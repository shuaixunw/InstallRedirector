$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"

if (-not (Test-Path $csc)) {
    throw "Could not find .NET Framework 64-bit C# compiler at $csc"
}

$outExe = Join-Path $root "InstallRedirector.exe"
$manifest = Join-Path $root "app.manifest"
$sources = Get-ChildItem (Join-Path $root "src") -Filter "*.cs" | ForEach-Object { $_.FullName }

Write-Host "Building InstallRedirector.exe..."
& $csc `
    /nologo `
    /target:winexe `
    /platform:x64 `
    /optimize+ `
    /utf8output `
    /win32manifest:"$manifest" `
    /out:"$outExe" `
    /reference:"$fw\System.dll" `
    /reference:"$fw\System.Core.dll" `
    /reference:"$fw\System.Drawing.dll" `
    /reference:"$fw\System.Windows.Forms.dll" `
    /reference:"$fw\System.Web.Extensions.dll" `
    /reference:"$wpf\UIAutomationClient.dll" `
    /reference:"$wpf\UIAutomationTypes.dll" `
    /reference:"$wpf\WindowsBase.dll" `
    $sources

if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $outExe"
Get-Item $outExe | Select-Object Name, Length, LastWriteTime
