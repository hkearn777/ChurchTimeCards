# Church Time Cards

A web application for church employee time-card entry. The application uses Google Sheets for configuration, employee records, and time entries.

## Current Features

- Responsive HTML and CSS for desktop and mobile browsers
- Displays the requester's public IP address and current date/time
- Limits time entry to the configured church IP address or IPv6 network
- Validates Employee ID against the `Employees` worksheet
- Requires employees to have `Active = Yes`
- Supports punch `IN` and `OUT` actions
- Accepts optional comments/notes
- Appends one row per punch to `TimeEntries`
- Updates the employee's `Status` and `LastStatusUpdate` fields

## Technology

- .NET 9 / ASP.NET Core
- Google Sheets API
- Google Cloud Run
- Google Secret Manager
- PowerShell deployment script

## Google Sheet Structure

The application is configured to use the existing `Time Cards` spreadsheet.

### `Config` worksheet

Row 1 contains `OptionId` and `OptionValue`.

| OptionId | Purpose |
| --- | --- |
| `IPAddress` | Church public IPv4 address |
| `IPAddressV6` | Church public IPv6 address or CIDR prefix, such as `2603:xxxx:xxxx:xxxx::/64` |

`IPAddressV6` is optional until the church network's IPv6 prefix is confirmed. Do not use a link-local address beginning with `fe80::`.

### `Employees` worksheet

| Column | Header |
| --- | --- |
| A | `Employee ID` |
| B | `FirstName` |
| C | `LastName` |
| D | `Role ID` |
| E | `CompanyId` |
| F | `Active` (`Yes` or `No`) |
| G | `Status` |
| H | `LastStatusUpdate` |

### `TimeEntries` worksheet

| Column | Header |
| --- | --- |
| A | `TimeEntryId` |
| B | `EmployeeId` |
| C | `TimeStamp` |
| D | `Action` (`IN` or `OUT`) |
| E | `Comments` |
| F | `AdjustedBy` |
| G | `AdjustedDate` |

## Prerequisites

- .NET 9 SDK
- Visual Studio or the `dotnet` CLI
- Google Cloud SDK for deployment
- A Google service-account key with access to Google Sheets
- The `Time Cards` spreadsheet shared with the service-account email

## Local Setup

1. Clone the repository:

```cmd
git clone https://github.com/hkearn777/ChurchTimeCards.git
cd ChurchTimeCards
```

2. Place the Google service-account JSON key in the project root as `credentials.json`.

`credentials.json` is ignored by Git and must never be committed.

3. Create an ignored `appsettings.Development.json` file in the project root and provide the private spreadsheet ID:

```json
{
  "TimeCards": {
    "SpreadsheetId": "YOUR_SPREADSHEET_ID"
  }
}
```

`appsettings.Development.json` is ignored by Git. The spreadsheet ID is an identifier rather than a credential, but keeping it out of the public repository reduces unnecessary exposure.

4. Run the app:

```cmd
dotnet run
```

For Visual Studio environments affected by browser-refresh startup issues, select the `ChurchTimeCards-CLI` debug profile.

## Local Network Testing

A request sent to the local app is received as loopback (`::1` or `127.0.0.1`). The application treats IPv4 and IPv6 loopback addresses as equivalent, so either loopback value can be temporarily used in the `IPAddress` configuration during local testing.

## Google Cloud Deployment

The deployment script expects:

- Google Cloud CLI to be installed and authenticated
- An active Google Cloud project selected
- `credentials.json` in the project directory

First-time Google Cloud setup:

```cmd
gcloud auth login
gcloud config set project YOUR_GCP_PROJECT_ID
gcloud services enable run.googleapis.com cloudbuild.googleapis.com secretmanager.googleapis.com artifactregistry.googleapis.com
```

Set the spreadsheet ID for deployment (or pass `-SpreadsheetId` directly):

```powershell
$env:TIMECARDS_SPREADSHEET_ID = "YOUR_SPREADSHEET_ID"
.\Deploy-ChurchTimeCards.ps1
```

The script creates or uses the `ctc-google-credentials` secret, grants Cloud Run access to it, builds with the included Dockerfile, and deploys the `church-time-cards` Cloud Run service to `us-central1`.

At runtime, credentials are provided through `GOOGLE_CREDENTIALS_JSON`; the local `credentials.json` file is only a local-development and deployment-source fallback.

## How a Punch Works

1. The server reads the requester's public IP address.
2. The configured church IPv4 or IPv6 network is checked.
3. The employee ID must exist in `Employees` column A.
4. `Employees` column F must equal `Yes`.
5. The punch action and optional comments are appended to `TimeEntries`.
6. The employee status is updated to `Clocked In` or `Clocked Out`.
7. `LastStatusUpdate` is set to the current local timestamp.

## Future Work

- Finalize the church's public IPv6 prefix with the network administrator
- Add payroll calculation and reporting routes
- Add administrative correction workflows
- Add automated tests and deployment checks
