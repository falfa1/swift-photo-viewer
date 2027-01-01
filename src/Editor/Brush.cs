using System;
using System.Collections.Generic;
using System.Drawing;

namespace SwiftPhoto.Editing
{
    internal enum BrushKind { Brush, Pencil, Eraser, Clone, History, Heal, SpotHeal, Dodge, Burn, Sponge, RedEye, Blur, Sharpen, Smudge, Push, Bloat, Pucker, Twirl, SelectAdd, SelectRemove }

    internal sealed class BrushSpec
    {
        public BrushKind Kind;
        public double Size = 30, Hardness = 0.8, Opacity = 1, Flow = 1;
        public Blend Mode = Blend.Normal;
        public uint Color = 0xFF000000;
        public int Range = 1;               // dodge and burn: 0 shadows, 1 midtones, 2 highlights
        public bool More;                   // sponge: add colour instead of removing it
        public bool AllLayers;              // clone and heal: copy from the finished picture
        public int OffX, OffY;              // clone and heal: where to copy from
        public DocState Past;               // history brush: what to paint back
    }

    /// <summary>
    /// One brush stroke. Coverage is collected separately and the result always worked out from the
    /// untouched layer, so going over the same spot twice in one stroke never doubles the effect.
    /// </summary>
    internal sealed unsafe class Stroke
    {
        readonly DocState start;
        readonly BrushSpec b;
        readonly Layer layer;
        readonly int ox, oy;                // offset of the thing being painted on
        readonly bool onMask, onSel;
        readonly MaskMap sel, baseMask;
        PixelMap work;                      // being changed
        MaskMap mask;                       // being changed, when painting on a mask or selection
        readonly MaskMap cover = MaskMap.None.Edit();
        readonly PixelMap source;
        readonly byte[] table;
        readonly Dictionary<int, byte[]> tips = new Dictionary<int, byte[]>();
        double lastX, lastY, left;
        bool begun;
        Rectangle touched;
        uint[] carry; int carryW;
        Raster whole; float[] fx, fy; int gw, gh;       // distortion field, one value every 4 pixels

        public DocState Live { get; private set; }
        public bool Changed { get { return !touched.IsEmpty; } }

        /// <summary>Why this stroke is not possible, or null.</summary>
        public static string Problem(DocState s, BrushKind k)
        {
            if (k == BrushKind.SelectAdd || k == BrushKind.SelectRemove) return null;
            Layer l = s.Current;
            if (l == null) return "Add a layer first";
            if (!l.Visible) return "This layer is hidden";
            if (s.OnMask && l.Mask != null) return k <= BrushKind.Eraser ? null : "This tool works on the layer, not on its mask";
            if (l.Adjust != null) return "Adjustment layers can't be painted on. Use their mask, or pick another layer.";
            return null;
        }

        public Stroke(DocState s, BrushSpec spec)
        {
            start = s; b = spec; layer = s.Current;
            onSel = b.Kind >= BrushKind.SelectAdd;
            onMask = !onSel && s.OnMask && layer.Mask != null;
            sel = onSel ? null : s.Sel;
            if (onSel) { baseMask = s.Sel ?? MaskMap.None; }
            else { ox = layer.X; oy = layer.Y; baseMask = onMask ? layer.Mask : null; }
            Live = s.Clone();
            if (onSel) { mask = baseMask.Edit(); Live.Sel = mask; }
            else
            {
                Layer l = layer.Clone();
                if (onMask) l.Mask = mask = baseMask.Edit();
                else { l.Px = work = layer.Px.Edit(); l.Text = null; }
                Live = s.WithCurrent(l);
            }
            if (b.Kind == BrushKind.Clone || b.Kind == BrushKind.Heal)
                source = b.AllLayers ? PixelMap.From(s.Area, Compositor.Flatten(s, s.Area)) : null;
            if (b.Kind == BrushKind.History) source = PastPixels();
            if (b.Kind == BrushKind.Dodge || b.Kind == BrushKind.Burn) table = ToneTable();
            if (b.Kind >= BrushKind.Push && b.Kind <= BrushKind.Twirl)
            {
                whole = layer.ToRaster(s.Area);
                gw = s.W / 4 + 2; gh = s.H / 4 + 2;
                fx = new float[gw * gh]; fy = new float[gw * gh];
            }
        }

