$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$projRoot = Split-Path -Parent $root
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"

$binDir = Join-Path $root "bin"
if (-not (Test-Path $binDir)) { New-Item -ItemType Directory -Path $binDir | Out-Null }

$mockExe = Join-Path $binDir "MockWindowApp.exe"
$testExe = Join-Path $binDir "TestRunner.exe"

Write-Host "Compiling MockWindowApp.exe..."
& $csc /nologo /target:winexe /platform:x64 /utf8output /out:"$mockExe" `
    /reference:"$fw\System.dll" `
    /reference:"$fw\System.Drawing.dll" `
    /reference:"$fw\System.Windows.Forms.dll" `
    (Join-Path $root "MockWindowApp.cs")
if ($LASTEXITCODE -ne 0) { throw "MockWindowApp compilation failed" }

Write-Host "Compiling TestRunner.exe..."
$coreSources = @(
    "L.cs",
    "AppConfig.cs",
    "NativeMethods.cs",
    "PathRewriter.cs",
    "RegistryRedirector.cs",
    "InstallerUiWatcher.cs",
    "InstallerLauncher.cs",
    "CDriveMonitor.cs",
    "AutoLinkManager.cs"
) | ForEach-Object { Join-Path (Join-Path $projRoot "src") $_ }

& $csc /nologo /target:exe /platform:x64 /utf8output /out:"$testExe" `
    /reference:"$fw\System.dll" `
    /reference:"$fw\System.Core.dll" `
    /reference:"$fw\System.Drawing.dll" `
    /reference:"$fw\System.Windows.Forms.dll" `
    /reference:"$fw\System.Web.Extensions.dll" `
    /reference:"$wpf\UIAutomationClient.dll" `
    /reference:"$wpf\UIAutomationTypes.dll" `
    /reference:"$wpf\WindowsBase.dll" `
    $coreSources (Join-Path $root "TestRunner.cs")
if ($LASTEXITCODE -ne 0) { throw "TestRunner compilation failed" }

Write-Host "Running automated tests..."
& $testExe "$mockExe"
exit $LASTEXITCODE
