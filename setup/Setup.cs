using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using SwiftPhoto;

#if !SCALING_TEST    // that test compiles this file together with the viewer, which has its own
[assembly: AssemblyTitle("Swift Photo Viewer Setup")]
[assembly: AssemblyProduct("Swift Photo Viewer")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.6.2", FrameworkDisplayName = ".NET Framework 4.6.2")]
#endif

namespace SwiftPhotoSetup
{
    /// <summary>
    /// Installs for the current user only, so no administrator password is needed.
    /// Switches:  /S  silent    /D=folder  install folder    /desktop  desktop shortcut    /uninstall
    /// </summary>
    internal static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool silent = false, uninstall = false, desktop = false;
            string dir = null, from = null;
            foreach (string a in args)
            {
                if (Is(a, "/S")) silent = true;
                else if (Is(a, "/uninstall")) uninstall = true;
                else if (Is(a, "/desktop")) desktop = true;
                else if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) dir = a.Substring(3).Trim('"');
                else if (a.StartsWith("/from=", StringComparison.OrdinalIgnoreCase)) from = a.Substring(6).Trim('"');
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                if (Environment.OSVersion.Version.Major < 10) throw new Exception("Swift Photo Viewer needs Windows 10 or 11.");
                if (uninstall) return RunUninstall(silent, from);
                if (silent)
                {
                    string place = dir ?? Installer.InstalledFolder() ?? Installer.DefaultFolder;
                    Version have = Installer.VersionIn(place);
                    if (have != null && have > Installer.Mine) return 1638;      // Windows' code for "another version is already installed"
                    Installer.Install(place, desktop);
                    return 0;
                }
                Application.Run(new SetupForm(dir ?? Installer.InstalledFolder() ?? Installer.DefaultFolder));
                return 0;
            }
            catch (Exception e)
            {
                if (!silent) MessageBox.Show(e.Message, "Swift Photo Viewer Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        static bool Is(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        static int RunUninstall(bool silent, string from)
        {
            if (from == null)
            {
                // A program cannot delete its own file, so carry on from a copy in the temp folder.
                string me = Assembly.GetExecutingAssembly().Location;
                string copy = Path.Combine(Path.GetTempPath(), "SwiftPhoto-uninstall.exe");
                try { File.Copy(me, copy, true); }
                catch (IOException) { copy = Path.Combine(Path.GetTempPath(), "SwiftPhoto-uninstall-" + Guid.NewGuid().ToString("N") + ".exe"); File.Copy(me, copy, true); }
                ProcessStartInfo si = new ProcessStartInfo(copy, "/uninstall " + (silent ? "/S " : "") + "\"/from=" + Path.GetDirectoryName(me) + "\"");
                si.UseShellExecute = false;
                si.WorkingDirectory = Path.GetTempPath();
                using (Process.Start(si)) { }
                return 0;
            }
            if (!silent && MessageBox.Show("Remove Swift Photo Viewer from this PC?\n\nYour photos are not touched.", "Swift Photo Viewer",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 2;
            Installer.Uninstall(from);
            if (!silent) MessageBox.Show("Swift Photo Viewer has been removed.", "Swift Photo Viewer", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
    }

    internal static class Installer
    {
        public const string AppName = "Swift Photo Viewer", ExeName = "SwiftPhoto.exe", UninstallName = "uninstall.exe", ProgId = "SwiftPhoto.AssocFile";
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SwiftPhoto";
        const string AppPathKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + ExeName;
        const string ApplicationsKey = @"Software\Classes\Applications\" + ExeName;

        public static string DefaultFolder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\SwiftPhoto"); } }
        static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName + ".lnk"); } }
        static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); } }

        public static string InstalledFolder()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                string s = k == null ? null : k.GetValue("InstallLocation") as string;
                return string.IsNullOrEmpty(s) ? null : s;
            }
        }

        public static Version Mine { get { Version v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, v.Build); } }

        /// <summary>The version of the program in a folder, or null if it is not there.</summary>
        public static Version VersionIn(string folder)
        {
            try { FileVersionInfo i = FileVersionInfo.GetVersionInfo(Path.Combine(Path.GetFullPath(folder), ExeName)); return new Version(i.FileMajorPart, i.FileMinorPart, i.FileBuildPart); }
            catch (FileNotFoundException) { return null; }
        }

        public static string Install(string folder, bool desktop)
        {
            folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);
            foreach (string old in Directory.GetFiles(folder, "*.old")) TryDelete(old);

            string exe = Path.Combine(folder, ExeName), remover = Path.Combine(folder, UninstallName), me = Assembly.GetExecutingAssembly().Location;
            byte[] app;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(ExeName))
            {
                if (s == null) throw new Exception("This setup file is damaged. Please copy it again.");
                app = new byte[s.Length];
                int at = 0, n;
                while (at < app.Length && (n = s.Read(app, at, app.Length - at)) > 0) at += n;
            }
            Replace(exe, app);
            if (!string.Equals(Path.GetFullPath(me), remover, StringComparison.OrdinalIgnoreCase)) Replace(remover, File.ReadAllBytes(me));

            Register(folder, exe, remover, (app.Length + new FileInfo(remover).Length) / 1024);
            CreateLink(StartMenuLink, exe);
            if (desktop) CreateLink(DesktopLink, exe);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
            return exe;
        }

        /// <summary>Writes the new file fully before swapping it in. A copy that is running is moved aside, not broken.</summary>
        static void Replace(string path, byte[] data)
        {
            string fresh = path + ".new";
            File.WriteAllBytes(fresh, data);
            if (File.Exists(path))
            {
                string old = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".old";
                File.Move(path, old);
                try { File.Move(fresh, path); }
                catch { File.Move(old, path); throw; }
                TryDelete(old);
            }
            else File.Move(fresh, path);
        }

        static void Register(string folder, string exe, string remover, long kb)
        {
            string open = "\"" + exe + "\" \"%1\"", icon = "\"" + exe + "\",0";
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", AppName);
                k.SetValue("DisplayVersion", Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
                k.SetValue("Publisher", AppName);
                k.SetValue("DisplayIcon", exe);
                k.SetValue("InstallLocation", folder);
                k.SetValue("UninstallString", "\"" + remover + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + remover + "\" /uninstall /S");
                k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            Set(AppPathKey, null, exe);
            Set(ApplicationsKey, "FriendlyAppName", AppName);
            Set(ApplicationsKey + @"\shell\open\command", null, open);
            Set(ApplicationsKey + @"\DefaultIcon", null, icon);
            Set(@"Software\SwiftPhoto\Capabilities", "ApplicationName", AppName);
            Set(@"Software\SwiftPhoto\Capabilities", "ApplicationDescription", "A fast photo viewer and editor");
            Set(@"Software\SwiftPhoto\Capabilities", "ApplicationIcon", icon);
            foreach (string ext in Formats.Everything)
            {
                string id = ProgId + ext;
                Set(@"Software\Classes\" + id, null, ext == ".sphoto" ? "Swift Photo project" : ext.Substring(1).ToUpperInvariant() + " photo");
                Set(@"Software\Classes\" + id + @"\DefaultIcon", null, icon);
                Set(@"Software\Classes\" + id + @"\shell\open\command", null, open);
                Set(@"Software\Classes\" + ext + @"\OpenWithProgids", id, "");
                Set(@"Software\SwiftPhoto\Capabilities\FileAssociations", ext, id);
                Set(ApplicationsKey + @"\SupportedTypes", ext, "");
            }
            Set(@"Software\RegisteredApplications", AppName, @"Software\SwiftPhoto\Capabilities");
        }

        static void Set(string key, string name, string value)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue(name, value);
        }

        public static void Uninstall(string folder)
        {
            folder = Path.GetFullPath(folder);
            string exe = Path.Combine(folder, ExeName);
            if (!File.Exists(exe) && InstalledFolder() == null) throw new Exception("Swift Photo Viewer is not installed here.");
            CloseRunning(exe);

            foreach (string link in new string[] { StartMenuLink, DesktopLink }) if (LinkTarget(link, exe)) TryDelete(link);
            foreach (string ext in Formats.Everything)
            {
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ProgId + ext, false);
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids", true))
                    if (k != null) k.DeleteValue(ProgId + ext, false);
            }
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true)) if (k != null) k.DeleteValue(AppName, false);
            foreach (string key in new string[] { ApplicationsKey, AppPathKey, @"Software\SwiftPhoto", UninstallKey }) Registry.CurrentUser.DeleteSubKeyTree(key, false);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

            // Only files this program created are removed, and a folder only once it is empty.
            List<string> mine = new List<string> { exe, Path.Combine(folder, UninstallName), exe + ".new", Path.Combine(folder, UninstallName + ".new") };
            if (Directory.Exists(folder)) { mine.AddRange(Directory.GetFiles(folder, ExeName + ".*.old")); mine.AddRange(Directory.GetFiles(folder, UninstallName + ".*.old")); }
            string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwiftPhoto");
            foreach (string f in new string[] { "settings.ini", "log.txt", "startup.prof", "editor.prof" }) mine.Add(Path.Combine(data, f));
            if (Directory.Exists(data)) mine.AddRange(Directory.GetFiles(data, "settings.ini.*.tmp"));
            foreach (string f in mine) for (int i = 0; i < 25 && !TryDelete(f); i++) Thread.Sleep(200);
            foreach (string d in new string[] { folder, Path.Combine(data, "recovery"), data })      // unsaved edits in "recovery" stay
                try { if (Directory.Exists(d) && Directory.GetFileSystemEntries(d).Length == 0) Directory.Delete(d); } catch (IOException) { }
            if (File.Exists(exe)) throw new Exception("Some files are still in use. Close Swift Photo Viewer and try again.");
        }

        static void CloseRunning(string exe)
        {
            foreach (Process p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName)))
                using (p)
                    try
                    {
                        if (!string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase)) continue;
                        if (p.MainWindowHandle != IntPtr.Zero && p.CloseMainWindow() && p.WaitForExit(4000)) continue;
                        if (!p.HasExited) { p.Kill(); p.WaitForExit(2000); }
                    }
                    catch (Exception) { }       // already gone, or belongs to someone else
        }

        static bool TryDelete(string f)
        {
            try { if (File.Exists(f)) File.Delete(f); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        [DllImport("shell32.dll")]
        static extern void SHChangeNotify(int eventId, int flags, IntPtr a, IntPtr b);

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr data, uint flags);
            void _GetIDList(); void _SetIDList(); void _GetDescription();
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void _GetWorkingDirectory(); void _SetWorkingDirectory(); void _GetArguments(); void _SetArguments();
            void _GetHotkey(); void _SetHotkey(); void _GetShowCmd(); void _SetShowCmd(); void _GetIconLocation();
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void _SetRelativePath(); void _Resolve();
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        static object NewLink() { return Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))); }

        static void CreateLink(string link, string exe)
        {
            object o = NewLink();
            try
            {
                IShellLinkW l = (IShellLinkW)o;
                l.SetPath(exe);
                l.SetDescription("View photos");
                l.SetIconLocation(exe, 0);
                Directory.CreateDirectory(Path.GetDirectoryName(link));
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Save(link, true);
            }
            finally { Marshal.ReleaseComObject(o); }
        }

        static bool LinkTarget(string link, string exe)
        {
            if (!File.Exists(link)) return false;
            object o = NewLink();
            try
            {
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)o).Load(link, 0);
                StringBuilder s = new StringBuilder(1024);
                ((IShellLinkW)o).GetPath(s, s.Capacity, IntPtr.Zero, 0);
                return string.Equals(s.ToString(), exe, StringComparison.OrdinalIgnoreCase);
            }
            catch (COMException) { return false; }
            finally { Marshal.ReleaseComObject(o); }
        }
    }

    internal sealed class SetupForm : Form
    {
        readonly Button install = new Button(), close = new Button();
        readonly CheckBox desktop = new CheckBox(), makeDefault = new CheckBox();
        readonly Label title = new Label(), text = new Label();
        readonly PictureBox pic = new PictureBox();
        readonly string folder;
        readonly bool update;
        readonly float scale;
        string exe;

        public SetupForm(string dir) : this(dir, ScreenScale(), Installer.VersionIn(dir)) { }

        /// <param name="displayScale">1 at 100% display scaling, 1.5 at 150% and so on</param>
        /// <param name="have">the version already installed, or null</param>
        internal SetupForm(string dir, float displayScale, Version have)
        {
            folder = dir;
            scale = displayScale;
            Version mine = Installer.Mine;
            bool again = have != null && have == mine, newer = have != null && have > mine;
            update = have != null && have < mine;
            AutoScaleMode = AutoScaleMode.None;         // Arrange does the scaling
            Font = new Font("Segoe UI", S(13), GraphicsUnit.Pixel);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            Text = "Swift Photo Viewer Setup";
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            using (Stream s = typeof(SetupForm).Assembly.GetManifestResourceStream("app.ico"))
                if (s != null) { Icon = new Icon(s); using (Icon big = new Icon(Icon, S(64), S(64))) pic.Image = big.ToBitmap(); }
            title.Font = new Font("Segoe UI Semibold", S(20), GraphicsUnit.Pixel);
            title.Text = "Swift Photo Viewer";
            text.ForeColor = Color.FromArgb(90, 90, 90);
            text.Text = newer ? "You already have a newer version, " + have + ", so there is nothing to update."
                : again ? "Version " + mine + " is already installed. You can install it again to repair it."
                : update ? (have.Major == 0 ? "A version is already installed." : "You have version " + have + ".") + " This updates it to " + mine + "."
                : "A fast photo viewer and editor for Windows 10 and 11.\nInstalls for you only. No administrator needed.";
            desktop.Text = "Add a shortcut to the &desktop";
            makeDefault.Text = "Make it my de&fault photo app (opens Settings)";
            install.Text = update ? "&Update" : again ? "&Reinstall" : "&Install";
            install.Click += delegate { Go(); };
            close.Text = newer ? "Close" : "Cancel";
            close.Click += delegate { Close(); };
            foreach (Button b in new Button[] { install, close }) b.FlatStyle = FlatStyle.System;
            AcceptButton = newer ? close : install; CancelButton = close;
            Controls.AddRange(new Control[] { pic, title, text, desktop, makeDefault, install, close });
            if (newer) desktop.Visible = makeDefault.Visible = install.Visible = false;
            Arrange();
        }

        string DoneText
        {
            get
            {
                return update ? "Updated to version " + Installer.Mine + ". If Swift Photo Viewer is open, close it and open it again to see what is new."
                    : "Find it in the Start menu, or right-click a photo and choose Open with.";
            }
        }

        static float ScreenScale() { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) return Math.Max(1, g.DpiX / 96f); }

        int S(double v) { return (int)Math.Round(v * scale); }

        /// <summary>Sizes everything from the text it holds, so nothing is cut off at any display scaling.</summary>
        void Arrange()
        {
            int pad = S(24), x = pad + S(64) + S(18), width = S(460);
            foreach (Control c in new Control[] { title, desktop, makeDefault }) width = Math.Max(width, x + c.GetPreferredSize(Size.Empty).Width + pad);
            int room = width - x - pad, y = pad;
            pic.SetBounds(pad, pad, S(64), S(64));
            foreach (Label l in new Label[] { title, text })
            {
                Size need = l.GetPreferredSize(new Size(room, 0));
                l.SetBounds(x, y, room, need.Height);
                y += need.Height + S(l == title ? 2 : 14);
            }
            foreach (CheckBox c in new CheckBox[] { desktop, makeDefault })
            {
                Size need = c.GetPreferredSize(Size.Empty);
                c.SetBounds(x, y, need.Width, need.Height + S(2));
                y += need.Height + S(8);
            }
            y = Math.Max(y, pad + S(64)) + S(26);
            int right = width - pad;
            foreach (Button b in new Button[] { close, install })
            {
                Size need = TextRenderer.MeasureText(b.Text, b.Font);
                int w = Math.Max(S(96), need.Width + S(28)), h = Math.Max(S(34), need.Height + S(12));
                b.SetBounds(right - w, y, w, h);
                right -= w + S(10);
            }
            ClientSize = new Size(width, install.Bottom + S(22));
        }

        void Go()
        {
            if (exe != null) { Launch(exe, ""); Close(); return; }
            install.Enabled = close.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                exe = Installer.Install(folder, desktop.Checked);
                title.Text = "All done";
                text.Text = DoneText;
                if (makeDefault.Checked)
                    Launch(Environment.OSVersion.Version.Build >= 22000 ? "ms-settings:defaultapps?registeredAppUser=Swift%20Photo%20Viewer" : "ms-settings:defaultapps", "");
                desktop.Visible = makeDefault.Visible = false;
                install.Text = "&Open it";
                close.Text = "Close";
                Arrange();
            }
            catch (Exception e)
            {
                MessageBox.Show(this, "It could not be installed.\n\n" + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            Cursor = Cursors.Default;
            install.Enabled = close.Enabled = true;
        }

        static void Launch(string what, string args)
        {
            try { using (Process.Start(new ProcessStartInfo(what, args) { UseShellExecute = true })) { } } catch (Exception) { }
        }
    }
}
