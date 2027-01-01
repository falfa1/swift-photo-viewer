using System;
using System.Collections.Generic;
using System.IO;

namespace SwiftPhoto.Editing
{
    /// <summary>Keeps a copy of unsaved work, so a power cut or crash costs a minute of work at most.</summary>
    internal sealed class Recovery : IDisposable
    {
        internal static string Folder = Path.Combine(Log.Folder, "recovery");
        readonly string stem = Path.Combine(Folder, Guid.NewGuid().ToString("N"));
        readonly object gate = new object();
        FileStream hold;
        bool closed;

        /// <summary>Called on a background thread.</summary>
        public void Save(DocState s, string about)
        {
            lock (gate)
            {
                if (closed) return;
                Directory.CreateDirectory(Folder);
                // Held open while this window lives, so other windows know this copy isn't left over.
                if (hold == null) hold = new FileStream(stem + ".lock", FileMode.Create, FileAccess.Write, FileShare.None, 8, FileOptions.DeleteOnClose);
                File.WriteAllText(stem + ".txt", about ?? "");
                Files.Save(s, stem + Files.ProjectExt, 0, null);
            }
        }

        /// <summary>The work was saved or given up on purpose.</summary>
        public void Clear() { lock (gate) Remove(stem); }

        public void Dispose() { lock (gate) { closed = true; if (hold != null) { hold.Dispose(); hold = null; } } }

        public static void Remove(string stem) { if (!Directory.Exists(Folder)) return; foreach (string e in new string[] { Files.ProjectExt, ".txt" }) try { File.Delete(stem + e); } catch (Exception x) { Log.Write("Recovery: " + x.Message); } }

        /// <summary>Copies left behind by a window that did not close normally, newest first.</summary>
        public static List<string> Left()
        {
            List<string> o = new List<string>();
            try
            {
                if (!Directory.Exists(Folder)) return o;
                foreach (string f in Directory.GetFiles(Folder, "*" + Files.ProjectExt))
                {
                    string s = f.Substring(0, f.Length - Files.ProjectExt.Length);
                    if (File.Exists(s + ".lock")) try { File.Delete(s + ".lock"); } catch (Exception) { continue; }        // in use by another window
                    o.Add(s);
                }
                o.Sort(delegate(string a, string b) { return File.GetLastWriteTimeUtc(b + Files.ProjectExt).CompareTo(File.GetLastWriteTimeUtc(a + Files.ProjectExt)); });
            }
            catch (Exception e) { Log.Write("Recovery: " + e.Message); }
            return o;
        }
        public static string About(string stem) { try { return File.ReadAllText(stem + ".txt").Trim(); } catch (Exception) { return ""; } }
    }
}
