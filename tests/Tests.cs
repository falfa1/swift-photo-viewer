using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SwiftPhoto
{
    internal static unsafe class Tests
    {
        static int passed, failures;
        static string dir, worker;
        static Random rnd = new Random(12345);

        static void Check(bool ok, string name)
        {
            if (ok) { passed++; return; }
            failures++;
            Console.WriteLine("  FAIL: " + name);
        }

        static int Main(string[] args)
        {
            worker = Path.GetFullPath(args[0]);
            dir = Path.GetFullPath(args[1]);
            string group = args[2];
            Log.Quiet = true;
            int fuzz = args.Length > 3 ? int.Parse(args[3]) : 300;
            if (args.Length > 4) rnd = new Random(int.Parse(args[4]));
            Directory.CreateDirectory(dir);
            Console.WriteLine("== " + group + ", " + (IntPtr.Size * 8) + "-bit");
            if (group == "samples") Run("Create samples", Samples.Create);
            if (group == "basic")
            {
                Run("Formats", TestFormats);
                Run("EXIF rotation", TestOrientation);
                Run("Colour profile", TestProfile);
                Run("Error messages", TestErrors);
                Run("Drawing accuracy", TestRendererAccuracy);
                Run("Drawing bounds fuzz", TestRendererFuzz);
                Run("No decoder process available", TestFallback);
            }
            if (group == "kill")
            {
                Run("Decoder killed repeatedly", TestKills);
                Run("Stuck decoder is replaced", TestTimeout);
            }
            if (group == "corrupt") Run("Corrupt files x" + fuzz, delegate { TestCorrupt(fuzz); });
            if (group == "speed") Run("Speed", TestSpeed);
            Console.WriteLine(failures == 0 ? "ALL PASSED (" + passed + " checks)" : failures + " FAILED, " + passed + " passed");
            return failures == 0 ? 0 : 1;
        }

        static void Run(string name, Action a)
        {
            Stopwatch s = Stopwatch.StartNew();
            Console.WriteLine("[" + name + "]");
            try { a(); } catch (Exception e) { Check(false, name + " threw " + e); }
            Console.WriteLine("  " + s.ElapsedMilliseconds + " ms");
        }

        // -------------------------------------------------------------------------------------

        sealed class Client : IDisposable
        {
            public readonly DecodeService Service;
            readonly AutoResetEvent ready = new AutoResetEvent(false);
            public Client(string exe) { Service = new DecodeService(exe); Service.ResultReady = delegate { ready.Set(); }; }

            public JobResult Get(JobKind kind, string path, int w, int h)
            {
                Service.SetWanted(new List<Job> { new Job(kind, path, w, h, true) });
                return Next(90000);
            }

            public JobResult Next(int ms)
            {
                Stopwatch s = Stopwatch.StartNew();
                JobResult r;
                while (!Service.TryGetResult(out r))
                {
                    if (s.ElapsedMilliseconds > ms) return null;
                    ready.WaitOne(50);
                }
                return r;
            }
            public void Dispose() { Service.Dispose(); }
        }

        static uint Pixel(PixelImage i, int x, int y) { int w, h; uint* p = i.GetPixels(0, 0, out w, out h); return p[y * w + x]; }
        static bool Near(uint a, uint b, int tol)
        {
            for (int s = 0; s < 32; s += 8) if (Math.Abs((int)((a >> s) & 255) - (int)((b >> s) & 255)) > tol) return false;
            return true;
        }
        static string F(string n) { return Path.Combine(dir, n); }

        static void TestFormats()
        {
            using (Client c = new Client(worker))
            {
                foreach (string n in new string[] { "quad.jpg", "quad.png", "quad.bmp", "quad.tif", "quad.gif", "pic with spaces é 写真.jpg" })
                {
                    JobResult r = c.Get(JobKind.Preview, F(n), 4000, 4000);
                    Check(r != null && r.Image != null, n + " opens");
                    if (r == null || r.Image == null) { if (r != null) Console.WriteLine("   error " + r.Reply.Error.ToString("X8")); continue; }
                    PixelImage i = r.Image;
                    Check(i.FullW == 300 && i.FullH == 200 && i.W == 300 && i.H == 200, n + " size " + i.W + "x" + i.H);
                    Check(Near(Pixel(i, 20, 20), 0xFFFF0000, 12) && Near(Pixel(i, 280, 20), 0xFF00FF00, 12) && Near(Pixel(i, 20, 180), 0xFF0000FF, 12) && Near(Pixel(i, 280, 180), 0xFFFFFF00, 12), n + " colours");
                    Check(!i.Alpha, n + " is opaque");
                    i.Dispose();
                    r = c.Get(JobKind.Preview, F(n), 150, 150);
                    Check(r.Image != null && r.Image.W == 150 && r.Image.H == 100 && r.Image.FullW == 300, n + " scaled");
                    Check(r.Image != null && Near(Pixel(r.Image, 10, 10), 0xFFFF0000, 12) && Near(Pixel(r.Image, 140, 90), 0xFFFFFF00, 12), n + " scaled colours");
                    if (r.Image != null) r.Image.Dispose();
                    r = c.Get(JobKind.Info, F(n), 0, 0);
                    Check(r.Reply.Error == 0 && r.Reply.Info.Any(delegate(string s) { return s.Contains("300 × 200"); }), n + " details");
                }
                JobResult a = c.Get(JobKind.Preview, F("alpha.png"), 4000, 4000);
                Check(a.Image != null && a.Image.Alpha && Pixel(a.Image, 5, 5) == 0 && Near(Pixel(a.Image, 100, 100), 0x80800000, 2), "transparency is premultiplied");
                a.Image.Dispose();
                a = c.Get(JobKind.Preview, F("multi.ico"), 4000, 4000);
                Check(a.Image != null && a.Image.W == 256, "icon uses its largest size");
                if (a.Image != null) a.Image.Dispose();
                a = c.Get(JobKind.Preview, F("tiny.webp"), 4000, 4000);
                Console.WriteLine("  WebP on this PC: " + (a.Image != null ? "opens, " + a.Image.W + "x" + a.Image.H : "no codec, error " + a.Reply.Error.ToString("X8")));
                if (a.Image != null) a.Image.Dispose();

                a = c.Get(JobKind.Preview, F("anim.gif"), 4000, 4000);
                Check(a.Image != null && a.Image.Animated, "GIF is recognised as animated");
                a.Image.Dispose();
                a = c.Get(JobKind.Anim, F("anim.gif"), 0, 0);
                Check(a.Image != null && a.Image.Frames == 3 && a.Image.Delays[0] == 50 && a.Image.Delays[1] == 100, "GIF frames and timing");
                if (a.Image != null)
                {
                    int w, h;
                    Check(Near(a.Image.GetPixels(0, 0, out w, out h)[0], 0xFFFF0000, 2) && Near(a.Image.GetPixels(1, 0, out w, out h)[0], 0xFF00FF00, 2) && Near(a.Image.GetPixels(2, 0, out w, out h)[0], 0xFF0000FF, 2), "GIF frame colours");
                    a.Image.Dispose();
                }

                // Each half-size level must be a clean average of the one above it.
                a = c.Get(JobKind.Full, F("big.jpg"), 0, 0);
                Check(a.Image != null && a.Image.W == 4032 && a.Image.Levels > 3, "full size with levels");
                if (a.Image != null)
                {
                    int w0, h0, w1, h1; uint* p0 = a.Image.GetPixels(0, 0, out w0, out h0); uint* p1 = a.Image.GetPixels(0, 1, out w1, out h1);
                    bool ok = w1 == 2016 && h1 == 1512;
                    for (int t = 0; ok && t < 2000; t++)
                    {
                        int x = rnd.Next(w1), y = rnd.Next(h1);
                        uint* q = p0 + (long)y * 2 * w0 + x * 2;
                        for (int s = 0; s < 32; s += 8) if (((p1[(long)y * w1 + x] >> s) & 255) != (((q[0] >> s) & 255) + ((q[1] >> s) & 255) + ((q[w0] >> s) & 255) + ((q[w0 + 1] >> s) & 255) + 2) / 4) ok = false;
                    }
                    Check(ok, "half-size level is exact");
                    a.Image.Dispose();
                }
            }
        }

        static void TestOrientation()
        {
            // Corners of the upright photo are always red, green, blue, yellow. The files store it turned.
            using (Client c = new Client(worker))
                for (int o = 1; o <= 8; o++)
                    foreach (int max in new int[] { 4000, 120 })
                    {
                        JobResult r = c.Get(JobKind.Preview, F("orient" + o + ".jpg"), max, max);
                        PixelImage i = r.Image;
                        if (i == null) { Check(false, "orientation " + o); continue; }
                        int w = i.W, h = i.H, m = w / 10;
                        Check(i.FullW == 300 && i.FullH == 200, "orientation " + o + " size");
                        Check(Near(Pixel(i, m, m), 0xFFFF0000, 14) && Near(Pixel(i, w - m, m), 0xFF00FF00, 14) && Near(Pixel(i, m, h - m), 0xFF0000FF, 14) && Near(Pixel(i, w - m, h - m), 0xFFFFFF00, 14), "orientation " + o + " at " + max);
                        i.Dispose();
                    }
        }

        static void TestProfile()
        {
            using (Client c = new Client(worker))
            {
                JobResult r = c.Get(JobKind.Preview, F("p3.jpg"), 4000, 4000);
                Check(r.Image != null, "photo with Display P3 profile opens");
                if (r.Image == null) return;
                // Display P3 (200,60,60) is sRGB (219,37,49); without conversion it would stay (200,60,60).
                uint p = Pixel(r.Image, 50, 50);
                Console.WriteLine("  P3 (200,60,60) became (" + ((p >> 16) & 255) + "," + ((p >> 8) & 255) + "," + (p & 255) + ")");
                Check(Near(p, 0xFFDB2531, 4), "Display P3 is converted to sRGB");
                r.Image.Dispose();
            }
        }

        static void TestErrors()
        {
            using (Client c = new Client(worker))
            {
                Check(c.Get(JobKind.Preview, F("nope.jpg"), 100, 100).Reply.Error == Wic.E_FILE_NOT_FOUND, "missing file");
                Check(c.Get(JobKind.Preview, F("empty.jpg"), 100, 100).Reply.Error == Wic.E_EMPTY_FILE, "empty file");
                Check(c.Get(JobKind.Preview, F("text.jpg"), 100, 100).Reply.Error != 0, "text file named .jpg");
                Check(c.Get(JobKind.Preview, dir, 100, 100).Reply.Error != 0, "folder instead of file");
                Check(c.Get(JobKind.Preview, "", 100, 100).Reply.Error != 0, "empty path");
                Check(c.Get(JobKind.Preview, "??|<>\0", 100, 100).Reply.Error != 0, "nonsense path");
                string own = F("own" + Process.GetCurrentProcess().Id + ".jpg"), del = F("del" + Process.GetCurrentProcess().Id + ".jpg");
                File.Copy(F("quad.jpg"), own, true);
                using (new FileStream(own, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    JobResult r = c.Get(JobKind.Preview, own, 100, 100);
                    Check(r.Image != null, "file open for writing in another program still shows");
                    if (r.Image != null) r.Image.Dispose();
                }
                using (new FileStream(own, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Check(c.Get(JobKind.Preview, own, 100, 100).Reply.Error == Wic.E_SHARING, "exclusively locked file");
                // The viewer must not keep a photo locked once it is decoded.
                File.Copy(F("quad.jpg"), del, true);
                JobResult d = c.Get(JobKind.Preview, del, 100, 100);
                File.Delete(del);
                Check(!File.Exists(del), "photo can be deleted while shown");
                d.Image.Dispose();

                JobResult t = c.Get(JobKind.Preview, F("truncated.jpg"), 1920, 1080);
                Console.WriteLine("  Half a JPEG: " + (t.Image != null ? "shows, damaged flag " + t.Image.Damaged : "error " + t.Reply.Error.ToString("X8")));
                Check(t.Image != null, "half-downloaded JPEG still shows what is there");
                if (t.Image != null) t.Image.Dispose();
                t = c.Get(JobKind.Preview, F("truncated.png"), 1920, 1080);
                Console.WriteLine("  Half a PNG: " + (t.Image != null ? "shows, damaged flag " + t.Image.Damaged : "error " + t.Reply.Error.ToString("X8")));
                Check(t.Image != null, "half-downloaded PNG still shows what is there");
                if (t.Image != null) t.Image.Dispose();
                Check(c.Service.WorkerRestarts == 0, "no decoder was lost");
                Check(c.Service.LiveWorkers > 0, "helper processes are really in use");
            }
        }

        // ---- drawing ---------------------------------------------------------------------------

        static void TestRendererAccuracy()
        {
            const int W = 37, H = 23;
            uint[] src = new uint[W * H];
            for (int i = 0; i < src.Length; i++) src[i] = 0xFF000000 | (uint)rnd.Next(0x1000000);
            Renderer r = new Renderer();
            fixed (uint* s = src)
                for (int rot = 0; rot < 4; rot++)
                    for (int f = 0; f < 2; f++)
                    {
                        int dw = (rot & 1) == 0 ? W : H, dh = (rot & 1) == 0 ? H : W;
                        uint[] dst = new uint[60 * 60];
                        fixed (uint* d = dst) r.Draw(d, 60, new Rectangle(0, 0, 60, 60), 5, 7, dw, dh, s, W, H, false, rot, f == 1, Renderer.Quality.Nearest, 0xFF123456, 8);
                        bool ok = dst[0] == 0xFF123456 && dst[59 * 60 + 59] == 0xFF123456;
                        for (int y = 0; y < dh; y++)
                            for (int x = 0; x < dw; x++)
                            {
                                int ex = f == 1 ? dw - 1 - x : x, sx, sy;
                                if (rot == 0) { sx = ex; sy = y; }
                                else if (rot == 1) { sx = y; sy = H - 1 - ex; }
                                else if (rot == 2) { sx = W - 1 - ex; sy = H - 1 - y; }
                                else { sx = W - 1 - y; sy = ex; }
                                if (dst[(y + 7) * 60 + x + 5] != src[sy * W + sx]) ok = false;
                            }
                        Check(ok, "rotation " + rot + " mirror " + f);
                    }
            // A flat colour must stay exactly that colour at every zoom.
            uint[] flat = Enumerable.Repeat(0xFF808182u, W * H).ToArray();
            fixed (uint* s = flat)
                foreach (Renderer.Quality q in new Renderer.Quality[] { Renderer.Quality.Smooth, Renderer.Quality.Best })
                    foreach (double z in new double[] { 0.3, 0.71, 1, 1.9, 7.3 })
                    {
                        uint[] dst = new uint[100 * 100];
                        fixed (uint* d = dst) r.Draw(d, 100, new Rectangle(0, 0, 100, 100), 0, 0, W * z, H * z, s, W, H, false, 0, false, q, 0, 8);
                        Check(Near(dst[101], 0xFF808182, 1), "flat colour " + q + " x" + z);
                    }
        }

        [DllImport("kernel32.dll")] static extern IntPtr VirtualAlloc(IntPtr a, IntPtr size, uint type, uint prot);
        [DllImport("kernel32.dll")] static extern bool VirtualProtect(IntPtr a, IntPtr size, uint prot, out uint old);

        /// <summary>Memory with forbidden pages on both sides, so a single stray read or write ends the test.</summary>
        static uint* Guarded(int pixels, bool atEnd)
        {
            int bytes = pixels * 4, pages = (bytes + 4095) / 4096;
            byte* p = (byte*)VirtualAlloc(IntPtr.Zero, (IntPtr)((pages + 2) * 4096), 0x3000, 4);
            uint old;
            VirtualProtect((IntPtr)p, (IntPtr)4096, 1, out old);
            VirtualProtect((IntPtr)(p + (pages + 1) * 4096), (IntPtr)4096, 1, out old);
            return (uint*)(atEnd ? p + (pages + 1) * 4096 - bytes : p + 4096);
        }

        static void TestRendererFuzz()
        {
            Renderer r = new Renderer();
            int n = 0;
            for (int size = 0; size < 40; size++)
            {
                int sw = size < 4 ? 1 + size : rnd.Next(1, 700), sh = size < 4 ? 4 - size : rnd.Next(1, 700), dw = rnd.Next(1, 900), dh = rnd.Next(1, 700);
                uint* s = Guarded(sw * sh, size % 2 == 0);
                uint* d = Guarded(dw * dh, size % 2 == 1);
                for (int i = 0; i < sw * sh; i++) s[i] = (uint)rnd.Next();
                for (int t = 0; t < 120; t++, n++)
                {
                    double z = Math.Exp(rnd.NextDouble() * 14 - 7);
                    double w = sw * z, h = sh * z, ox = (rnd.NextDouble() * 3 - 1.5) * Math.Max(w, dw), oy = (rnd.NextDouble() * 3 - 1.5) * Math.Max(h, dh);
                    if (t % 20 == 0) ox = double.NaN;
                    if (t % 21 == 0) w = double.PositiveInfinity;
                    if (t % 22 == 0) { ox = -1e18; oy = 1e18; }
                    if (t % 23 == 0) { w = h = 0; }
                    int cx = rnd.Next(dw), cy = rnd.Next(dh);
                    Rectangle clip = t % 2 == 0 ? new Rectangle(0, 0, dw, dh) : new Rectangle(cx, cy, rnd.Next(dw - cx + 1), rnd.Next(dh - cy + 1));
                    r.Draw(d, dw, clip, ox, oy, w, h, s, sw, sh, t % 3 == 0, rnd.Next(4), rnd.Next(2) == 1, (Renderer.Quality)rnd.Next(3), 0xFF161616, 1 + rnd.Next(20));
                }
            }
            Check(n == 4800, "drew " + n);
            Console.WriteLine("  " + n + " random draws between guard pages, no stray access");
        }

        // ---- resilience --------------------------------------------------------------------------

        static void TestKills()
        {
            using (Client c = new Client(worker))
            {
                int ok = 0, lost = 0;
                for (int i = 0; i < 40; i++)
                {
                    c.Service.SetWanted(new List<Job> { new Job(JobKind.Full, F("big.jpg"), 0, 0, true), new Job(JobKind.Preview, F("quad.png"), 500, 500, false) });
                    Thread.Sleep(rnd.Next(0, 60));
                    c.Service.CrashAllWorkers();
                    for (int k = 0; k < 2; k++)
                    {
                        JobResult r = c.Next(20000);
                        if (r == null) { Check(false, "no answer after a kill"); return; }
                        if (r.Image != null) { ok++; r.Image.Dispose(); } else lost++;
                    }
                }
                Console.WriteLine("  40 rounds of killed decoders: " + ok + " photos recovered, " + lost + " not, " + c.Service.WorkerRestarts + " restarts");
                Check(c.Service.WorkerRestarts > 5, "the kills really hit working decoders");
                Check(lost == 0, "every photo was decoded again after its decoder died");
            }
        }

        static void TestFallback()
        {
            using (Client c = new Client(@"C:\does\not\exist.exe"))
            {
                JobResult r = c.Get(JobKind.Preview, F("quad.jpg"), 500, 500);
                Check(r != null && r.Image != null && r.Image.W == 300, "decodes inside the viewer if helpers cannot start");
                if (r.Image != null) r.Image.Dispose();
            }
        }

        static void TestTimeout()
        {
            int old = DecodeService.TimeoutMs;
            DecodeService.TimeoutMs = 25;       // shorter than this file can possibly take
            try
            {
                using (Client c = new Client(worker))
                {
                    c.Next(600);
                    JobResult r = c.Get(JobKind.Full, F("huge.jpg"), 0, 0);
                    Check(r.Reply.Error == Wic.E_TIMEOUT, "timeout is reported, got " + r.Reply.Error.ToString("X8"));
                    DecodeService.TimeoutMs = old;
                    r = c.Get(JobKind.Preview, F("quad.jpg"), 500, 500);
                    Check(r.Image != null, "next photo opens after a timeout");
                    if (r.Image != null) r.Image.Dispose();

                    // Moving on from a slow photo must not wait for it.
                    c.Service.SetWanted(new List<Job> { new Job(JobKind.Full, F("huge.jpg"), 0, 0, true) });
                    Thread.Sleep(300);
                    Stopwatch s = Stopwatch.StartNew();
                    r = c.Get(JobKind.Preview, F("quad.jpg"), 500, 500);
                    while (r != null && r.Job.Path != F("quad.jpg")) { if (r.Image != null) r.Image.Dispose(); r = c.Next(5000); }
                    Check(r != null && r.Image != null && s.ElapsedMilliseconds < 1000, "next photo does not wait for a slow one (" + s.ElapsedMilliseconds + " ms)");
                }
            }
            finally { DecodeService.TimeoutMs = old; }
        }

        static void TestCorrupt(int count)
        {
            string[] seeds = { "quad.jpg", "quad.png", "quad.gif", "quad.bmp", "quad.tif", "multi.ico", "anim.gif", "alpha.png", "orient6.jpg", "p3.jpg", "tiny.webp" };
            byte[][] data = seeds.Select(delegate(string s) { return File.ReadAllBytes(F(s)); }).ToArray();
            using (Client c = new Client(worker))
            {
                int opened = 0, refused = 0;
                long slowest = 0;
                for (int i = 0; i < count; i++)
                {
                    int k = i % seeds.Length;
                    byte[] b = (byte[])data[k].Clone();
                    switch (rnd.Next(5))
                    {
                        case 0: Array.Resize(ref b, rnd.Next(1, b.Length)); break;
                        case 1: for (int j = rnd.Next(1, 40); j > 0; j--) b[rnd.Next(b.Length)] = (byte)rnd.Next(256); break;
                        case 2: for (int j = rnd.Next(1, 12); j > 0; j--) b[rnd.Next(Math.Min(b.Length, 200))] = (byte)rnd.Next(256); break;
                        case 3: { int a = rnd.Next(b.Length), n = rnd.Next(b.Length - a); Array.Clear(b, a, n); break; }
                        case 4: for (int j = 0; j < 4; j++) { int a = rnd.Next(Math.Max(1, Math.Min(b.Length, 300) - 4)); if (a + 4 <= b.Length) BitConverter.GetBytes(rnd.Next(2) == 0 ? -1 : 0x7FFFFFFF).CopyTo(b, a); } break;
                    }
                    string f = F("fuzz" + Process.GetCurrentProcess().Id + Path.GetExtension(seeds[k]));
                    File.WriteAllBytes(f, b);
                    foreach (JobKind kind in new JobKind[] { JobKind.Preview, JobKind.Full, JobKind.Anim, JobKind.Thumb, JobKind.Info })
                    {
                        Stopwatch s = Stopwatch.StartNew();
                        JobResult r = c.Get(kind, f, 200, 200);
                        slowest = Math.Max(slowest, s.ElapsedMilliseconds);
                        if (r == null) { Check(false, "no answer for a corrupt " + seeds[k]); File.Copy(f, F("bad" + i + Path.GetExtension(f)), true); return; }
                        if (r.Reply.Error == Wic.E_DECODER_DIED) File.Copy(f, F("crasher" + i + Path.GetExtension(f)), true);
                        if (r.Reply.Error == 0) opened++; else refused++;
                        if (r.Image != null)
                        {
                            int w, h; uint sum = 0;
                            for (int l = 0; l < r.Image.Levels; l++) { uint* p = r.Image.GetPixels(0, l, out w, out h); for (long q = (long)w * h - 1; q >= 0; q -= 97) sum += p[q]; }
                            r.Image.Dispose();
                        }
                    }
                }
                Check(c.Service.LiveWorkers > 0, "helper processes are really in use");
                Console.WriteLine("  " + count * 5 + " decodes of corrupt files: " + opened + " usable, " + refused + " politely refused, " + c.Service.WorkerRestarts + " decoder crashes contained, slowest " + slowest + " ms");
            }
        }

        static void TestSpeed()
        {
            using (Client c = new Client(worker))
            {
                c.Get(JobKind.Preview, F("quad.jpg"), 100, 100).Image.Dispose();
                foreach (string n in new string[] { "big.jpg", "huge.jpg", "big.png" })
                {
                    foreach (JobKind k in new JobKind[] { JobKind.Thumb, JobKind.Preview, JobKind.Full })
                    {
                        List<double> t = new List<double>();
                        string size = "";
                        for (int i = 0; i < 5; i++)
                        {
                            Stopwatch s = Stopwatch.StartNew();
                            JobResult r = c.Get(k, F(n), k == JobKind.Thumb ? 56 : 1920, k == JobKind.Thumb ? 56 : 1080);
                            t.Add(s.Elapsed.TotalMilliseconds);
                            if (r.Image == null) { Check(false, n + " " + k); break; }
                            size = r.Image.W + "x" + r.Image.H + " of " + r.Image.FullW + "x" + r.Image.FullH;
                            r.Image.Dispose();
                        }
                        t.Sort();
                        Console.WriteLine("  decode " + n.PadRight(9) + k.ToString().PadRight(8) + t[t.Count / 2].ToString("0").PadLeft(5) + " ms   " + size);
                    }
                }
                JobResult big = c.Get(JobKind.Full, F("big.jpg"), 0, 0);
                Renderer r2 = new Renderer();
                foreach (Size scr in new Size[] { new Size(1920, 1080), new Size(3840, 2160) })
                {
                    uint[] dst = new uint[scr.Width * scr.Height];
                    fixed (uint* d = dst)
                        foreach (Renderer.Quality q in new Renderer.Quality[] { Renderer.Quality.Smooth, Renderer.Quality.Best })
                        {
                            int w, h; uint* s = big.Image.GetPixels(0, 0, out w, out h);
                            Stopwatch sw = null;
                            for (int i = 0; i < 40; i++) { if (i == 10) sw = Stopwatch.StartNew(); r2.Draw(d, scr.Width, new Rectangle(Point.Empty, scr), -i, -i, w * 0.96, h * 0.96, s, w, h, false, 0, false, q, 0, 8); }
                            Console.WriteLine("  draw " + scr.Width + "x" + scr.Height + " " + q + ": " + (sw.Elapsed.TotalMilliseconds / 30).ToString("0.0") + " ms per frame");
                        }
                }
                big.Image.Dispose();
            }
        }

        // ---- sample files ---------------------------------------------------------------------------

        static class Samples
        {
            static Bitmap Quad(int w, int h)
            {
                Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.FillRectangle(Brushes.Red, 0, 0, w / 2, h / 2);
                    g.FillRectangle(Brushes.Lime, w / 2, 0, w - w / 2, h / 2);
                    g.FillRectangle(Brushes.Blue, 0, h / 2, w / 2, h - h / 2);
                    g.FillRectangle(Brushes.Yellow, w / 2, h / 2, w - w / 2, h - h / 2);
                }
                return b;
            }

            static void Jpeg(Image i, string file, int quality)
            {
                ImageCodecInfo c = ImageCodecInfo.GetImageEncoders().First(delegate(ImageCodecInfo x) { return x.FormatID == ImageFormat.Jpeg.Guid; });
                EncoderParameters p = new EncoderParameters(1);
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality);
                i.Save(file, c, p);
            }

            /// <summary>A busy picture that compresses like a real photo.</summary>
            static Bitmap Photo(int w, int h, int seed)
            {
                Random r = new Random(seed);
                Bitmap b = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (LinearGradientBrush br = new LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(r.Next(256), r.Next(256), 220), Color.FromArgb(240, r.Next(256), r.Next(200)), r.Next(90)))
                        g.FillRectangle(br, 0, 0, w, h);
                    for (int i = 0; i < 1500; i++)
                        using (SolidBrush s = new SolidBrush(Color.FromArgb(r.Next(60, 200), r.Next(256), r.Next(256), r.Next(256))))
                        {
                            int d = r.Next(w / 200 + 2, w / 12 + 4);
                            g.FillEllipse(s, r.Next(-d, w), r.Next(-d, h), d, d * (r.Next(50, 150) / 100f));
                        }
                }
                BitmapData bd = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
                uint x = (uint)seed | 1;
                for (int y = 0; y < h; y++)
                {
                    byte* p = (byte*)bd.Scan0 + (long)y * bd.Stride;
                    for (int i = 0; i < w * 3; i++) { x ^= x << 13; x ^= x >> 17; x ^= x << 5; int v = p[i] + (int)(x & 15) - 8; p[i] = (byte)(v < 0 ? 0 : v > 255 ? 255 : v); }
                }
                b.UnlockBits(bd);
                return b;
            }

            static byte[] Be(uint v) { return new byte[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }

            static byte[] P3Profile()
            {
                // Minimal ICC v2 matrix profile: Display P3 primaries adapted to D50, gamma 2.2.
                List<KeyValuePair<string, byte[]>> tags = new List<KeyValuePair<string, byte[]>>();
                Action<string, double, double, double> xyz = delegate(string n, double x, double y, double z)
                {
                    List<byte> d = new List<byte>(Encoding.ASCII.GetBytes("XYZ ")); d.AddRange(new byte[4]);
                    foreach (double v in new double[] { x, y, z }) d.AddRange(Be((uint)(int)Math.Round(v * 65536)));
                    tags.Add(new KeyValuePair<string, byte[]>(n, d.ToArray()));
                };
                List<byte> desc = new List<byte>(Encoding.ASCII.GetBytes("desc")); desc.AddRange(new byte[4]);
                byte[] name = Encoding.ASCII.GetBytes("Display P3 test\0"); desc.AddRange(Be((uint)name.Length)); desc.AddRange(name); desc.AddRange(new byte[8 + 3 + 67]);
                while (desc.Count % 4 != 0) desc.Add(0);
                tags.Add(new KeyValuePair<string, byte[]>("desc", desc.ToArray()));
                xyz("wtpt", 0.9642, 1, 0.8249); xyz("rXYZ", 0.51512, 0.2412, -0.00105); xyz("gXYZ", 0.29198, 0.69225, 0.04189); xyz("bXYZ", 0.1571, 0.06657, 0.78407);
                List<byte> trc = new List<byte>(Encoding.ASCII.GetBytes("curv")); trc.AddRange(new byte[4]); trc.AddRange(Be(1)); trc.AddRange(new byte[] { 2, 0x33, 0, 0 });
                foreach (string n in new string[] { "rTRC", "gTRC", "bTRC" }) tags.Add(new KeyValuePair<string, byte[]>(n, trc.ToArray()));
                tags.Add(new KeyValuePair<string, byte[]>("cprt", Encoding.ASCII.GetBytes("text\0\0\0\0test\0\0\0\0")));
                List<byte> table = new List<byte>(Be((uint)tags.Count)), body = new List<byte>();
                int off = 128 + 4 + tags.Count * 12;
                foreach (KeyValuePair<string, byte[]> t in tags) { table.AddRange(Encoding.ASCII.GetBytes(t.Key)); table.AddRange(Be((uint)(off + body.Count))); table.AddRange(Be((uint)t.Value.Length)); body.AddRange(t.Value); }
                byte[] head = new byte[128];
                Be((uint)(off + body.Count)).CopyTo(head, 0);
                head[8] = 2; head[9] = 0x10;
                Encoding.ASCII.GetBytes("mntrRGB XYZ ").CopyTo(head, 12);
                head[25] = 7; head[24] = 7; head[27] = 1; head[29] = 1;
                Encoding.ASCII.GetBytes("acsp").CopyTo(head, 36);
                Be(0xF6D6).CopyTo(head, 68); Be(0x10000).CopyTo(head, 72); Be(0xD32D).CopyTo(head, 76);
                return head.Concat(table).Concat(body).ToArray();
            }

            static byte[] AnimatedGif(Color[] colors, int[] delays)
            {
                List<byte> o = new List<byte>();
                for (int i = 0; i < colors.Length; i++)
                {
                    byte[] g;
                    using (Bitmap b = new Bitmap(64, 48)) using (Graphics gr = Graphics.FromImage(b)) using (MemoryStream m = new MemoryStream()) { gr.Clear(colors[i]); b.Save(m, ImageFormat.Gif); g = m.ToArray(); }
                    int table = 3 << ((g[10] & 7) + 1), p = 13 + table;
                    if (i == 0)
                    {
                        o.AddRange(Encoding.ASCII.GetBytes("GIF89a")); o.AddRange(g.Skip(6).Take(4)); o.AddRange(new byte[] { 0x70, 0, 0 });
                        o.AddRange(new byte[] { 0x21, 0xFF, 11 }); o.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0")); o.AddRange(new byte[] { 3, 1, 0, 0, 0 });
                    }
                    while (g[p] == 0x21) { p += 2; while (g[p] != 0) p += g[p] + 1; p++; }
                    o.AddRange(new byte[] { 0x21, 0xF9, 4, 0, (byte)delays[i], 0, 0, 0 });
                    o.AddRange(g.Skip(p).Take(9)); o.Add((byte)(0x80 | (g[10] & 7)));
                    o.AddRange(g.Skip(13).Take(table));
                    p += 10; int start = p++;
                    while (g[p] != 0) p += g[p] + 1;
                    o.AddRange(g.Skip(start).Take(p + 1 - start));
                }
                o.Add(0x3B);
                return o.ToArray();
            }

            public static void Create()
            {
                using (Bitmap q = Quad(300, 200))
                {
                    Jpeg(q, F("quad.jpg"), 95); Jpeg(q, F("pic with spaces é 写真.jpg"), 95);
                    q.Save(F("quad.png"), ImageFormat.Png); q.Save(F("quad.bmp"), ImageFormat.Bmp); q.Save(F("quad.tif"), ImageFormat.Tiff); q.Save(F("quad.gif"), ImageFormat.Gif);
                    // What a camera stores so that undoing orientation o gives the upright picture.
                    RotateFlipType[] stored = { RotateFlipType.RotateNoneFlipNone, RotateFlipType.RotateNoneFlipX, RotateFlipType.Rotate180FlipNone, RotateFlipType.Rotate180FlipX,
                        RotateFlipType.Rotate90FlipX, RotateFlipType.Rotate270FlipNone, RotateFlipType.Rotate270FlipX, RotateFlipType.Rotate90FlipNone };
                    for (int o = 1; o <= 8; o++)
                        using (Bitmap t = (Bitmap)q.Clone())
                        {
                            t.RotateFlip(stored[o - 1]);
                            PropertyItem p = (PropertyItem)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(PropertyItem));
                            p.Id = 0x112; p.Type = 3; p.Len = 2; p.Value = new byte[] { (byte)o, 0 };
                            t.SetPropertyItem(p);
                            Jpeg(t, F("orient" + o + ".jpg"), 95);
                        }
                }
                using (Bitmap a = new Bitmap(200, 200, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(a)) { g.Clear(Color.Transparent); g.CompositingMode = CompositingMode.SourceCopy; using (SolidBrush b = new SolidBrush(Color.FromArgb(128, 255, 0, 0))) g.FillRectangle(b, 50, 50, 100, 100); }
                    a.Save(F("alpha.png"), ImageFormat.Png);
                }
                File.Copy(Path.Combine(Path.GetDirectoryName(typeof(Tests).Assembly.Location), @"..\src\app.ico"), F("multi.ico"), true);
                File.WriteAllBytes(F("tiny.webp"), Convert.FromBase64String("UklGRiIAAABXRUJQVlA4IBYAAAAwAQCdASoBAAEADsD+JaQAA3AAAAAA"));
                File.WriteAllBytes(F("anim.gif"), AnimatedGif(new Color[] { Color.Red, Color.Lime, Color.Blue }, new int[] { 5, 0, 20 }));
                File.WriteAllBytes(F("empty.jpg"), new byte[0]);
                File.WriteAllText(F("text.jpg"), "This is not a picture at all.");
                using (Bitmap b = new Bitmap(100, 100, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(b)) g.Clear(Color.FromArgb(200, 60, 60));
                    Jpeg(b, F("p3.jpg"), 100);
                    byte[] j = File.ReadAllBytes(F("p3.jpg")), icc = P3Profile();
                    List<byte> seg = new List<byte> { 0xFF, 0xE2, (byte)((icc.Length + 16) >> 8), (byte)(icc.Length + 16) };
                    seg.AddRange(Encoding.ASCII.GetBytes("ICC_PROFILE\0")); seg.Add(1); seg.Add(1); seg.AddRange(icc);
                    int at = 2 + 2 + ((j[4] << 8) | j[5]);     // after the JFIF header
                    File.WriteAllBytes(F("p3.jpg"), j.Take(at).Concat(seg).Concat(j.Skip(at)).ToArray());
                }
                if (!File.Exists(F("huge.jpg")))
                {
                    using (Bitmap b = Photo(4032, 3024, 7)) { Jpeg(b, F("big.jpg"), 90); b.Save(F("big.png"), ImageFormat.Png); }
                    using (Bitmap b = Photo(10000, 7500, 9)) Jpeg(b, F("huge.jpg"), 88);
                }
                byte[] whole = File.ReadAllBytes(F("big.jpg")); File.WriteAllBytes(F("truncated.jpg"), whole.Take(whole.Length / 2).ToArray());
                whole = File.ReadAllBytes(F("big.png")); File.WriteAllBytes(F("truncated.png"), whole.Take(whole.Length / 2).ToArray());
                foreach (string n in new string[] { "big.jpg", "big.png", "huge.jpg" }) Console.WriteLine("  " + n + " " + (new FileInfo(F(n)).Length / 1048576.0).ToString("0.0") + " MB");
            }
        }
    }
}
