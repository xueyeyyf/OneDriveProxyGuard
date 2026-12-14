using System;
using System.Net.NetworkInformation;

namespace OneDriveProxyGuard
{
    internal sealed class FakeClient : ISyncClient
    {
        internal bool Running, Fail, Ignore;
        internal int Stops, Resumes, Reads;
        public string RunningPath() { Reads++; return Running ? "fake" : null; }
        public void Shutdown(string path)
        {
            Stops++;
            if (Fail) throw new InvalidOperationException("simulated failure");
            if (!Ignore) Running = false;
        }
        public void Resume(string path)
        {
            if (path != "fake") throw new Exception("wrong client");
            Resumes++;
            Running = true;
        }
    }

    internal static class Tests
    {
        private static int passed;
        private static void Check(bool value, string name)
        {
            if (!value) throw new Exception("FAIL " + name);
            Console.WriteLine("PASS " + name);
            passed++;
        }
        private static NetworkState Flags(int flags)
        {
            var state = new NetworkState();
            state.AddFlags(flags);
            return state;
        }
        private static void Main()
        {
            NetworkState direct = Flags(1), proxy = Flags(3), pac = Flags(5), error = Flags(1);
            error.Errors.Add("network unavailable");
            Check(direct.Clear && Flags(9).Clear, "direct and WPAD alone");
            Check(proxy.Active && pac.Active && Flags(7).Signals.Count == 2, "manual, PAC, both");
            Check(NetworkState.IsTunnel("xray_tun", "", OperationalStatus.Up, false), "xray connected");
            Check(NetworkState.IsTunnel("test", "Wintun Tunnel", OperationalStatus.Unknown, true), "Wintun with address");
            Check(!NetworkState.IsTunnel("xray_tun", "Wintun Tunnel", OperationalStatus.Unknown, false), "idle adapter");
            Check(!NetworkState.IsTunnel("xray_tun", "", OperationalStatus.Down, true), "disconnected");
            Check(!NetworkState.IsTunnel("WSL", "Hyper-V", OperationalStatus.Up, true), "unrelated adapter");
            var client = new FakeClient();
            var guard = new Guard(client, delegate {}, true);
            guard.Tick(proxy, 0);
            for (int i = 2; i <= 36; i += 2) guard.Tick(direct, i);
            Check(client.Stops == 0 && client.Resumes == 0, "originally off stays off");
            client.Running = true;
            guard.Tick(direct, 38);
            Check(client.Running, "normal sync");
            guard.Tick(proxy, 40);
            guard.Tick(proxy, 42);
            Check(client.Stops == 1 && !client.Running, "shutdown once and confirm");
            client.Running = true;
            guard.Tick(pac, 44);
            guard.Tick(pac, 46);
            Check(!client.Running && client.Stops == 2, "stop relaunch under PAC");
            for (int i = 48; i <= 74; i += 2) guard.Tick(direct, i);
            guard.Tick(proxy, 76);
            for (int i = 78; i <= 104; i += 2) guard.Tick(direct, i);
            Check(client.Resumes == 0, "proxy flap resets timer");
            guard.Tick(error, 106);
            for (int i = 108; i <= 136; i += 2) guard.Tick(direct, i);
            Check(client.Resumes == 0, "unknown status prevents resume");
            guard.Tick(direct, 300);
            Check(client.Resumes == 0, "sleep resets timer");
            for (int i = 302; i <= 336; i += 2) guard.Tick(direct, i);
            Check(client.Resumes == 1 && client.Running, "resume once after 30s");
            guard.Tick(proxy, 338);
            guard.Tick(proxy, 340);
            guard.AutoResume = false;
            for (int i = 342; i <= 378; i += 2) guard.Tick(direct, i);
            Check(!client.Running, "manual recovery");
            client.Running = client.Fail = true;
            guard.Tick(proxy, 380);
            Check(guard.Warning, "command failure visible");
            client.Fail = false;
            client.Ignore = true;
            guard.Tick(proxy, 382);
            Check(client.Stops == 4, "retry rate limited");
            guard.Tick(proxy, 390);
            client.Ignore = false;
            guard.Tick(proxy, 400);
            Check(client.Stops == 6 && !client.Running, "retry until stopped");
            Check(guard.Warning, "unconfirmed shutdown warning");
            guard.Tick(proxy, 402);
            Check(!guard.Warning, "clear warning after confirmation");
            var background = new FakeClient { Running = true };
            var monitor = new Guard(background, delegate {}, true);
            monitor.Tick(direct, 0, false);
            Check(background.Reads == 0, "no idle process scan");
            monitor.Tick(direct, 2, true);
            Check(background.Reads == 1, "refresh when visible");
            monitor.Tick(proxy, 4, false);
            monitor.Tick(direct, 6, false);
            Check(background.Reads == 3 && background.Stops == 1, "background shutdown confirmation");
            for (int i = 8; i <= 36; i += 2) monitor.Tick(direct, i, false);
            Check(background.Resumes == 1, "background resume");
            background.Running = false;
            monitor = new Guard(background, delegate {}, true, "fake");
            monitor.Tick(proxy, 40, false);
            for (int i = 42; i <= 72; i += 2) monitor.Tick(direct, i, false);
            Check(background.Resumes == 2, "upgrade handoff");
            Check(OneDrive.ValidateHandoff("unknown.exe") == null, "reject unrecognized handoff");
            bool found = false;
            using (var me = System.Diagnostics.Process.GetCurrentProcess())
            {
                foreach (var p in new OneDrive().Candidates(me.ProcessName + ".exe"))
                    using (p) if (p.Id == me.Id) found = true;
            }
            Check(found, "detect current process by exact name and session");
            Console.WriteLine("{0} tests passed.", passed);
        }
    }
}
