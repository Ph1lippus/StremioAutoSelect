param(
    [switch]$RemoveSettingsAndLogs
)

$ErrorActionPreference = "Stop"
$dataRoot = Join-Path $env:LOCALAPPDATA "Trackist\StremioAutoSelect"
$appRoot = Join-Path $dataRoot "app"
$executable = Join-Path $appRoot "Trackist.StremioAutoSelect.exe"
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

if (Test-Path -LiteralPath $runKey) {
    Remove-ItemProperty -Path $runKey -Name "TrackistStremioAutoSelect" -ErrorAction SilentlyContinue
}

$currentSession = (Get-Process -Id $PID).SessionId
$runningHelpers = Get-Process -Name "Trackist.StremioAutoSelect" -ErrorAction SilentlyContinue
foreach ($helper in $runningHelpers) {
    if ($helper.SessionId -eq $currentSession -and $helper.Path -eq $executable) {
        Stop-Process -Id $helper.Id -Force
    }
}

if (Test-Path -LiteralPath $appRoot) {
    Remove-Item -LiteralPath $appRoot -Recurse -Force
}

if ($RemoveSettingsAndLogs -and (Test-Path -LiteralPath $dataRoot)) {
    Remove-Item -LiteralPath (Join-Path $dataRoot "settings.json") -Force -ErrorAction SilentlyContinue
    $logs = Join-Path $dataRoot "logs"
    if (Test-Path -LiteralPath $logs) {
        Remove-Item -LiteralPath $logs -Recurse -Force
    }
}

Write-Host "Uninstalled. User settings and logs were preserved unless -RemoveSettingsAndLogs was specified."
