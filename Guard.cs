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

        public static NetworkState Read(bool includeAll = true)
        {
            var state = new NetworkState();
            try { state.AddFlags(ProxyFlags.Read()); }
            catch (Exception e) { state.Errors.Add("系统代理读取失败 (" + e.Message + ")"); }
            // 系统代理已足以决定退出。仅在窗口可见或需要判断直连时枚举网卡。
            if (state.Active && !includeAll) return state;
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
        private readonly int session, ownId;
        public OneDrive()
        {
            using (var current = Process.GetCurrentProcess()) { session = current.SessionId; ownId = current.Id; }
        }
        private static readonly string[] Locations = {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\OneDrive.exe")
        };

        // SYSTEM_BASICPROCESS_INFORMATION (x64)。不读取线程、计时或内存统计。
        private const int SystemBasicProcessInformation = 252;
        private byte[] buffer = new byte[65536];
        private bool useBasic = IntPtr.Size == 8;
        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int kind, IntPtr data, int size, out int written);

        private bool FindIds(string fileName, List<int> matches)
        {
            int written;
            var pin = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                IntPtr data = pin.AddrOfPinnedObject();
                int code = NtQuerySystemInformation(SystemBasicProcessInformation, data, buffer.Length, out written);
                if (code != 0)
                {
                    if (written > buffer.Length && written < 4194304) buffer = new byte[written + 8192];
                    if (code == unchecked((int)0xC0000003)) useBasic = false;
                    return false;
                }
                if (written > buffer.Length) return false;
                bool sawSelf = false;
                for (int offset = 0; offset <= written - 48; )
                {
                    int skip = BitConverter.ToInt32(buffer, offset);
                    int id = BitConverter.ToInt32(buffer, offset + 8);
                    if (id == ownId) sawSelf = true;
                    int bytes = BitConverter.ToUInt16(buffer, offset + 32);
                    if (bytes == fileName.Length * 2)
                    {
                        long pos = BitConverter.ToInt64(buffer, offset + 40) - data.ToInt64();
                        if (pos < 0 || pos > written - bytes) return false;
                        string name = System.Text.Encoding.Unicode.GetString(buffer, (int)pos, bytes);
                        if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase)) matches.Add(id);
                    }
                    if (skip == 0) return sawSelf;
                    if (skip < 48 || skip > written - offset) return false;
                    offset += skip;
                }
                return false;
            }
            catch (EntryPointNotFoundException) { useBasic = false; return false; }
            finally { pin.Free(); }
        }

        internal IEnumerable<Process> Candidates(string fileName)
        {
            var matches = new List<int>();
            if (!useBasic || !FindIds(fileName, matches))
            {
                foreach (var item in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(fileName))) yield return item;
                yield break;
            }
            foreach (int id in matches)
            {
                Process candidate;
                try { candidate = Process.GetProcessById(id); }
                catch (ArgumentException) { continue; }
                yield return candidate;
            }
        }

        internal static string ValidateHandoff(string path)
        {
            return Array.Exists(Locations, item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase))
                && File.Exists(path) ? path : null;
        }

        public string RunningPath()
        {
            string match = null;
            bool unknown = false;
            foreach (Process p in Candidates("OneDrive.exe"))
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

        public Guard(ISyncClient client, Action<string> log, bool resume, string pending = null)
        {
            this.client = client;
            this.log = log;
            AutoResume = resume;
            if (resume) stoppedPath = pending;
        }

        // now 来自单调时钟，测试可以在不操作真实客户端的情况下推进时间。
        public void Tick(NetworkState network, long now, bool visible = true)
        {
            Warning = network.Errors.Count > 0;
            if (!network.Clear || now - lastSample > 5) clearSince = -1;
            lastSample = now;
            if (!visible && network.Clear && requestedPath == null && stoppedPath == null)
            {
                Status = "正在监测代理";
                return;
            }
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
                    Status = "OneDrive 已关闭，等待代理解除";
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
