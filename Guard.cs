using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace OneDriveProxyGuard
{
    internal sealed class NetworkState
    {
        public readonly List<string> Signals = new List<string>();
        public readonly List<string> Errors = new List<string>();
        public bool Active { get { return Signals.Count != 0; } }
        public bool Clear { get { return !Active && Errors.Count == 0; } }
        public string Description
        {
            get
            {
                var parts = new List<string>(Signals);
                parts.AddRange(Errors);
                return Clear ? "未检测到代理" : string.Join("、", parts);
            }
        }

        internal void AddFlags(int flags)
        {
            if ((flags & 2) != 0) Signals.Add("系统代理");
            if ((flags & 4) != 0) Signals.Add("PAC 脚本");
            // 仅开启 Windows 的“自动检测设置”不代表正在使用代理。
        }

        internal static bool IsTunnel(string name, string description, OperationalStatus status, bool hasAddress)
        {
            bool known = name.Equals("xray_tun", StringComparison.OrdinalIgnoreCase)
                || name.Equals("singbox_tun", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Mihomo", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Meta", StringComparison.OrdinalIgnoreCase)
                || description.IndexOf("Wintun", StringComparison.OrdinalIgnoreCase) >= 0;
            return known && (status == OperationalStatus.Up ||
                (status == OperationalStatus.Unknown && hasAddress));
        }

        public static NetworkState Read()
        {
            var state = new NetworkState();
            try { state.AddFlags(ProxyFlags.Read()); }
            catch (Exception e) { state.Errors.Add("系统代理读取失败 (" + e.Message + ")"); }
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    var status = nic.OperationalStatus;
                    bool hasAddress = false;
                    if (status == OperationalStatus.Unknown && IsTunnel(nic.Name, nic.Description, status, true))
                        foreach (var address in nic.GetIPProperties().UnicastAddresses)
                            if (!IPAddress.IsLoopback(address.Address)) hasAddress = true;
                    if (IsTunnel(nic.Name, nic.Description, status, hasAddress))
                        state.Signals.Add("TUN (" + nic.Name + ")");
                }
            }
            catch (Exception e) { state.Errors.Add("网卡读取失败 (" + e.Message + ")"); }
            return state;
        }
    }

    // 只读取 Windows 默认连接的开关，不请求 PAC 内容，也不发起网络探测。
    internal static class ProxyFlags
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Option { public int Id; public long Value; }
        [StructLayout(LayoutKind.Sequential)]
        private struct OptionList
        {
            public int Size;
            public IntPtr Connection;
            public int Count, Error;
            public IntPtr Options;
        }

        [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", SetLastError = true)]
        private static extern bool Query(IntPtr handle, int key, ref OptionList list, ref int length);

        public static int Read()
        {
            var list = new OptionList { Size = Marshal.SizeOf(typeof(OptionList)), Count = 1 };
            list.Options = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Option)));
            try
            {
                // INTERNET_OPTION_PER_CONNECTION_OPTION, INTERNET_PER_CONN_FLAGS_UI
                Marshal.StructureToPtr(new Option { Id = 10 }, list.Options, false);
                int length = list.Size;
                if (!Query(IntPtr.Zero, 75, ref list, ref length))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                return (int)((Option)Marshal.PtrToStructure(list.Options, typeof(Option))).Value;
            }
            finally { Marshal.FreeHGlobal(list.Options); }
        }
    }

    internal interface ISyncClient
    {
        string RunningPath();
        void Shutdown(string path);
        void Resume(string path);
    }

    internal sealed class OneDrive : ISyncClient
    {
        private readonly int session = Process.GetCurrentProcess().SessionId;
        private static readonly string[] Locations = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\OneDrive.exe")
        };

        public string RunningPath()
        {
            string match = null;
            bool unknown = false;
            foreach (Process p in Process.GetProcessesByName("OneDrive"))
            using (p)
            {
                try
                {
                    if (p.SessionId != session || p.HasExited) continue;
                    string path = p.MainModule.FileName;
                    if (Array.Exists(Locations, item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase)))
                        match = path;
                    else unknown = true;
                }
                catch (InvalidOperationException) { /* 查询时进程已退出 */ }
                catch (System.ComponentModel.Win32Exception) { unknown = true; }
            }
            if (match == null && unknown) throw new IOException("无法确认 OneDrive 安装路径");
            return match;
        }

        private static void Launch(string path, string argument)
        {
            using (var process = Process.Start(new ProcessStartInfo(path, argument) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)
            }))
            {
                if (process == null) throw new IOException("无法执行 OneDrive 命令");
            }
        }
        public void Shutdown(string path) { Launch(path, "/shutdown"); }
        public void Resume(string path) { Launch(path, "/background"); }
    }

    internal sealed class Guard
    {
        internal const int Delay = 30;
        private readonly ISyncClient client;
        private readonly Action<string> log;
        private string requestedPath, stoppedPath;
        private long retryAt, clearSince = -1, lastSample = -1;
        private bool autoResume, retrying;
        public string Status { get; private set; }
        public bool Warning { get; private set; }
        public bool AutoResume
        {
            get { return autoResume; }
            set
            {
                autoResume = value;
                if (!value) { stoppedPath = null; clearSince = -1; }
            }
        }

        public Guard(ISyncClient client, Action<string> log, bool resume)
        {
            this.client = client;
            this.log = log;
            AutoResume = resume;
        }

        // now 来自单调时钟，测试可以在不操作真实客户端的情况下推进时间。
        public void Tick(NetworkState network, long now)
        {
            Warning = network.Errors.Count > 0;
            if (!network.Clear || now - lastSample > 5) clearSince = -1;
            lastSample = now;
            try
            {
                string running = client.RunningPath();
                if (running == null && requestedPath != null)
                {
                    if (AutoResume) stoppedPath = requestedPath;
                    requestedPath = null;
                    retryAt = 0;
                    retrying = false;
                    log("已确认 OneDrive 退出");
                }
                if (running != null)
                {
                    stoppedPath = null;
                    clearSince = -1;
                    if (!network.Active && now >= retryAt)
                    {
                        requestedPath = null;
                        retrying = false;
                    }
                    if (network.Active)
                    {
                        if (now >= retryAt)
                        {
                            retrying = requestedPath != null;
                            retryAt = now + 10;
                            client.Shutdown(running);
                            requestedPath = running;
                            log("已请求 OneDrive 正常退出");
                        }
                        Warning |= requestedPath == null || retrying;
                        Status = requestedPath == null ? "退出失败，等待重试" :
                            retrying ? "OneDrive 仍在运行，正在重试退出" : "已请求退出，等待确认";
                        return;
                    }
                    Status = "OneDrive 正在运行";
                    return;
                }
                Status = "OneDrive 已关闭";
                if (!AutoResume || stoppedPath == null) return;
                if (!network.Clear)
                {
                    Status = "已关闭，等待代理解除";
                    return;
                }
                if (clearSince < 0) clearSince = now;
                long remaining = Delay - (now - clearSince);
                if (remaining > 0)
                {
                    Status = "将在 " + remaining + " 秒后恢复同步";
                    return;
                }
                clearSince = now;
                client.Resume(stoppedPath);
                stoppedPath = null;
                Status = "已请求启动 OneDrive";
                log(Status);
            }
            catch (Exception e)
            {
                clearSince = -1;
                Status = "操作失败：" + e.Message;
                Warning = true;
            }
        }
    }
}
