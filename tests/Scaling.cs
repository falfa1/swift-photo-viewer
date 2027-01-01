using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace SwiftPhoto
{
    /// <summary>
    /// Shows the setup window and the viewer at 100% to 300% display scaling, off screen, and checks that
    /// no text is cut off. Usage: Scaling.exe (viewer exe) (photo) (output folder)
    /// </summary>
    internal static class Scaling
    {
        static int failures;

        [STAThread]
        static int Main(string[] args)
        {
            Log.Quiet = true;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            foreach (int percent in new int[] { 100, 125, 150, 175, 200, 250, 300 })
            {
                Setup(percent, false, null, "", args[2]);
                Setup(percent, true, null, "-done", args[2]);
                Setup(percent, false, new Version(1, 0, 1), "-update", args[2]);
                Setup(percent, true, new Version(1, 0, 1), "-updated", args[2]);
                Setup(percent, false, SwiftPhotoSetup.Installer.Mine, "-again", args[2]);
                Setup(percent, false, new Version(10, 20, 30), "-newer", args[2]);
                if (percent <= 250) Viewer(percent, args[0], args[1], args[2]);
            }
            Console.WriteLine(failures == 0 ? "SCALING: ALL PASSED" : failures + " FAILED");
            return failures == 0 ? 0 : 1;
        }

        static void Check(bool ok, string what) { if (!ok) { failures++; Console.WriteLine("  FAIL " + what); } }

        static void Setup(int percent, bool done, Version have, string tag, string folder)
        {
            using (SwiftPhotoSetup.SetupForm f = new SwiftPhotoSetup.SetupForm(@"C:\none", percent / 100f, have))
            {
                if (done)
                {
                    // The same wording and steps as after a real install.
                    Get<Label>(f, "title").Text = "All done";
                    Get<Label>(f, "text").Text = (string)f.GetType().GetProperty("DoneText", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(f, null);
                    Get<CheckBox>(f, "desktop").Visible = Get<CheckBox>(f, "makeDefault").Visible = false;
                    Get<Button>(f, "install").Text = "&Open it";
                    typeof(SwiftPhotoSetup.SetupForm).GetMethod("Arrange", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(f, null);
                }
                f.StartPosition = FormStartPosition.Manual;
                f.Location = new Point(-6000, 0);
                f.Show();
                Application.DoEvents();
                string name = "setup " + percent + "%" + tag;
                List<Control> seen = new List<Control>();
                foreach (Control c in f.Controls)
                {
                    if (!c.Visible) continue;
                    Check(f.ClientRectangle.Contains(c.Bounds), name + ": inside the window: " + c.Text);
                    foreach (Control o in seen) Check(!o.Bounds.IntersectsWith(c.Bounds), name + ": overlap: " + o.Text + " / " + c.Text);
                    seen.Add(c);
                    if (c.Text.Length == 0) continue;
                    Size need = c is Label ? c.GetPreferredSize(new Size(c.Width, 0)) : c is CheckBox ? c.GetPreferredSize(Size.Empty) : TextRenderer.MeasureText(c.Text, c.Font);
                    Check(need.Width <= c.Width && need.Height <= c.Height, name + ": cut off: " + c.Text + " needs " + need + " has " + c.Size);
                }
                Save(f, folder + "\\setup-" + percent + tag + ".png");
            }
        }

        static T Get<T>(object o, string field) where T : class
        {
            return (T)o.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(o);
        }

        static void Viewer(int percent, string exe, string photo, string folder)
        {
            using (DecodeService s = new DecodeService(exe))
            using (ViewerForm f = new ViewerForm(s, photo))        // disposed, not closed, so no settings are saved
            {
                f.WindowState = FormWindowState.Normal;
                f.Bounds = new Rectangle(-6000, 0, 900 * percent / 100, 620 * percent / 100);
                f.Show();
                BindingFlags any = BindingFlags.NonPublic | BindingFlags.Instance;
                typeof(ViewerForm).GetMethod("UpdateDpi", any).Invoke(f, new object[] { 96 * percent / 100 });
                typeof(ViewerForm).GetField("infoVisible", any).SetValue(f, true);
                DateTime end = DateTime.Now.AddMilliseconds(900);
                while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(10); }
                typeof(ViewerForm).GetMethod("UpdateWanted", any).Invoke(f, null);
                end = DateTime.Now.AddMilliseconds(500);
                while (DateTime.Now < end) { Application.DoEvents(); Thread.Sleep(10); }
                Save(f, folder + "\\viewer-" + percent + ".png");
            }
        }

        static void Save(Form f, string file)
        {
            using (Bitmap b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size)); b.Save(file); }
        }
    }
}
