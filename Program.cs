using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("OneDrive 代理守护")]
[assembly: System.Reflection.AssemblyProduct("OneDrive 代理守护")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]

namespace OneDriveProxyGuard
{
    internal static class Program
    {
        private const string Instance = @"Local\OneDriveProxyGuard.v1";
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "OneDriveProxyGuard";
        internal static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), RunName);
        private static readonly string Installed = Path.Combine(Folder, "OneDriveGuard.exe");
        private static readonly string Manual = Path.Combine(Folder, "manual-resume.txt");
        internal static readonly string LogPath = Path.Combine(Folder, "guard.log");

        internal static bool Resume
        {
            get { return !File.Exists(Manual); }
            set
            {
                Directory.CreateDirectory(Folder);
                if (value) File.Delete(Manual);
                else File.WriteAllText(Manual, "Manual resume");
            }
        }

        internal static bool Startup
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Run))
                    return key != null && key.GetValue(RunName) != null;
            }
            set
            {
                if (value)
                {
                    Directory.CreateDirectory(Folder);
                    if (!string.Equals(Application.ExecutablePath, Installed, StringComparison.OrdinalIgnoreCase))
                        File.Copy(Application.ExecutablePath, Installed, true);
                }
                using (var key = Registry.CurrentUser.CreateSubKey(Run))
                {
                    if (value) key.SetValue(RunName, "\"" + Installed + "\" --hidden");
                    else key.DeleteValue(RunName, false);
                }
            }
        }

        internal static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 262144)
                {
                    File.Copy(LogPath, LogPath + ".1", true);
                    File.Delete(LogPath);
                }
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + message + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string Check()
        {
            var network = NetworkState.Read();
            string path = new OneDrive().RunningPath();
            return "代理状态  " + network.Description + Environment.NewLine
                + "OneDrive  " + (path ?? "当前会话未检测到运行中的客户端") + Environment.NewLine
                + "预计操作  " + (path != null && network.Active ? "请求 OneDrive 正常退出" : "无")
                + Environment.NewLine + "本次只检查，未更改任何设置或进程。";
        }

        [STAThread]
        private static int Main(string[] args)
        {
            string mode = args.Length == 0 ? "" : args[0];
            try
            {
                if (mode == "--check")
                {
                    using (var output = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)))
                        output.WriteLine(Check());
                    return 0;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (mode == "--preview")
                {
                    MessageBox.Show(Check(), "OneDrive 代理守护 · 只读检查", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return 0;
                }
                if (mode != "" && mode != "--hidden") return 2;
                bool created;
                using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, Instance, out created))
                {
                    if (!created) { if (mode == "") show.Set(); return 0; }
                    string pending = mode == "--hidden" && args.Length == 3 && args[1] == "--handoff"
                        ? OneDrive.ValidateHandoff(args[2]) : null;
                    using (var context = new TrayContext(show, pending))
                    {
                        if (mode != "--hidden") context.Reveal();
                        Application.Run(context);
                    }
                }
                return 0;
            }
            catch (Exception e)
            {
                if (mode == "--check") Console.Error.WriteLine(e.Message);
                else MessageBox.Show(e.Message, "OneDrive 代理守护", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    // 登录自启时只创建托盘。首次打开窗口才加载界面控件和字体。
    internal sealed class TrayContext : ApplicationContext
    {
        private readonly EventWaitHandle show;
        private readonly Guard guard;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private Dashboard window;
        private string previous, previousIssue, previousStatus;
        private Icon normal;

        internal TrayContext(EventWaitHandle show, string pending)
        {
            this.show = show;
            guard = new Guard(new OneDrive(), Program.Log, Program.Resume, pending);
            menu.Items.Add("查看状态", null, delegate { Reveal(); });
            menu.Items.Add("退出守护", null, delegate { ExitThread(); });
            tray.ContextMenuStrip = menu;
            normal = Dashboard.TrayIcon();
            tray.Icon = normal;
            tray.DoubleClick += delegate { Reveal(); };
            Program.Log("开始监测");
            if (pending != null && guard.AutoResume) Program.Log("已接续更新前的自动恢复记录");
            Sample();
            tray.Visible = true;
            timer.Tick += delegate { if (show.WaitOne(0)) Reveal(); else Sample(); };
            timer.Start();
        }

        internal void Reveal()
        {
            if (window == null || window.IsDisposed)
            {
                window = new Dashboard(guard, ExitThread, Sample);
                window.FormClosed += delegate { window = null; };
            }
            window.RefreshStartup();
            window.Show();
            window.WindowState = FormWindowState.Normal;
            window.Activate();
            Sample();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && normal != null)
            {
                timer.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
                if (window != null) window.Dispose();
                normal.Dispose();
                normal = null;
                Program.Log("停止监测");
            }
            base.Dispose(disposing);
        }

        private void Sample()
        {
            bool visible = window != null && window.Visible;
            var state = NetworkState.Read(visible);
            guard.Tick(state, clock.ElapsedMilliseconds / 1000, visible);
            string description = state.Description;
            string issue = guard.Warning ? guard.Status + "  " + description : null;
            if (visible) window.Display(state, guard.Status, guard.Warning);
            if (previous == description && previousIssue == issue && previousStatus == guard.Status) return;
            if (previous != description) Program.Log(description);
            if ((issue == null) != (previousIssue == null)) tray.Icon = guard.Warning ? SystemIcons.Warning : normal;
            string tooltip = "OneDrive 代理守护 · " + description + "\n" + guard.Status;
            tray.Text = tooltip.Substring(0, Math.Min(63, tooltip.Length));
            if (issue != null && issue != previousIssue)
            {
                Program.Log(issue);
                tray.ShowBalloonTip(5000, "请检查监测状态", issue, ToolTipIcon.Warning);
            }
            previous = description;
            previousIssue = issue;
            previousStatus = guard.Status;
        }
    }
}
