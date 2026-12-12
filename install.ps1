$ErrorActionPreference = "Stop"

# Verify running as Administrator
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "ERROR: Please run this script in an Administrator PowerShell window!" -ForegroundColor Red
    exit 1
}

$srcDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcExe = Join-Path $srcDir "WinUpdateGuard.exe"
$installDir = "C:\Program Files\WinUpdateGuard"
$destExe = Join-Path $installDir "WinUpdateGuard.exe"

if (-not (Test-Path $srcExe)) {
    Write-Host "ERROR: WinUpdateGuard.exe not found at $srcExe" -ForegroundColor Red
    exit 1
}

Write-Host "1. Stopping any existing WinUpdateGuard instance..."
Get-Process -Name "WinUpdateGuard" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

Write-Host "2. Installing to $installDir..."
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -Path $srcExe -Destination $destExe -Force
Copy-Item -Path (Join-Path $srcDir "uninstall.ps1") -Destination (Join-Path $installDir "uninstall.ps1") -Force

Write-Host "3. Registering persistent auto-start Scheduled Task (Highest Privileges, survives Windows updates)..."
$taskName = "WinUpdateGuard"
Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue

$action = New-ScheduledTaskAction -Execute $destExe -Argument "--boot"
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) `
    -RestartCount 3 `
    -RestartInterval (New-TimeSpan -Minutes 1)

Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null

Write-Host "4. Launching WinUpdateGuard (LOCKED mode active)..."
Start-Process -FilePath $destExe

Write-Host ""
Write-Host "SUCCESS! WinUpdateGuard is installed and running in your System Tray." -ForegroundColor Green
Write-Host "Open Settings -> Windows Update to see the 'Update: OFF' button right next to 'Check for updates'!" -ForegroundColor Cyan