        PixelMap PastPixels()
        {
            DocState p = b.Past;
            if (p == null) return layer.Px;
            foreach (Layer l in p.Layers) if (l.Id == layer.Id) { if (l.X == ox && l.Y == oy) return Shifted(l); return PixelMap.From(start.Area, l.ToRaster(start.Area)); }
            return p.W == start.W && p.H == start.H ? PixelMap.From(start.Area, Compositor.Flatten(p, p.Area)) : PixelMap.Empty;
        }
        PixelMap Shifted(Layer l) { return PixelMap.From(start.Area, l.ToRaster(start.Area)); }

        byte[] ToneTable()
        {
            byte[] t = new byte[65536];
            for (int c = 0; c < 256; c++)
                for (int i = 0; i < 256; i++)
                {
                    double v = i / 255.0, e = c / 255.0 * 0.6, w = b.Range == 0 ? (1 - v) * (1 - v) : b.Range == 2 ? v * v : 4 * v * (1 - v) * 0.6 + 0.15;
                    t[c << 8 | i] = (byte)Compositor.Clamp((int)((b.Kind == BrushKind.Dodge ? v + e * w * (b.Range == 0 ? v * 2.2 + 0.03 : 1 - v) * 1.4 : v - e * w * v * 1.1) * 255 + 0.5));
                }
            return t;
        }

        // ---- following the pointer ------------------------------------------------------------------------

        /// <summary>Continues the stroke to this point and returns the area of the picture that changed.</summary>
        public Rectangle To(double x, double y)
        {
            Rectangle dirty = Rectangle.Empty;
            bool wet = b.Kind >= BrushKind.Blur && b.Kind <= BrushKind.Twirl;
            double gap = Math.Max(1, b.Size * (b.Kind >= BrushKind.Push && !onSel ? 0.1 : b.Kind == BrushKind.Smudge ? 0.05 : wet ? 0.15 : 0.08));
            if (!begun)
            {
                begun = true; lastX = x; lastY = y; left = gap;
                if (b.Kind != BrushKind.Push) dirty = Dab(x, y, 0, 0);
            }
            else
            {
                double dx = x - lastX, dy = y - lastY, len = Math.Sqrt(dx * dx + dy * dy), at = left;
                if (len > 200000) return dirty;
                double px = lastX, py = lastY;
                for (; at <= len; at += gap)
                {
                    double nx = lastX + dx * at / len, ny = lastY + dy * at / len;
                    dirty = Union(dirty, Dab(nx, ny, nx - px, ny - py));
                    px = nx; py = ny;
                }
                left = at - len; lastX = x; lastY = y;
            }
            if (!wet && !dirty.IsEmpty) Apply(dirty);
            touched = Union(touched, dirty);
            return dirty;
        }

        static Rectangle Union(Rectangle a, Rectangle z) { return a.IsEmpty ? z : z.IsEmpty ? a : Rectangle.Union(a, z); }

        /// <summary>The brush shape, centred in a square of side n.</summary>
        byte[] Tip(double x, double y, out int left, out int top, out int n)
        {
            double r = b.Size / 2;
            n = (int)Math.Ceiling(b.Size) + 3;
            int steps = b.Kind == BrushKind.Pencil || b.Size > 60 ? 1 : 4;
            double gx = Math.Floor(x * steps) / steps, gy = Math.Floor(y * steps) / steps;
            int ix = (int)Math.Floor(gx), iy = (int)Math.Floor(gy), sx = (int)((gx - ix) * steps), sy = (int)((gy - iy) * steps), half = n / 2, size = n;
            left = ix - half; top = iy - half;
            byte[] t;
            if (tips.TryGetValue(sy * 8 + sx, out t)) return t;
            t = new byte[n * n];
            double cx = half + (sx + 0.5) / steps, cy = half + (sy + 0.5) / steps, inner = r * Math.Min(0.99, b.Hardness);
            bool hard = b.Kind == BrushKind.Pencil;
            byte[] tt = t;
            Par.Rows(n, Cancel.Never, delegate(int from, int to)
            {
                for (int j = from; j < to; j++)
                    for (int i = 0; i < size; i++)
                    {
                        double dx = i + 0.5 - cx, dy = j + 0.5 - cy, d = Math.Sqrt(dx * dx + dy * dy), a = Math.Max(0, Math.Min(1, r + 0.5 - d));
                        if (hard) a = d <= Math.Max(0.5, r) ? 1 : 0;
                        else if (r - inner > 0.75 && d > inner) { double q = Math.Min(1, (d - inner) / (r - inner)); a = Math.Min(a, 0.5 + 0.5 * Math.Cos(q * Math.PI)); }
                        if (!hard && b.Size < 1) a *= b.Size;
                        tt[j * size + i] = (byte)(a * 255 + 0.5);
                    }
            });
            tips[sy * 8 + sx] = t;
            return t;
        }

