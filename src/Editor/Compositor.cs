using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace SwiftPhoto.Editing
{
    internal enum Blend
    {
        Normal, Darken, Multiply, ColorBurn, LinearBurn, DarkerColor, Lighten, Screen, ColorDodge, LinearDodge, LighterColor,
        Overlay, SoftLight, HardLight, VividLight, LinearLight, PinLight, HardMix, Difference, Exclusion, Subtract, Divide,
        Hue, Saturation, Color, Luminosity
    }

    /// <summary>Mixes layers together. Works on spans of pixels; the result is multiplied by alpha, ready to show.</summary>
    internal static unsafe class Compositor
    {
        public static readonly string[] BlendNames = {
            "Normal", "Darken", "Multiply", "Color Burn", "Linear Burn", "Darker Color", "Lighten", "Screen", "Color Dodge", "Linear Dodge (Add)", "Lighter Color",
            "Overlay", "Soft Light", "Hard Light", "Vivid Light", "Linear Light", "Pin Light", "Hard Mix", "Difference", "Exclusion", "Subtract", "Divide",
            "Hue", "Saturation", "Color", "Luminosity" };

        static readonly byte[][] tables = new byte[BlendNames.Length][];

        public static uint Div255(uint v) { v += 128; return (v + (v >> 8)) >> 8; }

        static double Mix(Blend m, double b, double s)
        {
            switch (m)
            {
                case Blend.Darken: return Math.Min(b, s);
                case Blend.Multiply: return b * s;
                case Blend.ColorBurn: return b >= 1 ? 1 : s <= 0 ? 0 : 1 - Math.Min(1, (1 - b) / s);
                case Blend.LinearBurn: return Math.Max(0, b + s - 1);
                case Blend.Lighten: return Math.Max(b, s);
                case Blend.Screen: return b + s - b * s;
                case Blend.ColorDodge: return b <= 0 ? 0 : s >= 1 ? 1 : Math.Min(1, b / (1 - s));
                case Blend.LinearDodge: return Math.Min(1, b + s);
                case Blend.Overlay: return Mix(Blend.HardLight, s, b);
                case Blend.HardLight: return s <= 0.5 ? b * 2 * s : b + (2 * s - 1) - b * (2 * s - 1);
                case Blend.SoftLight:
                    if (s <= 0.5) return b - (1 - 2 * s) * b * (1 - b);
                    return b + (2 * s - 1) * ((b <= 0.25 ? ((16 * b - 12) * b + 4) * b : Math.Sqrt(b)) - b);
                case Blend.VividLight: return s <= 0.5 ? Mix(Blend.ColorBurn, b, 2 * s) : Mix(Blend.ColorDodge, b, 2 * s - 1);
                case Blend.LinearLight: return Math.Max(0, Math.Min(1, b + 2 * s - 1));
                case Blend.PinLight: return s <= 0.5 ? Math.Min(b, 2 * s) : Math.Max(b, 2 * s - 1);
                case Blend.HardMix: return b + s >= 1 ? 1 : 0;
                case Blend.Difference: return Math.Abs(b - s);
                case Blend.Exclusion: return b + s - 2 * b * s;
                case Blend.Subtract: return Math.Max(0, b - s);
                case Blend.Divide: return s <= 0 ? (b <= 0 ? 0 : 1) : Math.Min(1, b / s);
            }
            return s;
        }

        static byte[] Table(Blend m)
        {
            byte[] t = tables[(int)m];
            if (t != null) return t;
            t = new byte[65536];
            for (int s = 0; s < 256; s++) for (int b = 0; b < 256; b++) t[(s << 8) | b] = (byte)(Mix(m, b / 255.0, s / 255.0) * 255 + 0.5);
            return tables[(int)m] = t;
        }

        static bool Whole(Blend m) { return m >= Blend.Hue || m == Blend.DarkerColor || m == Blend.LighterColor; }
        static int Lum(int r, int g, int b) { return (r * 77 + g * 151 + b * 28) >> 8; }

        /// <summary>Modes that look at the whole colour rather than one channel at a time.</summary>
        static uint MixColor(Blend m, uint back, uint src)
        {
            int br = (int)(back >> 16 & 255), bg = (int)(back >> 8 & 255), bb = (int)(back & 255);
            int sr = (int)(src >> 16 & 255), sg = (int)(src >> 8 & 255), sb = (int)(src & 255);
            switch (m)
            {
                case Blend.DarkerColor: return Lum(sr, sg, sb) < Lum(br, bg, bb) ? src : back;
                case Blend.LighterColor: return Lum(sr, sg, sb) > Lum(br, bg, bb) ? src : back;
                case Blend.Hue: SetSat(ref sr, ref sg, ref sb, Sat(br, bg, bb)); return SetLum(sr, sg, sb, Lum(br, bg, bb));
                case Blend.Saturation: { int r = br, g = bg, b = bb; SetSat(ref r, ref g, ref b, Sat(sr, sg, sb)); return SetLum(r, g, b, Lum(br, bg, bb)); }
                case Blend.Color: return SetLum(sr, sg, sb, Lum(br, bg, bb));
                default: return SetLum(br, bg, bb, Lum(sr, sg, sb));
            }
        }

        static int Sat(int r, int g, int b) { return Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)); }
        static void SetSat(ref int r, ref int g, ref int b, int s)
        {
            int lo = Math.Min(r, Math.Min(g, b)), d = Math.Max(r, Math.Max(g, b)) - lo;
            if (d == 0) { r = g = b = 0; return; }
            r = (r - lo) * s / d; g = (g - lo) * s / d; b = (b - lo) * s / d;
        }
        public static uint SetLum(int r, int g, int b, int l)
        {
            int d = l - Lum(r, g, b);
            r += d; g += d; b += d;
            int y = Lum(r, g, b), lo = Math.Min(r, Math.Min(g, b)), hi = Math.Max(r, Math.Max(g, b));
            if (lo < 0 && y > lo) { r = y + (r - y) * y / (y - lo); g = y + (g - y) * y / (y - lo); b = y + (b - y) * y / (y - lo); }
            if (hi > 255 && hi > y) { r = y + (r - y) * (255 - y) / (hi - y); g = y + (g - y) * (255 - y) / (hi - y); b = y + (b - y) * (255 - y) / (hi - y); }
            return 0xFF000000 | (uint)Clamp(r) << 16 | (uint)Clamp(g) << 8 | (uint)Clamp(b);
        }
        public static int Clamp(int v) { return v < 0 ? 0 : v > 255 ? 255 : v; }

        public static uint Unmultiply(uint p)
        {
            uint a = p >> 24;
            if (a == 255) return p;
            if (a == 0) return 0;
            uint h = a / 2;
            return a << 24 | Math.Min(255, ((p >> 16 & 255) * 255 + h) / a) << 16 | Math.Min(255, ((p >> 8 & 255) * 255 + h) / a) << 8 | Math.Min(255, ((p & 255) * 255 + h) / a);
        }

        public static uint Multiply(uint p)
        {
            uint a = p >> 24;
            if (a == 255) return p;
            if (a == 0) return 0;
            return a << 24 | Div255((p >> 16 & 255) * a) << 16 | Div255((p >> 8 & 255) * a) << 8 | Div255((p & 255) * a);
        }

        /// <param name="acc">what is below, multiplied by alpha; receives the result</param>
        /// <param name="src">the layer, not multiplied by alpha</param>
        /// <param name="cover">mask, or null</param>
        /// <param name="atop">keep the alpha of what is below (adjustment layers)</param>
        public static void Span(uint* acc, uint* src, byte* cover, int n, int opacity, Blend mode, bool atop)
        {
            uint op = (uint)(opacity * 255 + 50) / 100;
            if (op == 0) return;
            if (mode == Blend.Normal && !atop)
            {
                for (int i = 0; i < n; i++)
                {
                    uint s = src[i], a = s >> 24;
                    if (cover != null) a = Div255(a * cover[i]);
                    if (op != 255) a = Div255(a * op);
                    if (a == 255) { acc[i] = s; continue; }
                    if (a == 0) continue;
                    uint b = acc[i], ia = 255 - a;
                    acc[i] = (a + Div255((b >> 24) * ia)) << 24 | Div255((s >> 16 & 255) * a + (b >> 16 & 255) * ia) << 16
                        | Div255((s >> 8 & 255) * a + (b >> 8 & 255) * ia) << 8 | Div255((s & 255) * a + (b & 255) * ia);
                }
                return;
            }
            bool whole = Whole(mode);
            fixed (byte* table = whole ? tables0 : Table(mode))
                for (int i = 0; i < n; i++)
                {
                    uint s = src[i], a = s >> 24;
                    if (cover != null) a = Div255(a * cover[i]);
                    if (op != 255) a = Div255(a * op);
                    if (a == 0) continue;
                    uint b = acc[i], ab = b >> 24, ia = 255 - a;
                    if (ab == 0)
                    {
                        if (!atop) acc[i] = a << 24 | Div255((s >> 16 & 255) * a) << 16 | Div255((s >> 8 & 255) * a) << 8 | Div255((s & 255) * a);
                        continue;
                    }
                    uint c = Unmultiply(b), mr, mg, mb;
                    if (whole) { uint m = MixColor(mode, c, s); mr = m >> 16 & 255; mg = m >> 8 & 255; mb = m & 255; }
                    else { mr = table[(s >> 8 & 0xFF00) | (c >> 16 & 255)]; mg = table[(s & 0xFF00) | (c >> 8 & 255)]; mb = table[(s << 8 & 0xFF00) | (c & 255)]; }
                    if (atop)
                    {
                        mr = Div255(mr * a + (c >> 16 & 255) * ia); mg = Div255(mg * a + (c >> 8 & 255) * ia); mb = Div255(mb * a + (c & 255) * ia);
                        acc[i] = ab == 255 ? 0xFF000000 | mr << 16 | mg << 8 | mb : Multiply(ab << 24 | mr << 16 | mg << 8 | mb);
                        continue;
                    }
                    if (ab != 255)
                    {
                        uint iab = 255 - ab;
                        mr = Div255(mr * ab + (s >> 16 & 255) * iab); mg = Div255(mg * ab + (s >> 8 & 255) * iab); mb = Div255(mb * ab + (s & 255) * iab);
                    }
                    acc[i] = (a + Div255(ab * ia)) << 24 | Div255(mr * a + (b >> 16 & 255) * ia) << 16 | Div255(mg * a + (b >> 8 & 255) * ia) << 8 | Div255(mb * a + (b & 255) * ia);
                }
        }
        static readonly byte[] tables0 = new byte[1];

        sealed class Scratch { public readonly uint[] Src = new uint[Tile.Count]; public readonly byte[] Cover = new byte[Tile.Count], Base = new byte[Tile.Count]; }
        [ThreadStatic] static Scratch scratch;

        /// <summary>Mixes all visible layers for an area of at most 128 x 128.</summary>
        public static void Compose(DocState s, Rectangle r, uint* dst, int stride)
        {
            if (r.Width > Tile.Size || r.Height > Tile.Size) throw new ArgumentOutOfRangeException();
            Scratch k = scratch ?? (scratch = new Scratch());
            int w = r.Width, h = r.Height, n = w * h;
            for (int y = 0; y < h; y++) { uint* d = dst + (long)y * stride; for (int x = 0; x < w; x++) d[x] = 0; }
            bool baseShown = false;
            fixed (uint* src = k.Src) fixed (byte* mask = k.Cover) fixed (byte* under = k.Base)
                for (int i = 0; i < s.Layers.Length; i++)
                {
                    Layer l = s.Layers[i];
                    bool clip = l.Clip && i > 0, holdsClip = !clip && i + 1 < s.Layers.Length && s.Layers[i + 1].Clip;
                    if (!clip) baseShown = l.Visible;
                    if (!l.Visible || (clip && !baseShown)) continue;
                    Rectangle local = r; local.Offset(-l.X, -l.Y);
                    bool adjust = l.Adjust != null;
                    if (!adjust && !l.Px.Read(local, src, w)) { if (holdsClip) baseShown = false; continue; }
                    byte* cover = null;
                    if (l.Mask != null && l.MaskOn) { l.Mask.Read(local, mask, w); cover = mask; }
                    if (clip)
                    {
                        if (cover == null) cover = under; else for (int j = 0; j < n; j++) mask[j] = (byte)Div255((uint)mask[j] * under[j]);
                    }
                    if (holdsClip)
                    {
                        uint op = (uint)(l.Opacity * 255 + 50) / 100;
                        for (int j = 0; j < n; j++) { uint a = adjust ? 255 : src[j] >> 24; if (cover != null) a = Div255(a * cover[j]); under[j] = (byte)Div255(a * op); }
                    }
                    for (int y = 0; y < h; y++)
                    {
                        uint* d = dst + (long)y * stride, sr = src + y * w;
                        if (adjust)
                        {
                            for (int x = 0; x < w; x++) sr[x] = Unmultiply(d[x]);
                            l.Adjust.Fn(sr, w);
                            for (int x = 0; x < w; x++) sr[x] |= 0xFF000000;
                        }
                        Span(d, sr, cover == null ? null : cover + y * w, w, l.Opacity, l.Mode, adjust);
                    }
                }
        }

        /// <summary>The finished picture (or part of it) as one raster.</summary>
        public static Raster Flatten(DocState s, Rectangle area) { return Flatten(s, area, Cancel.Never); }
        public static Raster Flatten(DocState s, Rectangle area, Cancel cancel)
        {
            Raster r = new Raster(area.Width, area.Height);
            int cols = (r.W + Tile.Mask) / Tile.Size, rows = (r.H + Tile.Mask) / Tile.Size;
            Par.Rows(cols * rows, 1, cancel, delegate(int from, int to)
            {
                fixed (uint* p = r.P)
                    for (int i = from; i < to; i++)
                    {
                        int x = i % cols * Tile.Size, y = i / cols * Tile.Size, w = Math.Min(Tile.Size, r.W - x), h = Math.Min(Tile.Size, r.H - y);
                        uint* d = p + (long)y * r.W + x;
                        Compose(s, new Rectangle(area.X + x, area.Y + y, w, h), d, r.W);
                        for (int yy = 0; yy < h; yy++) { uint* q = d + (long)yy * r.W; for (int xx = 0; xx < w; xx++) q[xx] = Unmultiply(q[xx]); }
                    }
            });
            return r;
        }
    }

    /// <summary>
    /// The finished picture as it is shown, with half-size copies for clean zooming out. Only tiles that
    /// changed and are on screen get redone.
    /// </summary>
    internal sealed unsafe class Surface : IDisposable
    {
        public int W, H, Levels;
        readonly IntPtr[] mem = new IntPtr[32];
        readonly int[] lw = new int[32], lh = new int[32];
        bool[] dirty = new bool[0];
        int cols, rows;
        DocState shown;

        public bool Ready { get { return Levels > 0; } }

        void Allocate(int w, int h)
        {
            Free();
            int a = w, b = h, n = 0;
            while (true)
            {
                lw[n] = a; lh[n] = b;
                mem[n] = Marshal.AllocHGlobal((IntPtr)((long)a * b * 4));
                GC.AddMemoryPressure((long)a * b * 4);
                n++; Levels = n;
                if (Math.Max(a, b) <= 400 || n >= 20) break;
                a = Math.Max(1, a / 2); b = Math.Max(1, b / 2);
            }
            W = w; H = h;
            cols = (w + Tile.Mask) / Tile.Size; rows = (h + Tile.Mask) / Tile.Size;
            dirty = new bool[cols * rows];
            InvalidateAll();
        }

        void Free()
        {
            for (int i = 0; i < Levels; i++) { Marshal.FreeHGlobal(mem[i]); GC.RemoveMemoryPressure((long)lw[i] * lh[i] * 4); mem[i] = IntPtr.Zero; }
            Levels = 0; W = H = 0; shown = null;
        }

        public void Dispose() { Free(); GC.SuppressFinalize(this); }
        ~Surface() { Free(); }

        public uint* GetPixels(int level, out int w, out int h)
        {
            if (level < 0 || level >= Levels) throw new ArgumentOutOfRangeException();
            w = lw[level]; h = lh[level];
            return (uint*)mem[level];
        }

        public void InvalidateAll() { for (int i = 0; i < dirty.Length; i++) dirty[i] = true; }

        public void Invalidate(Rectangle doc)
        {
            Rectangle c = Tile.Cover(Rectangle.Intersect(doc, new Rectangle(0, 0, W, H)));
            for (int y = c.Top; y < c.Bottom; y++) for (int x = c.Left; x < c.Right; x++) dirty[y * cols + x] = true;
        }

        /// <summary>Switches to another state, working out which parts look different.</summary>
        public void Show(DocState s)
        {
            if (s.W != W || s.H != H || !Ready) { Allocate(s.W, s.H); shown = s; return; }
            DocState old = shown;
            shown = s;
            if (old == s) return;
            if (old == null || old.Layers.Length != s.Layers.Length) { InvalidateAll(); return; }
            for (int i = 0; i < s.Layers.Length; i++) if (old.Layers[i].Id != s.Layers[i].Id) { InvalidateAll(); return; }
            for (int i = 0; i < s.Layers.Length; i++)
            {
                Layer a = old.Layers[i], b = s.Layers[i];
                if (a == b) continue;
                bool same = a.Visible == b.Visible && a.Clip == b.Clip && a.Opacity == b.Opacity && a.Mode == b.Mode && a.X == b.X && a.Y == b.Y && a.Adjust == b.Adjust && a.MaskOn == b.MaskOn && (a.Mask == null) == (b.Mask == null);
                if (!same)
                {
                    if (a.Adjust != null || b.Adjust != null) { InvalidateAll(); return; }
                    Invalidate(TileArea(a)); Invalidate(TileArea(b));
                    continue;
                }
                if (a.Px != b.Px)
                {
                    foreach (KeyValuePair<long, uint[]> t in a.Px.Tiles) if (b.Px.Get(Tile.X(t.Key), Tile.Y(t.Key)) != t.Value) Mark(b, t.Key);
                    foreach (KeyValuePair<long, uint[]> t in b.Px.Tiles) if (a.Px.Get(Tile.X(t.Key), Tile.Y(t.Key)) == null) Mark(b, t.Key);
                }
                if (a.Mask != b.Mask)
                {
                    if (a.Mask.Outside != b.Mask.Outside) { InvalidateAll(); return; }
                    foreach (KeyValuePair<long, byte[]> t in a.Mask.Tiles) if (b.Mask.Get(Tile.X(t.Key), Tile.Y(t.Key)) != t.Value) Mark(b, t.Key);
                    foreach (KeyValuePair<long, byte[]> t in b.Mask.Tiles) if (a.Mask.Get(Tile.X(t.Key), Tile.Y(t.Key)) == null) Mark(b, t.Key);
                }
            }
        }

        void Mark(Layer l, long key) { Invalidate(new Rectangle(Tile.X(key) * Tile.Size + l.X, Tile.Y(key) * Tile.Size + l.Y, Tile.Size, Tile.Size)); }

        static Rectangle TileArea(Layer l)
        {
            Rectangle r = Rectangle.Empty;
            foreach (KeyValuePair<long, uint[]> t in l.Px.Tiles)
            {
                Rectangle q = new Rectangle(Tile.X(t.Key) * Tile.Size + l.X, Tile.Y(t.Key) * Tile.Size + l.Y, Tile.Size, Tile.Size);
                r = r.IsEmpty ? q : Rectangle.Union(r, q);
            }
            return r;
        }

        /// <summary>Brings the visible part up to date. s is what is shown now, possibly with a brush stroke in progress.</summary>
        public void Update(DocState s, Rectangle visible)
        {
            Rectangle c = Tile.Cover(Rectangle.Intersect(visible, new Rectangle(0, 0, W, H)));
            List<int> todo = new List<int>();
            for (int y = c.Top; y < c.Bottom; y++) for (int x = c.Left; x < c.Right; x++) if (dirty[y * cols + x]) todo.Add(y * cols + x);
            if (todo.Count == 0) return;
            Par.Rows(todo.Count, 1, Cancel.Never, delegate(int from, int to)
            {
                for (int i = from; i < to; i++)
                {
                    Rectangle r = TileRect(todo[i]);
                    Compositor.Compose(s, r, (uint*)mem[0] + (long)r.Y * W + r.X, W);
                }
            });
            for (int level = 1; level < Levels; level++)
            {
                int k = level;
                Par.Rows(todo.Count, 4, Cancel.Never, delegate(int from, int to) { for (int i = from; i < to; i++) Halve(TileRect(todo[i]), k); });
            }
            foreach (int i in todo) dirty[i] = false;
        }

        Rectangle TileRect(int i)
        {
            int x = i % cols * Tile.Size, y = i / cols * Tile.Size;
            return new Rectangle(x, y, Math.Min(Tile.Size, W - x), Math.Min(Tile.Size, H - y));
        }

        void Halve(Rectangle r, int level)
        {
            int w = lw[level], h = lh[level], sw = lw[level - 1], sh = lh[level - 1];
            int x0 = Math.Min(w - 1, r.Left >> level), y0 = Math.Min(h - 1, r.Top >> level), x1 = Math.Min(w, ((r.Right - 1) >> level) + 1), y1 = Math.Min(h, ((r.Bottom - 1) >> level) + 1);
            uint* src = (uint*)mem[level - 1], dst = (uint*)mem[level];
            for (int y = y0; y < y1; y++)
            {
                uint* a = src + (long)Math.Min(sh - 1, y * 2) * sw, b = src + (long)Math.Min(sh - 1, y * 2 + 1) * sw, d = dst + (long)y * w;
                for (int x = x0; x < x1; x++)
                {
                    int u = Math.Min(sw - 1, x * 2), v = Math.Min(sw - 1, x * 2 + 1);
                    uint p = a[u], q = a[v], s = b[u], t = b[v];
                    uint rb = (p & 0xFF00FF) + (q & 0xFF00FF) + (s & 0xFF00FF) + (t & 0xFF00FF) + 0x20002;
                    uint ag = (p >> 8 & 0xFF00FF) + (q >> 8 & 0xFF00FF) + (s >> 8 & 0xFF00FF) + (t >> 8 & 0xFF00FF) + 0x20002;
                    d[x] = (rb >> 2 & 0xFF00FF) | (ag << 6 & 0xFF00FF00);
                }
            }
        }
    }
}
