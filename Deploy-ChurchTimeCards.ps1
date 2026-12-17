param(
    [string]$SpreadsheetId = $env:TIMECARDS_SPREADSHEET_ID
)

$ErrorActionPreference = "Stop"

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

$projectId = (& gcloud config get-value project 2>$null).Trim()
if ([string]::IsNullOrWhiteSpace($projectId) -or $projectId -eq "(unset)") {
	throw "No active gcloud project is configured. Run 'gcloud config set project YOUR_PROJECT_ID'."
}

Write-Host "Deploying to project: $projectId" -ForegroundColor Yellow
Write-Host "Checking Google credentials secret..." -ForegroundColor Green

& gcloud secrets describe $SecretName --project=$projectId *> $null
if ($LASTEXITCODE -ne 0) {
	Write-Host "Creating secret $SecretName..." -ForegroundColor Yellow
	& gcloud secrets create $SecretName --data-file="credentials.json" --project=$projectId
	if ($LASTEXITCODE -ne 0) {
		throw "Unable to create secret $SecretName."
	}
}
else {
	Write-Host "Secret $SecretName already exists; current version will be used." -ForegroundColor Gray
}

$projectNumber = (& gcloud projects describe $projectId --format="value(projectNumber)").Trim()
if ([string]::IsNullOrWhiteSpace($projectNumber)) {
	throw "Unable to determine the Google Cloud project number."
}

$computeServiceAccount = "$projectNumber-compute@developer.gserviceaccount.com"
Write-Host "Ensuring $computeServiceAccount can access $SecretName..." -ForegroundColor Green
& gcloud secrets add-iam-policy-binding $SecretName `
	--member="serviceAccount:$computeServiceAccount" `
	--role="roles/secretmanager.secretAccessor" `
	--project=$projectId *> $null
if ($LASTEXITCODE -ne 0) {
	throw "Unable to grant Secret Manager access."
}

$envVars = "TimeCards__SpreadsheetId=$SpreadsheetId,GoogleSheets__ApplicationName=$ApplicationName"
$secretVars = "GOOGLE_CREDENTIALS_JSON=$SecretName`:latest"

Write-Host "Building and deploying $ServiceName..." -ForegroundColor Green
& gcloud run deploy $ServiceName `
	--source . `
	--platform managed `
	--region $Region `
	--allow-unauthenticated `
	--set-env-vars $envVars `
	--set-secrets $secretVars `
	--project=$projectId

if ($LASTEXITCODE -ne 0) {
	throw "Cloud Run deployment failed. Check the output above for details."
}

Write-Host ""
Write-Host "Deployment completed successfully." -ForegroundColor Green
Write-Host "Retrieving service URL..." -ForegroundColor Gray
& gcloud run services describe $ServiceName `
	--region=$Region `
	--project=$projectId `
	--format="value(status.url)"