        Rectangle Dab(double x, double y, double mx, double my)
        {
            if (b.Kind >= BrushKind.Push && b.Kind <= BrushKind.Twirl) return Bend(x, y, mx, my);
            int l, t, n;
            byte[] tip = Tip(x, y, out l, out t, out n);
            Rectangle r = Rectangle.Intersect(start.Area, new Rectangle(l, t, n, n));
            if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;
            if (b.Kind >= BrushKind.Blur && b.Kind <= BrushKind.Smudge) { Wet(tip, l, t, n, r); return r; }
            uint flow = (uint)(Math.Max(0.01, Math.Min(1, b.Flow)) * 255 + 0.5);
            Rectangle c = Tile.Cover(r);
            List<byte[]> tiles = new List<byte[]>();
            for (int ty = c.Top; ty < c.Bottom; ty++) for (int tx = c.Left; tx < c.Right; tx++) tiles.Add(cover.Write(tx, ty));
            Action<int, int> body = delegate(int from, int to)
            {
                for (int i = from; i < to; i++)
                {
                    int tx = c.Left + i % c.Width, ty = c.Top + i / c.Width;
                    Rectangle part = Rectangle.Intersect(r, new Rectangle(tx * Tile.Size, ty * Tile.Size, Tile.Size, Tile.Size));
                    fixed (byte* d = tiles[i]) fixed (byte* s = tip)
                        for (int yy = part.Top; yy < part.Bottom; yy++)
                        {
                            byte* dr = d + (yy & Tile.Mask) * Tile.Size + (part.X & Tile.Mask), sr = s + (yy - t) * n + part.X - l;
                            if (flow == 255) { for (int k = 0; k < part.Width; k++) if (sr[k] > dr[k]) dr[k] = sr[k]; }
                            else for (int k = 0; k < part.Width; k++) if (sr[k] != 0) dr[k] = (byte)(dr[k] + Compositor.Div255((255u - dr[k]) * Compositor.Div255(sr[k] * flow)));
                        }
                }
            };
            if (tiles.Count > 6) Par.Rows(tiles.Count, 1, Cancel.Never, body); else body(0, tiles.Count);
            return r;
        }

        // ---- turning coverage into pixels ------------------------------------------------------------------------

        void Apply(Rectangle dirty)
        {
            Rectangle local = dirty; local.Offset(-ox, -oy);
            Rectangle c = Tile.Cover(local);
            int count = c.Width * c.Height;
            uint[][] px = new uint[count][]; byte[][] ms = new byte[count][];
            for (int i = 0; i < count; i++) { int tx = c.Left + i % c.Width, ty = c.Top + i / c.Width; if (mask != null) ms[i] = mask.Write(tx, ty); else px[i] = work.Write(tx, ty); }
            uint op = (uint)(Math.Max(0, Math.Min(1, b.Opacity)) * 255 + 0.5);
            Action<int, int> body = delegate(int from, int to)
            {
                byte* cov = stackalloc byte[Tile.Size], sl = stackalloc byte[Tile.Size];
                uint* src = stackalloc uint[Tile.Size], acc = stackalloc uint[Tile.Size], orig = stackalloc uint[Tile.Size];
                for (int i = from; i < to; i++)
                {
                    int tx = c.Left + i % c.Width, ty = c.Top + i / c.Width;
                    Rectangle part = Rectangle.Intersect(local, new Rectangle(tx * Tile.Size, ty * Tile.Size, Tile.Size, Tile.Size));
                    for (int y = part.Top; y < part.Bottom; y++)
                    {
                        int n = part.Width, at = (y & Tile.Mask) * Tile.Size + (part.X & Tile.Mask);
                        Rectangle row = new Rectangle(part.X + ox, y + oy, n, 1);
                        cover.Read(row, cov, n);
                        if (sel != null) { sel.Read(row, sl, n); for (int k = 0; k < n; k++) cov[k] = (byte)Compositor.Div255((uint)cov[k] * sl[k]); }
                        if (op != 255) for (int k = 0; k < n; k++) cov[k] = (byte)Compositor.Div255(cov[k] * op);
                        if (mask != null)
                        {
                            baseMask.Read(new Rectangle(part.X, y, n, 1), sl, n);
                            uint v = onSel ? (b.Kind == BrushKind.SelectAdd ? 255u : 0u) : b.Kind == BrushKind.Eraser ? 0u : ((b.Color >> 16 & 255) * 77 + (b.Color >> 8 & 255) * 151 + (b.Color & 255) * 28) >> 8;
                            fixed (byte* d = ms[i]) for (int k = 0; k < n; k++) d[at + k] = (byte)Compositor.Div255(v * cov[k] + sl[k] * (255u - cov[k]));
                            continue;
                        }
                        layer.Px.Read(new Rectangle(part.X, y, n, 1), orig, n);
                        fixed (uint* dt = px[i]) Row(orig, dt + at, cov, src, acc, n, row);
                    }
                }
            };
            if (count > 3) Par.Rows(count, 1, Cancel.Never, body); else body(0, count);
        }

