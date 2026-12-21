using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

// PDF 03/07 页：超时恢复 15→30→60 秒；普通失败退避 2/5/10/30/60 秒；常规刷新走智能周期。
internal sealed class ScanTimings
{
    public int WarnMs = 10000;
    public int HardTimeoutMs = 12000;
    public int RecoveryInitialMs = 15000;
    public int RecoveryMaxMs = 60000;
    public int[] NormalFailureDelaysMs = new int[] { 2000, 5000, 10000, 30000, 60000 };
    public int EmptyRetryDelayMs = 2000;
}

internal sealed class ScanPlan
{
    public bool FullScan = true;
    public List<HidInterfaceInfo> Targets = new List<HidInterfaceInfo>();
}

internal sealed class ScanExecutionResult
{
    public string Status = "worker_error"; // ok / empty / error / timeout / canceled / worker_error
    public List<BatteryResult> Results = new List<BatteryResult>();
    public List<BatteryResult> Attempts = new List<BatteryResult>();
    public List<string> Debug = new List<string>();
    public List<string> DeviceExceptions = new List<string>();
    public string ErrorRaw = "";
    public string ErrorType = "";
    public string ErrorMessage = "";
    public int ExceptionCount;
    public long WorkerElapsedMs;
    public long ParentElapsedMs;
    public int ExitCode = -1;
    public bool ProcessExited;
    public bool WarningIssued;
    public bool FullScan = true;

    public bool IsSuccess { get { return Status == "ok" || Status == "empty"; } }
}

internal interface IScanExecutor
{
    ScanExecutionResult Execute(int scanId, string trigger, CancellationToken ct, Action<long> onWarning, ScanPlan plan);
}

internal sealed class ScanCompletion
{
    public int ScanId;
    public int Generation;
    public string Trigger = "";
    public string Status = "";
    public bool Stale;
    public bool Succeeded;
    public bool FullScan = true;
    public bool EmptyRetryScheduled;
    public List<BatteryResult> Results = new List<BatteryResult>();
    public List<BatteryResult> Attempts = new List<BatteryResult>();
    public List<string> Debug = new List<string>();
    public string ErrorRaw = "";
    public long ElapsedMs;
    public DateTime ScanStartedUtc;
}

// 同步 HID 调用全在 --scan-worker 辅助进程里；父进程只做有限等待、告警、取消、强杀。
internal sealed class ProcessScanExecutor : IScanExecutor
{
    private readonly string executablePath;
    private readonly ScanTimings timings;

    public ProcessScanExecutor(string executablePath, ScanTimings timings)
    {
        this.executablePath = executablePath;
        this.timings = timings;
    }

