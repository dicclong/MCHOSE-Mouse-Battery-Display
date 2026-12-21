using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace BatteryStrings.Tests
{
    internal sealed class DelegateScanExecutor : IScanExecutor
    {
        public Func<int, string, CancellationToken, Action<long>, ScanPlan, ScanExecutionResult> Body;
        private int calls;

        public int Calls { get { return Volatile.Read(ref calls); } }

        public ScanExecutionResult Execute(int scanId, string trigger, CancellationToken ct, Action<long> onWarning, ScanPlan plan)
        {
            Interlocked.Increment(ref calls);
            return Body(scanId, trigger, ct, onWarning, plan);
        }
    }

    internal sealed class SignalSink
    {
        private readonly object sync = new object();
        private readonly List<ListenerSignal> signals = new List<ListenerSignal>();

        public void Add(ListenerSignal s) { lock (sync) signals.Add(s); }
        public int Count { get { lock (sync) return signals.Count; } }
        public List<ListenerSignal> Snapshot() { lock (sync) return new List<ListenerSignal>(signals); }
        public bool WaitForCount(int count, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                lock (sync) if (signals.Count >= count) return true;
                Thread.Sleep(10);
            }
            lock (sync) return signals.Count >= count;
        }
    }
}