        void Row(uint* o, uint* d, byte* cov, uint* src, uint* acc, int n, Rectangle row)
        {
            switch (b.Kind)
            {
                case BrushKind.Eraser:
                    for (int k = 0; k < n; k++) { uint a = Compositor.Div255((o[k] >> 24) * (255u - cov[k])); d[k] = a == 0 ? 0 : a << 24 | (o[k] & 0xFFFFFF); }
                    return;
                case BrushKind.Dodge: case BrushKind.Burn:
                    fixed (byte* t = table) for (int k = 0; k < n; k++) { uint p = o[k]; byte* q = t + (cov[k] << 8); d[k] = (p & 0xFF000000) | (uint)q[p >> 16 & 255] << 16 | (uint)q[p >> 8 & 255] << 8 | q[p & 255]; }
                    return;
                case BrushKind.Sponge:
                    for (int k = 0; k < n; k++)
                    {
                        uint p = o[k]; int r = (int)(p >> 16 & 255), g = (int)(p >> 8 & 255), bl = (int)(p & 255), y = (r * 77 + g * 151 + bl * 28) >> 8, f = b.More ? 256 + cov[k] : 256 - cov[k];
                        d[k] = (p & 0xFF000000) | (uint)Compositor.Clamp(y + ((r - y) * f >> 8)) << 16 | (uint)Compositor.Clamp(y + ((g - y) * f >> 8)) << 8 | (uint)Compositor.Clamp(y + ((bl - y) * f >> 8));
                    }
                    return;
                case BrushKind.RedEye:
                    for (int k = 0; k < n; k++)
                    {
                        uint p = o[k]; int r = (int)(p >> 16 & 255), g = (int)(p >> 8 & 255), bl = (int)(p & 255), m = Math.Max(g, bl), f = Compositor.Clamp((r - m - 12) * 6) * cov[k] / 255;
                        d[k] = f <= 0 ? p : (p & 0xFF000000) | (uint)(r + ((g + bl) / 2 - r) * f / 255) << 16 | (p & 0xFFFF);
                    }
                    return;
                case BrushKind.SpotHeal:
                    for (int k = 0; k < n; k++) { uint p = o[k], f = 255 - cov[k] * 120u / 255; d[k] = (p & 0xFF000000) | Compositor.Div255((p >> 16 & 255) * f) << 16 | Compositor.Div255((p >> 8 & 255) * f) << 8 | Compositor.Div255((p & 255) * f); }
                    return;
                case BrushKind.Clone: case BrushKind.Heal: case BrushKind.History: ReadSource(new Rectangle(row.X, row.Y, n, 1), src, n); break;
                default: for (int k = 0; k < n; k++) src[k] = b.Color | 0xFF000000; break;
            }
            for (int k = 0; k < n; k++) acc[k] = Compositor.Multiply(o[k]);
            Compositor.Span(acc, src, cov, n, 100, b.Mode, false);
            if (b.Kind == BrushKind.History) for (int k = 0; k < n; k++)
                {   // painting back must also bring back transparency
                    uint a = cov[k], p = Compositor.Multiply(o[k]), q = Compositor.Multiply(src[k]), ia = 255 - a;
                    acc[k] = Compositor.Div255((p >> 24) * ia + (q >> 24) * a) << 24 | Compositor.Div255((p >> 16 & 255) * ia + (q >> 16 & 255) * a) << 16 | Compositor.Div255((p >> 8 & 255) * ia + (q >> 8 & 255) * a) << 8 | Compositor.Div255((p & 255) * ia + (q & 255) * a);
                }
            for (int k = 0; k < n; k++) d[k] = cov[k] == 0 ? o[k] : Compositor.Unmultiply(acc[k]);
        }