    public ScanExecutionResult Execute(int scanId, string trigger, CancellationToken ct, Action<long> onWarning, ScanPlan plan)
    {
        var result = new ScanExecutionResult();
        result.FullScan = plan == null || plan.FullScan;
        var total = Stopwatch.StartNew();
        string workDir = Path.Combine(Path.Combine(Path.GetTempPath(), "BatteryStrings"), "worker");
        string resultPath = Path.Combine(workDir, "scan-" + DiagNative.GetCurrentProcessId() + "-" + scanId + "-" + Guid.NewGuid().ToString("N") + ".bin");
        Process process = null;
        CancellationTokenRegistration registration = default(CancellationTokenRegistration);
        try
        {
            Directory.CreateDirectory(workDir);
            var psi = new ProcessStartInfo();
            psi.FileName = executablePath;
            psi.Arguments = "--scan-worker";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = Path.GetDirectoryName(executablePath) ?? Environment.CurrentDirectory;
            psi.EnvironmentVariables["BATTERYSTRINGS_SCAN_RESULT"] = resultPath;
            psi.EnvironmentVariables["BATTERYSTRINGS_SCAN_ID"] = scanId.ToString();
            psi.EnvironmentVariables["BATTERYSTRINGS_SCAN_TARGETS"] = plan == null || plan.FullScan ? "" : ScanTargetsCodec.Encode(plan.Targets);
            psi.EnvironmentVariables["BATTERYSTRINGS_LOG_DIR"] = AppLog.DirectoryPath;
            try { psi.EnvironmentVariables["BATTERYSTRINGS_LOG_FALLBACK_DIR"] = AppLog.FallbackDirectory; } catch { }
            process = Process.Start(psi);
            if (process == null) throw new InvalidOperationException("Process.Start returned null");
            Process proc = process;
            registration = ct.Register(delegate
            {
                try { if (!proc.HasExited) proc.Kill(); } catch { }
            });

            bool timedOut = false;
            var sw = Stopwatch.StartNew();
            while (true)
            {
                if (process.WaitForExit(25)) break;
                long elapsed = sw.ElapsedMilliseconds;
                if (!result.WarningIssued && elapsed >= timings.WarnMs)
                {
                    result.WarningIssued = true;
                    try { if (onWarning != null) onWarning(elapsed); } catch { }
                }
                if (elapsed >= timings.HardTimeoutMs)
                {
                    timedOut = true;
                    KillAndWait(process, 2000);
                    break;
                }
            }
            result.ParentElapsedMs = total.ElapsedMilliseconds;
            result.ProcessExited = SafeHasExited(process);
            try { if (result.ProcessExited) result.ExitCode = process.ExitCode; } catch { }
            if (ct.IsCancellationRequested)
            {
                result.Status = "canceled";
                result.ErrorRaw = "扫描已取消，辅助进程已终止";
                result.ErrorType = "OperationCanceledException";
                result.ErrorMessage = result.ErrorRaw;
                return result;
            }
            if (timedOut)
            {
                result.Status = "timeout";
                result.ErrorRaw = "整轮扫描超过 " + timings.HardTimeoutMs + " ms，辅助进程已终止";
                result.ErrorType = "ScanTimeout";
                result.ErrorMessage = result.ErrorRaw;
                return result;
            }
            if (!result.ProcessExited)
            {
                result.Status = "worker_error";
                result.ErrorRaw = "无法确认扫描辅助进程已退出";
                result.ErrorType = "ScanWorkerUnreaped";
                result.ErrorMessage = result.ErrorRaw;
                return result;
            }
            if (!File.Exists(resultPath))
            {
                result.Status = "worker_error";
                result.ErrorRaw = "扫描辅助进程未产生结果文件，退出码=" + result.ExitCode;
                result.ErrorType = "ScanWorkerNoResult";
                result.ErrorMessage = result.ErrorRaw;
                return result;
            }
            ScanWorkerPayload payload;
            try { payload = ScanWorkerPayload.Read(resultPath); }
            catch (Exception ex)
            {
                result.Status = "worker_error";
                result.ErrorRaw = ex.ToString();
                result.ErrorType = ex.GetType().FullName;
                result.ErrorMessage = ex.Message;
                return result;
            }
            result.Status = payload.Status;
            result.Results = payload.Results ?? new List<BatteryResult>();
            result.Attempts = payload.Attempts ?? new List<BatteryResult>();
            result.Debug = payload.Debug ?? new List<string>();
            result.DeviceExceptions = payload.DeviceExceptions ?? new List<string>();
            result.ErrorRaw = payload.ErrorRaw ?? "";
            result.ErrorType = payload.ErrorType ?? "";
            result.ErrorMessage = payload.ErrorMessage ?? "";
            result.ExceptionCount = payload.ExceptionCount;
            result.WorkerElapsedMs = payload.WorkerElapsedMs;
            return result;
        }
        catch (Exception ex)
        {
            result.Status = "worker_error";
            result.ErrorRaw = ex.ToString();
            result.ErrorType = ex.GetType().FullName;
            result.ErrorMessage = ex.Message;
            result.ParentElapsedMs = total.ElapsedMilliseconds;
            result.ProcessExited = process == null;
            return result;
        }
        finally
        {
            try { registration.Dispose(); } catch { }
            if (process != null) { try { process.Dispose(); } catch { } }
            try { if (File.Exists(resultPath)) File.Delete(resultPath); } catch { }
        }
    }

