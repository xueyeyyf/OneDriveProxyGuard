using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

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
                    using (var window = new Dashboard(show))
                    {
                        if (mode != "--hidden") window.Show();
                        Application.Run();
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

    internal sealed class Dashboard : Form
    {
        private readonly EventWaitHandle show;
        private readonly Guard guard = new Guard(new OneDrive(), Program.Log, Program.Resume);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly ContextMenuStrip menu = new ContextMenuStrip();
        private readonly Label heading = new Label(), reason = new Label(), sync = new Label();
        private readonly CheckBox resume = new CheckBox(), startup = new CheckBox();
        private readonly Color navy = Color.FromArgb(24, 47, 74);
        private readonly Color muted = Color.FromArgb(75, 94, 113);
        private readonly Color blue = Color.FromArgb(16, 91, 180);
        private string previous, previousIssue;

        internal Dashboard(EventWaitHandle show)
        {
            this.show = show;
            Text = "OneDrive 代理守护";
            Icon = SystemIcons.Shield;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            Font = new Font("Microsoft YaHei UI", 10);
            ForeColor = navy;
            BackColor = Color.White;
            ClientSize = new Size(466, 366);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            var top = new Panel { BackColor = Color.FromArgb(240, 246, 253), Bounds = new Rectangle(0, 0, 466, 143) };
            Controls.Add(top);
            AddText(top, new Label(), 19, 23, 9, "OneDrive   /   代理监测", muted, true);
            AddText(top, heading, 45, 39, 16, "", navy, true);
            AddText(top, reason, 91, 42, 10, "", muted, false);
            AddText(this, sync, 158, 28, 11, "", navy, true);
            AddOption(resume, 198, "代理关闭 30 秒后，恢复由本程序关闭的 OneDrive");
            resume.Checked = guard.AutoResume;
            resume.Click += delegate {
                try { Program.Resume = resume.Checked; guard.AutoResume = resume.Checked; }
                catch (Exception e) { resume.Checked = guard.AutoResume; Report(e); }
            };
            AddOption(startup, 232, "登录 Windows 时自动在后台运行");
            try { startup.Checked = Program.Startup; }
            catch (Exception e) { startup.Enabled = false; Program.Log("无法读取自启设置：" + e.Message); }
            startup.Click += delegate {
                try { Program.Startup = startup.Checked; }
                catch (Exception e) { startup.Checked = !startup.Checked; Report(e); }
            };
            AddText(this, new Label(), 269, 24, 9, "关闭窗口后仍在托盘监测。退出守护不会启动 OneDrive。", muted, false);
            AddButton(25, 94, "查看日志", false, delegate {
                try { Process.Start("notepad.exe", "\"" + Program.LogPath + "\""); }
                catch (Exception e) { Report(e); }
            });
            AddButton(213, 104, "退出守护", false, Quit);
            AddButton(329, 112, "隐藏到托盘", true, delegate { Hide(); });
            menu.Items.Add("查看状态", null, delegate { Reveal(); });
            menu.Items.Add("退出守护", null, Quit);
            tray.ContextMenuStrip = menu;
            tray.Icon = Icon;
            tray.Text = Text;
            tray.DoubleClick += delegate { Reveal(); };
            tray.Visible = true;
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            };
            Program.Log("开始监测");
            timer.Tick += delegate { if (show.WaitOne(0)) Reveal(); Sample(); };
            Sample();
            timer.Start();
        }

        private void AddText(Control parent, Label label, int y, int h, float size, string text, Color color, bool bold)
        {
            label.Bounds = new Rectangle(25, y, 416, h);
            label.Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular);
            label.ForeColor = color;
            label.AutoEllipsis = true;
            label.UseMnemonic = false;
            label.Text = text;
            parent.Controls.Add(label);
        }
        private void AddOption(CheckBox option, int y, string text)
        {
            option.Bounds = new Rectangle(28, y, 412, 28);
            option.Text = text;
            Controls.Add(option);
        }
        private void AddButton(int x, int width, string text, bool primary, EventHandler click)
        {
            var b = new Button { Bounds = new Rectangle(x, 306, width, 37), FlatStyle = FlatStyle.Flat,
                Text = text, ForeColor = primary ? Color.White : navy, BackColor = primary ? blue : Color.White };
            b.FlatAppearance.BorderColor = primary ? blue : Color.FromArgb(202, 214, 226);
            b.Click += click;
            Controls.Add(b);
        }
        private void Report(Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        private void Reveal() { Show(); WindowState = FormWindowState.Normal; Activate(); }
        private void Quit(object sender, EventArgs e) { Application.ExitThread(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
                Program.Log("停止监测");
            }
            base.Dispose(disposing);
        }

        private void Sample()
        {
            var state = NetworkState.Read();
            guard.Tick(state, clock.ElapsedMilliseconds / 1000);
            heading.Text = guard.Warning ? "请检查监测状态" : state.Active ? "已检测到代理" : "未检测到代理";
            heading.ForeColor = guard.Warning ? Color.DarkRed : state.Active ? blue : Color.Teal;
            reason.Text = state.Clear ? "正在监测系统代理、PAC 脚本和 TUN 网卡" : state.Description;
            sync.Text = guard.Status;
            tray.Icon = guard.Warning ? SystemIcons.Warning : state.Active ? SystemIcons.Shield : SystemIcons.Information;
            string tooltip = Text + " · " + heading.Text + "\n" + sync.Text;
            tray.Text = tooltip.Substring(0, Math.Min(63, tooltip.Length));
            if (previous != state.Description) { previous = state.Description; Program.Log(previous); }
            string issue = guard.Warning ? sync.Text + "  " + state.Description : null;
            if (issue != null && issue != previousIssue)
            {
                Program.Log(issue);
                tray.ShowBalloonTip(5000, heading.Text, issue, ToolTipIcon.Warning);
            }
            previousIssue = issue;
        }
    }
}
