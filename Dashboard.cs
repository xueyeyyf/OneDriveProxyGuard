using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace OneDriveProxyGuard
{
    internal sealed class Dashboard : Form
    {
        private static readonly Color Ink = Color.FromArgb(20, 40, 68);
        private static readonly Color Detail = Color.FromArgb(77, 98, 122);
        private static readonly Color Accent = Color.FromArgb(15, 94, 201);
        private static readonly Color Line = Color.FromArgb(220, 228, 239);
        private static readonly Color Paper = Color.FromArgb(245, 248, 252);
        private const int WidthUnits = 480;
        private readonly float scale;
        private readonly Font normal, body, title, small;
        private readonly CheckBox resume, startup;
        private readonly Button settings, logs, exit, hide;
        private string heading = "正在检测", summary = "", startupText = "";
        private bool warning, blocked;
        private int extra;
        private int Px(int value) { return (int)Math.Round(scale * value); }
        private Rectangle Box(int x, int y, int w, int h) { return new Rectangle(Px(x), Px(y), Px(w), Px(h)); }
        private Font MakeFont(float size, bool bold)
        {
            return new Font("Microsoft YaHei UI", size * scale, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        }

        internal Dashboard(Guard guard, Action quit, Action sample, float previewScale = 0)
        {
            AutoScaleMode = AutoScaleMode.None;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = previewScale > 0 ? previewScale : g.DpiX / 96f;
            normal = MakeFont(14, false);
            body = MakeFont(14, true);
            title = MakeFont(21, true);
            small = MakeFont(12, false);
            Font = normal;
            Text = "OneDrive 代理守护";
            Icon = TrayIcon();
            DoubleBuffered = true;
            BackColor = Paper;
            ForeColor = Ink;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            resume = Option("自动恢复同步", "代理关闭 30 秒后，仅恢复本程序关闭的 OneDrive");
            resume.Checked = guard.AutoResume;
            resume.Click += delegate {
                try { Program.Resume = resume.Checked; guard.AutoResume = resume.Checked; sample(); }
                catch (Exception e) { resume.Checked = guard.AutoResume; Report(e); }
            };
            startup = Option("登录时启动", "登录 Windows 后，在托盘中运行守护程序");
            startup.Click += delegate {
                try { Program.Startup = startup.Checked; }
                catch (Exception e) { Report(e); }
                RefreshStartup();
            };
            settings = MakeButton("启动设置", false, delegate {
                try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); }
                catch (Exception e) { Report(e); }
            });
            settings.Font = small;
            settings.ForeColor = Accent;
            settings.FlatAppearance.BorderSize = 0;
            logs = MakeButton("查看日志", false, delegate {
                try { Process.Start("notepad.exe", "\"" + Program.LogPath + "\""); }
                catch (Exception e) { Report(e); }
            });
            exit = MakeButton("退出守护", false, delegate { quit(); });
            hide = MakeButton("隐藏到托盘", true, delegate { Close(); });
            CancelButton = hide;
            ArrangeControls();
            Activated += delegate { if (previewScale == 0) RefreshStartup(); };
        }

        private CheckBox Option(string text, string description)
        {
            var c = new CheckBox { Text = text, Font = body, BackColor = Color.White, AccessibleDescription = description,
                AutoSize = true, Cursor = Cursors.Hand, Padding = new Padding(0), UseVisualStyleBackColor = false };
            Controls.Add(c);
            return c;
        }

        private Button MakeButton(string text, bool primary, EventHandler click)
        {
            var b = new Button { Text = text, FlatStyle = FlatStyle.Flat, ForeColor = primary ? Color.White : Ink,
                BackColor = primary ? Accent : Color.White, Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(203, 215, 229);
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(9, 76, 170) : Color.FromArgb(233, 242, 255);
            b.Click += click;
            Controls.Add(b);
            return b;
        }

        private void ArrangeControls()
        {
            SuspendLayout();
            ClientSize = new Size(Px(WidthUnits), Px(352 + extra));
            resume.Location = new Point(Px(38), Px(133 + extra));
            startup.Location = new Point(Px(38), Px(208 + extra));
            settings.Bounds = Box(364, 208 + extra, 78, 29);
            logs.Bounds = Box(20, 295 + extra, 94, 37);
            exit.Bounds = Box(238, 295 + extra, 96, 37);
            hide.Bounds = Box(344, 295 + extra, 116, 37);
            ResumeLayout();
        }

        internal void RefreshStartup()
        {
            try
            {
                startup.Checked = Program.Startup;
                startup.Enabled = true;
                bool disabled = false;
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
                {
                    var value = key == null ? null : key.GetValue("OneDriveProxyGuard") as byte[];
                    disabled = value != null && value.Length > 0 && (value[0] == 3 || value[0] == 7);
                }
                ShowStartupStatus(startup.Checked, disabled);
            }
            catch (Exception e)
            {
                startup.Enabled = false;
                startupText = "无法读取自启设置，请查看日志";
                Program.Log(e.Message);
            }
            Invalidate();
        }

        internal void ShowStartupStatus(bool enabled, bool disabled)
        {
            startup.Checked = enabled;
            startupText = !enabled ? "未设置登录自启" : disabled
                ? "Windows 已禁用，请在启动设置中启用" : "OneDrive 代理守护   ·   任务管理器中为 OneDriveGuard.exe";
        }

        internal void Display(NetworkState state, string status, bool problem)
        {
            string next = problem ? "需要检查" : state.Active ? "已检测到代理" : "未检测到代理";
            string detail = state.Clear ? status : state.Description + "   ·   " + status;
            if (heading == next && summary == detail) return;
            heading = next;
            summary = detail;
            warning = problem;
            blocked = state.Active;
            AccessibleDescription = heading + "。" + summary;
            int height = TextRenderer.MeasureText(summary, normal, new Size(Px(341), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Height;
            int grow = Math.Max(0, (int)Math.Ceiling(height / scale) - 21);
            if (extra != grow) { extra = grow; ArrangeControls(); }
            Invalidate();
        }

        private void Write(Graphics g, string content, Font font, Color color, Rectangle bounds)
        {
            TextRenderer.DrawText(g, content, font, bounds, color, TextFormatFlags.NoPadding |
                TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color tone = warning ? Color.FromArgb(175, 72, 20) : blocked ? Accent : Color.FromArgb(0, 120, 101);
            using (var fill = new SolidBrush(warning ? Color.FromArgb(255, 241, 222) :
                blocked ? Color.FromArgb(229, 240, 255) : Color.FromArgb(222, 246, 240)))
                Round(g, fill, Box(20, 18, 440, 85 + extra), Px(13));
            DrawMark(g, Box(37, 37, 47, 47), tone, blocked);
            Write(g, heading, title, Ink, Box(100, 32, 340, 32));
            Write(g, summary, normal, Detail, Box(101, 64, 341, 24 + extra));
            Round(g, Brushes.White, Box(20, 116 + extra, 440, 152), Px(13));
            using (var pen = new Pen(Line, Math.Max(1f, scale / 2)))
                g.DrawLine(pen, Px(38), Px(192 + extra), Px(442), Px(192 + extra));
            int indent = resume.Left + Math.Max(Px(19), resume.PreferredSize.Width -
                TextRenderer.MeasureText(resume.Text, body, Size.Empty, TextFormatFlags.NoPadding).Width - Px(4));
            Write(g, resume.AccessibleDescription, small, Detail, new Rectangle(indent, Px(160 + extra), Px(440)-indent, Px(22)));
            Write(g, startupText, small, Detail, new Rectangle(indent, Px(235 + extra), Px(440)-indent, Px(22)));
        }

        private static void Round(Graphics g, Brush fill, Rectangle r, int radius)
        {
            using (var path = new GraphicsPath())
            {
                int d = radius * 2;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right-d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right-d, r.Bottom-d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom-d, d, d, 90, 90);
                path.CloseFigure();
                g.FillPath(fill, path);
            }
        }

        private static void DrawMark(Graphics g, Rectangle r, Color color, bool paused)
        {
            var saved = g.Save();
            g.TranslateTransform(r.X, r.Y);
            g.ScaleTransform(r.Width / 48f, r.Height / 48f);
            using (var fill = new SolidBrush(color))
            {
                g.FillEllipse(fill, 0, 0, 48, 48);
                g.FillEllipse(Brushes.White, 9, 19, 15, 15);
                g.FillEllipse(Brushes.White, 15, 12, 20, 20);
                g.FillEllipse(Brushes.White, 25, 20, 14, 14);
                g.FillRectangle(Brushes.White, 16, 24, 16, 10);
                if (paused)
                {
                    g.FillRectangle(fill, 19, 20, 3, 10);
                    g.FillRectangle(fill, 26, 20, 3, 10);
                }
                else using (var pen = new Pen(fill, 3))
                    g.DrawLines(pen, new Point[] { new Point(18, 24), new Point(23, 29), new Point(31, 20) });
            }
            g.Restore(saved);
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
        internal static Icon TrayIcon()
        {
            using (var bitmap = new Bitmap(48, 48))
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                DrawMark(g, new Rectangle(0, 0, 48, 48), Accent, false);
                IntPtr handle = bitmap.GetHicon();
                try { using (var icon = Icon.FromHandle(handle)) return (Icon)icon.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
        private void Report(Exception e) { MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        protected override void Dispose(bool disposing)
        {
            if (disposing && title != null)
            {
                if (Icon != null) Icon.Dispose();
                title.Dispose(); body.Dispose(); normal.Dispose(); small.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