        void ReadSource(Rectangle r, uint* dst, int stride)
        {
            r.Offset(b.Kind == BrushKind.History ? 0 : b.OffX, b.Kind == BrushKind.History ? 0 : b.OffY);
            if (source != null) { source.Read(r, dst, stride); return; }
            r.Offset(-ox, -oy);
            layer.Px.Read(r, dst, stride);
        }

        // ---- blur, sharpen and smudge work on what is already there ----------------------------------------------------

        uint[] ReadWork(Rectangle doc)
        {
            uint[] p = new uint[doc.Width * doc.Height];
            doc.Offset(-ox, -oy);
            fixed (uint* q = p) { work.Read(doc, q, doc.Width); for (int i = 0; i < p.Length; i++) q[i] = Compositor.Multiply(q[i]); }
            return p;
        }

        static uint Lerp(uint p, uint q, uint a)
        {
            uint ia = 255 - a;
            return Compositor.Div255((p >> 24) * ia + (q >> 24) * a) << 24 | Compositor.Div255((p >> 16 & 255) * ia + (q >> 16 & 255) * a) << 16 | Compositor.Div255((p >> 8 & 255) * ia + (q >> 8 & 255) * a) << 8 | Compositor.Div255((p & 255) * ia + (q & 255) * a);
        }

        void Wet(byte[] tip, int l, int t, int n, Rectangle r)
        {
            uint strength = (uint)(Math.Max(0, Math.Min(1, b.Opacity)) * 255);
            uint[] cur, next;
            if (b.Kind == BrushKind.Smudge)
            {
                // The brush carries paint along. Outside the picture there is nothing to pick up.
                cur = ReadWork(r);
                if (carry == null) { carry = new uint[n * n]; carryW = n; for (int y = 0; y < r.Height; y++) Array.Copy(cur, y * r.Width, carry, (r.Y - t + y) * n + r.X - l, r.Width); return; }
                next = new uint[cur.Length];
                for (int y = 0; y < r.Height; y++) for (int x = 0; x < r.Width; x++) { uint c = carry[(r.Y - t + y) * n + r.X - l + x]; next[y * r.Width + x] = c == 0 ? cur[y * r.Width + x] : c; }
            }
            else
            {
                Rectangle wide = Rectangle.Intersect(start.Area, Rectangle.Inflate(r, 2, 2));
                uint[] a = ReadWork(wide);
                int w = wide.Width, h = wide.Height;
                uint[] soft = new uint[a.Length];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        uint s0 = 0, s1 = 0, s2 = 0, s3 = 0;
                        for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                        { uint p = a[Math.Max(0, Math.Min(h - 1, y + dy)) * w + Math.Max(0, Math.Min(w - 1, x + dx))], k = (uint)((2 - Math.Abs(dx)) * (2 - Math.Abs(dy))); s0 += (p & 255) * k; s1 += (p >> 8 & 255) * k; s2 += (p >> 16 & 255) * k; s3 += (p >> 24) * k; }
                        soft[y * w + x] = (s3 + 8) >> 4 << 24 | (s2 + 8) >> 4 << 16 | (s1 + 8) >> 4 << 8 | (s0 + 8) >> 4;
                    }
                cur = new uint[r.Width * r.Height]; next = new uint[cur.Length];
                for (int y = 0; y < r.Height; y++)
                    for (int x = 0; x < r.Width; x++)
                    {
                        int i = (r.Y - wide.Y + y) * w + r.X - wide.X + x; uint p = a[i], q = soft[i]; cur[y * r.Width + x] = p;
                        if (b.Kind == BrushKind.Blur) { next[y * r.Width + x] = q; continue; }
                        uint al = p >> 24, o = al << 24;
                        for (int ch = 0; ch < 24; ch += 8) { int v = (int)(p >> ch & 255); o |= (uint)Math.Max(0, Math.Min((int)al, v + (v - (int)(q >> ch & 255)) / 2)) << ch; }
                        next[y * r.Width + x] = o;
                    }
            }
            byte[] sl = sel == null ? null : sel.Read(r);
            for (int y = 0; y < r.Height; y++)
                for (int x = 0; x < r.Width; x++)
                {
                    int i = y * r.Width + x;
                    uint a = Compositor.Div255(tip[(r.Y - t + y) * n + r.X - l + x] * strength);
                    if (sl != null) a = Compositor.Div255(a * sl[i]);
                    uint v = Lerp(cur[i], next[i], a);
                    if (b.Kind == BrushKind.Smudge) carry[(r.Y - t + y) * n + r.X - l + x] = v;
                    cur[i] = v;
                }
            Write(r, cur);
        }

