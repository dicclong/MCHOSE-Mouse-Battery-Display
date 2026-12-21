param(
    [Parameter(Mandatory = $true)][string]$Root,
    [string]$SoakDir = "",
    [int]$DurationSeconds = 86400,
    [int]$IntervalSeconds = 60
)
$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrEmpty($SoakDir)) { $SoakDir = Join-Path $Root 'artifacts\soak-24h' }
New-Item -ItemType Directory -Force -Path $SoakDir | Out-Null
$logDir = Join-Path $SoakDir 'logs-primary'
$fallbackDir = Join-Path $SoakDir 'logs-fallback'
$exe = Join-Path $Root 'dist\BatteryStrings.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "Missing release exe: $exe" }
$csv = Join-Path $SoakDir 'soak-samples.csv'
$summary = Join-Path $SoakDir 'soak-summary.txt'
$instance = 'soak-' + [guid]::NewGuid().ToString('N').Substring(0, 10)
if (-not (Test-Path -LiteralPath $csv)) {
    [IO.File]::AppendAllText($csv, "timestampUtc,alive,pid,handles,gdi,user,threads,privateMB,workingSetMB,cpuSeconds,scanCount,badScans,lastScanAgeSec,workerCount,lastLogWriteAgeSec,errorLogBytes,crashLogBytes`r`n", (New-Object Text.UTF8Encoding($false)))
}
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class SoakNative {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder b, int n);
    [DllImport("user32.dll")] public static extern uint GetGuiResources(IntPtr hProcess, uint flags);
    [DllImport("user32.dll", SetLastError=true)] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    public static IntPtr[] FormWindows(uint target) {
        var list = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr p) {
            uint pid; GetWindowThreadProcessId(h, out pid);
            if (pid == target) {
                var sb = new StringBuilder(256); GetClassName(h, sb, 256);
                if (sb.ToString().StartsWith("WindowsForms10.Window", StringComparison.Ordinal)) list.Add(h);
            }
            return true;
        }, IntPtr.Zero);
        return list.ToArray();
    }
    public static void PostClose(IntPtr h) { PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); }
}
'@
function Read-LinesShared([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return @() }
    $fs = New-Object IO.FileStream($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        $sr = New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8, $true)
        try { $text = $sr.ReadToEnd() } finally { $sr.Dispose() }
    } finally { $fs.Dispose() }
    return @($text -split "`r?`n" | Where-Object { $_.Length -gt 0 })
}
$startedUtc = [DateTime]::UtcNow
$appArgs = '--tray --test-instance ' + $instance + ' --log-dir "' + $logDir + '" --log-fallback-dir "' + $fallbackDir + '"'
$proc = Start-Process -FilePath $exe -ArgumentList $appArgs -PassThru -WindowStyle Hidden -RedirectStandardOutput (Join-Path $SoakDir 'app.stdout.txt') -RedirectStandardError (Join-Path $SoakDir 'app.stderr.txt')
$appPid = $proc.Id
$instance | Set-Content -LiteralPath (Join-Path $SoakDir 'instance.txt') -Encoding ASCII
$appPid | Set-Content -LiteralPath (Join-Path $SoakDir 'app.pid') -Encoding ASCII
$PID | Set-Content -LiteralPath (Join-Path $SoakDir 'monitor.pid') -Encoding ASCII
[IO.File]::WriteAllText((Join-Path $SoakDir 'soak-started.txt'), ("startedUtc={0}`r`nplannedDurationSeconds={1}`r`nintervalSeconds={2}`r`nappPid={3}`r`ninstance={4}`r`n" -f $startedUtc.ToString('o'), $DurationSeconds, $IntervalSeconds, $appPid, $instance), (New-Object Text.UTF8Encoding($false)))
$samples = 0
$aliveSamples = 0
$badScans = 0
$exitedEarly = $false
$peak = @{ handles = -1; gdi = -1; user = -1; threads = -1; privateMB = 0.0; cpuSeconds = 0.0 }
$first = @{}
$last = @{}
while ($true) {
    $elapsed = ([DateTime]::UtcNow - $startedUtc).TotalSeconds
    if ($elapsed -ge $DurationSeconds) { break }
    try {
        $proc.Refresh()
        if ($proc.HasExited) { $exitedEarly = $true; break }
        $appLines = @(Read-LinesShared (Join-Path $logDir 'app.log'))
        if ($appLines.Count -eq 0) { $appLines = @(Read-LinesShared (Join-Path $fallbackDir 'app.log')) }
        $scanEnds = @($appLines | Where-Object { $_ -match '"event":"scan_end"' })
        $scanCount = $scanEnds.Count
        $bad = @($scanEnds | Where-Object { $_ -notmatch '"outcome":"(ok|empty)"' }).Count
        $lastScanAge = -1.0
        if ($scanEnds.Count -gt 0) {
            try {
                $o = $scanEnds[$scanEnds.Count - 1] | ConvertFrom-Json
                $lastScanAge = ([DateTimeOffset]::UtcNow - [DateTimeOffset]::Parse($o.ts)).TotalSeconds
            } catch { }
        }
        $handles = [int]$proc.HandleCount
        $gdi = [int][SoakNative]::GetGuiResources($proc.Handle, 0)
        $user = [int][SoakNative]::GetGuiResources($proc.Handle, 1)
        $threads = [int]$proc.Threads.Count
        $privateMB = [math]::Round($proc.PrivateMemorySize64 / 1MB, 3)
        $workingSetMB = [math]::Round($proc.WorkingSet64 / 1MB, 3)
        $cpuSeconds = [math]::Round($proc.TotalProcessorTime.TotalSeconds, 3)
        $children = @()
        try { $children = @(Get-CimInstance Win32_Process -Filter "Name='BatteryStrings.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.ParentProcessId -eq $appPid -and $_.CommandLine -like '*--scan-worker*' }) } catch { }
        $appLogPath = Join-Path $logDir 'app.log'
        if (-not (Test-Path -LiteralPath $appLogPath)) { $appLogPath = Join-Path $fallbackDir 'app.log' }
        $logAge = -1.0
        if (Test-Path -LiteralPath $appLogPath) { $logAge = [math]::Round(([DateTime]::UtcNow - (Get-Item -LiteralPath $appLogPath).LastWriteTimeUtc).TotalSeconds, 1) }
        $errorPath = Join-Path $logDir 'error.log'
        $crashPath = Join-Path $logDir 'crash.log'
        $errorBytes = if (Test-Path -LiteralPath $errorPath) { (Get-Item -LiteralPath $errorPath).Length } else { 0 }
        $crashBytes = if (Test-Path -LiteralPath $crashPath) { (Get-Item -LiteralPath $crashPath).Length } else { 0 }
        $row = [ordered]@{ sample = $samples + 1; handles = $handles; gdi = $gdi; user = $user; threads = $threads; privateMB = $privateMB; cpuSeconds = $cpuSeconds; scanCount = $scanCount; badScans = $bad; lastScanAgeSec = [math]::Round($lastScanAge, 1); workerCount = $children.Count }
        if ($samples -eq 0) { $first = $row }
        $last = $row
        foreach ($k in @('handles', 'gdi', 'user', 'threads')) { if ($row[$k] -gt $peak[$k]) { $peak[$k] = $row[$k] } }
        if ($row.privateMB -gt $peak.privateMB) { $peak.privateMB = $row.privateMB }
        if ($row.cpuSeconds -gt $peak.cpuSeconds) { $peak.cpuSeconds = $row.cpuSeconds }
        if ($bad -gt 0) { $badScans = $bad }
        $aliveSamples++
        $line = ('{0},1,{1},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11},{12},{13},{14},{15}' -f ([DateTime]::UtcNow.ToString('o')), $appPid, $handles, $gdi, $user, $threads, $privateMB, $workingSetMB, $cpuSeconds, $scanCount, $bad, [math]::Round($lastScanAge, 1), $children.Count, $logAge, $errorBytes, $crashBytes)
        [IO.File]::AppendAllText($csv, $line + "`r`n", (New-Object Text.UTF8Encoding($false)))
        $samples++
    } catch {
        [IO.File]::AppendAllText((Join-Path $SoakDir 'monitor-errors.txt'), ([DateTime]::UtcNow.ToString('o') + ' ' + $_.Exception.ToString() + "`r`n"), (New-Object Text.UTF8Encoding($false)))
    }
    $remaining = $DurationSeconds - ([DateTime]::UtcNow - $startedUtc).TotalSeconds
    if ($remaining -le 0) { break }
    Start-Sleep -Milliseconds ([int]([math]::Min($IntervalSeconds * 1000, [math]::Max(250, $remaining * 1000))))
}
$proc.Refresh()
$wasAlive = -not $proc.HasExited
if ($wasAlive) {
    $forms = @([SoakNative]::FormWindows([uint32]$appPid))
    foreach ($h in $forms) { [SoakNative]::PostClose($h) }
    if (-not $proc.WaitForExit(10000)) { try { $proc.Kill(); $proc.WaitForExit(3000) | Out-Null } catch { } }
}
$endedUtc = [DateTime]::UtcNow
$actualDuration = ($endedUtc - $startedUtc).TotalSeconds
$appExit = if ($proc.HasExited) { $proc.ExitCode } else { 'unknown' }
$status = 'INCOMPLETE'
if ($actualDuration -ge ($DurationSeconds - [math]::Max(15, $IntervalSeconds))) {
    if ($exitedEarly) { $status = 'FAILED-EARLY-EXIT' } else { $status = 'COMPLETE-DURATION-ELAPSED' }
}
$peakScanAge = -1.0
$maxLogGap = -1.0
if (Test-Path -LiteralPath $csv) {
    $rows = @(Import-Csv -LiteralPath $csv)
    foreach ($r in $rows) {
        if ([double]$r.lastScanAgeSec -gt $peakScanAge) { $peakScanAge = [double]$r.lastScanAgeSec }
        if ([double]$r.lastLogWriteAgeSec -gt $maxLogGap) { $maxLogGap = [double]$r.lastLogWriteAgeSec }
    }
}
$lines = @(
    'BatteryStrings 24h soak monitor summary',
    ('status=' + $status),
    ('startedUtc=' + $startedUtc.ToString('o')),
    ('endedUtc=' + $endedUtc.ToString('o')),
    ('plannedDurationSeconds=' + $DurationSeconds),
    ('actualDurationSeconds=' + [math]::Round($actualDuration, 1)),
    ('samples=' + $samples),
    ('aliveSamples=' + $aliveSamples),
    ('exitedEarly=' + $exitedEarly),
    ('appExitCodeAfterClose=' + $appExit),
    ('first=' + ($first | ConvertTo-Json -Compress)),
    ('last=' + ($last | ConvertTo-Json -Compress)),
    ('peak=' + ($peak | ConvertTo-Json -Compress)),
    ('badScanOutcomesLastSeen=' + $badScans),
    ('maxLastScanAgeSec=' + [math]::Round($peakScanAge, 1)),
    ('maxLastLogWriteAgeSec=' + [math]::Round($maxLogGap, 1)),
    ('csv=' + $csv)
)
[IO.File]::WriteAllLines($summary, [string[]]$lines, (New-Object Text.UTF8Encoding($false)))
if ($status -ne 'COMPLETE-DURATION-ELAPSED') { exit 2 } else { exit 0 }
