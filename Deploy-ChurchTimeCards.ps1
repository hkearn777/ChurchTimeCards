param(
    [string]$SpreadsheetId = $env:TIMECARDS_SPREADSHEET_ID
)

$ErrorActionPreference = "Stop"

function Invoke-GCloud {
	param(
		[Parameter(Mandatory = $true)]
		[string[]]$Arguments,
		[switch]$IgnoreExitCode,
		[switch]$Quiet
	)

	$previousErrorActionPreference = $ErrorActionPreference
	$ErrorActionPreference = "Continue"
	try {
		$output = & gcloud @Arguments 2>&1
		$exitCode = $LASTEXITCODE
	}
	finally {
		$ErrorActionPreference = $previousErrorActionPreference
	}

	if (-not $Quiet -and $output) {
		$output | ForEach-Object { Write-Host $_ }
	}

	if (-not $IgnoreExitCode -and $exitCode -ne 0) {
		throw "gcloud command failed (exit $exitCode): gcloud $($Arguments -join ' ')"
	}

	return [PSCustomObject]@{
		ExitCode = $exitCode
		Output = ($output -join "`n")
	}
}

$ServiceName = "church-time-cards"
$Region = "us-central1"
$SecretName = "ctc-google-credentials"
$ApplicationName = "Church Time Cards"
$scriptPath = Split-Path -Parent $MyInvocation.MyCommand.Path

Set-Location $scriptPath

Write-Host "Church Time Cards - Google Cloud Run Deployment" -ForegroundColor Cyan
Write-Host "Project directory: $scriptPath" -ForegroundColor Gray
Write-Host ""

if (-not (Test-Path "credentials.json")) {
	throw "credentials.json was not found in the project directory."
}

if (-not (Test-Path "Dockerfile")) {
	throw "Dockerfile was not found in the project directory."
}

if ([string]::IsNullOrWhiteSpace($SpreadsheetId)) {
	throw "Set TIMECARDS_SPREADSHEET_ID or run the script with -SpreadsheetId YOUR_SPREADSHEET_ID."
}

$projectResult = Invoke-GCloud -Arguments @("config", "get-value", "project") -Quiet
$projectId = $projectResult.Output.Trim()
if ([string]::IsNullOrWhiteSpace($projectId) -or $projectId -eq "(unset)") {
	throw "No active gcloud project is configured. Run 'gcloud config set project YOUR_PROJECT_ID'."
}

Write-Host "Deploying to project: $projectId" -ForegroundColor Yellow
Write-Host "Checking Google credentials secret..." -ForegroundColor Green

$secretDescribeResult = Invoke-GCloud -Arguments @("secrets", "describe", $SecretName, "--project=$projectId") -IgnoreExitCode -Quiet
if ($secretDescribeResult.ExitCode -ne 0) {
	Write-Host "Creating secret $SecretName..." -ForegroundColor Yellow
	Invoke-GCloud -Arguments @("secrets", "create", $SecretName, "--data-file=credentials.json", "--project=$projectId") -Quiet | Out-Null
}
else {
	Write-Host "Secret $SecretName already exists; current version will be used." -ForegroundColor Gray
}

$projectNumberResult = Invoke-GCloud -Arguments @("projects", "describe", $projectId, "--format=value(projectNumber)") -Quiet
$projectNumber = $projectNumberResult.Output.Trim()
if ([string]::IsNullOrWhiteSpace($projectNumber)) {
	throw "Unable to determine the Google Cloud project number."
}

$computeServiceAccount = "$projectNumber-compute@developer.gserviceaccount.com"
Write-Host "Ensuring $computeServiceAccount can access $SecretName..." -ForegroundColor Green
Invoke-GCloud -Arguments @(
	"secrets", "add-iam-policy-binding", $SecretName,
	"--member=serviceAccount:$computeServiceAccount",
	"--role=roles/secretmanager.secretAccessor",
	"--project=$projectId"
) -Quiet | Out-Null

$envVars = "TimeCards__SpreadsheetId=$SpreadsheetId,GoogleSheets__ApplicationName=$ApplicationName"
$secretVars = "GOOGLE_CREDENTIALS_JSON=$SecretName`:latest"

Write-Host "Building and deploying $ServiceName..." -ForegroundColor Green
Invoke-GCloud -Arguments @(
	"run", "deploy", $ServiceName,
	"--source", ".",
	"--platform", "managed",
	"--region", $Region,
	"--allow-unauthenticated",
	"--set-env-vars", $envVars,
	"--set-secrets", $secretVars,
	"--project=$projectId"
) | Out-Null

Write-Host ""
Write-Host "Deployment completed successfully." -ForegroundColor Green
Write-Host "Retrieving service URL..." -ForegroundColor Gray
$serviceUrlResult = Invoke-GCloud -Arguments @(
	"run", "services", "describe", $ServiceName,
	"--region=$Region",
	"--project=$projectId",
	"--format=value(status.url)"
) -Quiet
Write-Host $serviceUrlResult.Output.Trim()
