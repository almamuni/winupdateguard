$ErrorActionPreference = "Stop"

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "ERROR: Please run this script in an Administrator PowerShell window!" -ForegroundColor Red
    exit 1
}

$installDir = "C:\Program Files\WinUpdateGuard"
$destExe = Join-Path $installDir "WinUpdateGuard.exe"

Write-Host "1. Restoring Windows Update to normal (Unlocking)..."
if (Test-Path $destExe) {
    Start-Process -FilePath $destExe -ArgumentList "--unlock" -Wait
}

Write-Host "2. Stopping WinUpdateGuard..."
Get-Process -Name "WinUpdateGuard" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

Write-Host "3. Removing auto-start Scheduled Task..."
Unregister-ScheduledTask -TaskName "WinUpdateGuard" -Confirm:$false -ErrorAction SilentlyContinue

Write-Host "4. Removing registry settings & install folder..."
Remove-Item -Path "HKLM:\SOFTWARE\WinUpdateGuard" -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -Path $installDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "WinUpdateGuard uninstalled and Windows Update restored to default!" -ForegroundColor Green
