param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [string]$OutputDir = ""
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrEmpty($OutputDir)) { $OutputDir = Join-Path $Root 'dist' }
$csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler not found: $csc" }
$sourceNames = @('Diagnostics.cs', 'Settings.cs', 'BatteryNotifications.cs', 'BatteryHistory.cs', 'Presentation.cs', 'SettingsForm.cs', 'HistoryForm.cs', 'ScanWire.cs', 'ScanCoordinator.cs', 'DeviceRegistry.cs', 'RefreshPolicy.cs', 'Listener.cs', 'TrayText.cs', 'BatteryStrings.cs')
$sources = $sourceNames | ForEach-Object { Join-Path (Join-Path $Root 'src') $_ }
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$out = Join-Path $OutputDir 'BatteryStrings.exe'
& $csc /nologo /target:winexe /optimize+ /platform:anycpu /codepage:65001 `
    "/out:$out" "/win32icon:$(Join-Path $Root 'src\app.ico')" `
    /r:System.dll /r:System.Core.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll @sources
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
$f = Get-Item -LiteralPath $out
Write-Output ("Built {0} ({1} bytes) version {2}, SHA256 {3}" -f $f.FullName, $f.Length, $f.VersionInfo.FileVersion, (Get-FileHash -LiteralPath $f.FullName -Algorithm SHA256).Hash)
