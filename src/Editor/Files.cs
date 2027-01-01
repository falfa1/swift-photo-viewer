using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace SwiftPhoto.Editing
{
    /// <summary>An error whose message is written for the user.</summary>
    internal sealed class FriendlyException : Exception { public FriendlyException(string m) : base(m) { } }

    internal static unsafe class Files
    {
        public const string ProjectExt = ".sphoto";
        public static long MaxPixels { get { return IntPtr.Size == 4 ? 30000000 : Math.Max(40000000, Math.Min(400000000, Native.TotalPhysicalMemory() / 40)); } }
        public const int MaxSide = 30000;

        public static bool IsProject(string path) { return path.EndsWith(ProjectExt, StringComparison.OrdinalIgnoreCase); }
        public static bool IsPsd(string path) { return path.EndsWith(".psd", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".psb", StringComparison.OrdinalIgnoreCase); }

        public static void CheckSize(long w, long h)
        {
            if (w < 1 || h < 1) throw new FriendlyException("The picture needs to be at least 1 pixel wide and high.");
            if (w > MaxSide || h > MaxSide || w * h > MaxPixels) throw new FriendlyException("That picture would be too large to edit on this PC. The limit is " + MaxPixels / 1000000 + " megapixels and " + MaxSide.ToString("N0") + " pixels per side.");
        }

        // ---- opening ---------------------------------------------------------------------------------------------

        /// <param name="note">something the user should know about how it was opened, or null</param>
        public static DocState Open(string path, out string note)
        {
            note = null;
            if (IsProject(path)) using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16)) return ReadProject(f);
            if (IsPsd(path)) return Psd.Read(File.ReadAllBytes(path), out note);
            Raster r = OpenPhoto(path, out note);
            DocState s = new DocState { W = r.W, H = r.H };
            s.Layers = new Layer[] { Layer.FromRaster("Background", s.Area, r) };
            return s;
        }

        /// <summary>Opens a photo in a helper process, the same way the viewer does, so a damaged file can't do harm.</summary>
        public static Raster OpenPhoto(string path, out string note)
        {
            note = null;
            using (DecodeService svc = new DecodeService(HelperExe ?? System.Reflection.Assembly.GetExecutingAssembly().Location))
            using (AutoResetEvent ready = new AutoResetEvent(false))
            {
                svc.ResultReady = delegate { try { ready.Set(); } catch (ObjectDisposedException) { } };
                svc.SetWanted(new List<Job> { new Job(JobKind.Full, path, 0, 0, true) });
                JobResult r;
                long end = Clock.Ms + DecodeService.TimeoutMs * 2 + 10000;
                while (!svc.TryGetResult(out r)) { if (Clock.Ms > end) throw new FriendlyException("This photo took too long to open."); ready.WaitOne(100); }
                svc.ResultReady = null;
                if (r.Image == null)
                {
                    string codec;
                    string why = ViewerForm.Explain(r.Reply.Error, path, out codec);
                    throw new FriendlyException(codec == null ? why : why + " Look for \"" + codec + "\" in the Microsoft Store.");
                }
                using (r.Image)
                {
                    PixelImage img = r.Image;
                    int w, h;
                    uint* p = img.GetPixels(0, 0, out w, out h);
                    if (w > MaxSide || h > MaxSide || (long)w * h > MaxPixels) CheckSize(w, h);
                    if (!img.IsFullSize) note = "This photo is so large that it was opened at a reduced size of " + w + " × " + h + ".";
                    else if (img.Animated) note = "Only the first picture of this animation was opened.";
                    Raster o = new Raster(w, h);
                    IntPtr src = (IntPtr)p;
                    Par.Rows(h, Cancel.Never, delegate(int from, int to) { uint* q = (uint*)src; for (long i = (long)from * w; i < (long)to * w; i++) o.P[i] = Compositor.Unmultiply(q[i]); });
                    return o;
                }
            }
        }
        internal static string HelperExe;       // set by the test program

        public static Raster FromBitmap(Image img)
        {
            CheckSize(img.Width, img.Height);
            Raster r = new Raster(img.Width, img.Height);
            using (Bitmap b = new Bitmap(r.W, r.H, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(b)) { g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; g.DrawImage(img, new Rectangle(0, 0, r.W, r.H), 0, 0, r.W, r.H, GraphicsUnit.Pixel); }
                BitmapData d = b.LockBits(new Rectangle(0, 0, r.W, r.H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { for (int y = 0; y < r.H; y++) { uint* p = (uint*)((byte*)d.Scan0 + (long)y * d.Stride); for (int x = 0; x < r.W; x++) r.P[y * r.W + x] = p[x]; } }
                finally { b.UnlockBits(d); }
            }
            return r;
        }

        public static Bitmap ToBitmap(Raster r, bool opaque)
        {
            Bitmap b = new Bitmap(r.W, r.H, opaque ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppArgb);
            BitmapData d = b.LockBits(new Rectangle(0, 0, r.W, r.H), ImageLockMode.WriteOnly, b.PixelFormat);
            try
            {
                IntPtr at = d.Scan0; int stride = d.Stride;
                Par.Rows(r.H, Cancel.Never, delegate(int from, int to)
                {
                    for (int y = from; y < to; y++)
                    {
                        byte* p = (byte*)at + (long)y * stride;
                        if (!opaque) { uint* q = (uint*)p; for (int x = 0; x < r.W; x++) q[x] = r.P[y * r.W + x]; continue; }
                        for (int x = 0; x < r.W; x++, p += 3)
                        {   // see-through areas become white, as in a print
                            uint v = r.P[y * r.W + x], a = v >> 24, w = 255 * (255 - a);
                            p[0] = (byte)Compositor.Div255((v & 255) * a + w); p[1] = (byte)Compositor.Div255((v >> 8 & 255) * a + w); p[2] = (byte)Compositor.Div255((v >> 16 & 255) * a + w);
                        }
                    }
                });
            }
            finally { b.UnlockBits(d); }
            return b;
        }

        // ---- saving ------------------------------------------------------------------------------------------------

        /// <summary>Writes next to the target first and only then swaps it in, so a failed save never harms an existing file.</summary>
        static void Safely(string path, Action<string> write)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                write(temp);
                if (new FileInfo(temp).Length == 0) throw new IOException("Nothing was written");
                if (!File.Exists(path)) { File.Move(temp, path); return; }
                try { File.Replace(temp, path, null); }
                catch (IOException) { if (!File.Exists(temp)) throw; File.Copy(temp, path, true); }     // some network and USB drives can't swap files
            }
            finally { try { File.Delete(temp); } catch (Exception) { } }
        }

        /// <param name="details">photo to copy camera details from, or null</param>
        public static void Save(DocState s, string path, int quality, string details)
        {
            if (IsProject(path)) { Safely(path, delegate(string t) { using (FileStream f = new FileStream(t, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16)) WriteProject(s, f); }); return; }
            if (IsPsd(path)) { Safely(path, delegate(string t) { File.WriteAllBytes(t, Psd.Write(s)); }); return; }
            string ext = Path.GetExtension(path).ToLowerInvariant();
            string mime = ext == ".png" ? "image/png" : ext == ".tif" || ext == ".tiff" ? "image/tiff" : ext == ".bmp" ? "image/bmp" : ext == ".jpg" || ext == ".jpeg" || ext == ".jpe" || ext == ".jfif" ? "image/jpeg" : null;
            if (mime == null) throw new FriendlyException("Pictures can't be saved as " + ext + ". Choose JPEG, PNG, TIFF, BMP, PSD or a Swift Photo project.");
            ImageCodecInfo codec = null;
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == mime) codec = c;
            List<PropertyItem> keep = details == null || mime == "image/bmp" || mime == "image/png" ? null : ReadDetails(details);
            Raster flat = Compositor.Flatten(s, s.Area);
            bool opaque = mime == "image/jpeg" || mime == "image/bmp";
            if (!opaque) { opaque = true; foreach (uint p in flat.P) if (p >> 24 != 255) { opaque = false; break; } }
            using (Bitmap b = ToBitmap(flat, opaque))
            using (EncoderParameters ep = new EncoderParameters(1))
            {
                flat = null;
                if (keep != null) foreach (PropertyItem i in keep) try { b.SetPropertyItem(i); } catch (ArgumentException) { }
                ep.Param[0] = mime == "image/tiff" ? new EncoderParameter(System.Drawing.Imaging.Encoder.Compression, (long)EncoderValue.CompressionLZW) : new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Max(1, Math.Min(100, quality)));
                Safely(path, delegate(string t) { b.Save(t, codec, mime == "image/jpeg" || mime == "image/tiff" ? ep : null); });
            }
        }

        /// <summary>Camera, date, place and author. Left out: rotation (already applied), old thumbnails and colour profiles.</summary>
        static List<PropertyItem> ReadDetails(string path)
        {
            List<PropertyItem> keep = new List<PropertyItem>();
            string e = Path.GetExtension(path).ToLowerInvariant();
            if (e != ".jpg" && e != ".jpeg" && e != ".jpe" && e != ".jfif" && e != ".tif" && e != ".tiff") return keep;
            try
            {
                using (FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (Image img = Image.FromStream(f, false, false))
                    foreach (PropertyItem p in img.PropertyItems)
                    {
                        int id = p.Id;
                        bool wanted = id <= 0x1F || id == 0x10E || id == 0x10F || id == 0x110 || id == 0x132 || id == 0x13B || id == 0x8298 || (id >= 0x829A && id <= 0x9292 && id != 0x8773) || id == 0xA20E || id == 0xA20F || id == 0xA210 || (id >= 0xA217 && id <= 0xA435);
                        if (wanted && p.Len < 60000) keep.Add(p);
                    }
            }
            catch (Exception x) { Log.Write("Photo details not read: " + x.Message); }
            return keep;
        }

        // ---- the project format: everything stays editable --------------------------------------------------------------

        const string Magic = "SwiftPhoto project\n";

        public static void WriteProject(DocState s, Stream f)
        {
            BinaryWriter w = new BinaryWriter(f);
            w.Write(Encoding.ASCII.GetBytes(Magic));
            w.Write(1);
            w.Write(s.W); w.Write(s.H); w.Write(s.Active); w.Write(s.Layers.Length);
            foreach (Layer l in s.Layers)
            {
                w.Write(l.Name); w.Write(l.Visible); w.Write(l.Clip); w.Write(l.MaskOn); w.Write(l.Opacity); w.Write((int)l.Mode); w.Write(l.X); w.Write(l.Y);
                w.Write(l.Adjust == null ? "" : l.Adjust.Def.Id); w.Write(l.Adjust == null ? "" : l.Adjust.V.Save());
                w.Write(l.Text == null ? "" : SaveText(l.Text));
                List<KeyValuePair<long, byte[]>> t = new List<KeyValuePair<long, byte[]>>();
                foreach (KeyValuePair<long, uint[]> k in l.Px.Tiles) t.Add(new KeyValuePair<long, byte[]>(k.Key, null));
                uint[][] raw = new uint[t.Count][];
                for (int i = 0; i < raw.Length; i++) raw[i] = l.Px.Get(Tile.X(t[i].Key), Tile.Y(t[i].Key));
                WriteTiles(w, t, delegate(int i) { byte[] b = new byte[Tile.Count * 4]; Buffer.BlockCopy(raw[i], 0, b, 0, b.Length); return b; });
                w.Write(l.Mask != null);
                if (l.Mask != null) { w.Write(l.Mask.Outside); WriteMask(w, l.Mask); }
            }
            w.Write(s.Sel != null);
            if (s.Sel != null) WriteMask(w, s.Sel);
            w.Flush();
        }

        static void WriteMask(BinaryWriter w, MaskMap m) { List<KeyValuePair<long, byte[]>> t = new List<KeyValuePair<long, byte[]>>(m.Tiles); WriteTiles(w, t, delegate(int i) { return t[i].Value; }); }

        static void WriteTiles(BinaryWriter w, List<KeyValuePair<long, byte[]>> t, Func<int, byte[]> data)
        {
            w.Write(t.Count);
            const int Batch = 256;
            for (int from = 0; from < t.Count; from += Batch)
            {
                int n = Math.Min(Batch, t.Count - from), at = from;
                byte[][] z = new byte[n][];
                Par.Rows(n, 4, Cancel.Never, delegate(int a, int b)
                { for (int i = a; i < b; i++) using (MemoryStream m = new MemoryStream()) { using (DeflateStream d = new DeflateStream(m, CompressionLevel.Fastest, true)) { byte[] q = data(at + i); d.Write(q, 0, q.Length); } z[i] = m.ToArray(); } });
                for (int i = 0; i < n; i++) { w.Write(t[from + i].Key); w.Write(z[i].Length); w.Write(z[i]); }
            }
        }

        static void ReadTiles(BinaryReader r, int size, Action<int, int, byte[]> put)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > 2000000) throw new InvalidDataException();
            const int Batch = 256;
            for (int from = 0; from < count; from += Batch)
            {
                int n = Math.Min(Batch, count - from);
                long[] key = new long[n]; byte[][] z = new byte[n][], o = new byte[n][];
                for (int i = 0; i < n; i++)
                {
                    key[i] = r.ReadInt64(); int len = r.ReadInt32();
                    if (len < 0 || len > 200000 || Math.Abs((long)Tile.X(key[i])) > 100000 || Math.Abs((long)Tile.Y(key[i])) > 100000) throw new InvalidDataException();
                    z[i] = r.ReadBytes(len);
                    if (z[i].Length != len) throw new EndOfStreamException();
                }
                bool bad = false;
                Par.Rows(n, 4, Cancel.Never, delegate(int a, int b)
                {
                    for (int i = a; i < b; i++)
                        try
                        {
                            byte[] q = new byte[size]; int at = 0, got;
                            using (DeflateStream d = new DeflateStream(new MemoryStream(z[i]), CompressionMode.Decompress)) while (at < size && (got = d.Read(q, at, size - at)) > 0) at += got;
                            if (at == size) o[i] = q; else bad = true;
                        }
                        catch (InvalidDataException) { bad = true; }
                });
                if (bad) throw new InvalidDataException();
                for (int i = 0; i < n; i++) put(Tile.X(key[i]), Tile.Y(key[i]), o[i]);
            }
        }

        static MaskMap ReadMask(BinaryReader r, byte outside) { MaskMap m = (outside == 0 ? MaskMap.None : MaskMap.All).Edit(); ReadTiles(r, Tile.Count, delegate(int x, int y, byte[] b) { m.Set(x, y, b); }); return m.Done(); }

        public static DocState ReadProject(Stream f)
        {
            try
            {
                BinaryReader r = new BinaryReader(f);
                if (Encoding.ASCII.GetString(r.ReadBytes(Magic.Length)) != Magic) throw new InvalidDataException();
                if (r.ReadInt32() != 1) throw new FriendlyException("This project was made with a newer version of Swift Photo Viewer.");
                DocState s = new DocState { W = r.ReadInt32(), H = r.ReadInt32(), Active = r.ReadInt32() };
                int n = r.ReadInt32();
                if (n < 1 || n > 10000) throw new InvalidDataException();
                CheckSize(s.W, s.H);
                List<Layer> layers = new List<Layer>();
                for (int i = 0; i < n; i++)
                {
                    Layer l = new Layer { Name = r.ReadString(), Visible = r.ReadBoolean(), Clip = r.ReadBoolean(), MaskOn = r.ReadBoolean(), Opacity = Math.Max(0, Math.Min(100, r.ReadInt32())) };
                    int mode = r.ReadInt32();
                    l.Mode = mode >= 0 && mode < Compositor.BlendNames.Length ? (Blend)mode : Blend.Normal;
                    l.X = r.ReadInt32(); l.Y = r.ReadInt32();
                    if (Math.Abs((long)l.X) > 1000000 || Math.Abs((long)l.Y) > 1000000) throw new InvalidDataException();
                    string id = r.ReadString(), v = r.ReadString(), text = r.ReadString();
                    AdjustDef def = id.Length == 0 ? null : Adjusts.Find(id);
                    if (id.Length > 0 && def == null) throw new InvalidDataException();
                    if (def != null) l.Adjust = new Adjust(def, Values.Load(v));
                    if (text.Length > 0) l.Text = LoadText(text);
                    PixelMap m = PixelMap.Empty.Edit();
                    ReadTiles(r, Tile.Count * 4, delegate(int x, int y, byte[] b) { uint[] t = new uint[Tile.Count]; Buffer.BlockCopy(b, 0, t, 0, b.Length); m.Set(x, y, t); });
                    l.Px = m.Done();
                    if (r.ReadBoolean()) { byte o = r.ReadByte(); l.Mask = ReadMask(r, o == 0 ? (byte)0 : (byte)255); }
                    layers.Add(l);
                }
                if (r.ReadBoolean()) s.Sel = ReadMask(r, 0);
                if (s.Sel != null && s.Sel.Bounds().IsEmpty) s.Sel = null;
                s.Layers = layers.ToArray();
                s.Active = Math.Max(0, Math.Min(s.Layers.Length - 1, s.Active));
                return s;
            }
            catch (FriendlyException) { throw; }
            catch (OutOfMemoryException) { throw; }
            catch (Exception e) { Log.Write("Project: " + e.Message); throw new FriendlyException("This project file is damaged or isn't a Swift Photo project."); }
        }

        static string SaveText(TextSpec t)
        {
            return new Values().Set("size", t.Size).Set("spacing", t.Spacing).Set("b", t.Bold ? 1 : 0).Set("i", t.Italic ? 1 : 0).Set("u", t.Underline ? 1 : 0).Set("align", t.Align).Set("color", t.Color).Set("x", t.X).Set("y", t.Y).Set("text", t.Text).Set("font", t.Font).Save();
        }
        static TextSpec LoadText(string s)
        {
            Values v = Values.Load(s);
            return new TextSpec { Text = v.Text("text"), Font = v.Text("font"), Size = Math.Max(1, Math.Min(5000, v["size"])), Spacing = Math.Max(10, Math.Min(500, v["spacing"])), Bold = v.On("b"), Italic = v.On("i"), Underline = v.On("u"), Align = Math.Max(0, Math.Min(2, v.Int("align"))), Color = v.Color("color"), X = v.Int("x"), Y = v.Int("y") };
        }
    }

    /// <summary>Photoshop files: reads and writes layers, names, visibility, opacity, blend modes, masks and clipping.</summary>
    internal static class Psd
    {
        static readonly string[] Keys = { "norm", "dark", "mul ", "idiv", "lbrn", "dkCl", "lite", "scrn", "div ", "lddg", "lgCl", "over", "sLit", "hLit", "vLit", "lLit", "pLit", "hMix", "diff", "smud", "fsub", "fdiv", "hue ", "sat ", "colr", "lum " };

        sealed class In
        {
            public readonly byte[] B; public long P;
            public In(byte[] b) { B = b; }
            public void Need(long n) { if (n < 0 || P + n > B.Length || P < 0) throw new InvalidDataException(); }
            public int U8() { Need(1); return B[P++]; }
            public int U16() { Need(2); int v = B[P] << 8 | B[P + 1]; P += 2; return v; }
            public int I16() { return (short)U16(); }
            public int I32() { Need(4); int v = B[P] << 24 | B[P + 1] << 16 | B[P + 2] << 8 | B[P + 3]; P += 4; return v; }
            public long Len(bool big) { if (big) { long hi = (uint)I32(); return hi << 32 | (uint)I32(); } return (uint)I32(); }
            public string Ascii(int n) { Need(n); string s = Encoding.ASCII.GetString(B, (int)P, n); P += n; return s; }
            public void To(long p) { if (p < 0 || p > B.Length) throw new InvalidDataException(); P = p; }
        }

        sealed class Rec { public Layer L; public Rectangle R, MaskR; public int[] Ids; public long[] Lens; public int MaskDef, Section; public bool MaskOff; }

        public static DocState Read(byte[] b, out string note)
        {
            note = null;
            try { return ReadCore(b, out note); }
            catch (FriendlyException) { throw; }
            catch (OutOfMemoryException) { throw; }
            catch (Exception e) { Log.Write("PSD: " + e.Message); throw new FriendlyException("This Photoshop file is damaged or uses something that can't be read here."); }
        }

        static DocState ReadCore(byte[] b, out string note)
        {
            note = null;
            In f = new In(b);
            if (f.Ascii(4) != "8BPS") throw new InvalidDataException();
            int version = f.U16();
            bool big = version == 2;
            if (version != 1 && !big) throw new InvalidDataException();
            f.To(12);
            int channels = f.U16(), h = f.I32(), w = f.I32(), depth = f.U16(), mode = f.U16();
            if (channels < 1 || channels > 56) throw new InvalidDataException();
            Files.CheckSize(w, h);
            if (depth != 8 && depth != 16) throw new FriendlyException("Photoshop files with " + depth + " bits per color can't be opened here. Save it with 8 or 16 bits first.");
            if (mode != 3 && mode != 1 && mode != 4 && mode != 2 && mode != 8) throw new FriendlyException("This Photoshop file doesn't use RGB, grayscale or CMYK colors, so it can't be opened here.");
            byte[] palette = null;
            long n = (uint)f.I32(), at = f.P;
            f.Need(n);
            if (mode == 2) { if (n < 768) throw new InvalidDataException(); palette = new byte[768]; Array.Copy(b, at, palette, 0, 768); }
            f.To(at + n);
            n = (uint)f.I32(); f.To(f.P + n);
            n = f.Len(big); at = f.P;
            long merged = at + n;
            DocState s = new DocState { W = w, H = h };
            bool lost = false;
            if (n > 0 && depth == 8 && (mode == 3 || mode == 1 || mode == 4))
            {
                long infoLen = f.Len(big);
                if (infoLen > 0) s.Layers = ReadLayers(f, big, mode, w, h, ref lost).ToArray();
            }
            if (s.Layers.Length == 0)
            {
                f.To(merged);
                s.Layers = new Layer[] { Layer.FromRaster("Background", s.Area, ReadMerged(f, big, channels, w, h, depth, mode, palette)) };
                if (depth == 16) note = "This 16-bit Photoshop file was opened as one layer with 8 bits per color.";
            }
            else if (lost) note = "Some Photoshop-only features in this file, such as adjustment layers or effects, were left out.";
            s.Active = s.Layers.Length - 1;
            return s;
        }

        static List<Layer> ReadLayers(In f, bool big, int mode, int w, int h, ref bool lost)
        {
            int count = Math.Abs(f.I16());
            List<Rec> recs = new List<Rec>();
            long area = 0;
            for (int i = 0; i < count; i++)
            {
                Rec r = new Rec { L = new Layer() };
                int t = f.I32(), l = f.I32(), bo = f.I32(), ri = f.I32(), nc = f.U16();
                if (nc > 60 || Math.Abs((long)t) > 1000000 || Math.Abs((long)l) > 1000000 || Math.Abs((long)bo) > 1000000 || Math.Abs((long)ri) > 1000000) throw new InvalidDataException();
                r.R = bo > t && ri > l ? Rectangle.FromLTRB(l, t, ri, bo) : Rectangle.Empty;
                area += (long)r.R.Width * r.R.Height;
                if (r.R.Width > 60000 || r.R.Height > 60000 || (long)r.R.Width * r.R.Height > Files.MaxPixels * 2 || area > Files.MaxPixels * 40) throw new InvalidDataException();
                r.Ids = new int[nc]; r.Lens = new long[nc];
                for (int c = 0; c < nc; c++) { r.Ids[c] = f.I16(); r.Lens[c] = f.Len(big); }
                if (f.Ascii(4) != "8BIM") throw new InvalidDataException();
                int k = Array.IndexOf(Keys, f.Ascii(4));
                r.L.Mode = k < 0 ? Blend.Normal : (Blend)k;
                r.L.Opacity = (int)Math.Round(f.U8() / 2.55); r.L.Clip = f.U8() != 0; r.L.Visible = (f.U8() & 2) == 0; f.U8();
                long extra = (uint)f.I32(), end = f.P + extra;
                f.Need(extra);
                long ml = (uint)f.I32(), me = f.P + ml;
                f.Need(ml);
                if (ml >= 18) { int mt = f.I32(), mleft = f.I32(), mb = f.I32(), mr = f.I32(); r.MaskDef = f.U8(); r.MaskOff = (f.U8() & 2) != 0; if (mb > mt && mr > mleft && (long)(mb - mt) * (mr - mleft) < Files.MaxPixels * 2 && Math.Abs((long)mt) < 1000000 && Math.Abs((long)mleft) < 1000000) r.MaskR = Rectangle.FromLTRB(mleft, mt, mr, mb); }
                f.To(me);
                long bl = (uint)f.I32(); f.Need(bl); f.To(f.P + bl);
                int len = f.U8(); long ns = f.P; f.Need(len);
                r.L.Name = Encoding.Default.GetString(f.B, (int)ns, len);
                f.To(ns + len + (3 - len % 4));
                while (f.P + 12 <= end)
                {
                    string sig = f.Ascii(4), key = f.Ascii(4);
                    if (sig != "8BIM" && sig != "8B64") break;
                    bool wide = big && (key == "LMsk" || key == "Lr16" || key == "Lr32" || key == "Layr" || key == "Mt16" || key == "Mt32" || key == "Mtrn" || key == "Alph" || key == "FMsk" || key == "lnk2" || key == "FEid" || key == "FXid" || key == "PxSD");
                    long dl = f.Len(wide), ds = f.P;
                    f.Need(dl);
                    if (key == "luni" && dl >= 4) { int c = f.I32(); if (c > 0 && c < 1000 && c * 2L + 4 <= dl) r.L.Name = Encoding.BigEndianUnicode.GetString(f.B, (int)f.P, c * 2).TrimEnd('\0'); }
                    else if (key == "lsct" && dl >= 4) r.Section = f.I32();
                    else if ("levl curv brit CgEd hue2 blnc nvrt post thrs phfl mixr selc grdm expA vibA blwh SoCo GdFl PtFl lfx2 lrFX clrL".Contains(key)) lost = true;
                    f.To(ds + dl + (dl & 1));
                }
                f.To(end);
                recs.Add(r);
            }
            List<Layer> o = new List<Layer>();
            Stack<int> groups = new Stack<int>();
            foreach (Rec r in recs)
            {
                byte[][] ch = new byte[5][];      // red or cyan, green, blue, black, alpha
                byte[] mask = null;
                for (int c = 0; c < r.Ids.Length; c++)
                {
                    long start = f.P; f.Need(r.Lens[c]);
                    int id = r.Ids[c];
                    Rectangle q = id == -2 ? r.MaskR : r.R;
                    if (r.Lens[c] > 2 && q.Width > 0 && q.Height > 0 && id >= -2 && id <= 3)
                    {
                        byte[] d = ReadChannel(f, big, q.Width, q.Height, start + r.Lens[c]);
                        if (id == -2) mask = d; else if (id == -1) ch[4] = d; else ch[id] = d;
                    }
                    f.To(start + r.Lens[c]);
                }
                if (r.Section == 3) { groups.Push(o.Count); continue; }
                if (r.Section == 1 || r.Section == 2) { int from = groups.Count > 0 ? groups.Pop() : o.Count; if (!r.L.Visible) for (int i = from; i < o.Count; i++) o[i].Visible = false; continue; }
                if (ch[0] == null) continue;        // adjustment layers and the like have no pixels
                Layer l = r.L;
                l.X = r.R.X; l.Y = r.R.Y;
                l.Px = PixelMap.From(new Rectangle(0, 0, r.R.Width, r.R.Height), Join(ch, r.R.Width, r.R.Height, mode));
                if (mask != null)
                {
                    Rectangle m = r.MaskR; m.Offset(-l.X, -l.Y);
                    l.Mask = (r.MaskDef == 0 ? MaskMap.None : MaskMap.All).With(m, mask); l.MaskOn = !r.MaskOff;
                }
                if (o.Count == 0) l.Clip = false;
                if (l.Name.Trim().Length == 0) l.Name = "Layer " + (o.Count + 1);
                o.Add(l);
            }
            return o;
        }

        static Raster Join(byte[][] c, int w, int h, int mode)
        {
            Raster r = new Raster(w, h);
            byte[] a = c[4], x = c[0], y = mode == 1 || mode == 8 ? x : c[1] ?? x, z = mode == 1 || mode == 8 ? x : c[2] ?? x, k = c[3];
            for (int i = 0; i < r.P.Length; i++)
            {
                uint al = a == null ? 255u : a[i];
                if (mode != 4 || k == null) r.P[i] = al << 24 | (uint)x[i] << 16 | (uint)y[i] << 8 | z[i];
                else r.P[i] = al << 24 | Compositor.Div255((uint)x[i] * k[i]) << 16 | Compositor.Div255((uint)y[i] * k[i]) << 8 | Compositor.Div255((uint)z[i] * k[i]);   // CMYK is stored inverted
            }
            return r;
        }

        static void Unpack(In f, long end, byte[] d, int at, int w)
        {
            int stop = at + w;
            while (at < stop && f.P < end)
            {
                int c = (sbyte)f.U8();
                if (c >= 0) { c++; f.Need(c); for (int i = 0; i < c && at < stop; i++) d[at++] = f.B[f.P + i]; f.P += c; }
                else if (c != -128) { byte v = (byte)f.U8(); for (int i = 0; i < 1 - c && at < stop; i++) d[at++] = v; }
            }
        }

        static byte[] ReadChannel(In f, bool big, int w, int h, long end)
        {
            byte[] d = new byte[checked(w * h)];
            int how = f.U16();
            if (how == 0) { f.Need(d.Length); Array.Copy(f.B, f.P, d, 0, d.Length); }
            else if (how == 1)
            {
                long[] len = new long[h];
                for (int y = 0; y < h; y++) len[y] = big ? (uint)f.I32() : (long)f.U16();
                for (int y = 0; y < h; y++) { long s = f.P; f.Need(len[y]); Unpack(f, s + len[y], d, y * w, w); f.To(s + len[y]); }
            }
            else if (how == 2 || how == 3)
            {
                f.P += 2;       // skip the zlib header
                f.Need(0);
                using (DeflateStream z = new DeflateStream(new MemoryStream(f.B, (int)f.P, (int)Math.Max(0, end - f.P)), CompressionMode.Decompress)) { int at = 0, got; while (at < d.Length && (got = z.Read(d, at, d.Length - at)) > 0) at += got; }
                if (how == 3) for (int y = 0; y < h; y++) for (int x = 1; x < w; x++) d[y * w + x] += d[y * w + x - 1];
            }
            else throw new InvalidDataException();
            return d;
        }

        static Raster ReadMerged(In f, bool big, int channels, int w, int h, int depth, int mode, byte[] palette)
        {
            int how = f.U16(), bytes = depth / 8, color = mode == 3 ? 3 : mode == 4 ? 4 : 1, use = Math.Min(channels, color + 1), row = w * bytes;
            if (channels < color || (how != 0 && how != 1)) throw new InvalidDataException();
            byte[][] c = new byte[5][];
            long[] len = null;
            if (how == 1) { len = new long[(long)channels * h]; for (int i = 0; i < len.Length; i++) len[i] = big ? (uint)f.I32() : (long)f.U16(); }
            for (int k = 0; k < use; k++)
            {
                byte[] d = new byte[checked(w * h)], line = new byte[row];
                for (int y = 0; y < h; y++)
                {
                    if (how == 0) { f.Need(row); Array.Copy(f.B, f.P, line, 0, row); f.P += row; }
                    else { long s = f.P, n = len[(long)k * h + y]; f.Need(n); Unpack(f, s + n, line, 0, row); f.To(s + n); }
                    if (bytes == 1) Array.Copy(line, 0, d, y * w, w); else for (int x = 0; x < w; x++) d[y * w + x] = line[x * 2];
                }
                if (k >= color) c[4] = d; else c[k] = d;
            }
            if (mode == 2)
            {
                byte[] i = c[0]; c[0] = new byte[i.Length]; c[1] = new byte[i.Length]; c[2] = new byte[i.Length];
                for (int k = 0; k < i.Length; k++) { c[0][k] = palette[i[k]]; c[1][k] = palette[256 + i[k]]; c[2][k] = palette[512 + i[k]]; }
                mode = 3;
            }
            return Join(c, w, h, mode);
        }

        // ---- writing ---------------------------------------------------------------------------------------------------

        sealed class Out
        {
            public readonly MemoryStream M = new MemoryStream();
            public void U8(int v) { M.WriteByte((byte)v); }
            public void U16(int v) { U8(v >> 8); U8(v); }
            public void I32(long v) { U8((int)(v >> 24)); U8((int)(v >> 16)); U8((int)(v >> 8)); U8((int)v); }
            public void Ascii(string s) { byte[] b = Encoding.ASCII.GetBytes(s); M.Write(b, 0, b.Length); }
            public void Put(byte[] b) { M.Write(b, 0, b.Length); }
            public void Put(Out o) { o.M.WriteTo(M); }
        }

        static byte[] PackRow(byte[] d, int at, int w)
        {
            MemoryStream m = new MemoryStream(w / 2 + 8);
            int i = 0;
            while (i < w)
            {
                int run = 1;
                while (i + run < w && run < 128 && d[at + i + run] == d[at + i]) run++;
                if (run > 2) { m.WriteByte((byte)(257 - run)); m.WriteByte(d[at + i]); i += run; continue; }
                int n = 0;
                while (i + n < w && n < 128 && !(i + n + 2 < w && d[at + i + n] == d[at + i + n + 1] && d[at + i + n] == d[at + i + n + 2])) n++;
                m.WriteByte((byte)(n - 1)); m.Write(d, at + i, n); i += n;
            }
            return m.ToArray();
        }

        static byte[][] PackAll(byte[] d, int w, int h)
        {
            byte[][] r = new byte[h][];
            Par.Rows(h, Cancel.Never, delegate(int from, int to) { for (int y = from; y < to; y++) r[y] = PackRow(d, y * w, w); });
            return r;
        }

        static byte[] Plane(Raster r, int shift) { byte[] d = new byte[r.W * r.H]; for (int i = 0; i < d.Length; i++) d[i] = (byte)(r.P[i] >> shift); return d; }

        static byte[] Channel(byte[] d, int w, int h)
        {
            Out o = new Out(); byte[][] rows = PackAll(d, w, h);
            o.U16(1); foreach (byte[] x in rows) o.U16(x.Length); foreach (byte[] x in rows) o.Put(x);
            return o.M.ToArray();
        }

        public static byte[] Write(DocState s)
        {
            if (s.W > 30000 || s.H > 30000) throw new FriendlyException("Photoshop files can't be larger than 30,000 pixels per side.");
            // Adjustment layers work differently in Photoshop, so the layers they change are merged to keep the look.
            for (int i = 0; i < s.Layers.Length; i++)
            {
                if (s.Layers[i].Adjust == null) continue;
                if (s.Layers[i].Visible) { s = Ops.Merge(s, 0, i, "Background"); i = 0; }
                else if (s.Layers.Length > 1) s = s.Remove(i--);
            }
            Raster flat = Compositor.Flatten(s, s.Area);
            bool clear = false;
            foreach (uint p in flat.P) if (p >> 24 != 255) { clear = true; break; }
            Out o = new Out(), info = new Out(), data = new Out();
            o.Ascii("8BPS"); o.U16(1); o.Put(new byte[6]); o.U16(clear ? 4 : 3); o.I32(s.H); o.I32(s.W); o.U16(8); o.U16(3); o.I32(0); o.I32(0);
            info.U16(clear ? -s.Layers.Length : s.Layers.Length);
            foreach (Layer l in s.Layers)
            {
                Rectangle b = l.Bounds;
                if (b.IsEmpty) b = new Rectangle(0, 0, 1, 1);
                if (b.Width > 30000 || b.Height > 30000) b = Rectangle.Intersect(b, s.Area);
                Raster r = l.ToRaster(b);
                List<byte[]> ch = new List<byte[]> { Channel(Plane(r, 24), r.W, r.H), Channel(Plane(r, 16), r.W, r.H), Channel(Plane(r, 8), r.W, r.H), Channel(Plane(r, 0), r.W, r.H) };
                Rectangle m = s.Area;
                if (l.Mask != null) { Rectangle local = m; local.Offset(-l.X, -l.Y); ch.Add(Channel(l.Mask.Read(local), m.Width, m.Height)); }
                info.I32(b.Top); info.I32(b.Left); info.I32(b.Bottom); info.I32(b.Right); info.U16(ch.Count);
                for (int i = 0; i < ch.Count; i++) { info.U16(i == 0 ? -1 : i == 4 ? -2 : i - 1); info.I32(ch[i].Length); data.Put(ch[i]); }
                info.Ascii("8BIM"); info.Ascii(Keys[(int)l.Mode]); info.U8((int)Math.Round(l.Opacity * 2.55)); info.U8(l.Clip ? 1 : 0); info.U8(l.Visible ? 8 : 10); info.U8(0);
                Out x = new Out();
                if (l.Mask == null) x.I32(0); else { x.I32(20); x.I32(m.Top); x.I32(m.Left); x.I32(m.Bottom); x.I32(m.Right); x.U8(l.Mask.Outside); x.U8(l.MaskOn ? 0 : 2); x.U16(0); }
                x.I32(0);
                string name = l.Name.Length > 200 ? l.Name.Substring(0, 200) : l.Name;
                byte[] plain = Encoding.ASCII.GetBytes(name.Length > 31 ? name.Substring(0, 31) : name);
                x.U8(plain.Length); x.Put(plain); x.Put(new byte[3 - plain.Length % 4]);
                int ul = 4 + name.Length * 2, pad = (4 - ul % 4) % 4;
                x.Ascii("8BIM"); x.Ascii("luni"); x.I32(ul + pad); x.I32(name.Length); x.Put(Encoding.BigEndianUnicode.GetBytes(name)); x.Put(new byte[pad]);
                info.I32(x.M.Length); info.Put(x);
            }
            info.Put(data);
            if ((info.M.Length & 1) != 0) info.U8(0);
            if (info.M.Length > int.MaxValue - 1000) throw new FriendlyException("This picture is too large for a Photoshop file. Save it as a Swift Photo project instead.");
            o.I32(info.M.Length + 8); o.I32(info.M.Length); o.Put(info); o.I32(0);
            o.U16(1);
            List<byte[][]> planes = new List<byte[][]> { PackAll(Plane(flat, 16), s.W, s.H), PackAll(Plane(flat, 8), s.W, s.H), PackAll(Plane(flat, 0), s.W, s.H) };
            if (clear) planes.Add(PackAll(Plane(flat, 24), s.W, s.H));
            foreach (byte[][] p in planes) foreach (byte[] row in p) o.U16(row.Length);
            foreach (byte[][] p in planes) foreach (byte[] row in p) o.Put(row);
            return o.M.ToArray();
        }
    }
}
