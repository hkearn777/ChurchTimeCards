using System.Net;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Services;
using Google.Apis.Sheets.v4;
using Google.Apis.Sheets.v4.Data;

namespace ChurchTimeCards.Services;

public sealed record EmployeeValidationResult(bool Exists, bool IsActive, int RowNumber);
public sealed record ChurchPublicIpAddresses(string? IPv4, string? IPv6);

public sealed class GoogleSheetsService
{
    private readonly IConfiguration _configuration;
    private readonly ILogger<GoogleSheetsService> _logger;
    private SheetsService? _sheetsService;

    public GoogleSheetsService(IConfiguration configuration, ILogger<GoogleSheetsService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<ChurchPublicIpAddresses> GetChurchPublicIpAddressesAsync()
    {
        var spreadsheetId = GetTimeCardsSpreadsheetId();
        var service = await GetSheetsServiceAsync();
        var response = await service.Spreadsheets.Values.Get(spreadsheetId, "Config!A:B").ExecuteAsync();

        var values = response.Values;
        if (values == null || values.Count < 2)
        {
            throw new InvalidOperationException("Config tab must include OptionId/OptionValue rows.");
        }

        string? ipv4 = null;
        string? ipv6 = null;

        foreach (var row in values.Skip(1))
        {
            var optionId = row.Count > 0 ? row[0]?.ToString()?.Trim() : string.Empty;
            var optionValue = row.Count > 1 ? row[1]?.ToString()?.Trim() : string.Empty;

            if (string.Equals(optionId, "IPAddress", StringComparison.OrdinalIgnoreCase))
            {
                ipv4 = ParseConfiguredIpAddress(optionValue, "IPAddress", System.Net.Sockets.AddressFamily.InterNetwork);
            }
            else if (string.Equals(optionId, "IPAddressV6", StringComparison.OrdinalIgnoreCase))
            {
                ipv6 = ParseConfiguredIpAddress(optionValue, "IPAddressV6", System.Net.Sockets.AddressFamily.InterNetworkV6);
            }
        }

        if (string.IsNullOrWhiteSpace(ipv4) && string.IsNullOrWhiteSpace(ipv6))
        {
            throw new InvalidOperationException("Config tab must contain IPAddress, IPAddressV6, or both.");
        }

        return new ChurchPublicIpAddresses(ipv4, ipv6);
    }

    private static string ParseConfiguredIpAddress(
        string value,
        string optionId,
        System.Net.Sockets.AddressFamily expectedFamily)
    {
        var parts = value.Split('/', 2, StringSplitOptions.TrimEntries);
        if (!IPAddress.TryParse(parts[0], out var ipAddress) || ipAddress.AddressFamily != expectedFamily)
        {
            throw new InvalidOperationException($"Config OptionId '{optionId}' does not contain a valid {expectedFamily} address or CIDR prefix.");
        }

        if (parts.Length == 1)
        {
            return ipAddress.ToString();
        }

        var maximumPrefixLength = expectedFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128;
        if (!int.TryParse(parts[1], out var prefixLength) || prefixLength < 0 || prefixLength > maximumPrefixLength)
        {
            throw new InvalidOperationException($"Config OptionId '{optionId}' has an invalid CIDR prefix length.");
        }

        return $"{ipAddress}/{prefixLength}";
    }

    public async Task<int> CreateTimeEntryAsync(string employeeId, string action, string? comments)
    {
        var spreadsheetId = GetTimeCardsSpreadsheetId();
        var service = await GetSheetsServiceAsync();

        var nextTimeEntryId = await GetNextTimeEntryIdAsync(service, spreadsheetId);
        var timeStamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var commentText = comments?.Trim() ?? string.Empty;

        var valueRange = new ValueRange
        {
            Values = new List<IList<object>>
            {
                new List<object>
                {
                    nextTimeEntryId,
                    employeeId,
                    timeStamp,
                    action,
                    commentText,
                    string.Empty,
                    string.Empty
                }
            }
        };

        var appendRequest = service.Spreadsheets.Values.Append(valueRange, spreadsheetId, "TimeEntries!A:G");
        appendRequest.ValueInputOption = SpreadsheetsResource.ValuesResource.AppendRequest.ValueInputOptionEnum.RAW;
        await appendRequest.ExecuteAsync();

        return nextTimeEntryId;
    }

    public async Task<EmployeeValidationResult> ValidateEmployeeAsync(string employeeId)
    {
        var spreadsheetId = GetTimeCardsSpreadsheetId();
        var service = await GetSheetsServiceAsync();

        var response = await service.Spreadsheets.Values.Get(spreadsheetId, "Employees!A2:G").ExecuteAsync();
        var values = response.Values;

        if (values == null)
        {
            return new EmployeeValidationResult(false, false, 0);
        }

        var rowNumber = 2;
        foreach (var row in values)
        {
            if (row.Count == 0)
            {
                rowNumber++;
                continue;
            }

            var existingEmployeeId = row[0]?.ToString()?.Trim();
            if (!string.Equals(existingEmployeeId, employeeId, StringComparison.OrdinalIgnoreCase))
            {
                rowNumber++;
                continue;
            }

            var activeValue = row.Count > 5 ? row[5]?.ToString()?.Trim() : string.Empty;
            var isActive = string.Equals(activeValue, "Yes", StringComparison.OrdinalIgnoreCase);

            return new EmployeeValidationResult(true, isActive, rowNumber);
        }

        return new EmployeeValidationResult(false, false, 0);
    }

    public async Task UpdateEmployeeStatusAsync(int employeeRowNumber, string status)
    {
        if (employeeRowNumber < 2)
        {
            throw new InvalidOperationException("Invalid employee row number for status update.");
        }

        var spreadsheetId = GetTimeCardsSpreadsheetId();
        var service = await GetSheetsServiceAsync();

        var range = $"Employees!G{employeeRowNumber}:H{employeeRowNumber}";
        var valueRange = new ValueRange
        {
            Values = new List<IList<object>>
            {
                new List<object>
                {
                    status,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                }
            }
        };

        var updateRequest = service.Spreadsheets.Values.Update(valueRange, spreadsheetId, range);
        updateRequest.ValueInputOption = SpreadsheetsResource.ValuesResource.UpdateRequest.ValueInputOptionEnum.RAW;
        await updateRequest.ExecuteAsync();
    }

    private string GetTimeCardsSpreadsheetId()
    {
        var spreadsheetId = _configuration["TimeCards:SpreadsheetId"];
        if (string.IsNullOrWhiteSpace(spreadsheetId))
        {
            throw new InvalidOperationException("Missing configuration value: TimeCards:SpreadsheetId");
        }

        return spreadsheetId;
    }

    private static async Task<int> GetNextTimeEntryIdAsync(SheetsService service, string spreadsheetId)
    {
        var response = await service.Spreadsheets.Values.Get(spreadsheetId, "TimeEntries!A2:A").ExecuteAsync();
        var values = response.Values;

        var maxTimeEntryId = 0;
        if (values != null)
        {
            foreach (var row in values)
            {
                if (row.Count > 0 && int.TryParse(row[0]?.ToString(), out var parsedId) && parsedId > maxTimeEntryId)
                {
                    maxTimeEntryId = parsedId;
                }
            }
        }

        return maxTimeEntryId + 1;
    }

    private async Task<SheetsService> GetSheetsServiceAsync()
    {
        if (_sheetsService != null)
        {
            return _sheetsService;
        }

        string credentialsJson;
        var credentialsBase64 = Environment.GetEnvironmentVariable("GOOGLE_CREDENTIALS_JSON_BASE64");

        if (!string.IsNullOrWhiteSpace(credentialsBase64))
        {
            credentialsJson = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(credentialsBase64));
            _logger.LogInformation("Using Google credentials from GOOGLE_CREDENTIALS_JSON_BASE64");
        }
        else
        {
            var credentialsFromEnv = Environment.GetEnvironmentVariable("GOOGLE_CREDENTIALS_JSON");
            if (!string.IsNullOrWhiteSpace(credentialsFromEnv))
            {
                credentialsJson = credentialsFromEnv;
                _logger.LogInformation("Using Google credentials from GOOGLE_CREDENTIALS_JSON");
            }
            else
            {
                var credentialsPath = _configuration["GoogleSheets:CredentialsPath"] ?? "credentials.json";
                credentialsJson = await File.ReadAllTextAsync(credentialsPath);
                _logger.LogInformation("Using Google credentials from file path {CredentialsPath}", credentialsPath);
            }
        }

#pragma warning disable CS0618
        var credential = GoogleCredential.FromJson(credentialsJson)
            .CreateScoped(SheetsService.Scope.Spreadsheets);
#pragma warning restore CS0618

        _sheetsService = new SheetsService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = _configuration["GoogleSheets:ApplicationName"] ?? "Church Time Cards"
        });

        return _sheetsService;
    }
}
