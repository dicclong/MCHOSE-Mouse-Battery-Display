using System;
using System.Collections.Generic;
using System.Threading;

namespace BatteryStrings.Tests
{
    // 测试 ProcessScanExecutor 的可控辅助进程：通过 FAKE_SCAN_MODE 模拟正常、错误、永久阻塞。
    internal static class FakeScanWorker
    {
        private static int Main(string[] args)
        {
            string mode = Environment.GetEnvironmentVariable("FAKE_SCAN_MODE") ?? "ok";
            int scanId;
            int.TryParse(Environment.GetEnvironmentVariable("BATTERYSTRINGS_SCAN_ID"), out scanId);
            string path = Environment.GetEnvironmentVariable("BATTERYSTRINGS_SCAN_RESULT");
            if (mode == "hang") { Thread.Sleep(60000); return 0; }
            if (mode == "sleep150") { Thread.Sleep(150); mode = "ok"; }
            var p = new ScanWorkerPayload();
            p.ScanId = scanId;
            p.WorkerElapsedMs = 5;
            if (mode == "ok")
            {
                p.Status = "ok";
                var r = new BatteryResult();
                r.Ok = true; r.Protocol = "MC"; r.Product = "FAKE"; r.Vid = 0x3837; r.Pid = 0x1018;
                r.Battery = 77; r.ChargeStatus = 0; r.Full = false; r.ConnectMode = 0;
                r.DeviceLabel = "fake"; r.Path = "fake-path"; r.InputLen = 64;
                p.Results.Add(r);
            }
            else if (mode == "empty")
            {
                p.Status = "empty";
            }
            else if (mode == "targets" || mode == "targetfail")
            {
                var targets = ScanTargetsCodec.Decode(Environment.GetEnvironmentVariable("BATTERYSTRINGS_SCAN_TARGETS"));
                if (targets.Count == 0) p.Status = "empty";
                else if (mode == "targets")
                {
                    p.Status = "ok";
                    foreach (var t in targets)
                    {
                        var r = new BatteryResult();
                        r.Ok = true; r.Protocol = "MC"; r.Product = t.Product; r.Vid = t.Vid; r.Pid = t.Pid;
                        r.Battery = 88; r.ChargeStatus = 0; r.ConnectMode = 0; r.DeviceId = t.DeviceId;
                        r.Path = t.Path; r.InputLen = t.InputLen; r.OutputLen = t.OutputLen; r.FeatureLen = t.FeatureLen;
                        r.UsagePage = t.UsagePage; r.DeviceLabel = t.DeviceId;
                        r.Endpoints.Add(new ListenerEndpoint { Path = t.Path, InputLen = t.InputLen });
                        p.Results.Add(r); p.Attempts.Add(r);
                    }
                }
                else
                {
                    p.Status = "empty";
                    foreach (var t in targets)
                    {
                        var a = new BatteryResult();
                        a.Ok = false; a.Protocol = "MC"; a.Product = t.Product; a.Vid = t.Vid; a.Pid = t.Pid;
                        a.Battery = -1; a.DeviceId = t.DeviceId; a.Path = t.Path; a.InputLen = t.InputLen;
                        a.Error = "FAKE-TARGET-FAILURE"; a.DeviceLabel = t.DeviceId;
                        p.Attempts.Add(a);
                    }
                }
            }
            else
            {
                p.Status = "error";
                p.ErrorRaw = "System.InvalidOperationException: FAKE-WORKER-ERROR\n   at FakeScanWorker.Main";
                p.ExceptionCount = 1;
            }
            if (string.IsNullOrEmpty(path)) return 2;
            ScanWorkerPayload.Write(path, p);
            return 0;
        }
    }
}
