using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Swift Photo Viewer")]
[assembly: AssemblyProduct("Swift Photo Viewer")]
[assembly: AssemblyDescription("Fast photo viewer for Windows 10 and 11")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.6.2", FrameworkDisplayName = ".NET Framework 4.6.2")]
[assembly: ComVisible(false)]

namespace SwiftPhoto
{
    internal static class Program
    {
        public static readonly long StartTicks = System.Diagnostics.Stopwatch.GetTimestamp();

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--decode-worker") return Decoder.RunWorkerProcess();
            return RunWindow(args);
        }

        // Kept separate so decoder processes never load the windowing libraries.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int RunWindow(string[] args)
        {
            bool edit = args.Length > 0 && args[0] == "--edit";
            if (edit) { string[] rest = new string[args.Length - 1]; Array.Copy(args, 1, rest, 0, rest.Length); args = rest; }
            try
            {
                // Lets .NET compile startup code on spare cores, based on what the last run needed.
                Directory.CreateDirectory(Log.Folder);
                ProfileOptimization.SetProfileRoot(Log.Folder);
                ProfileOptimization.StartProfile(edit ? "editor.prof" : "startup.prof");
            }
            catch (Exception) { }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write("Recovered: " + e.Exception); };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e) { Log.Write("Fatal: " + e.ExceptionObject); };

            string path = null;
            foreach (string a in args)
            {
                if (string.IsNullOrEmpty(a)) continue;
                try { path = Path.GetFullPath(a.Trim('"')); break; }
                catch (Exception) { }
            }

            System.Windows.Forms.WindowsFormsSynchronizationContext.AutoInstall = false;
            SynchronizationContext.SetSynchronizationContext(new NoPumpContext());
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (edit || (path != null && Formats.IsEditorFile(path))) RunEditor(path); else RunViewer(path);
            return 0;
        }

        // Two separate methods, so opening a photo never loads any of the editor.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunViewer(string path) { using (DecodeService service = new DecodeService(Assembly.GetExecutingAssembly().Location)) Application.Run(new ViewerForm(service, path)); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunEditor(string path) { Application.Run(new Editing.EditorForm(path)); }
    }

    /// <summary>
    /// While a window thread waits for a lock or for other threads, .NET normally lets Windows deliver
    /// messages to it. A resize arriving in the middle of drawing would then free the surface that other
    /// cores are still writing to, and crash. With this in place, waiting simply waits.
    /// </summary>
    internal sealed class NoPumpContext : SynchronizationContext
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern int WaitForMultipleObjectsEx(int count, IntPtr[] handles, [MarshalAs(UnmanagedType.Bool)] bool waitAll, int timeout, [MarshalAs(UnmanagedType.Bool)] bool alertable);

        public NoPumpContext()
        {
            Marshal.PrelinkAll(typeof(NoPumpContext));
            SetWaitNotificationRequired();
        }

        // Not WaitHelper: despite its documentation, that still delivers messages on a window thread.
        [System.Runtime.ConstrainedExecution.PrePrepareMethod]
        public override int Wait(IntPtr[] handles, bool waitAll, int timeout) { return WaitForMultipleObjectsEx(handles.Length, handles, waitAll, timeout, false); }
        public override SynchronizationContext CreateCopy() { return this; }
    }

    internal static class Log
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwiftPhoto");
        static readonly object gate = new object();
        internal static bool Quiet;         // set by the test program
        internal static Action<string> Heard;
        static readonly string traceFile = Environment.GetEnvironmentVariable("SWIFTPHOTO_TRACE");

        public static void Write(string text)
        {
            Action<string> heard = Heard;
            if (heard != null) heard(text);
            if (Quiet) return;
            try
            {
                lock (gate)
                {
                    string file = Path.Combine(Folder, "log.txt");
                    Directory.CreateDirectory(Folder);
                    FileInfo fi = new FileInfo(file);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(file, DateTime.Now.ToString("s") + "  " + text + Environment.NewLine);
                }
            }
            catch (Exception) { }
        }

        /// <summary>Timing log for testing. Does nothing unless SWIFTPHOTO_TRACE names a file.</summary>
        public static void Trace(string text)
        {
            if (traceFile == null) return;
            try
            {
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - Program.StartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                lock (gate) File.AppendAllText(traceFile, ms.ToString("0.0", CultureInfo.InvariantCulture) + "\t" + text + Environment.NewLine);
            }
            catch (Exception) { }
        }
    }

    /// <summary>Small key=value file in the user's profile. A missing or damaged file just means defaults.</summary>
    internal sealed class Settings
    {
        readonly Dictionary<string, string> values = new Dictionary<string, string>();
        static string FilePath { get { return Path.Combine(Log.Folder, "settings.ini"); } }

        public static Settings Load()
        {
            Settings s = new Settings();
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) s.values[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch (Exception e) { Log.Write("Settings not read: " + e.Message); }
            return s;
        }

        public int Get(string key, int fallback)
        {
            string v;
            int n;
            return values.TryGetValue(key, out v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : fallback;
        }

        public void Set(string key, int value) { values[key] = value.ToString(CultureInfo.InvariantCulture); }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Log.Folder);
                List<string> lines = new List<string>();
                foreach (KeyValuePair<string, string> kv in values) lines.Add(kv.Key + "=" + kv.Value);
                string temp = FilePath + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
                try
                {
                    File.WriteAllLines(temp, lines.ToArray());
                    if (File.Exists(FilePath)) File.Replace(temp, FilePath, null); else File.Move(temp, FilePath);
                }
                finally { File.Delete(temp); }      // still there only if another window saved at the same moment
            }
            catch (Exception e) { Log.Write("Settings not saved: " + e.Message); }
        }
    }

}

namespace SwiftPhoto
{
    /// <summary>Milliseconds that only ever go up (TickCount wraps after 25 days of uptime).</summary>
    internal static class Clock
    {
        public static long Ms { get { return System.Diagnostics.Stopwatch.GetTimestamp() / (System.Diagnostics.Stopwatch.Frequency / 1000); } }
    }
}
