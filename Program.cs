using System.Net;
using ChurchTimeCards.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<GoogleSheetsService>();

var app = builder.Build();

app.MapGet("/", async (HttpContext context, GoogleSheetsService sheetsService) =>
{
    try
    {
        var userIp = GetClientIpAddress(context);
        var churchIps = await sheetsService.GetChurchPublicIpAddressesAsync();
        var isOnsite = IpMatches(userIp, churchIps);

        var html = BuildHomePage(userIp, DateTimeOffset.Now, isOnsite);
        return Results.Content(html, "text/html");
    }
    catch (Exception ex)
    {
        var errorHtml = BuildErrorPage(ex.Message);
        return Results.Content(errorHtml, "text/html", statusCode: 503);
    }
});

app.MapPost("/punch", async (HttpContext context, GoogleSheetsService sheetsService) =>
{
    try
    {
        var userIp = GetClientIpAddress(context);
        var churchIps = await sheetsService.GetChurchPublicIpAddressesAsync();
        var isOnsite = IpMatches(userIp, churchIps);

        if (!isOnsite)
        {
            return Results.Content(BuildHomePage(userIp, DateTimeOffset.Now, false), "text/html");
        }

        var form = await context.Request.ReadFormAsync();
        var employeeId = form["employeeId"].ToString().Trim();
        var action = form["action"].ToString().Trim().ToUpperInvariant();
        var comments = form["comments"].ToString().Trim();

        if (string.IsNullOrWhiteSpace(employeeId))
        {
            var html = BuildHomePage(userIp, DateTimeOffset.Now, true, "Employee ID is required.", employeeId, action, comments);
            return Results.Content(html, "text/html", statusCode: 400);
        }

        if (action is not "IN" and not "OUT")
        {
            var html = BuildHomePage(userIp, DateTimeOffset.Now, true, "Please select IN or OUT.", employeeId, action, comments);
            return Results.Content(html, "text/html", statusCode: 400);
        }

        var employeeValidation = await sheetsService.ValidateEmployeeAsync(employeeId);
        if (!employeeValidation.Exists)
        {
            var html = BuildHomePage(userIp, DateTimeOffset.Now, true, "Employee ID was not found. Please check and try again.", employeeId, action, comments);
            return Results.Content(html, "text/html", statusCode: 400);
        }

        if (!employeeValidation.IsActive)
        {
            var html = BuildHomePage(userIp, DateTimeOffset.Now, true, "Employee ID is not active. Please contact your administrator.", employeeId, action, comments);
            return Results.Content(html, "text/html", statusCode: 400);
        }

        var timeEntryId = await sheetsService.CreateTimeEntryAsync(employeeId, action, comments);
        var status = action == "IN" ? "Clocked In" : "Clocked Out";
        await sheetsService.UpdateEmployeeStatusAsync(employeeValidation.RowNumber, status);

        return Results.Content(BuildCompletePage(DateTimeOffset.Now, employeeId, action, timeEntryId), "text/html");
    }
    catch (Exception ex)
    {
        var errorHtml = BuildErrorPage(ex.Message);
        return Results.Content(errorHtml, "text/html", statusCode: 503);
    }
});

app.Run();

static string GetClientIpAddress(HttpContext context)
{
    var forwardedFor = context.Request.Headers["X-Forwarded-For"].ToString();
    var candidate = forwardedFor
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .FirstOrDefault();

    if (string.IsNullOrWhiteSpace(candidate))
    {
        candidate = context.Connection.RemoteIpAddress?.ToString();
    }

    if (!IPAddress.TryParse(candidate, out var address))
    {
        return "Unknown";
    }

    if (address.IsIPv4MappedToIPv6)
    {
        address = address.MapToIPv4();
    }

    return address.ToString();
}

