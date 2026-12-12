$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpfDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF"
$outExe = Join-Path $dir "WinUpdateGuard.exe"

Write-Host "Building WinUpdateGuard.exe..."
& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /win32icon:"$dir\app.ico" `
    /win32manifest:"$dir\app.manifest" `
    /out:"$outExe" `
    /r:System.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.ServiceProcess.dll `
    /r:"$wpfDir\WindowsBase.dll" `
    /r:"$wpfDir\UIAutomationClient.dll" `
    /r:"$wpfDir\UIAutomationTypes.dll" `
    "$dir\Program.cs" `
    "$dir\MainWindow.cs" `
    "$dir\UpdateEngine.cs" `
    "$dir\OverlayManager.cs"

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$info = Get-Item $outExe
Write-Host "Build succeeded: $($info.FullName) ($([Math]::Round($info.Length / 1KB, 1)) KB)"

$setupExe = Join-Path $dir "WinUpdateGuard_Setup.exe"
Write-Host "Building standalone WinUpdateGuard_Setup.exe..."
& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /win32icon:"$dir\app.ico" `
    /win32manifest:"$dir\app.manifest" `
    /resource:"$outExe,WinUpdateGuard.exe" `
    /out:"$setupExe" `
    /r:System.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    "$dir\SetupProgram.cs"

if ($LASTEXITCODE -ne 0) {
    throw "Setup compilation failed with exit code $LASTEXITCODE"
}

$setupInfo = Get-Item $setupExe
Write-Host "Setup build succeeded: $($setupInfo.FullName) ($([Math]::Round($setupInfo.Length / 1KB, 1)) KB)"
