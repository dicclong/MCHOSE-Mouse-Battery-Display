using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BatteryStrings.Tests
{
    // 只链接 R0 基线源码。此程序在改监听/取消之前运行并保存结果。
    internal static class LegacyBlockingRepro
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeInfo(IntPtr h, out uint flags, out uint outBuf, out uint inBuf, out uint maxInstances);

        private static bool HandleStillValid(IntPtr h)
        {
            uint f, o, i, m;
            return GetNamedPipeInfo(h, out f, out o, out i, out m);
        }

        private static int ThreadCount()
        {
            using (var p = Process.GetCurrentProcess())
            {
                p.Refresh();
                return p.Threads.Count;
            }
        }

        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            string outPath = args.Length > 0 ? args[0] : null;
            var lines = new List<string>();
            Action<string> say = delegate(string s) { Console.WriteLine(s); lines.Add(s); };
            say("R0 baseline blocking reproduction (real Win32 named-pipe handles)");
            say("build=baseline-source");

            say("-- scenario: listener stop while synchronous ReadFile is pending --");
            var pipe = new SimulatedPipeDevice(1);
            MainForm form = null;
            IntPtr listenerHandle = IntPtr.Zero;
            try
            {
                form = new MainForm(true, AppSettingsStore.InMemory());
                var ifaces = new List<HidInterfaceInfo>();
                ifaces.Add(new HidInterfaceInfo
                {
                    Path = pipe.ClientPath,
                    Product = "SIMULATED-HID",
                    InputLen = 64,
                    OutputLen = 64,
                    FeatureLen = 64,
                    Vid = 0x3837,
                    Pid = 0x1018,
                    UsagePage = 0xFF01
                });
                var start = typeof(MainForm).GetMethod("StartListeners", BindingFlags.Instance | BindingFlags.NonPublic);
                var stop = typeof(MainForm).GetMethod("StopListeners", BindingFlags.Instance | BindingFlags.NonPublic);
                var handlesField = typeof(MainForm).GetField("listenerHandles", BindingFlags.Instance | BindingFlags.NonPublic);
                int threadsBefore = ThreadCount();
                start.Invoke(form, new object[] { ifaces });
                bool connected = pipe.WaitForConnections(1, 2000);
                var handles = (List<IntPtr>)handlesField.GetValue(form);
                var swWait = Stopwatch.StartNew();
                while (swWait.ElapsedMilliseconds < 2000)
                {
                    lock (handles) { if (handles.Count > 0) { listenerHandle = handles[0]; break; } }
                    Thread.Sleep(20);
                }
                int threadsAfterStart = ThreadCount();
                Thread.Sleep(150);
                say("listener.connected=" + connected);
                say("listener.handleCaptured=" + (listenerHandle != IntPtr.Zero));
                say("listener.threads.before=" + threadsBefore + " afterStart=" + threadsAfterStart);
                var swStop = Stopwatch.StartNew();
                stop.Invoke(form, null);
                swStop.Stop();
                Thread.Sleep(750);
                bool validAfterStop = listenerHandle != IntPtr.Zero && HandleStillValid(listenerHandle);
                int threadsAfterStop = ThreadCount();
                say("listener.StopListeners.returnMs=" + swStop.ElapsedMilliseconds);
                say("listener.handleStillOpenAfterStop=" + validAfterStop);
                say("listener.threads.afterStop=" + threadsAfterStop);
                // 关闭模拟设备，使基线阻塞线程最终返回；这也验证句柄只在 finally 中释放。
                pipe.Dispose();
                Thread.Sleep(350);
                say("listener.handleOpenAfterSimulatedUnplug=" + (listenerHandle != IntPtr.Zero && HandleStillValid(listenerHandle)));
            }
            catch (Exception ex) { say("listener.reproException=" + ex); }
            finally
            {
                pipe.Dispose();
                if (form != null) { try { form.Dispose(); } catch { } }
            }

            say("-- scenario: TryMc blocks waiting for a silent simulated device --");
            var scanPipe = new SimulatedPipeDevice(2);
            try
            {
                var iface = new HidInterfaceInfo
                {
                    Path = scanPipe.ClientPath,
                    Product = "SIMULATED-MC",
                    InputLen = 64,
                    OutputLen = 64,
                    FeatureLen = 64,
                    Vid = 0x3837,
                    Pid = 0x1018,
                    UsagePage = 0xFF01
                };
                BatteryResult result = null;
                var scanThread = new Thread(delegate() { try { result = Mchose.TryMc(iface); } catch { } });
                scanThread.IsBackground = true;
                var sw = Stopwatch.StartNew();
                scanThread.Start();
                bool connected = scanPipe.WaitForConnections(2, 2500);
                byte[] command = connected ? scanPipe.ReadClientBytes(0, 64) : new byte[0];
                Thread.Sleep(250);
                say("scan.connectedTwoClientHandles=" + connected);
                say("scan.commandBytes=" + command.Length);
                say("scan.stillBlockedAfter250ms=" + scanThread.IsAlive);
                say("scan.cancellationApiAvailable=false");
                bool exited = scanThread.Join(5000);
                sw.Stop();
                say("scan.exited=" + exited + " waitMs=" + sw.ElapsedMilliseconds);
                if (result != null) say("scan.error=" + result.Error);
            }
            catch (Exception ex) { say("scan.reproException=" + ex); }
            finally { scanPipe.Dispose(); }

            if (!string.IsNullOrEmpty(outPath)) File.WriteAllLines(outPath, lines.ToArray(), new UTF8Encoding(false));
            return 0;
        }
    }
}
