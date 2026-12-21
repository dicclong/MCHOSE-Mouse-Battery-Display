using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Threading;

namespace BatteryStrings.Tests
{
    // 可阻塞的“模拟设备”: 命名管道服务端。客户端使用真实 Win32 句柄和 ReadFile，
    // 因而能复现同步/重叠 I/O 的取消、完成与清理顺序（不是只在内存里 Sleep）。
    internal sealed class SimulatedPipeDevice : IDisposable
    {
        private readonly string name;
        private readonly string fullName;
        private readonly int expectedConnections;
        private readonly NamedPipeServerStream[] servers;
        private readonly ManualResetEvent allAccepted = new ManualResetEvent(false);
        private readonly Thread acceptThread;
        private readonly object sync = new object();
        private int accepted;
        private volatile bool disposed;

        public SimulatedPipeDevice(int expectedConnections)
        {
            this.expectedConnections = expectedConnections;
            name = "BatteryStrings.Sim." + Guid.NewGuid().ToString("N");
            fullName = @"\\.\pipe\" + name;
            servers = new NamedPipeServerStream[expectedConnections];
            acceptThread = new Thread(AcceptLoop);
            acceptThread.IsBackground = true;
            acceptThread.Name = "SimPipeAccept-" + name.Substring(name.Length - 8);
            acceptThread.Start();
            Thread.Sleep(30); // 让各实例的 ConnectNamedPipe 进入等待，避免测试客户端抢先 CreateFile
        }

        public string ClientPath { get { return fullName; } }
        public int AcceptedCount { get { lock (sync) return accepted; } }

        private void AcceptLoop()
        {
            var waiters = new List<Thread>();
            try
            {
                // 先创建全部实例，再让每个实例同时进入 ConnectNamedPipe 等待。
                // 只靠单线程顺序 WaitForConnection 会让第二个 CreateFile 偶发遇到管道忙。
                for (int i = 0; i < expectedConnections && !disposed; i++)
                {
                    var s = new NamedPipeServerStream(name, PipeDirection.InOut, expectedConnections,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536);
                    lock (sync) { servers[i] = s; }
                }
                for (int i = 0; i < expectedConnections && !disposed; i++)
                {
                    int index = i;
                    var waiter = new Thread(delegate()
                    {
                        try
                        {
                            var s = GetServer(index);
                            if (disposed || s == null) return;
                            s.WaitForConnection();
                            lock (sync)
                            {
                                accepted++;
                                if (accepted >= expectedConnections) allAccepted.Set();
                            }
                        }
                        catch { }
                    });
                    waiter.IsBackground = true;
                    waiters.Add(waiter);
                    waiter.Start();
                }
                foreach (var waiter in waiters) waiter.Join();
            }
            catch (Exception ex)
            {
                if (!disposed) Console.Error.WriteLine("SimPipe accept: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        public bool WaitForConnections(int count, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                lock (sync) if (accepted >= count) return true;
                allAccepted.WaitOne(25);
            }
            lock (sync) return accepted >= count;
        }

        public NamedPipeServerStream GetServer(int index)
        {
            lock (sync) return servers[index];
        }

        // 从指定连接读取客户端请求；用于让写入端完成并确认命令已到达模拟设备。
        public byte[] ReadClientBytes(int connectionIndex, int count)
        {
            var s = GetServer(connectionIndex);
            var data = new byte[count];
            int off = 0;
            while (off < count)
            {
                int n = s.Read(data, off, count - off);
                if (n <= 0) break;
                off += n;
            }
            if (off == count) return data;
            var partial = new byte[off];
            Array.Copy(data, partial, off);
            return partial;
        }

        public bool TryWriteToClient(int connectionIndex, byte[] data)
        {
            try
            {
                var s = GetServer(connectionIndex);
                s.Write(data, 0, data.Length);
                s.Flush();
                return true;
            }
            catch { return false; }
        }

        public bool IsClientConnected(int connectionIndex)
        {
            try { return GetServer(connectionIndex) != null && GetServer(connectionIndex).IsConnected; }
            catch { return false; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            allAccepted.Set();
            for (int i = 0; i < servers.Length; i++)
            {
                NamedPipeServerStream s;
                lock (sync) { s = servers[i]; servers[i] = null; }
                if (s != null) { try { s.Dispose(); } catch { } }
            }
            try { acceptThread.Join(1000); } catch { }
        }
    }
}
