using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftPhoto
{
    /// <summary>
    /// Turns image files into pixels using the codecs built into Windows. Runs inside separate
    /// helper processes, so a file that crashes or hangs a codec cannot take the viewer down.
    /// </summary>
    internal sealed unsafe class Decoder : IDisposable
    {
        public const int ProtocolVersion = 0x53500001;

        IWICImagingFactory factory;
        MemoryMappedFile held;      // kept open until the viewer has opened its own handle

        // ---- helper process entry point -------------------------------------------

        public static int RunWorkerProcess()
        {
            Native.SetErrorMode(0x0001 | 0x0002 | 0x8000);   // never show crash or "insert disk" boxes
            int exit = 0;
            Thread t = new Thread(delegate() { exit = WorkerLoop(); });
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            t.Join();
            return exit;
        }

        static int WorkerLoop()
        {
            try
            {
                using (Decoder d = new Decoder())
                using (BinaryReader input = new BinaryReader(Console.OpenStandardInput()))
                using (BinaryWriter output = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput(), 8192)))
                {
                    output.Write(ProtocolVersion);
                    output.Flush();
                    while (true)
                    {
                        DecodeRequest q;
                        try { q = DecodeRequest.Read(input); }
                        catch (EndOfStreamException) { return 0; }     // viewer closed
                        if (q.Kind == JobKind.Release) { d.ReleaseHeld(); continue; }   // no reply
                        d.Handle(q).Write(output);
                    }
                }
            }
            catch (IOException) { return 0; }
            catch (Exception) { return 1; }
        }

        // ---- request handling -----------------------------------------------------

        public DecodeReply Handle(DecodeRequest q)
        {
            ReleaseHeld();
            try { return HandleOnce(q); }
            catch (OutOfMemoryException) { return DecodeReply.Fail(Wic.E_OUTOFMEMORY); }
            catch (WicException e) { return DecodeReply.Fail(e.Code); }
            catch (FileNotFoundException) { return DecodeReply.Fail(Wic.E_FILE_NOT_FOUND); }
            catch (DirectoryNotFoundException) { return DecodeReply.Fail(Wic.E_PATH_NOT_FOUND); }
            catch (UnauthorizedAccessException) { return DecodeReply.Fail(Wic.E_ACCESS_DENIED); }
            catch (Exception e) { return DecodeReply.Fail(Marshal.GetHRForException(e)); }
        }

        DecodeReply HandleOnce(DecodeRequest q)
        {
            FileInfo fi = new FileInfo(q.Path);
            if (!fi.Exists) throw new WicException(Wic.E_FILE_NOT_FOUND);
            if (fi.Length == 0) throw new WicException(Wic.E_EMPTY_FILE);

            List<object> coms = new List<object>();
            FileStream fallback = null;
            try
            {
                if (factory == null)
                    factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(Wic.ClsidFactory));

                IWICBitmapDecoder dec;
                int hr = factory.CreateDecoderFromFilename(q.Path, IntPtr.Zero, 0x80000000, 0, out dec);
                if (hr == Wic.E_SHARING)
                {
                    // Another program has the file open for writing: ask for it with relaxed sharing.
                    fallback = new FileStream(q.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    hr = factory.CreateDecoderFromFileHandle(fallback.SafeFileHandle.DangerousGetHandle(), IntPtr.Zero, 0, out dec);
                }
                Check(hr);
                coms.Add(dec);
                DecodeReply r = q.Kind == JobKind.Info ? ReadInfo(dec, fi, coms) : DecodeImage(dec, q, coms);
                r.Stamp = fi.LastWriteTimeUtc.Ticks;
                return r;
            }
            finally
            {
                // Release now, not at the next garbage collection, so the file is not left locked.
                for (int i = coms.Count - 1; i >= 0; i--)
                    if (coms[i] != null) Marshal.ReleaseComObject(coms[i]);
                if (fallback != null) fallback.Dispose();
            }
        }

        static void Check(int hr) { if (hr < 0) throw new WicException(hr); }

        static long FullSizeByteLimit()
        {
            if (IntPtr.Size == 4) return 160L << 20;
            return Math.Max(256L << 20, Math.Min(1536L << 20, Native.TotalPhysicalMemory() / 4));
        }

        DecodeReply DecodeImage(IWICBitmapDecoder dec, DecodeRequest q, List<object> coms)
        {
            Guid container;
            Check(dec.GetContainerFormat(out container));
            uint frameCount;
            Check(dec.GetFrameCount(out frameCount));
            if (frameCount == 0) throw new WicException(Wic.E_BAD_IMAGE);

            IWICBitmapFrameDecode frame = PickFrame(dec, container, frameCount, coms);
            uint uw, uh;
            Check(frame.GetSize(out uw, out uh));
            if (uw == 0 || uh == 0 || uw > 1000000 || uh > 1000000) throw new WicException(Wic.E_BAD_IMAGE);
            int sw = (int)uw, sh = (int)uh;

            DecodeReply r = new DecodeReply();
            r.Format = Wic.FormatName(container);
            r.Animated = container == Wic.Gif && frameCount > 1;

            if (q.Kind == JobKind.Anim)
            {
                if (!r.Animated) throw new WicException(Wic.E_BAD_IMAGE);
                DecodeGif(q.Path, r);
                return r;
            }

            int orient = ReadOrientation(frame);
            bool swap = orient >= 5;
            r.FullW = swap ? sh : sw;
            r.FullH = swap ? sw : sh;

            double scale = 1;
            if (q.Kind == JobKind.Preview)
                scale = Math.Min(1.0, Math.Min((double)Math.Max(1, q.MaxW) / r.FullW, (double)Math.Max(1, q.MaxH) / r.FullH));
            else if (q.Kind == JobKind.Thumb)   // fill the square, the strip crops the overhang
                scale = Math.Min(1.0, Math.Max((double)Math.Max(1, q.MaxW) / r.FullW, (double)Math.Max(1, q.MaxH) / r.FullH));

            // Giant photos are reduced so that they fit comfortably in memory.
            double bytes = (double)sw * sh * 4 * scale * scale * 1.34;
            double limit = FullSizeByteLimit();
            if (bytes > limit) scale *= Math.Sqrt(limit / bytes);

            for (int attempt = 0; ; attempt++)
            {
                int tw = Math.Max(1, (int)Math.Round(sw * scale)), th = Math.Max(1, (int)Math.Round(sh * scale));
                try
                {
                    DecodeStill(frame, r, sw, sh, tw, th, orient, q.Kind != JobKind.Thumb, coms);
                    return r;
                }
                catch (OutOfMemoryException) { if (attempt >= 3) throw; }
                catch (IOException) { if (attempt >= 3) throw new OutOfMemoryException(); }
                scale *= 0.5;    // not enough memory free: a smaller copy beats an error
            }
        }

        static IWICBitmapFrameDecode PickFrame(IWICBitmapDecoder dec, Guid container, uint count, List<object> coms)
        {
            IWICBitmapFrameDecode best;
            int hr = dec.GetFrame(0, out best);
            if (container != Wic.Ico || count < 2) { Check(hr); coms.Add(best); return best; }

            // Icons hold several sizes; show the biggest one.
            long bestArea = -1;
            uint w, h;
            if (hr >= 0) { coms.Add(best); if (best.GetSize(out w, out h) >= 0) bestArea = (long)w * h; }
            for (uint i = 1; i < Math.Min(count, 64); i++)
            {
                IWICBitmapFrameDecode f;
                if (dec.GetFrame(i, out f) < 0) continue;
                coms.Add(f);
                if (f.GetSize(out w, out h) >= 0 && (long)w * h > bestArea) { bestArea = (long)w * h; best = f; }
            }
            if (bestArea < 0) throw new WicException(Wic.E_BAD_IMAGE);
            return best;
        }

        // ---- still photos -----------------------------------------------------------

        void DecodeStill(IWICBitmapFrameDecode frame, DecodeReply r, int sw, int sh, int tw, int th, int orient, bool wantLevels, List<object> coms)
        {
            bool swap = orient >= 5;
            r.W = swap ? th : tw;
            r.H = swap ? tw : th;
            r.Levels = 1;
            if (wantLevels)
            {
                int w = r.W, h = r.H;
                while (Math.Min(w, h) >= 64 && r.Levels < 16) { PixelImage.LevelSize(ref w, ref h); r.Levels++; }
            }
            r.MapBytes = PixelImage.RequiredBytes(r.W, r.H, r.Levels, 1);

            string name = "Local\\SwiftPhoto-" + Guid.NewGuid().ToString("N");
            MemoryMappedFile map = MemoryMappedFile.CreateNew(name, r.MapBytes);
            bool ok = false;
            IntPtr temp = IntPtr.Zero;
            try
            {
                using (MemoryMappedViewAccessor view = map.CreateViewAccessor(0, 0))
                {
                    byte* basePtr = null;
                    view.SafeMemoryMappedViewHandle.AcquirePointer(ref basePtr);
                    try
                    {
                        long level0 = (long)tw * th * 4;
                        if (orient <= 1) CopyPixels(frame, sw, sh, tw, th, (IntPtr)basePtr, r, coms);
                        else
                        {
                            temp = Marshal.AllocHGlobal(new IntPtr(level0));
                            CopyPixels(frame, sw, sh, tw, th, temp, r, coms);
                            ApplyOrientation((uint*)temp, tw, th, (uint*)basePtr, r.W, r.H, orient);
                        }
                        r.Alpha = r.Format != "JPEG" && HasTransparency((uint*)basePtr, (long)r.W * r.H);

                        uint* src = (uint*)basePtr;
                        int w = r.W, h = r.H;
                        for (int i = 1; i < r.Levels; i++)
                        {
                            int nw = w, nh = h;
                            PixelImage.LevelSize(ref nw, ref nh);
                            uint* dst = src + (long)w * h;
                            HalveImage(src, w, dst, nw, nh);
                            src = dst; w = nw; h = nh;
                        }
                    }
                    finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
                }
                r.MapName = name;
                held = map;
                ok = true;
            }
            finally
            {
                if (temp != IntPtr.Zero) Marshal.FreeHGlobal(temp);
                if (!ok) map.Dispose();
            }
        }

        void CopyPixels(IWICBitmapFrameDecode frame, int sw, int sh, int tw, int th, IntPtr buf, DecodeReply r, List<object> coms)
        {
            uint stride = (uint)tw * 4, size = (uint)((long)tw * 4 * th);
            bool usedColor;
            IWICBitmapSource s = BuildPipeline(frame, sw, sh, tw, th, true, out usedColor, coms);
            int hr = s.CopyPixels(IntPtr.Zero, stride, size, buf);
            if (hr >= 0) return;
            if (usedColor)
            {
                s = BuildPipeline(frame, sw, sh, tw, th, false, out usedColor, coms);
                hr = s.CopyPixels(IntPtr.Zero, stride, size, buf);
                if (hr >= 0) return;
            }
            if (hr == Wic.E_OUTOFMEMORY) throw new OutOfMemoryException();

            // The file is damaged. Recover as many rows from the top as the codec can still read.
            uint* p = (uint*)buf;
            long n = (long)tw * th;
            for (long i = 0; i < n; i++) p[i] = 0xFF303030;
            s = BuildPipeline(frame, sw, sh, tw, th, false, out usedColor, coms);
            int band = Math.Max(1, th / 48), good = 0;
            int* rect = stackalloc int[4];
            for (int y = 0; y < th; y += band)
            {
                int rows = Math.Min(band, th - y);
                rect[0] = 0; rect[1] = y; rect[2] = tw; rect[3] = rows;
                if (s.CopyPixels((IntPtr)rect, stride, (uint)rows * stride, (IntPtr)((byte*)buf + (long)y * stride)) < 0) break;
                good += rows;
            }
            if (good == 0) throw new WicException(hr);
            r.Damaged = true;
        }

        IWICBitmapSource BuildPipeline(IWICBitmapFrameDecode frame, int sw, int sh, int tw, int th, bool color, out bool usedColor, List<object> coms)
        {
            Guid pf;
            Check(frame.GetPixelFormat(out pf));
            bool scale = tw != sw || th != sh;
            IWICBitmapSource s = (IWICBitmapSource)frame;
            usedColor = false;

            // Scaling straight off the decoder lets the JPEG codec skip most of the work.
            bool direct = pf == Wic.Bgr24 || pf == Wic.Bgr32 || pf == Wic.Rgb24 || pf == Wic.Gray8 || pf == Wic.Cmyk32;
            if (scale && direct) { s = Scale(s, tw, th, coms); scale = false; }
            if (color)
            {
                IWICBitmapSource c = TryColorTransform(frame, s, pf, coms);
                if (c != null) { s = c; usedColor = true; }
            }
            s = Convert(s, Wic.Pbgra32, coms);
            if (scale) s = Scale(s, tw, th, coms);
            return s;
        }

        IWICBitmapSource Scale(IWICBitmapSource s, int w, int h, List<object> coms)
        {
            IWICBitmapScaler x;
            Check(factory.CreateBitmapScaler(out x));
            coms.Add(x);
            Check(x.Initialize(s, (uint)w, (uint)h, 3));    // 3 = Fant, an area-averaging filter
            return (IWICBitmapSource)x;
        }

        IWICBitmapSource Convert(IWICBitmapSource s, Guid format, List<object> coms)
        {
            Guid have;
            Check(s.GetPixelFormat(out have));
            if (have == format) return s;
            IWICFormatConverter x;
            Check(factory.CreateFormatConverter(out x));
            coms.Add(x);
            Check(x.Initialize(s, ref format, 0, IntPtr.Zero, 0, 0));
            return (IWICBitmapSource)x;
        }

        /// <summary>Photos tagged Display P3, Adobe RGB and so on are converted to sRGB so colours look right.</summary>
        IWICBitmapSource TryColorTransform(IWICBitmapFrameDecode frame, IWICBitmapSource s, Guid pf, List<object> coms)
        {
            try
            {
                if (pf == Wic.Gray8) return null;
                uint n;
                if (frame.GetColorContexts(0, null, out n) < 0 || n == 0) return null;
                n = Math.Min(n, 8);
                IWICColorContext[] ctx = new IWICColorContext[n];
                IntPtr[] raw = new IntPtr[n];
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        Check(factory.CreateColorContext(out ctx[i]));
                        coms.Add(ctx[i]);
                        raw[i] = Marshal.GetComInterfaceForObject(ctx[i], typeof(IWICColorContext));
                    }
                    uint got;
                    if (frame.GetColorContexts(n, raw, out got) < 0) return null;
                }
                finally { foreach (IntPtr p in raw) if (p != IntPtr.Zero) Marshal.Release(p); }

                IWICColorContext use = null;
                bool cmyk = pf == Wic.Cmyk32;
                foreach (IWICColorContext c in ctx)
                {
                    int type;
                    if (c.GetContextType(out type) < 0) continue;
                    if (type == 1)
                    {
                        uint size;
                        if (c.GetProfileBytes(0, null, out size) < 0 || size < 132 || size > 16 << 20) continue;
                        byte[] icc = new byte[size];
                        if (c.GetProfileBytes(size, icc, out size) < 0) continue;
                        string space = System.Text.Encoding.ASCII.GetString(icc, 16, 4);
                        if (space != (cmyk ? "CMYK" : "RGB ")) continue;
                        if (!cmyk && IsSrgb(icc)) return null;
                        use = c;
                        break;
                    }
                    uint exif;
                    if (type == 2 && !cmyk && c.GetExifColorSpace(out exif) >= 0 && exif == 2) use = c;   // Adobe RGB
                }
                if (use == null) return null;

                IWICColorContext srgb;
                Check(factory.CreateColorContext(out srgb));
                coms.Add(srgb);
                Check(srgb.InitializeFromExifColorSpace(1));

                Guid outFormat = pf == Wic.Bgr24 || cmyk ? Wic.Bgr24 : Wic.Bgra32;
                if (pf != Wic.Bgr24 && pf != Wic.Bgra32 && !cmyk) s = Convert(s, Wic.Bgra32, coms);
                IWICColorTransform t;
                Check(factory.CreateColorTransformer(out t));
                coms.Add(t);
                Check(t.Initialize(s, use, srgb, ref outFormat));
                return (IWICBitmapSource)t;
            }
            catch (WicException) { return null; }       // colours slightly off is better than no photo
            catch (COMException) { return null; }
            catch (ArgumentException) { return null; }
        }

        static bool IsSrgb(byte[] icc)
        {
            int end = Math.Min(icc.Length, 4096) - 8;
            for (int i = 128; i < end; i++)
            {
                if (icc[i] != 's') continue;
                if (icc[i + 1] == 'R' && icc[i + 2] == 'G' && icc[i + 3] == 'B') return true;
                if (icc[i + 1] == 0 && icc[i + 2] == 'R' && icc[i + 4] == 'G' && icc[i + 6] == 'B') return true;
            }
            return false;
        }

        // ---- animated GIF -------------------------------------------------------------

        [MethodImpl(MethodImplOptions.NoInlining)]
        void DecodeGif(string path, DecodeReply r)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (System.Drawing.Image img = System.Drawing.Image.FromStream(fs, false, false))
            {
                System.Drawing.Imaging.FrameDimension dim = System.Drawing.Imaging.FrameDimension.Time;
                int frames = Math.Min(img.GetFrameCount(dim), 20000);
                int w = img.Width, h = img.Height;
                if (frames < 1 || w < 1 || h < 1) throw new WicException(Wic.E_BAD_IMAGE);

                double limit = IntPtr.Size == 4 ? 96L << 20 : Math.Min(512L << 20, FullSizeByteLimit());
                double need = (double)w * h * 4 * frames;
                double scale = need > limit ? Math.Sqrt(limit / need) : 1;
                int tw = Math.Max(1, (int)(w * scale)), th = Math.Max(1, (int)(h * scale));

                int[] delays = new int[frames];
                byte[] raw = null;
                try { raw = img.GetPropertyItem(0x5100).Value; } catch (ArgumentException) { }
                for (int i = 0; i < frames; i++)
                {
                    int d = raw != null && raw.Length >= i * 4 + 4 ? BitConverter.ToInt32(raw, i * 4) : 10;
                    delays[i] = d < 2 || d > 100000 ? 100 : d * 10;     // browsers treat 0-1 as "use 100 ms"
                }

                r.FullW = w; r.FullH = h; r.W = tw; r.H = th;
                r.Levels = 1; r.Frames = frames; r.Delays = delays; r.Alpha = true;
                long frameBytes = (long)tw * th * 4;
                r.MapBytes = frameBytes * frames;
                string name = "Local\\SwiftPhoto-" + Guid.NewGuid().ToString("N");
                MemoryMappedFile map;
                try { map = MemoryMappedFile.CreateNew(name, r.MapBytes); }
                catch (IOException) { throw new OutOfMemoryException(); }
                bool ok = false;
                try
                {
                    using (MemoryMappedViewAccessor view = map.CreateViewAccessor(0, 0))
                    {
                        byte* p = null;
                        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
                        try
                        {
                            bool alpha = false;
                            for (int i = 0; i < frames; i++)
                            {
                                img.SelectActiveFrame(dim, i);
                                using (System.Drawing.Bitmap b = new System.Drawing.Bitmap(tw, th, tw * 4, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, (IntPtr)(p + i * frameBytes)))
                                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(b))
                                {
                                    g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                                    g.InterpolationMode = scale < 1 ? System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear
                                                                    : System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                                    g.DrawImage(img, new System.Drawing.Rectangle(0, 0, tw, th), 0, 0, w, h, System.Drawing.GraphicsUnit.Pixel);
                                }
                                if (!alpha) alpha = HasTransparency((uint*)(p + i * frameBytes), (long)tw * th);
                            }
                            r.Alpha = alpha;
                        }
                        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
                    }
                    r.MapName = name;
                    held = map;
                    ok = true;
                }
                finally { if (!ok) map.Dispose(); }
            }
        }

        // ---- pixel helpers --------------------------------------------------------------

        static bool HasTransparency(uint* p, long n)
        {
            long i = 0;
            for (; i + 8 <= n; i += 8)
            {
                uint a = p[i] & p[i + 1] & p[i + 2] & p[i + 3] & p[i + 4] & p[i + 5] & p[i + 6] & p[i + 7];
                if (a < 0xFF000000) return true;
            }
            for (; i < n; i++) if (p[i] < 0xFF000000) return true;
            return false;
        }

        static void HalveImage(uint* src, int sw, uint* dst, int dw, int dh)
        {
            // A 1-pixel-wide or 1-pixel-high source repeats its only column or row.
            int right = sw > 1 ? 1 : 0;
            IntPtr s0 = (IntPtr)src, d0 = (IntPtr)dst;
            Action<int> row = delegate(int y)
            {
                uint* a = (uint*)s0 + (long)y * 2 * sw;
                uint* b = a + sw;
                uint* d = (uint*)d0 + (long)y * dw;
                for (int x = 0; x < dw; x++, a += 2, b += 2)
                {
                    uint p0 = a[0], p1 = a[right], p2 = b[0], p3 = b[right];
                    uint rb = (p0 & 0xFF00FF) + (p1 & 0xFF00FF) + (p2 & 0xFF00FF) + (p3 & 0xFF00FF) + 0x020002;
                    uint ag = ((p0 >> 8) & 0xFF00FF) + ((p1 >> 8) & 0xFF00FF) + ((p2 >> 8) & 0xFF00FF) + ((p3 >> 8) & 0xFF00FF) + 0x020002;
                    d[x] = ((rb >> 2) & 0xFF00FF) | (((ag >> 2) & 0xFF00FF) << 8);
                }
            };
            if ((long)dw * dh < 65536) for (int y = 0; y < dh; y++) row(y);
            else Parallel.For(0, dh, row);
        }

        internal static void ApplyOrientation(uint* src, int sw, int sh, uint* dst, int dw, int dh, int o)
        {
            long o00 = SourceOffset(0, 0, sw, sh, o);
            long dx = SourceOffset(1, 0, sw, sh, o) - o00, dy = SourceOffset(0, 1, sw, sh, o) - o00;
            IntPtr s0 = (IntPtr)src, d0 = (IntPtr)dst;
            const int T = 64;
            Parallel.For(0, (dh + T - 1) / T, delegate(int tile)
            {
                uint* s = (uint*)s0;
                uint* d = (uint*)d0;
                int y0 = tile * T, y1 = Math.Min(dh, y0 + T);
                for (int x0 = 0; x0 < dw; x0 += T)
                {
                    int x1 = Math.Min(dw, x0 + T);
                    for (int y = y0; y < y1; y++)
                    {
                        uint* p = s + (o00 + x0 * dx + y * dy);
                        uint* q = d + (long)y * dw;
                        for (int x = x0; x < x1; x++, p += dx) q[x] = *p;
                    }
                }
            });
        }

        static long SourceOffset(int x, int y, int sw, int sh, int o)
        {
            long sx, sy;
            switch (o)
            {
                case 2: sx = sw - 1 - x; sy = y; break;
                case 3: sx = sw - 1 - x; sy = sh - 1 - y; break;
                case 4: sx = x; sy = sh - 1 - y; break;
                case 5: sx = y; sy = x; break;
                case 6: sx = y; sy = sh - 1 - x; break;
                case 7: sx = sw - 1 - y; sy = sh - 1 - x; break;
                case 8: sx = sw - 1 - y; sy = x; break;
                default: sx = x; sy = y; break;
            }
            return sy * sw + sx;
        }

        // ---- metadata --------------------------------------------------------------------

        static int ReadOrientation(IWICBitmapFrameDecode frame)
        {
            IWICMetadataQueryReader m;
            if (frame.GetMetadataQueryReader(out m) < 0 || m == null) return 1;
            try
            {
                object v = ReadMeta(m, "System.Photo.Orientation");
                int o = v is double ? (int)(double)v : 1;
                return o >= 1 && o <= 8 ? o : 1;
            }
            finally { Marshal.ReleaseComObject(m); }
        }

        /// <summary>Returns a double, string or DateTime, or null when the photo has no such value.</summary>
        static object ReadMeta(IWICMetadataQueryReader m, string name)
        {
            byte* pv = stackalloc byte[24];
            for (int i = 0; i < 24; i++) pv[i] = 0;
            if (m.GetMetadataByName(name, (IntPtr)pv) < 0) return null;
            try
            {
                byte* v = pv + 8;
                switch (*(ushort*)pv)
                {
                    case 17: return (double)*v;
                    case 2: return (double)*(short*)v;
                    case 18: return (double)*(ushort*)v;
                    case 3: case 22: return (double)*(int*)v;
                    case 19: case 23: return (double)*(uint*)v;
                    case 4: return (double)*(float*)v;
                    case 5: return *(double*)v;
                    case 21: return (double)*(ulong*)v;
                    case 30: return Marshal.PtrToStringAnsi(*(IntPtr*)v);
                    case 31: return Marshal.PtrToStringUni(*(IntPtr*)v);
                    case 64: return DateTime.FromFileTime(*(long*)v);
                    case 0x1000 | 18:
                        if (*(uint*)v > 0) return (double)**(ushort**)(v + IntPtr.Size);
                        return null;
                }
                return null;
            }
            catch (ArgumentOutOfRangeException) { return null; }
            finally { Native.PropVariantClear((IntPtr)pv); }
        }

        static DecodeReply ReadInfo(IWICBitmapDecoder dec, FileInfo fi, List<object> coms)
        {
            DecodeReply r = new DecodeReply();
            Guid container;
            Check(dec.GetContainerFormat(out container));
            uint count;
            Check(dec.GetFrameCount(out count));
            IWICBitmapFrameDecode frame = PickFrame(dec, container, count, coms);
            uint w, h;
            Check(frame.GetSize(out w, out h));
            int o = ReadOrientation(frame);
            if (o >= 5) { uint t = w; w = h; h = t; }

            CultureInfo c = CultureInfo.CurrentCulture;
            List<string> lines = new List<string>();
            lines.Add("Name\t" + fi.Name);
            lines.Add("Size\t" + string.Format(c, "{0:N0} × {1:N0}  ({2:0.#} MP)", w, h, w * (double)h / 1e6));
            lines.Add("File\t" + FormatBytes(fi.Length) + "  " + Wic.FormatName(container));
            lines.Add("Modified\t" + fi.LastWriteTime.ToString("g", c));

            IWICMetadataQueryReader m;
            if (frame.GetMetadataQueryReader(out m) >= 0 && m != null)
            {
                coms.Add(m);
                object v = ReadMeta(m, "System.Photo.DateTaken");
                if (v is DateTime) lines.Add("Taken\t" + ((DateTime)v).ToString("g", c));
                string make = ReadMeta(m, "System.Photo.CameraManufacturer") as string;
                string model = ReadMeta(m, "System.Photo.CameraModel") as string;
                string camera = ((make ?? "").Trim() + " " + (model ?? "").Trim()).Trim();
                if (!string.IsNullOrEmpty(make) && !string.IsNullOrEmpty(model) && model.StartsWith(make.Trim(), StringComparison.OrdinalIgnoreCase)) camera = model.Trim();
                if (camera.Length > 0) lines.Add("Camera\t" + camera);

                List<string> exp = new List<string>();
                v = ReadMeta(m, "System.Photo.ExposureTime");
                if (v is double && (double)v > 0)
                    exp.Add((double)v < 0.4 ? "1/" + Math.Round(1 / (double)v).ToString(c) + " s" : ((double)v).ToString("0.#", c) + " s");
                v = ReadMeta(m, "System.Photo.FNumber");
                if (v is double && (double)v > 0) exp.Add("f/" + ((double)v).ToString("0.#", c));
                v = ReadMeta(m, "System.Photo.ISOSpeed");
                if (v is double && (double)v > 0) exp.Add("ISO " + ((double)v).ToString("0", c));
                v = ReadMeta(m, "System.Photo.FocalLength");
                if (v is double && (double)v > 0) exp.Add(((double)v).ToString("0.#", c) + " mm");
                if (exp.Count > 0) lines.Add("Exposure\t" + string.Join("   ", exp.ToArray()));
            }
            lines.Add("Folder\t" + fi.DirectoryName);
            r.Info = lines.ToArray();
            return r;
        }

        static string FormatBytes(long b)
        {
            if (b < 1024) return b + " bytes";
            if (b < 1 << 20) return (b / 1024.0).ToString("0.#") + " KB";
            if (b < 1L << 30) return (b / 1048576.0).ToString("0.#") + " MB";
            return (b / 1073741824.0).ToString("0.##") + " GB";
        }

        public void ReleaseHeld()
        {
            if (held != null) { held.Dispose(); held = null; }
        }

        public void Dispose()
        {
            ReleaseHeld();
            if (factory != null) { Marshal.ReleaseComObject(factory); factory = null; }
        }
    }
}
