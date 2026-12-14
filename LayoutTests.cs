using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace OneDriveProxyGuard
{
    internal static class LayoutTests
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            var guard = new Guard(new FakeClient(), delegate {}, true);
            var state = new NetworkState();
            state.AddFlags(3);
            foreach (int percent in new int[] { 100, 125, 150, 175, 200, 250 })
            using (var form = new Dashboard(guard, delegate {}, delegate {}, percent / 100f))
            {
                form.ShowStartupStatus(true, false);
                form.Display(state, "OneDrive 已关闭，等待代理解除", false);
                GC.KeepAlive(form.Handle);
                foreach (Control child in form.Controls) GC.KeepAlive(child.Handle);
                form.PerformLayout();
                using (var frame = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(frame, new Rectangle(Point.Empty, frame.Size));
                    if (args.Length > 0) frame.Save(Path.Combine(args[0], percent + ".png"));
                }
                foreach (Control item in form.Controls)
                {
                    if (!form.ClientRectangle.Contains(item.Bounds))
                        throw new Exception(item.Text + " outside form");
                    if (item is Button && TextRenderer.MeasureText(item.Text, item.Font).Width > item.Width)
                        throw new Exception(item.Text + " too narrow");
                    foreach (Control other in form.Controls)
                        if (item != other && item.Bounds.IntersectsWith(other.Bounds))
                            throw new Exception(item.Text + " overlaps " + other.Text);
                }
                int height = form.Height;
                form.Display(state, new string('长', 90), true);
                if (form.Height <= height) throw new Exception("Long warning did not wrap");
                form.Close();
                if (!form.IsDisposed) throw new Exception("Window resources not released");
                Console.WriteLine("PASS Layout {0}%", percent);
            }
        }
    }
}
