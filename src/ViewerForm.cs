using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SwiftPhoto
{
    internal sealed unsafe partial class ViewerForm : Form
    {
        const int WM_RESULTS = 0x8001, WM_LIST = 0x8002;
        const uint CanvasColor = 0xFF161616;

        readonly DecodeService service;
        readonly Settings settings = Settings.Load();
        readonly Renderer renderer = new Renderer();
        readonly BackBuffer back = new BackBuffer();
        readonly System.Windows.Forms.Timer housekeeping = new System.Windows.Forms.Timer();  // runs only while something is pending
        readonly System.Windows.Forms.Timer animTimer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer slideTimer = new System.Windows.Forms.Timer();
        IntPtr hwnd;

        // ---- folder ----
        List<string> files = new List<string>();
        int index = -1;
        int direction = 1;
        string folder;
        DateTime folderStamp;
        int listGeneration;
        sealed class ListResult { public int Generation; public string Folder; public List<string> Files; public DateTime Stamp; public bool SelectFirst; }
        ListResult pendingList;
        bool sortByDate;

        // ---- current photo ----
        string current;                 // the photo the user asked for
        string shownPath;               // the photo on screen (or whose error is on screen)
        PixelImage preview, full, anim; // preview is owned by the cache, the other two by this window
        bool fullFailed, animFailed;
        int animFrame;
        string error, errorCodec;
        long loadingSince;
        string[] info;
        string infoPath;
        bool copyWhenFull;

        // ---- caches ----
        sealed class CacheEntry { public string Path; public PixelImage Image; }
        readonly LinkedList<CacheEntry> lru = new LinkedList<CacheEntry>();
        readonly Dictionary<string, LinkedListNode<CacheEntry>> cache = new Dictionary<string, LinkedListNode<CacheEntry>>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> failed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Bitmap> thumbs = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> thumbOrder = new Queue<string>();
        readonly HashSet<string> thumbFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long cacheBytes;
        readonly long cacheBudget = IntPtr.Size == 4 ? 96L << 20 : Math.Max(128L << 20, Math.Min(512L << 20, Native.TotalPhysicalMemory() / 16));

        // ---- view ----
        int rotation;                   // quarter turns clockwise, on top of the photo's own rotation
        bool flip;
        bool fit = true;
        double zoom = 1, zoomTarget = 1;
        double offX, offY;              // top-left corner of the photo in window coordinates
        double anchorX, anchorY, anchorU, anchorV;
        bool zooming, interacting;
        long lastFrame, interactedAt;
        double bestCostMs;              // how long the last top-quality frame took

        bool slideshow;
        string toast;
        long toastUntil;

        public ViewerForm(DecodeService svc, string path)
        {
            service = svc;
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            Text = "Swift Photo Viewer";
            BackColor = Color.FromArgb(0x16, 0x16, 0x16);
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            AllowDrop = true;
            try
            {
                using (Stream s = typeof(ViewerForm).Assembly.GetManifestResourceStream("app.ico"))
                    if (s != null) Icon = new Icon(s);
            }
            catch (Exception) { }

            sortByDate = settings.Get("SortByDate", 0) == 1;
            stripVisible = settings.Get("Filmstrip", 1) == 1;
            slideSeconds = Math.Max(1, Math.Min(60, settings.Get("SlideSeconds", 4)));
            housekeeping.Interval = 60;
            housekeeping.Tick += delegate { Housekeeping(); };
            animTimer.Tick += delegate { NextAnimFrame(); };
            slideTimer.Tick += delegate { slideTimer.Stop(); if (slideshow) Step(1, true); };

            RestoreWindow();
            service.ResultReady = delegate { IntPtr h = hwnd; if (h != IntPtr.Zero) Native.PostMessageW(h, WM_RESULTS, IntPtr.Zero, IntPtr.Zero); };
            if (path != null) Open(path);       // decoding starts before the window exists
        }

        // ---- window ------------------------------------------------------------------------

        void RestoreWindow()
        {
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Rectangle r = new Rectangle(settings.Get("X", int.MinValue), settings.Get("Y", 0), settings.Get("W", 0), settings.Get("H", 0));
            bool visible = false;
            if (r.Width >= 300 && r.Height >= 200 && r.X != int.MinValue)
                foreach (Screen s in Screen.AllScreens)
                {
                    Rectangle o = Rectangle.Intersect(s.WorkingArea, r);
                    if (o.Width > 120 && o.Height > 80) visible = true;
                }
            if (!visible)
            {
                int w = (int)(work.Width * 0.72), h = (int)(work.Height * 0.8);
                r = new Rectangle(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h);
            }
            Bounds = r;
            if (settings.Get("Max", 0) == 1) WindowState = FormWindowState.Maximized;
        }

        void SaveWindow()
        {
            if (fullscreen) SetFullscreen(false);
            Rectangle r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            settings.Set("X", r.X); settings.Set("Y", r.Y); settings.Set("W", r.Width); settings.Set("H", r.Height);
            settings.Set("Max", WindowState == FormWindowState.Maximized ? 1 : 0);
            settings.Set("SortByDate", sortByDate ? 1 : 0);
            settings.Set("Filmstrip", stripVisible ? 1 : 0);
            settings.Set("SlideSeconds", slideSeconds);
            settings.Save();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            hwnd = Handle;
            Native.UseDarkTitleBar(hwnd);
            UpdateDpi(Native.GetDpi(hwnd));
            // Results may have arrived before there was a window to notify.
            Native.PostMessageW(hwnd, WM_RESULTS, IntPtr.Zero, IntPtr.Zero);
            Native.PostMessageW(hwnd, WM_LIST, IntPtr.Zero, IntPtr.Zero);
        }

        protected override void OnHandleDestroyed(EventArgs e) { hwnd = IntPtr.Zero; base.OnHandleDestroyed(e); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (e.Cancel) return;
            SaveWindow();
            hwnd = IntPtr.Zero;
            service.Dispose();
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case WM_RESULTS: DrainResults(); return;
                case WM_LIST: ApplyList(); return;
                case 0x0014: m.Result = (IntPtr)1; return;                  // WM_ERASEBKGND: we paint everything
                case 0x02E0:                                                // WM_DPICHANGED: moved to another monitor
                    UpdateDpi((int)((long)m.WParam & 0xFFFF));
                    Native.RECT r = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                    if (!fullscreen) Native.SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x14);
                    return;
                case 0x0319:                                                // WM_APPCOMMAND: back/forward keys
                    int cmd = (int)(((long)m.LParam >> 16) & 0xFFF);
                    if (cmd == 1) { Step(-1, false); m.Result = (IntPtr)1; return; }
                    if (cmd == 2) { Step(1, false); m.Result = (IntPtr)1; return; }
                    break;
            }
            base.WndProc(ref m);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            CheckFolderChanged();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) return;
            LayoutChanged();
        }

        void LayoutChanged()
        {
            if (hwnd == IntPtr.Zero) return;
            if (fit) { zooming = false; zoom = zoomTarget = FitZoom(); }
            ClampOffset();
            CenterStrip(false);
            if (shownPath != null) UpdateWanted();
            Invalidate();
        }

        Size MonitorSize()
        {
            Size s = (hwnd != IntPtr.Zero ? Screen.FromHandle(hwnd) : Screen.FromRectangle(Bounds)).Bounds.Size;
            return new Size(Math.Max(640, s.Width), Math.Max(480, s.Height));
        }

        // ---- opening and folder list ----------------------------------------------------------

        void Open(string path)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    LoadFolder(path, true);
                    return;
                }
                string dir = Path.GetDirectoryName(path);
                files = new List<string>();
                files.Add(path);
                index = 0;
                direction = 1;
                failed.Remove(path);
                Show(path);
                if (!string.IsNullOrEmpty(dir)) LoadFolder(dir, false);
            }
            catch (Exception e)
            {
                Log.Write("Open failed: " + e.Message);
                Toast("That location can't be opened");
            }
        }

        void LoadFolder(string dir, bool selectFirst)
        {
            folder = dir;
            int gen = ++listGeneration;
            bool byDate = sortByDate;
            ThreadPool.QueueUserWorkItem(delegate
            {
                ListResult r = new ListResult();
                r.Generation = gen; r.Folder = dir; r.SelectFirst = selectFirst;
                try
                {
                    r.Stamp = Directory.GetLastWriteTimeUtc(dir);
                    List<string> found = new List<string>();
                    List<DateTime> dates = new List<DateTime>();
                    foreach (FileInfo f in new DirectoryInfo(dir).EnumerateFiles())
                    {
                        if (!Formats.IsPhoto(f.Name) || (f.Attributes & FileAttributes.Hidden) != 0) continue;
                        found.Add(Path.Combine(dir, f.Name));
                        if (byDate) dates.Add(f.LastWriteTimeUtc);
                    }
                    string[] names = found.ToArray();
                    if (byDate)
                    {
                        DateTime[] keys = dates.ToArray();
                        Array.Sort(keys, names);
                        Array.Reverse(names);                       // newest first
                    }
                    else Array.Sort(names, Native.StrCmpLogicalW);  // same order as File Explorer: 2 before 10
                    r.Files = new List<string>(names);
                }
                catch (Exception e)
                {
                    Log.Write("Folder not listed: " + e.Message);
                    r.Files = null;
                }
                Interlocked.Exchange(ref pendingList, r);
                IntPtr h = hwnd;
                if (h != IntPtr.Zero) Native.PostMessageW(h, WM_LIST, IntPtr.Zero, IntPtr.Zero);
            });
        }

        void ApplyList()
        {
            ListResult r = Interlocked.Exchange(ref pendingList, null);
            if (r == null || r.Generation != listGeneration) return;
            if (r.Files == null)
            {
                if (r.SelectFirst) Toast("That folder can't be opened");
                return;
            }
            folderStamp = r.Stamp;
            if (r.SelectFirst)
            {
                if (r.Files.Count == 0) { Toast("No photos in that folder"); return; }
                files = r.Files;
                index = 0;
                Show(files[0]);
                CenterStrip(false);
                return;
            }

            int old = index;
            int i = current == null ? -1 : r.Files.FindIndex(delegate(string f) { return string.Equals(f, current, StringComparison.OrdinalIgnoreCase); });
            if (i < 0 && current != null)
            {
                // Keep the photo in the list if it has an unusual extension or is hidden, and also if it could
                // never be shown, so that the message about it stays up instead of some other photo.
                bool seen = preview != null && shownPath == current;
                if (!seen || File.Exists(current)) { i = Math.Max(0, Math.Min(old, r.Files.Count)); r.Files.Insert(i, current); }
                else if (r.Files.Count > 0) { files = r.Files; GoTo(Math.Min(Math.Max(0, old), r.Files.Count - 1)); CenterStrip(false); return; }
                else { files = r.Files; CloseFile(); return; }
            }
            files = r.Files;
            index = i;
            CenterStrip(false);
            UpdateWanted();
            Invalidate();
        }

        void CheckFolderChanged()
        {
            string photo = preview != null && shownPath == current ? current : null;
            if (photo != null)
            {
                long seen = preview.Stamp;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        if (!File.Exists(photo) || File.GetLastWriteTimeUtc(photo).Ticks == seen) return;
                        if (hwnd != IntPtr.Zero) BeginInvoke((Action)delegate { if (current == photo) Reload(); });
                    }
                    catch (Exception) { }
                });
            }
            string dir = folder;
            DateTime stamp = folderStamp;
            int gen = listGeneration;
            if (dir == null || stamp == default(DateTime)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) == stamp) return;
                    if (hwnd != IntPtr.Zero) BeginInvoke((Action)delegate { if (listGeneration == gen) LoadFolder(dir, false); });
                }
                catch (Exception) { }
            });
        }

        void CloseFile()
        {
            current = shownPath = null;
            index = -1;
            ReleaseShown();
            preview = null;
            error = null;
            slideshow = false;
            UpdateWanted();
            UpdateTitle();
            Invalidate();
        }

        // ---- moving between photos --------------------------------------------------------------

        void Step(int delta, bool wrap)
        {
            if (files.Count == 0) return;
            int i = index + delta;
            if (i < 0 || i >= files.Count)
            {
                if (!wrap) { Toast(delta > 0 ? "Last photo" : "First photo"); return; }
                i = i < 0 ? files.Count - 1 : 0;
            }
            direction = delta >= 0 ? 1 : -1;
            GoTo(i);
        }

        void GoTo(int i)
        {
            if (i < 0 || i >= files.Count) return;
            index = i;
            Show(files[i]);
            CenterStrip(true);
        }

        void Show(string path)
        {
            current = path;
            copyWhenFull = false;
            loadingSince = Clock.Ms;
            int code;
            LinkedListNode<CacheEntry> node;
            if (cache.TryGetValue(path, out node)) SetShown(path, node.Value.Image, 0);
            else if (failed.TryGetValue(path, out code)) SetShown(path, null, code);
            else
            {
                housekeeping.Start();
                UpdateWanted();
            }
            UpdateTitle();
            Invalidate();
        }

        void ReleaseShown()
        {
            if (full != null) { full.Dispose(); full = null; }
            if (anim != null) { anim.Dispose(); anim = null; }
            animTimer.Stop();
            animFrame = 0;
            fullFailed = animFailed = false;
        }

        void SetShown(string path, PixelImage img, int errorCode)
        {
            bool same = string.Equals(path, shownPath, StringComparison.OrdinalIgnoreCase) && preview != null && img != null;
            ReleaseShown();
            shownPath = path;
            preview = img;
            if (!same) { rotation = 0; flip = false; fit = true; }
            zooming = interacting = false;
            error = img == null ? Explain(errorCode, path, out errorCodec) : null;
            if (img != null)
            {
                Touch(path);
                if (fit) zoom = zoomTarget = FitZoom();
                ClampOffset();
                if (img.Damaged) Toast("This file is damaged. Showing the part that can be read.");
            }
            if (slideshow) { slideTimer.Stop(); slideTimer.Interval = slideSeconds * 1000; slideTimer.Start(); }
            if (!string.Equals(infoPath, path, StringComparison.OrdinalIgnoreCase)) { info = null; infoPath = null; }
            UpdateWanted();
            UpdateTitle();
            Invalidate();
            Log.Trace("shown " + Path.GetFileName(path) + (img == null ? " ERROR " + errorCode.ToString("X8") : " " + img.W + "x" + img.H));
        }

        internal static string Explain(int code, string path, out string codec)
        {
            codec = null;
            switch (code)
            {
                case Wic.E_FILE_NOT_FOUND: case Wic.E_PATH_NOT_FOUND: return "This photo has been moved or deleted.";
                case Wic.E_ACCESS_DENIED: return "You don't have permission to open this photo.";
                case Wic.E_SHARING: return "Another program is using this photo.";
                case Wic.E_OUTOFMEMORY: return "There isn't enough free memory to open this photo.";
                case Wic.E_EMPTY_FILE: return "This file is empty.";
                case Wic.E_TIMEOUT: return "This photo took too long to open.";
                case Wic.E_DECODER_DIED: return "This file is damaged and can't be opened.";
            }
            codec = Formats.StoreCodec(path);
            if (codec != null) return "This photo is damaged, or Windows needs an add-on to open it.";
            return "This file is damaged or isn't a photo.";
        }

        void Reload()
        {
            if (current == null) return;
            string path = current;
            failed.Clear();
            thumbFailed.Clear();
            Forget(path);
            shownPath = null;
            ReleaseShown();
            preview = null;
            Show(path);
            if (folder != null) LoadFolder(folder, false);
        }

        void Forget(string path)
        {
            LinkedListNode<CacheEntry> n;
            if (cache.TryGetValue(path, out n))
            {
                if (preview == n.Value.Image) preview = null;
                cacheBytes -= n.Value.Image.Bytes;
                n.Value.Image.Dispose();
                lru.Remove(n);
                cache.Remove(path);
            }
            Bitmap b;
            if (thumbs.TryGetValue(path, out b)) { b.Dispose(); thumbs.Remove(path); }
        }

        void UpdateTitle()
        {
            Text = current == null ? "Swift Photo Viewer" : Path.GetFileName(current) + " - Swift Photo Viewer";
        }

        // ---- decode requests and results -----------------------------------------------------------

        void UpdateWanted()
        {
            List<Job> want = new List<Job>();
            Size mon = MonitorSize();
            if (current != null)
            {
                bool loaded = string.Equals(shownPath, current, StringComparison.OrdinalIgnoreCase);
                if (!loaded) want.Add(new Job(JobKind.Preview, current, mon.Width, mon.Height, true));
                else
                {
                    if (preview != null && full == null && !fullFailed && !preview.IsFullSize && !preview.Animated && (NeedsFull() || copyWhenFull))
                        want.Add(new Job(JobKind.Full, current, 0, 0, true));
                    if (preview != null && preview.Animated && anim == null && !animFailed)
                        want.Add(new Job(JobKind.Anim, current, 0, 0, true));
                    if (infoVisible && infoPath == null && error == null)
                        want.Add(new Job(JobKind.Info, current, 0, 0, true));

                    // Neighbours, nearest first, as many as the cache can hold at once.
                    long each = (long)mon.Width * mon.Height * 4 * 4 / 3;
                    int ahead = (int)Math.Max(1, Math.Min(4, cacheBudget / each - 2));
                    int[] order = { direction, direction * 2, -direction, direction * 3 };
                    for (int i = 0; i < ahead; i++)
                    {
                        int k = index + order[i];
                        if (k < 0 || k >= files.Count || failed.ContainsKey(files[k])) continue;
                        if (cache.ContainsKey(files[k])) Touch(files[k]);
                        else want.Add(new Job(JobKind.Preview, files[k], mon.Width, mon.Height, false));
                    }
                }
                if (StripShown && loaded)
                {
                    int first, last;
                    VisibleThumbs(out first, out last);
                    int size = CellSize;
                    for (int i = first; i <= last; i++)
                        if (!thumbs.ContainsKey(files[i]) && !thumbFailed.Contains(files[i]))
                            want.Add(new Job(JobKind.Thumb, files[i], size, size, false));
                }
            }
            service.SetWanted(want);
        }

        bool NeedsFull()
        {
            return preview != null && Math.Max(zoom, zoomTarget) * preview.FullW > preview.W * 1.002;
        }

        void DrainResults()
        {
            JobResult r;
            bool any = false;
            while (service.TryGetResult(out r))
            {
                any = true;
                try { Accept(r); }
                catch (Exception e)
                {
                    Log.Write("Result dropped: " + e);
                    if (r.Image != null) r.Image.Dispose();
                }
            }
            if (any) UpdateWanted();
        }

        void Accept(JobResult r)
        {
            string path = r.Job.Path;
            int code = r.Reply.Error;
            bool isShown = string.Equals(path, shownPath, StringComparison.OrdinalIgnoreCase);
            if (code == Wic.E_CANCELLED) return;
            switch (r.Job.Kind)
            {
                case JobKind.Preview:
                    if (r.Image == null) failed[path] = code;
                    else if (cache.ContainsKey(path)) { r.Image.Dispose(); return; }
                    else AddToCache(path, r.Image);
                    if (string.Equals(path, current, StringComparison.OrdinalIgnoreCase) && !isShown) SetShown(path, r.Image, code);
                    break;
                case JobKind.Full:
                    if (!isShown || full != null || preview == null) { if (r.Image != null) r.Image.Dispose(); return; }
                    if (r.Image == null) { fullFailed = true; if (copyWhenFull) { copyWhenFull = false; Toast("Couldn't copy this photo"); } return; }
                    full = r.Image;
                    if (copyWhenFull) { copyWhenFull = false; CopyPhoto(); }
                    Log.Trace("full " + full.W + "x" + full.H);
                    Invalidate();
                    break;
                case JobKind.Anim:
                    if (!isShown || anim != null) { if (r.Image != null) r.Image.Dispose(); return; }
                    if (r.Image == null) { animFailed = true; return; }
                    anim = r.Image;
                    animFrame = 0;
                    animTimer.Interval = Math.Max(10, anim.Delays[0]);
                    animTimer.Start();
                    Log.Trace("anim frames " + anim.Frames);
                    Invalidate();
                    break;
                case JobKind.Thumb:
                    if (r.Image == null) thumbFailed.Add(path);
                    else { AddThumb(path, r.Image); r.Image.Dispose(); }
                    Invalidate();
                    break;
                case JobKind.Info:
                    if (!isShown) return;
                    info = code == 0 ? r.Reply.Info : new string[] { "Name\t" + Path.GetFileName(path), "Details\tNot available" };
                    infoPath = path;
                    Invalidate();
                    break;
            }
        }

        void AddToCache(string path, PixelImage img)
        {
            CacheEntry e = new CacheEntry();
            e.Path = path; e.Image = img;
            cache[path] = lru.AddFirst(e);
            cacheBytes += img.Bytes;
            LinkedListNode<CacheEntry> n = lru.Last;
            while (cacheBytes > cacheBudget && n != null)
            {
                LinkedListNode<CacheEntry> prev = n.Previous;
                // Never free the pixels being drawn, or the photo that just arrived.
                if (n.Value.Image != preview && n.Value.Image != img)
                {
                    cacheBytes -= n.Value.Image.Bytes;
                    cache.Remove(n.Value.Path);
                    n.Value.Image.Dispose();
                    lru.Remove(n);
                }
                n = prev;
            }
        }

        void Touch(string path)
        {
            LinkedListNode<CacheEntry> n;
            if (cache.TryGetValue(path, out n) && lru.First != n) { lru.Remove(n); lru.AddFirst(n); }
        }

        void AddThumb(string path, PixelImage img)
        {
            int cell = CellSize;
            int w = Math.Min(cell, img.W), h = Math.Min(cell, img.H), sw, sh;
            uint* src = img.GetPixels(0, 0, out sw, out sh) + (long)((img.H - h) / 2) * img.W + (img.W - w) / 2;
            Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            for (int y = 0; y < h; y++)
            {
                uint* to = (uint*)((byte*)d.Scan0 + (long)y * d.Stride);
                uint* from = src + (long)y * img.W;
                for (int x = 0; x < w; x++) to[x] = from[x];
            }
            b.UnlockBits(d);
            Bitmap old;
            if (thumbs.TryGetValue(path, out old)) old.Dispose(); else thumbOrder.Enqueue(path);
            thumbs[path] = b;
            while (thumbOrder.Count > 800)
            {
                string k = thumbOrder.Dequeue();
                if (thumbs.TryGetValue(k, out old)) { old.Dispose(); thumbs.Remove(k); }
            }
        }

        void Housekeeping()
        {
            long now = Clock.Ms;
            bool keep = false;
            if (current != null && !string.Equals(current, shownPath, StringComparison.OrdinalIgnoreCase))
            {
                keep = true;
                UpdateWanted();                          // lets the service end a helper stuck on an old photo
                if (now - loadingSince > 250) Invalidate();
            }
            if (interacting && MouseButtons == MouseButtons.None)
            {
                if (now - interactedAt > 90) { interacting = false; Invalidate(); } else keep = true;
            }
            else if (interacting) keep = true;
            if (toast != null)
            {
                if (now >= toastUntil) { toast = null; Invalidate(); } else keep = true;
            }
            if (fullscreen && !cursorHidden)
            {
                if (now - mouseMovedAt > 1800 && !barsHot && menuOpen == 0 && ContainsFocus) { Cursor.Hide(); cursorHidden = true; Invalidate(); } else keep = true;
            }
            if (!keep) housekeeping.Stop();
        }

        void Interacting()
        {
            interacting = true;
            interactedAt = Clock.Ms;
            housekeeping.Start();
        }

        void Toast(string text)
        {
            toast = text;
            toastUntil = Clock.Ms + 2200;
            housekeeping.Start();
            Invalidate();
        }

        void NextAnimFrame()
        {
            if (anim == null || anim.Frames < 2) { animTimer.Stop(); return; }
            animFrame = (animFrame + 1) % anim.Frames;
            animTimer.Interval = Math.Max(10, anim.Delays[animFrame]);
            if (WindowState != FormWindowState.Minimized) Invalidate();
        }

        // ---- geometry ----------------------------------------------------------------------------------

        int DispW { get { return preview == null ? 1 : (rotation & 1) == 0 ? preview.FullW : preview.FullH; } }
        int DispH { get { return preview == null ? 1 : (rotation & 1) == 0 ? preview.FullH : preview.FullW; } }

        double FitZoom()
        {
            Rectangle c = Canvas;
            if (preview == null || c.Width < 1 || c.Height < 1) return 1;
            return Math.Min(1.0, Math.Min((double)c.Width / DispW, (double)c.Height / DispH));
        }

        double MinZoom { get { return Math.Min(FitZoom(), 1) * 0.25; } }
        double MaxZoom { get { return Math.Max(32, FitZoom()); } }

        /// <summary>Centres the photo when it is smaller than the window, otherwise stops it being dragged out of view.</summary>
        void ClampOffset()
        {
            Rectangle c = Canvas;
            double w = DispW * zoom, h = DispH * zoom;
            offX = w <= c.Width ? c.X + (c.Width - w) / 2 : Math.Min(c.X, Math.Max(c.Right - w, offX));
            offY = h <= c.Height ? c.Y + (c.Height - h) / 2 : Math.Min(c.Y, Math.Max(c.Bottom - h, offY));
        }

        void ZoomTo(double target, Point at)
        {
            if (preview == null) return;
            target = Math.Max(MinZoom, Math.Min(MaxZoom, target));
            double fitZoom = FitZoom();
            fit = Math.Abs(target / fitZoom - 1) < 0.001;
            zoomTarget = fit ? fitZoom : target;
            anchorX = at.X; anchorY = at.Y;
            anchorU = (at.X - offX) / zoom;
            anchorV = (at.Y - offY) / zoom;
            if (!zooming) lastFrame = Stopwatch.GetTimestamp();
            zooming = true;
            UpdateWanted();
            Invalidate();
        }

        void ZoomStep(double factor, Point at)
        {
            double t = zoomTarget * factor, f = FitZoom();
            // Pause at the two sizes people look for: whole photo and 100%.
            if (zoomTarget < 0.999 && t > 1 || zoomTarget > 1.001 && t < 1) t = 1;
            else if (zoomTarget < f * 0.999 && t > f || zoomTarget > f * 1.001 && t < f) t = f;
            ZoomTo(t, at);
        }

        Point CanvasCenter { get { Rectangle c = Canvas; return new Point(c.X + c.Width / 2, c.Y + c.Height / 2); } }

        void AdvanceZoom()
        {
            if (!zooming) return;
            long now = Stopwatch.GetTimestamp();
            double dt = Math.Min(0.05, (now - lastFrame) / (double)Stopwatch.Frequency);
            lastFrame = now;
            double a = Math.Log(zoom), b = Math.Log(zoomTarget);
            double next = a + (b - a) * (1 - Math.Exp(-dt / 0.045));
            if (Math.Abs(b - next) < 0.003) { zoom = zoomTarget; zooming = false; }
            else zoom = Math.Exp(next);
            offX = anchorX - anchorU * zoom;
            offY = anchorY - anchorV * zoom;
            ClampOffset();
        }

        void Rotate(int quarter)
        {
            if (preview == null) return;
            rotation = (rotation + quarter + 4) & 3;
            zooming = false;
            if (fit) zoom = zoomTarget = FitZoom();
            ClampOffset();
            UpdateWanted();
            Invalidate();
        }

        // ---- painting -------------------------------------------------------------------------------------

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            // NoPumpContext makes nested painting impossible; if that ever changed, skip the inner paint
            // rather than free the surface the outer one is still drawing on.
            if (painting) { Log.Write("Nested paint skipped"); return; }
            painting = true;
            // Nothing may escape: WinForms permanently stops painting a window whose OnPaint has thrown.
            try
            {
                Size s = ClientSize;
                if (s.Width < 1 || s.Height < 1) return;
                if (!back.Ensure(s.Width, s.Height)) { e.Graphics.Clear(BackColor); return; }
                AdvanceZoom();
                AdvanceStrip();
                DrawPhoto();
                DrawChrome(back.Graphics);
                back.Graphics.Flush(FlushIntention.Sync);
                Native.GdiFlush();
                IntPtr dc = e.Graphics.GetHdc();
                try { Native.BitBlt(dc, 0, 0, s.Width, s.Height, back.Dc, 0, 0, 0x00CC0020); }
                finally { e.Graphics.ReleaseHdc(dc); }
            }
            catch (Exception ex)
            {
                Log.Write("Paint: " + ex);
                back.Dispose();          // start from a clean surface next time
            }
            painting = false;
            if (zooming || stripMoving)
            {
                try { Native.DwmFlush(); } catch (Exception) { }    // wait for the next screen refresh, then draw again
                Invalidate();
            }
        }

        void DrawPhoto()
        {
            Rectangle c = Canvas;
            Rectangle all = new Rectangle(0, 0, back.Width, back.Height);
            PixelImage baseImg = preview;
            if (baseImg == null || baseImg.Disposed) { Renderer.Fill(back.Bits, back.Width, all, CanvasColor); return; }
            if (!string.Equals(shownPath, current, StringComparison.OrdinalIgnoreCase) && Clock.Ms - loadingSince > 400)
            {
                Renderer.Fill(back.Bits, back.Width, all, CanvasColor);     // slow photo: clear the old one and say so
                return;
            }

            double w = DispW * zoom, h = DispH * zoom, x = offX, y = offY;
            if (!zooming)
            {
                // At rest, sit exactly on the pixel grid so the photo is as sharp as possible.
                w = Math.Max(1, Math.Round(w)); h = Math.Max(1, Math.Round(h));
                x = Math.Round(x); y = Math.Round(y);
            }

            int frame = 0, sw, sh;
            uint* src;
            PixelImage img;
            if (anim != null) { img = anim; frame = Math.Min(animFrame, anim.Frames - 1); src = img.GetPixels(frame, 0, out sw, out sh); }
            else
            {
                // Use the smallest copy that still has at least as many pixels as the screen needs.
                img = full != null && NeedsFullNow() ? full : baseImg;
                int level = 0;
                src = img.GetPixels(0, 0, out sw, out sh);
                double need = zoom * baseImg.FullW * 0.999;
                while (level + 1 < img.Levels)
                {
                    int lw, lh;
                    uint* p = img.GetPixels(0, level + 1, out lw, out lh);
                    if (lw < need) break;
                    src = p; sw = lw; sh = lh;
                    level++;
                }
            }

            double scale = w / ((rotation & 1) == 0 ? sw : sh);
            Renderer.Quality q;
            bool exact = w == ((rotation & 1) == 0 ? sw : sh) && h == ((rotation & 1) == 0 ? sh : sw) && !zooming;
            if (exact || (scale >= 4 && img.W >= img.FullW)) q = Renderer.Quality.Nearest;
            else if (scale < 1 && (!(zooming || interacting) || bestCostMs < 6)) q = Renderer.Quality.Best;
            else q = Renderer.Quality.Smooth;

            long t0 = Stopwatch.GetTimestamp();
            Rectangle clip = fullscreen ? all : Rectangle.Intersect(all, new Rectangle(0, 0, back.Width, c.Bottom));
            renderer.Draw(back.Bits, back.Width, clip, x, y, w, h, src, sw, sh, img.Alpha, rotation, flip, q, CanvasColor, Math.Max(4, S(8)));
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            if (q == Renderer.Quality.Best) bestCostMs = bestCostMs == 0 ? ms : bestCostMs * 0.7 + ms * 0.3;
            if (firstPaint) { firstPaint = false; Log.Trace("first photo painted"); }
            Log.Trace("frame " + q + " " + ms.ToString("0.00"));
        }

        bool firstPaint = true, painting;

        bool NeedsFullNow() { return zoom * preview.FullW > preview.W * 1.002; }

        // ---- commands ----------------------------------------------------------------------------------------

        void OpenDialog()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Open a photo";
                string pattern = "*" + string.Join(";*", Formats.Extensions);
                d.Filter = "Photos|" + pattern + "|All files|*.*";
                if (folder != null) d.InitialDirectory = folder;
                if (d.ShowDialog(this) == DialogResult.OK) Open(d.FileName);
            }
        }

        void DeletePhoto()
        {
            if (current == null || shownPath == null || !string.Equals(current, shownPath, StringComparison.OrdinalIgnoreCase)) return;
            string path = current;
            int at = index;
            try
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.AllDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin, Microsoft.VisualBasic.FileIO.UICancelOption.DoNothing);
            }
            catch (Exception e) { Log.Write("Delete: " + e.Message); }
            if (File.Exists(path)) { Toast("Not deleted"); return; }
            Forget(path);
            shownPath = null;
            ReleaseShown();
            preview = null;
            listGeneration++;                       // ignore a folder listing taken before the delete
            files.RemoveAt(at);
            if (files.Count == 0) CloseFile();
            else GoTo(Math.Min(at, files.Count - 1));
            Toast("Moved to the Recycle Bin");
        }

        void CopyPhoto()
        {
            if (preview == null || shownPath == null) return;
            PixelImage img = full ?? preview;
            if (!img.IsFullSize && full == null && !fullFailed && !preview.Animated)
            {
                copyWhenFull = true;                // fetch every pixel first, then copy
                UpdateWanted();
                return;
            }
            try
            {
                int sw, sh;
                uint* src = img.GetPixels(0, 0, out sw, out sh);
                int w = (rotation & 1) == 0 ? sw : sh, h = (rotation & 1) == 0 ? sh : sw;
                using (Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
                {
                    BitmapData d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    new Renderer().Draw((uint*)d.Scan0, d.Stride / 4, new Rectangle(0, 0, w, h), 0, 0, w, h, src, sw, sh, false, rotation, flip, Renderer.Quality.Nearest, 0, 8);
                    b.UnlockBits(d);
                    DataObject o = new DataObject();
                    o.SetImage(b);
                    StringCollection list = new StringCollection();
                    list.Add(shownPath);
                    o.SetFileDropList(list);
                    Clipboard.SetDataObject(o, true, 5, 60);
                }
                Toast("Copied");
            }
            catch (Exception e)
            {
                Log.Write("Copy: " + e.Message);
                Toast("Couldn't copy. Another program may be using the clipboard.");
            }
        }

        void ShellRun(string file, string args, string verb)
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(file, args);
                si.UseShellExecute = true;
                if (verb != null) si.Verb = verb;
                using (Process.Start(si)) { }
            }
            catch (Exception e)
            {
                Log.Write("Shell: " + e.Message);
                Toast("Windows couldn't do that");
            }
        }

        /// <summary>The editor is a program of its own, so nothing that happens there can touch this window.</summary>
        void EditPhoto()
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(typeof(ViewerForm).Assembly.Location, current == null ? "--edit" : "--edit \"" + current + "\"");
                si.UseShellExecute = false;
                using (Process.Start(si)) { }
                Toast("Opening the editor");
            }
            catch (Exception e) { Log.Write("Editor: " + e.Message); Toast("The editor couldn't be started"); }
        }

        void ShowInFolder() { if (current != null) ShellRun("explorer.exe", "/select,\"" + current + "\"", null); }
        void Print() { if (current != null) ShellRun(current, "", "print"); }

        void CopyPath()
        {
            if (current == null) return;
            try { Clipboard.SetDataObject(current, true, 5, 60); Toast("Path copied"); }
            catch (Exception) { Toast("Couldn't copy"); }
        }

        void SetSlideshow(bool on)
        {
            if (on && files.Count < 2) { Toast("A slideshow needs at least two photos"); return; }
            slideshow = on;
            slideTimer.Stop();
            if (on)
            {
                SetFullscreen(true);
                slideTimer.Interval = slideSeconds * 1000;
                slideTimer.Start();
            }
            Invalidate();
        }

        void SetSort(bool byDate)
        {
            sortByDate = byDate;
            if (folder != null) LoadFolder(folder, false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                housekeeping.Dispose(); animTimer.Dispose(); slideTimer.Dispose();
                ReleaseShown();
                foreach (CacheEntry e in lru) e.Image.Dispose();
                lru.Clear(); cache.Clear();
                preview = null;
                foreach (Bitmap b in thumbs.Values) b.Dispose();
                thumbs.Clear();
                back.Dispose();
                DisposeChrome();
            }
            base.Dispose(disposing);
        }
    }
}