        void Write(Rectangle doc, uint[] premultiplied)
        {
            Rectangle local = doc; local.Offset(-ox, -oy);
            Rectangle c = Tile.Cover(local);
            for (int ty = c.Top; ty < c.Bottom; ty++)
                for (int tx = c.Left; tx < c.Right; tx++)
                {
                    uint[] t = work.Write(tx, ty);
                    Rectangle part = Rectangle.Intersect(local, new Rectangle(tx * Tile.Size, ty * Tile.Size, Tile.Size, Tile.Size));
                    for (int y = part.Top; y < part.Bottom; y++) for (int x = part.Left; x < part.Right; x++)
                        {   // pixels that did not change stay exactly as they were, without rounding
                            int at = (y & Tile.Mask) * Tile.Size + (x & Tile.Mask); uint v = premultiplied[(y - local.Y) * local.Width + x - local.X];
                            if (Compositor.Multiply(t[at]) != v) t[at] = Compositor.Unmultiply(v);
                        }
                }
        }

        // ---- liquify ------------------------------------------------------------------------------------------------------

        static float Field(float[] f, int w, int h, double x, double y)
        {
            x = Math.Max(0, Math.Min(w - 1.001, x)); y = Math.Max(0, Math.Min(h - 1.001, y));
            int ix = (int)x, iy = (int)y; float u = (float)(x - ix), v = (float)(y - iy); int i = iy * w + ix;
            return (f[i] * (1 - u) + f[i + 1] * u) * (1 - v) + (f[i + w] * (1 - u) + f[i + w + 1] * u) * v;
        }

        Rectangle Bend(double x, double y, double mx, double my)
        {
            double r = Math.Max(4, b.Size / 2), power = Math.Max(0, Math.Min(1, b.Opacity));
            int x0 = Math.Max(0, (int)((x - r) / 4)), y0 = Math.Max(0, (int)((y - r) / 4)), x1 = Math.Min(gw, (int)((x + r) / 4) + 2), y1 = Math.Min(gh, (int)((y + r) / 4) + 2);
            if (x1 <= x0 || y1 <= y0) return Rectangle.Empty;
            float[] nx = new float[(x1 - x0) * (y1 - y0)], ny = new float[nx.Length];
            for (int j = y0; j < y1; j++)
                for (int i = x0; i < x1; i++)
                {
                    double px = i * 4, py = j * 4, dx = px - x, dy = py - y, q = (dx * dx + dy * dy) / (r * r), w = q >= 1 ? 0 : (1 - q) * (1 - q) * power, ex, ey;
                    if (b.Kind == BrushKind.Push) { ex = -mx * w; ey = -my * w; }
                    else if (b.Kind == BrushKind.Bloat) { ex = -dx * w * 0.06; ey = -dy * w * 0.06; }
                    else if (b.Kind == BrushKind.Pucker) { ex = dx * w * 0.06; ey = dy * w * 0.06; }
                    else { ex = -dy * w * 0.06; ey = dx * w * 0.06; }
                    int k = (j - y0) * (x1 - x0) + i - x0;
                    nx[k] = (float)(Field(fx, gw, gh, (px + ex) / 4, (py + ey) / 4) + ex); ny[k] = (float)(Field(fy, gw, gh, (px + ex) / 4, (py + ey) / 4) + ey);
                }
            for (int j = y0; j < y1; j++) { Array.Copy(nx, (j - y0) * (x1 - x0), fx, j * gw + x0, x1 - x0); Array.Copy(ny, (j - y0) * (x1 - x0), fy, j * gw + x0, x1 - x0); }
            Rectangle area = Rectangle.Intersect(start.Area, Rectangle.FromLTRB(x0 * 4 - 4, y0 * 4 - 4, x1 * 4 + 4, y1 * 4 + 4));
            if (area.Width <= 0 || area.Height <= 0) return Rectangle.Empty;
            uint[] o = new uint[area.Width * area.Height];
            byte[] sl = sel == null ? null : sel.Read(area);
            Par.Rows(area.Height, Cancel.Never, delegate(int from, int to)
            {
                fixed (uint* p = whole.P)
                    for (int j = from; j < to; j++)
                        for (int i = 0; i < area.Width; i++)
                        {
                            double ux = area.X + i, uy = area.Y + j; int k = j * area.Width + i;
                            float a = Field(fx, gw, gh, ux / 4, uy / 4), z = Field(fy, gw, gh, ux / 4, uy / 4);
                            uint was = whole.P[(area.Y + j) * whole.W + area.X + i];
                            uint v = a == 0 && z == 0 ? was : Filters.Sample(p, whole.W, whole.H, ux + 0.5 + a, uy + 0.5 + z, false);
                            v = Compositor.Multiply(v);
                            o[k] = sl == null || sl[k] == 255 ? v : Lerp(Compositor.Multiply(was), v, sl[k]);
                        }
            });
            Write(area, o);
            return area;
        }

