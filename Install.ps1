param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$project = Join-Path $PSScriptRoot "StremioAutoSelect.csproj"
$dataRoot = Join-Path $env:LOCALAPPDATA "Trackist\StremioAutoSelect"
$appRoot = Join-Path $dataRoot "app"
$published = Join-Path ([System.IO.Path]::GetTempPath()) "Trackist.StremioAutoSelect-$([guid]::NewGuid().ToString('N'))"
$executable = Join-Path $appRoot "Trackist.StremioAutoSelect.exe"

$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnetExecutable = if ($dotnetCommand) { $dotnetCommand.Source } else { $null }
$availableSdks = @()
if ($dotnetExecutable) {
    $availableSdks = & $dotnetExecutable --list-sdks
}

$hasSdk10 = [bool]($availableSdks | Where-Object { $_ -match '^10\.' })
if (-not $hasSdk10) {
    $userLocalDotnet = Join-Path $env:LOCALAPPDATA "Programs\dotnet-sdk10\dotnet.exe"
    if (Test-Path -LiteralPath $userLocalDotnet) {
        $dotnetExecutable = $userLocalDotnet
        $availableSdks = & $dotnetExecutable --list-sdks
        $hasSdk10 = [bool]($availableSdks | Where-Object { $_ -match '^10\.' })
    }
}

if (-not $hasSdk10) {
    throw ".NET SDK 10 is required to build the helper. Install the SDK, then run Install.ps1 again."
}

& $dotnetExecutable publish $project -c $Configuration -o $published
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

New-Item -ItemType Directory -Force -Path $appRoot | Out-Null
Copy-Item -Path (Join-Path $published "*") -Destination $appRoot -Recurse -Force
Remove-Item -LiteralPath $published -Recurse -Force

$settingsPath = Join-Path $dataRoot "settings.json"
if (-not (Test-Path -LiteralPath $settingsPath)) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "settings.example.json") -Destination $settingsPath
}

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
New-Item -Path $runKey -Force | Out-Null
Set-ItemProperty -Path $runKey -Name "TrackistStremioAutoSelect" -Value "`"$executable`""

Write-Host "Installed. Configure $settingsPath before enabling any provider."
Write-Host "The helper starts at sign-in and runs silently in the background."
