param([string]$Root = (Split-Path -Parent $PSScriptRoot))
$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
$artifacts = Join-Path $Root 'artifacts'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null
$srcDir = Join-Path $Root 'src'
$sourceNames = @('Diagnostics.cs', 'Settings.cs', 'BatteryNotifications.cs', 'BatteryHistory.cs', 'Presentation.cs', 'SettingsForm.cs', 'HistoryForm.cs', 'ScanWire.cs', 'ScanCoordinator.cs', 'DeviceRegistry.cs', 'RefreshPolicy.cs', 'Listener.cs', 'TrayText.cs', 'BatteryStrings.cs')
$sources = $sourceNames | ForEach-Object { Join-Path $srcDir $_ }
$refs = @('/r:System.dll', '/r:System.Core.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll')
$testExe = Join-Path $artifacts 'Stage01Tests.exe'
$fakeExe = Join-Path $artifacts 'FakeScanWorker.exe'
& $csc /nologo /target:exe /optimize+ /platform:anycpu /codepage:65001 /main:BatteryStrings.Tests.TestRunner `
    "/out:$testExe" @refs @sources `
    (Join-Path $Root 'tests\PipeFixture.cs') (Join-Path $Root 'tests\Stage01TestSupport.cs') (Join-Path $Root 'tests\Beta01Tests.cs') (Join-Path $Root 'tests\Beta02Tests.cs') (Join-Path $Root 'tests\Beta03Tests.cs') (Join-Path $Root 'tests\TestRunner.cs')
if ($LASTEXITCODE -ne 0) { throw "Test build failed: $LASTEXITCODE" }
& $csc /nologo /target:exe /optimize+ /platform:anycpu /codepage:65001 /main:BatteryStrings.Tests.FakeScanWorker `
    "/out:$fakeExe" @refs @sources (Join-Path $Root 'tests\FakeScanWorker.cs')
if ($LASTEXITCODE -ne 0) { throw "Fake worker build failed: $LASTEXITCODE" }
$output = Join-Path $artifacts 'Stage01-tests-output.txt'
& $testExe *> $output
$code = $LASTEXITCODE
[System.IO.File]::ReadAllText($output, [System.Text.Encoding]::UTF8)
exit $code