        // ---- the end of the stroke -------------------------------------------------------------------------------------------

        /// <summary>The finished result. Healing does its real work here, so this may run on another thread.</summary>
        public DocState Finish(Cancel c)
        {
            if (touched.IsEmpty) return start;
            if (onSel) { mask.Done(); return start.WithSel(mask); }
            Layer l = layer.Clone();
            if (onMask) { l.Mask = mask.Done(); return start.WithCurrent(l); }
            l.Text = null;
            if (b.Kind == BrushKind.Heal || b.Kind == BrushKind.SpotHeal)
            {
                Raster fixedUp = Repair(c);
                return fixedUp == null ? start : start.WithCurrent(l.WithRaster(repaired, fixedUp));
            }
            List<long> blank = new List<long>();
            foreach (KeyValuePair<long, uint[]> t in work.Tiles)
            {
                if (layer.Px.Get(Tile.X(t.Key), Tile.Y(t.Key)) == t.Value) continue;
                uint any = 0;
                foreach (uint v in t.Value) any |= v;
                if (any == 0) blank.Add(t.Key);
            }
            foreach (long k in blank) work.Set(Tile.X(k), Tile.Y(k), null);
            l.Px = work.Done();
            return start.WithCurrent(l);
        }

        Rectangle repaired;

        Raster Repair(Cancel c)
        {
            int margin = b.Kind == BrushKind.Heal ? 6 : (int)Math.Min(600, Math.Max(40, Math.Max(b.Size * 1.5, Math.Min(touched.Width, touched.Height) * 1.2)));
            Rectangle r = repaired = Rectangle.Intersect(start.Area, Rectangle.Inflate(touched, margin, margin));
            Raster orig = layer.ToRaster(r), patched;
            byte[] cov = cover.Read(r), hole = new byte[cov.Length];
            if (sel != null) { byte[] sl = sel.Read(r); for (int i = 0; i < cov.Length; i++) cov[i] = (byte)Compositor.Div255((uint)cov[i] * sl[i]); }
            for (int i = 0; i < hole.Length; i++) hole[i] = cov[i] > 8 ? (byte)255 : (byte)0;
            if (b.Kind == BrushKind.SpotHeal) patched = Patch.Fill(orig, hole, c);
            else
            {
                patched = new Raster(r.Width, r.Height);
                fixed (uint* p = patched.P) ReadSource(r, p, r.Width);
                patched = Patch.Heal(orig, patched, hole);
            }
            if (patched == null) return null;
            uint op = (uint)(Math.Max(0, Math.Min(1, b.Opacity)) * 255);
            for (int i = 0; i < cov.Length; i++)
            {
                // Spot healing covers its whole area: half-removed spots would still show.
                uint a = b.Kind == BrushKind.SpotHeal ? (uint)Math.Min(255, cov[i] * 3) : cov[i];
                a = Compositor.Div255(a * op);
                patched.P[i] = a == 0 ? orig.P[i] : Compositor.Unmultiply(Lerp(Compositor.Multiply(orig.P[i]), Compositor.Multiply(patched.P[i]), a));
            }
            return patched;
        }
    }
}