    private static bool SafeHasExited(Process p)
    {
        try { return p.HasExited; } catch { return false; }
    }

    private static bool KillAndWait(Process p, int ms)
    {
        try
        {
            if (p.HasExited) return true;
            p.Kill();
        }
        catch { if (SafeHasExited(p)) return true; }
        try { if (p.WaitForExit(ms)) return true; } catch { }
        return SafeHasExited(p);
    }
}

// 唯一调度器：一轮在途、一个待刷新标志、一个可取消延迟重试。
// 常规扫描复用已知接口，只有启动/设备变化/恢复/连续失败才完整枚举。
internal sealed class ScanCoordinator
{
    private readonly object sync = new object();
    private readonly IScanExecutor executor;
    private readonly ScanTimings timings;
    private readonly Action<ScanCompletion> completed;
    private readonly Func<int> listenerCount;
    private readonly Func<DateTime> utcNow;
    private readonly System.Threading.Timer autoTimer;
    private readonly System.Threading.Timer retryTimer;

    private bool paused;
    private bool autoEnabled = true;
    private bool inFlight;
    private bool pendingAuto;
    private string pendingAutoTrigger = "";
    private bool pendingManual;
    private string pendingManualTrigger = "";
    private bool pendingManualForceFull;
    private bool blockedByUnreapedWorker;
    private bool retryPending;
    private bool emptyRetryAvailable = true;
    private int generatedRunSequence;
    private int globalScanSequence;
    private ActiveRun active;
    private int normalFailureStreak;
    private int timeoutFailureStreak;
    private int fastFailureStreak;
    private DateTime nextAutoAllowedUtc = DateTime.MinValue;
    private DateTime nextAutoScanUtc = DateTime.MinValue;
    private DateTime lastCompletionUtc = DateTime.MinValue;
    private int recommendedIntervalMs = 30000;
    private List<HidInterfaceInfo> knownTargets = new List<HidInterfaceInfo>();

    private readonly Dictionary<string,int> misses = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
    private bool needsDiscovery;