static bool IpMatches(string userIp, ChurchPublicIpAddresses churchIps)
{
    if (!IPAddress.TryParse(userIp, out var userAddress))
    {
        return false;
    }

    if (userAddress.IsIPv4MappedToIPv6)
    {
        userAddress = userAddress.MapToIPv4();
    }

    var configuredAddress = userAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
        ? churchIps.IPv4
        : churchIps.IPv6;

    if (string.IsNullOrWhiteSpace(configuredAddress))
    {
        return false;
    }

    var configuredParts = configuredAddress.Split('/', 2, StringSplitOptions.TrimEntries);
    if (!IPAddress.TryParse(configuredParts[0], out var churchAddress))
    {
        return false;
    }

    if (configuredParts.Length == 1)
    {
        return userAddress.AddressFamily == churchAddress.AddressFamily
            && (userAddress.Equals(churchAddress)
                || (IPAddress.IsLoopback(userAddress) && IPAddress.IsLoopback(churchAddress)));
    }

    if (!int.TryParse(configuredParts[1], out var prefixLength))
    {
        return false;
    }

    return IsInIpNetwork(userAddress, churchAddress, prefixLength);
}

static bool IsInIpNetwork(IPAddress address, IPAddress network, int prefixLength)
{
    if (address.AddressFamily != network.AddressFamily)
    {
        return false;
    }

    var addressBytes = address.GetAddressBytes();
    var networkBytes = network.GetAddressBytes();
    var maximumPrefixLength = addressBytes.Length * 8;
    if (prefixLength < 0 || prefixLength > maximumPrefixLength)
    {
        return false;
    }

    var fullBytes = prefixLength / 8;
    var remainingBits = prefixLength % 8;

    for (var index = 0; index < fullBytes; index++)
    {
        if (addressBytes[index] != networkBytes[index])
        {
            return false;
        }
    }

    if (remainingBits == 0)
    {
        return true;
    }

    var mask = (byte)(0xFF << (8 - remainingBits));
    return (addressBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
}

static string BuildHomePage(
    string userIp,
    DateTimeOffset now,
    bool isOnsite,
    string? validationError = null,
    string? employeeIdValue = null,
    string? selectedAction = null,
    string? commentsValue = null)
{
    var safeEmployeeId = WebUtility.HtmlEncode(employeeIdValue ?? string.Empty);
    var safeComments = WebUtility.HtmlEncode(commentsValue ?? string.Empty);
    var isInSelected = string.Equals(selectedAction, "IN", StringComparison.OrdinalIgnoreCase);
    var isOutSelected = string.Equals(selectedAction, "OUT", StringComparison.OrdinalIgnoreCase);

    var content = isOnsite
        ? $@"
            <form method='post' action='/punch'>
                <div class='field'>
                    <label for='employeeId'>Employee ID</label>
                    <input id='employeeId' name='employeeId' type='text' maxlength='50' value='{safeEmployeeId}' required />
                </div>
                <div class='field'>
                    <label>Action</label>
                    <div class='actions'>
                        <label class='action-option'><input type='radio' name='action' value='IN' {(isInSelected ? "checked" : string.Empty)} required> IN</label>
                        <label class='action-option'><input type='radio' name='action' value='OUT' {(isOutSelected ? "checked" : string.Empty)} required> OUT</label>
                    </div>
                </div>
                <div class='field'>
                    <label for='comments'>Comments / Notes (optional)</label>
                    <textarea id='comments' name='comments' rows='3' maxlength='500' placeholder='Optional notes...'>{safeComments}</textarea>
                </div>
                {(string.IsNullOrWhiteSpace(validationError) ? string.Empty : $"<p class='error'>{WebUtility.HtmlEncode(validationError)}</p>")}
                <button type='submit'>Submit Punch</button>
            </form>"
        : @"
            <div class='notice'>
                <h2>Offsite access</h2>
                <p>Time entry can only be performed onsite.</p>
            </div>";

    return $@"
<!DOCTYPE html>
<html lang='en'>
<head>
  <meta charset='UTF-8'>
  <meta name='viewport' content='width=device-width, initial-scale=1.0'>
  <title>Church Time Cards</title>
  <style>
    * {{ box-sizing: border-box; }}
    body {{ margin: 0; font-family: Arial, sans-serif; background: #f1f5f9; color: #0f172a; }}
    .page {{ min-height: 100vh; display: flex; align-items: center; justify-content: center; padding: 1rem; }}
    .card {{ width: 100%; max-width: 560px; background: #fff; border-radius: 12px; box-shadow: 0 8px 26px rgba(15, 23, 42, .12); padding: 1.5rem; }}
    h1 {{ margin: 0 0 .4rem; font-size: 1.8rem; }}
    .meta {{ margin: 0 0 1rem; color: #334155; }}
    .meta p {{ margin: .4rem 0; overflow-wrap: anywhere; }}
    .field {{ margin: .8rem 0; }}
    label {{ display: block; font-weight: 700; margin-bottom: .35rem; }}
    input, textarea {{ width: 100%; padding: .7rem; border: 1px solid #cbd5e1; border-radius: 8px; font-size: 1rem; font-family: inherit; }}
    textarea {{ resize: vertical; }}
    .actions {{ display: flex; gap: .8rem; margin-top: .2rem; }}
    .action-option {{ display: inline-flex; align-items: center; gap: .35rem; font-weight: 600; }}
    .action-option input {{ width: auto; }}
    button {{ width: 100%; margin-top: .6rem; padding: .8rem; border: 0; border-radius: 8px; background: #2563eb; color: #fff; font-weight: 700; font-size: 1rem; cursor: pointer; }}
    button:hover {{ background: #1d4ed8; }}
    .notice {{ border: 1px solid #fecaca; background: #fef2f2; color: #991b1b; border-radius: 8px; padding: .9rem; }}
    .notice h2 {{ margin: 0 0 .4rem; font-size: 1.1rem; }}
    .notice p {{ margin: 0; }}
    .error {{ color: #b91c1c; margin: 0; font-weight: 700; }}
  </style>
</head>
<body>
  <main class='page'>
    <section class='card'>
      <h1>Church Time Cards</h1>
      <div class='meta'>
        <p><strong>Public IP address:</strong> {WebUtility.HtmlEncode(userIp)}</p>
        <p><strong>Current Date and Time:</strong> {now:yyyy-MM-dd hh:mm:ss tt zzz}</p>
      </div>
      {content}
    </section>
  </main>
</body>
</html>";
}

static string BuildCompletePage(DateTimeOffset now, string employeeId, string action, int timeEntryId)
{
    return $@"
<!DOCTYPE html>
<html lang='en'>
<head>
  <meta charset='UTF-8'>
  <meta name='viewport' content='width=device-width, initial-scale=1.0'>
  <title>Time Card Entry Complete</title>
  <style>
    body {{ margin: 0; min-height: 100vh; display: grid; place-items: center; font-family: Arial, sans-serif; background: #f1f5f9; color: #0f172a; padding: 1rem; }}
    .card {{ width: 100%; max-width: 500px; background: #fff; border-radius: 12px; box-shadow: 0 8px 26px rgba(15, 23, 42, .12); padding: 1.6rem; text-align: center; }}
    h1 {{ margin-top: 0; }}
    p {{ margin: .45rem 0; }}
    a {{ display: inline-block; margin-top: 1rem; padding: .7rem 1rem; border-radius: 8px; background: #2563eb; color: #fff; text-decoration: none; font-weight: 700; }}
  </style>
</head>
<body>
  <section class='card'>
    <h1>Time card entry complete</h1>
    <p><strong>Entry ID:</strong> {timeEntryId}</p>
    <p><strong>Employee ID:</strong> {WebUtility.HtmlEncode(employeeId)}</p>
    <p><strong>Action:</strong> {WebUtility.HtmlEncode(action)}</p>
    <p>{now:yyyy-MM-dd hh:mm:ss tt zzz}</p>
    <a href='/'>Return Home</a>
  </section>
</body>
</html>";
}

static string BuildErrorPage(string message)
{
    return $@"
<!DOCTYPE html>
<html lang='en'>
<head>
  <meta charset='UTF-8'>
  <meta name='viewport' content='width=device-width, initial-scale=1.0'>
  <title>Configuration Issue</title>
  <style>
    body {{ margin: 0; min-height: 100vh; display: grid; place-items: center; padding: 1rem; font-family: Arial, sans-serif; background: #f1f5f9; color: #0f172a; }}
    .card {{ width: 100%; max-width: 560px; border: 1px solid #fecaca; background: #fff1f2; color: #881337; border-radius: 12px; padding: 1.25rem; }}
    h1 {{ margin-top: 0; }}
    p {{ overflow-wrap: anywhere; }}
  </style>
</head>
<body>
  <section class='card'>
    <h1>Unable to load time cards</h1>
    <p>{WebUtility.HtmlEncode(message)}</p>
  </section>
</body>
</html>";
}