    private void TrackTargets(ScanPlan plan, ScanExecutionResult result)
    {
        if (!result.IsSuccess) return;
        if (plan.FullScan) { misses.Clear(); needsDiscovery = false; return; }
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in result.Results) if (item != null && item.Ok) found.Add(item.DeviceId);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in plan.Targets)
        {
            string id = target.DeviceId;
            if (string.IsNullOrEmpty(id) || !seen.Add(id)) continue;
            if (found.Contains(id)) { misses.Remove(id); continue; }
            int count;
            misses.TryGetValue(id, out count);
            misses[id] = count + 1;
            if (count + 1 >= 2) needsDiscovery = true;
        }
    }

    private sealed class ActiveRun
    {
        public int ScanId;
        public int Generation;
        public string Trigger;
        public bool Manual;
        public ScanPlan Plan;
        public CancellationTokenSource Cts;
        public int Expired;
        public Stopwatch Clock;
        public DateTime StartedUtc;
    }

    public ScanCoordinator(IScanExecutor executor, ScanTimings timings, Action<ScanCompletion> completed,
        Func<int> listenerCount = null)
        : this(executor, timings, completed, listenerCount, delegate { return DateTime.UtcNow; })
    {
    }

    internal ScanCoordinator(IScanExecutor executor, ScanTimings timings, Action<ScanCompletion> completed,
        Func<int> listenerCount, Func<DateTime> utcNow)
    {
        this.executor = executor;
        this.timings = timings;
        this.completed = completed;
        this.listenerCount = listenerCount;
        this.utcNow = utcNow;
        autoTimer = new System.Threading.Timer(OnAutoTimer, null, Timeout.Infinite, Timeout.Infinite);
        retryTimer = new System.Threading.Timer(OnRetryTimer, null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool InFlight { get { lock (sync) return inFlight; } }
    public bool AutoEnabled { get { lock (sync) return autoEnabled; } }
    public int NormalFailureStreak { get { lock (sync) return normalFailureStreak; } }
    public int TimeoutFailureStreak { get { lock (sync) return timeoutFailureStreak; } }
    public int FastFailureStreak { get { lock (sync) return fastFailureStreak; } }
    public DateTime NextAutoAllowedUtc { get { lock (sync) return nextAutoAllowedUtc; } }
    // 下一次自动扫描的真实排期时间（含失败退避）；未排期时为 DateTime.MinValue。
    public DateTime NextAutoScanUtc { get { lock (sync) return nextAutoScanUtc; } }
    public bool BlockedByUnreapedWorker { get { lock (sync) return blockedByUnreapedWorker; } }
    public int KnownTargetCount { get { lock (sync) return knownTargets.Count; } }

    public void SetKnownTargets(List<HidInterfaceInfo> targets)
    {
        lock (sync)
        {
            knownTargets = new List<HidInterfaceInfo>();
            if (targets != null)
                foreach (var t in targets)
                    if (t != null && !string.IsNullOrEmpty(t.Path)) knownTargets.Add(t);
        }
    }

    public void SetRecommendedIntervalMs(int milliseconds)
    {
        lock (sync) { recommendedIntervalMs = Math.Max(100, Math.Min(3600000, milliseconds)); }
    }

    public void SetAutoEnabled(bool enabled)
    {
        lock (sync)
        {
            autoEnabled = enabled;
            if (!enabled)
            {
                pendingAuto = false;
                CancelTimersLocked();
                return;
            }
            if (paused || inFlight || blockedByUnreapedWorker) return;
            ScheduleAutoLocked(ComputeNextDelayLocked(utcNow()));
        }
    }

    // 窗口显示/隐藏会改变目标周期；只在没有在途扫描时把下一次自动刷新按新周期重新排期。
    public void RescheduleAuto()
    {
        lock (sync)
        {
            if (!autoEnabled || paused || inFlight || blockedByUnreapedWorker) return;
            ScheduleAutoLocked(ComputeNextDelayLocked(utcNow()));
        }
    }

    public void CancelDelayedRetry()
    {
        lock (sync) CancelRetryLocked();
    }

    // priority=true 用于手动/托盘/设备变化/恢复/有效推送：允许越过退避，并可取消在途扫描且只留一个待刷新。
    public bool Request(string trigger, bool priority)
    {
        return Request(trigger, priority, false);
    }

    public bool Request(string trigger, bool priority, bool forceFull)
    {
        ActiveRun run = null;
        CancellationTokenSource cancel = null;
        bool logBackoff = false;
        lock (sync)
        {
            if (paused || blockedByUnreapedWorker) return false;
            if (!priority && !autoEnabled) return false;
            if (inFlight)
            {
                if (priority)
                {
                    bool fromListener = trigger == "valid-push" || trigger == "listener-refresh";
                    if (fromListener && pendingManual) return false;
                    pendingManualForceFull = (pendingManual && pendingManualForceFull) || forceFull ||
                        (active != null && active.Plan.FullScan);
                    pendingManual = true;
                    pendingManualTrigger = trigger;
                    if (!fromListener) cancel = active == null ? null : active.Cts;
                    CancelRetryLocked();
                }
                else
                {
                    pendingAuto = true;
                    pendingAutoTrigger = trigger; // 自动请求只留一个 pending 标志
                }
            }
            else
            {
                DateTime now = utcNow();
                if (!priority && now < nextAutoAllowedUtc)
                {
                    logBackoff = true;
                }
                else
                {
                    if (priority)
                    {
                        pendingManual = false; pendingAuto = false;
                        CancelRetryLocked();
                    }
                    run = CreateRunLocked(trigger, priority, forceFull);
                }
            }
        }
        if (cancel != null) { try { cancel.Cancel(); } catch { } }
        if (logBackoff)
        {
            AppLog.Write("scan_backoff_skip", "trigger", trigger,
                "remainingMs", Math.Max(0, (long)(nextAutoAllowedUtc - utcNow()).TotalMilliseconds),
                "normalFailureStreak", NormalFailureStreak, "timeoutFailureStreak", TimeoutFailureStreak);
        }
        if (run != null) StartRun(run);
        return run != null;
    }

    private ActiveRun CreateRunLocked(string trigger, bool manual, bool forceFull)
    {
        nextAutoScanUtc = DateTime.MinValue;
        autoTimer.Change(Timeout.Infinite, Timeout.Infinite);
        if (retryPending) { retryPending = false; retryTimer.Change(Timeout.Infinite, Timeout.Infinite); }
        generatedRunSequence++;
        inFlight = true;
        var run = new ActiveRun();
        run.ScanId = Interlocked.Increment(ref globalScanSequence);
        run.Generation = generatedRunSequence;
        run.Trigger = string.IsNullOrEmpty(trigger) ? "unknown" : trigger;
        run.Manual = manual;
        run.Cts = new CancellationTokenSource();
        run.Clock = Stopwatch.StartNew();
        run.StartedUtc = utcNow();

        var plan = new ScanPlan();
        bool full = forceFull || needsDiscovery || knownTargets.Count == 0 || normalFailureStreak > 0 ||
            timeoutFailureStreak > 0 || fastFailureStreak >= 2;
        if (full)
        {
            plan.FullScan = true;
        }
        else
        {
            plan.FullScan = false;
            plan.Targets = new List<HidInterfaceInfo>(knownTargets);
        }
        run.Plan = plan;
        active = run;
        return run;
    }

    private void StartRun(ActiveRun run)
    {
        AppLog.Write("scan_start", "scanId", run.ScanId, "trigger", run.Trigger,
            "generation", run.Generation, "manual", run.Manual,
            "mode", run.Plan.FullScan ? "full" : "fast", "targetCount", run.Plan.Targets.Count,
            "knownTargets", KnownTargetCount, "resources", ResourceCounts.Capture());
        var th = new Thread(delegate() { ExecuteRun(run); });
        th.IsBackground = true;
        th.Name = "ScanCoordinator-" + run.ScanId;
        th.Start();
    }

    private void ExecuteRun(ActiveRun run)
    {
        ScanExecutionResult outcome = null;
        try
        {
            outcome = executor.Execute(run.ScanId, run.Trigger, run.Cts.Token, delegate(long ageMs)
            {
                if (Interlocked.Exchange(ref run.Expired, 1) == 0)
                {
                    AppLog.Write("scan_warning", "scanId", run.ScanId, "generation", run.Generation,
                        "trigger", run.Trigger, "ageMs", ageMs, "thresholdMs", timings.WarnMs,
                        "markedExpired", true, "action", "discard-late-result",
                        "resources", ResourceCounts.Capture());
                }
            }, run.Plan);
        }
        catch (Exception ex)
        {
            outcome = new ScanExecutionResult();
            outcome.Status = "worker_error";
            outcome.ErrorRaw = ex.ToString();
            outcome.ErrorType = ex.GetType().FullName;
            outcome.ErrorMessage = ex.Message;
            outcome.ProcessExited = true;
            outcome.FullScan = run.Plan.FullScan;
        }
        if (outcome == null)
        {
            outcome = new ScanExecutionResult { Status = "worker_error", ErrorRaw = "scan executor returned null", ProcessExited = true, FullScan = run.Plan.FullScan };
        }
        outcome.FullScan = run.Plan.FullScan;

        ScanCompletion comp = new ScanCompletion();
        ActiveRun next = null;
        try
        {
            lock (sync)
            {
                if (!ReferenceEquals(active, run)) return;
                DateTime now = utcNow();
                bool expired = Volatile.Read(ref run.Expired) != 0;
                bool stale = outcome.IsSuccess && expired;
                if (stale) outcome.Status = "expired";
                if (!outcome.IsSuccess)
                {
                    outcome.Results = new List<BatteryResult>();
                }

                comp.ScanId = run.ScanId;
                comp.Generation = run.Generation;
                comp.Trigger = run.Trigger;
                comp.Status = outcome.Status;
                comp.Stale = stale;
                comp.Succeeded = outcome.IsSuccess && !stale;
                comp.FullScan = outcome.FullScan;
                comp.Results = outcome.Results ?? new List<BatteryResult>();
                comp.Attempts = outcome.Attempts ?? new List<BatteryResult>();
                comp.Debug = outcome.Debug ?? new List<string>();
                comp.ErrorRaw = outcome.ErrorRaw ?? "";
                comp.ElapsedMs = run.Clock.ElapsedMilliseconds;
                comp.ScanStartedUtc = run.StartedUtc;

                LogOutcome(run, outcome, stale, expired);
                TrackTargets(run.Plan, outcome);
                UpdateRecoveryStateLocked(run, outcome, now);
                inFlight = false;
                active = null;
                lastCompletionUtc = now;
                try { run.Cts.Dispose(); } catch { }

                if (!outcome.ProcessExited)
                {
                    blockedByUnreapedWorker = true;
                    pendingAuto = false; pendingManual = false;
                    CancelTimersLocked();
                    AppLog.Error("scan_worker_unreaped", "fingerprint", "worker-unreaped",
                        "scanId", run.ScanId, "message", "辅助进程未确认退出，禁止启动新的扫描任务");
                }
                else if (!paused && !blockedByUnreapedWorker)
                {
                    if (pendingManual)
                    {
                        pendingManual = false; pendingAuto = false;
                        next = CreateRunLocked(string.IsNullOrEmpty(pendingManualTrigger) ? "manual" : pendingManualTrigger,
                            true, pendingManualForceFull);
                        pendingManualForceFull = false;
                    }
                    else if (pendingAuto && outcome.IsSuccess && !stale)
                    {
                        // 在途期间合并进来的自动请求：成功时只补跑这一轮；失败时交给退避定时器，不能立即重试。
                        string t = string.IsNullOrEmpty(pendingAutoTrigger) ? "auto" : pendingAutoTrigger;
                        pendingAuto = false;
                        next = CreateRunLocked(t, false, false);
                    }
                    else
                    {
                        pendingAuto = false;
                        if (autoEnabled)
                        {
                            if (outcome.IsSuccess && outcome.Results.Count > 0)
                            {
                                emptyRetryAvailable = true;
                                CancelRetryLocked();
                            }
                            if (outcome.Status == "empty" && outcome.FullScan && emptyRetryAvailable && knownTargets.Count > 0 && !stale)
                            {
                                // 只有一次可取消的延迟补扫；短暂空结果先保留当前设备缓存，第二次仍空才移除。
                                emptyRetryAvailable = false;
                                retryPending = true;
                                retryTimer.Change(Math.Max(100, timings.EmptyRetryDelayMs), Timeout.Infinite);
                                comp.EmptyRetryScheduled = true;
                            }
                            ScheduleAutoLocked(ComputeNextDelayLocked(now));
                        }
                    }
                }
                else
                {
                    pendingAuto = false;
                    CancelRetryLocked();
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("scan_coordinator_exception", "fingerprint", ex.GetType().FullName,
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                "exceptionRaw", ex.ToString(), "resources", ResourceCounts.Capture());
            lock (sync)
            {
                if (ReferenceEquals(active, run)) { inFlight = false; active = null; }
            }
        }

        try { if (completed != null) completed(comp); }
        catch (Exception ex)
        {
            AppLog.Error("scan_completion_exception", "fingerprint", ex.GetType().FullName,
                "exceptionType", ex.GetType().FullName, "exceptionMessage", ex.Message,
                "exceptionRaw", ex.ToString(), "resources", ResourceCounts.Capture());
        }
        if (next != null) StartRun(next);
    }

    private void UpdateRecoveryStateLocked(ActiveRun run, ScanExecutionResult outcome, DateTime now)
    {
        string status = outcome.Status;
        if (status == "ok")
        {
            normalFailureStreak = 0; timeoutFailureStreak = 0; fastFailureStreak = 0;
            nextAutoAllowedUtc = DateTime.MinValue;
            return;
        }
        if (status == "empty")
        {
            normalFailureStreak = 0; timeoutFailureStreak = 0;
            if (!outcome.FullScan) fastFailureStreak++;
            else fastFailureStreak = 0;
            nextAutoAllowedUtc = DateTime.MinValue;
            return;
        }
        if (status == "canceled") return;

        int delay;
        if (status == "timeout" || status == "expired")
        {
            timeoutFailureStreak++;
            normalFailureStreak = 0;
            fastFailureStreak++;
            long d = timings.RecoveryInitialMs;
            for (int i = 1; i < timeoutFailureStreak && d < timings.RecoveryMaxMs; i++) d *= 2;
            delay = (int)Math.Min(timings.RecoveryMaxMs, d);
        }
        else
        {
            normalFailureStreak++;
            timeoutFailureStreak = 0;
            fastFailureStreak++;
            int[] delays = timings.NormalFailureDelaysMs;
            if (delays == null || delays.Length == 0) delays = new int[] { 2000, 5000, 10000, 30000, 60000 };
            delay = delays[Math.Min(normalFailureStreak - 1, delays.Length - 1)];
        }
        nextAutoAllowedUtc = now.AddMilliseconds(delay);
        AppLog.Write("scan_recovery", "scanId", run.ScanId, "status", status,
            "normalFailureStreak", normalFailureStreak, "timeoutFailureStreak", timeoutFailureStreak,
            "fastFailureStreak", fastFailureStreak, "delayMs", delay,
            "nextAutoAllowedUtc", nextAutoAllowedUtc.ToString("o"));
    }

    private int ComputeNextDelayLocked(DateTime now)
    {
        if (now < nextAutoAllowedUtc)
            return Math.Max(10, (int)Math.Ceiling((nextAutoAllowedUtc - now).TotalMilliseconds));
        return Math.Max(100, recommendedIntervalMs);
    }

    private void ScheduleAutoLocked(int delayMs)
    {
        nextAutoScanUtc = DateTime.MinValue;
        if (!autoEnabled || paused || blockedByUnreapedWorker) return;
        int delay = Math.Max(10, delayMs);
        nextAutoScanUtc = utcNow().AddMilliseconds(delay);
        autoTimer.Change(delay, Timeout.Infinite);
    }

    private void CancelRetryLocked()
    {
        if (retryPending || retryTimer != null)
        {
            retryPending = false;
            try { retryTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        }
    }

    private void CancelTimersLocked()
    {
        nextAutoScanUtc = DateTime.MinValue;
        try { autoTimer.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
        CancelRetryLocked();
    }

    private void OnAutoTimer(object state)
    {
        Request("auto", false, false);
    }

    private void OnRetryTimer(object state)
    {
        bool fire;
        lock (sync)
        {
            fire = retryPending && !paused && autoEnabled && !blockedByUnreapedWorker && !inFlight;
            retryPending = false;
        }
        if (fire) Request("empty-retry", false, true);
    }

    private void LogOutcome(ActiveRun run, ScanExecutionResult outcome, bool stale, bool expired)
    {
        var devices = new List<Dictionary<string, object>>();
        if (outcome.Results != null)
        {
            foreach (var r in outcome.Results)
            {
                var d = new Dictionary<string, object>();
                d["deviceId"] = r.DeviceId; d["protocol"] = r.Protocol; d["battery"] = r.Battery;
                d["chargeStatus"] = r.ChargeStatus; d["full"] = r.Full; d["offline"] = r.MouseOffline;
                d["vid"] = r.Vid; d["pid"] = r.Pid;
                devices.Add(d);
            }
        }
        int listeners = 0;
        try { if (listenerCount != null) listeners = listenerCount(); } catch { }
        AppLog.Write("scan_end", "scanId", run.ScanId, "trigger", run.Trigger,
            "generation", run.Generation, "mode", outcome.FullScan ? "full" : "fast",
            "targetCount", run.Plan.Targets.Count, "elapsedMs", run.Clock.ElapsedMilliseconds,
            "workerElapsedMs", outcome.WorkerElapsedMs, "outcome", outcome.Status,
            "stale", stale, "expired", expired, "resultCount", outcome.Results == null ? 0 : outcome.Results.Count,
            "attemptCount", outcome.Attempts == null ? 0 : outcome.Attempts.Count,
            "exceptionCount", outcome.ExceptionCount, "exitCode", outcome.ExitCode,
            "processExited", outcome.ProcessExited, "error", outcome.ErrorRaw,
            "errorType", outcome.ErrorType, "errorMessage", outcome.ErrorMessage,
            "listenerCount", listeners, "devices", devices,
            "resources", ResourceCounts.Capture());
        if (!outcome.IsSuccess && !string.IsNullOrEmpty(outcome.ErrorRaw) &&
            outcome.Status != "canceled" && outcome.Status != "expired")
        {
            AppLog.Error("scan_exception", "fingerprint", outcome.Status + "|" + HashPrefix(outcome.ErrorRaw),
                "scanId", run.ScanId, "trigger", run.Trigger,
                "exceptionType", string.IsNullOrEmpty(outcome.ErrorType) ? outcome.Status : outcome.ErrorType,
                "exceptionMessage", string.IsNullOrEmpty(outcome.ErrorMessage) ? FirstLine(outcome.ErrorRaw) : outcome.ErrorMessage,
                "exceptionRaw", outcome.ErrorRaw, "resources", ResourceCounts.Capture());
        }
        if (outcome.Attempts != null)
        {
            foreach (var r in outcome.Attempts)
            {
                if (string.IsNullOrEmpty(r.ExceptionRaw)) continue;
                AppLog.Error("device_exception", "fingerprint", (r.ExceptionType ?? "Exception") + "|" + r.Path,
                    "scanId", run.ScanId, "device", r.DeviceLabel, "protocol", r.Protocol,
                    "exceptionType", r.ExceptionType, "exceptionMessage", r.Error,
                    "exceptionRaw", r.ExceptionRaw, "resources", ResourceCounts.Capture());
            }
        }
    }

    private static int HashPrefix(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        unchecked
        {
            int hash = 17; int n = Math.Min(text.Length, 256);
            for (int i = 0; i < n; i++) hash = hash * 31 + text[i];
            return hash;
        }
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        int n = text.IndexOfAny(new[] { '\r', '\n' });
        string line = n >= 0 ? text.Substring(0, n) : text;
        return line.Length > 512 ? line.Substring(0, 512) : line;
    }

    // 暂停自动与手动调度、取消在途辅助进程；取消回调会同步向子进程发送 Kill。
    public void Pause()
    {
        CancellationTokenSource cts = null;
        lock (sync)
        {
            paused = true;
            pendingAuto = false; pendingManual = false;
            CancelTimersLocked();
            if (active != null) cts = active.Cts;
        }
        if (cts != null) { try { cts.Cancel(); } catch { } }
    }

    public void Resume(bool resetBackoff)
    {
        lock (sync)
        {
            paused = false;
            if (resetBackoff)
            {
                normalFailureStreak = 0; timeoutFailureStreak = 0; fastFailureStreak = 0;
                nextAutoAllowedUtc = DateTime.MinValue;
            }
        }
    }

    public void ResetBackoff()
    {
        lock (sync)
        {
            normalFailureStreak = 0; timeoutFailureStreak = 0; fastFailureStreak = 0;
            nextAutoAllowedUtc = DateTime.MinValue;
        }
    }
}
