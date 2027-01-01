using System;
using System.Collections.Generic;
using System.Drawing;

namespace SwiftPhoto.Editing
{
    internal static unsafe class Selection
    {
        /// <param name="mode">0 replace, 1 add, 2 take away, 3 keep what both have</param>
        public static MaskMap Combine(MaskMap old, MaskMap add, int mode, Rectangle area)
        {
            if (old == null || mode == 0) { if (mode == 2) { old = MaskMap.Rect(area); } else return add; }
            byte[] a = old.Read(area), b = add.Read(area);
            Par.Rows(area.Height, Cancel.Never, delegate(int from, int to)
            {
                for (int i = from * area.Width; i < to * area.Width; i++)
                    a[i] = mode == 1 ? (byte)(a[i] + b[i] - Compositor.Div255((uint)a[i] * b[i])) : mode == 2 ? (byte)Compositor.Div255((uint)a[i] * (255u - b[i])) : (byte)Compositor.Div255((uint)a[i] * b[i]);
            });
            return MaskMap.From(area, a);
        }

        public static MaskMap Invert(MaskMap m, Rectangle area)
        {
            if (m == null) return null;
            byte[] a = m.Read(area);
            for (int i = 0; i < a.Length; i++) a[i] = (byte)(255 - a[i]);
            return MaskMap.From(area, a);
        }

        static MaskMap Near(DocState s, int margin, Func<byte[], Rectangle, byte[]> fn)
        {
            Rectangle r = Rectangle.Intersect(s.Area, Rectangle.Inflate(s.Sel.Bounds(), margin, margin));
            if (r.Width <= 0 || r.Height <= 0) return s.Sel;
            byte[] o = fn(s.Sel.Read(r), r);
            return o == null ? null : MaskMap.From(r, o);
        }

        public static MaskMap Feather(DocState s, double radius, Cancel c) { return Near(s, (int)(radius * 3) + 2, delegate(byte[] m, Rectangle r) { return Blur.Mask(m, r.Width, r.Height, radius, c); }); }

        /// <summary>Grows (positive) or shrinks (negative) the selection evenly in every direction.</summary>
        public static MaskMap Grow(DocState s, double by, Cancel c)
        {
            return Near(s, (int)Math.Max(0, by) + 2, delegate(byte[] m, Rectangle r)
            {
                float[] d = Distance.To(m, r.Width, r.Height, by > 0, c);
                byte[] o = new byte[m.Length];
                for (int i = 0; i < o.Length; i++) { double v = by > 0 ? by + 0.5 - d[i] : d[i] + by; o[i] = (byte)Compositor.Clamp((int)(v * 255)); }
                return o;
            });
        }

        public static MaskMap Border(DocState s, double width, Cancel c)
        {
            return Near(s, (int)width + 2, delegate(byte[] m, Rectangle r)
            {
                float[] a = Distance.To(m, r.Width, r.Height, true, c), b = Distance.To(m, r.Width, r.Height, false, c);
                byte[] o = new byte[m.Length];
                for (int i = 0; i < o.Length; i++) o[i] = (byte)Compositor.Clamp((int)((width / 2 + 0.5 - Math.Max(a[i], b[i])) * 255));
                return o;
            });
        }

        public static MaskMap Smooth(DocState s, double radius, Cancel c)
        {
            return Near(s, (int)(radius * 3) + 2, delegate(byte[] m, Rectangle r)
            {
                byte[] o = Blur.Mask(m, r.Width, r.Height, radius, c);
                if (o != null) for (int i = 0; i < o.Length; i++) o[i] = (byte)Compositor.Clamp((int)((o[i] - 127.5) * Math.Max(1, radius) + 127.5));
                return o;
            });
        }

        static bool Like(uint a, uint b, int tol)
        {
            int aa = (int)(a >> 24), ba = (int)(b >> 24);
            if (aa < 8 && ba < 8) return true;
            return Math.Abs(aa - ba) <= tol && Math.Abs((int)(a >> 16 & 255) - (int)(b >> 16 & 255)) <= tol && Math.Abs((int)(a >> 8 & 255) - (int)(b >> 8 & 255)) <= tol && Math.Abs((int)(a & 255) - (int)(b & 255)) <= tol;
        }

        /// <summary>Selects pixels like the one clicked: the connected patch, or everywhere.</summary>
        public static byte[] Wand(Raster s, int x, int y, int tol, bool connected)
        {
            int w = s.W, h = s.H;
            byte[] m = new byte[w * h];
            uint want = s.P[y * w + x];
            if (!connected) { Par.Rows(h, Cancel.Never, delegate(int from, int to) { for (int i = from * w; i < to * w; i++) if (Like(s.P[i], want, tol)) m[i] = 255; }); return m; }
            Stack<int> todo = new Stack<int>();
            todo.Push(y * w + x);
            fixed (uint* p = s.P) fixed (byte* o = m)
                while (todo.Count > 0)
                {
                    int i = todo.Pop(), row = i / w * w;
                    if (o[i] != 0) continue;
                    int l = i, r = i;
                    while (l > row && o[l - 1] == 0 && Like(p[l - 1], want, tol)) l--;
                    while (r < row + w - 1 && o[r + 1] == 0 && Like(p[r + 1], want, tol)) r++;
                    for (int k = l; k <= r; k++) o[k] = 255;
                    for (int side = -w; side <= w; side += 2 * w)
                    {
                        if (row + side < 0 || row + side >= w * h) continue;
                        bool open = false;
                        for (int k = l + side; k <= r + side; k++) { bool ok = o[k] == 0 && Like(p[k], want, tol); if (ok && !open) todo.Push(k); open = ok; }
                    }
                }
            return m;
        }

        /// <summary>Softens the jagged outline of a hard-edged mask by half a pixel.</summary>
        public static byte[] Soften(byte[] m, int w, int h)
        {
            byte[] o = new byte[m.Length];
            Par.Rows(h, Cancel.Never, delegate(int from, int to)
            {
                for (int y = from; y < to; y++)
                {
                    int a = Math.Max(0, y - 1) * w, b = y * w, c = Math.Min(h - 1, y + 1) * w;
                    for (int x = 0; x < w; x++) { int l = Math.Max(0, x - 1), r = Math.Min(w - 1, x + 1); o[b + x] = (byte)((m[b + x] * 4 + (m[a + x] + m[c + x] + m[b + l] + m[b + r]) * 2 + m[a + l] + m[a + r] + m[c + l] + m[c + r] + 8) / 16); }
                }
            });
            return o;
        }

        public static byte[] ColorRange(Raster s, uint want, double fuzz, Cancel c)
        {
            byte[] m = new byte[s.W * s.H];
            int r0 = (int)(want >> 16 & 255), g0 = (int)(want >> 8 & 255), b0 = (int)(want & 255);
            Par.Rows(s.H, c, delegate(int from, int to)
            {
                for (int i = from * s.W; i < to * s.W; i++)
                {
                    uint p = s.P[i]; int r = (int)(p >> 16 & 255) - r0, g = (int)(p >> 8 & 255) - g0, b = (int)(p & 255) - b0;
                    double d = Math.Sqrt((r * r * 2 + g * g * 4 + b * b * 3) / 9.0) * 1.7;
                    m[i] = (byte)Compositor.Div255((uint)Compositor.Clamp((int)((1.5 - d / Math.Max(1, fuzz)) * 255)) * (p >> 24));
                }
            });
            return m;
        }

        /// <summary>Selects by brightness: 0 shadows, 1 midtones, 2 highlights.</summary>
        public static byte[] Tones(Raster s, int which)
        {
            byte[] m = new byte[s.W * s.H];
            Par.Rows(s.H, Cancel.Never, delegate(int from, int to)
            {
                for (int i = from * s.W; i < to * s.W; i++)
                {
                    uint p = s.P[i]; double y = ((p >> 16 & 255) * 77 + (p >> 8 & 255) * 151 + (p & 255) * 28) / 65280.0;
                    double v = which == 0 ? 1.5 - y * 3.5 : which == 2 ? y * 3.5 - 2 : 1.6 - Math.Abs(y - 0.5) * 4.5;
                    m[i] = (byte)Compositor.Div255((uint)Compositor.Clamp((int)(v * 255)) * (p >> 24));
                }
            });
            return m;
        }

        public static MaskMap OfLayer(Layer l, Rectangle area)
        {
            Raster r = l.ToRaster(area);
            byte[] m = new byte[r.P.Length];
            for (int i = 0; i < m.Length; i++) m[i] = (byte)(r.P[i] >> 24);
            return MaskMap.From(area, m);
        }

        /// <summary>
        /// Finds the thing that stands out inside a rough selection.
        /// </summary>
        public static byte[] Subject(Raster full, byte[] rough, Cancel c)
        {
            // Work small; the edge is then refined at full size.
            int k = Math.Max(1, Math.Max(full.W, full.H) / 360), w = Math.Max(1, full.W / k), h = Math.Max(1, full.H / k);
            Raster s = Geometry.Resize(full, w, h, 1, c);
            if (s == null) return null;
            byte[] inside = new byte[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) inside[y * w + x] = rough[Math.Min(full.H - 1, (int)((y + 0.5) * full.H / h)) * full.W + Math.Min(full.W - 1, (int)((x + 0.5) * full.W / w))];
            byte[] keep = Cut.Find(s, inside, c);
            if (keep == null) return null;
            int n = 0;
            foreach (byte v in keep) if (v != 0) n++;
            if (n < 20) return rough;       // nothing stands out
            FillHoles(keep, w, h);
            byte[] o = new byte[full.W * full.H];
            Raster small = new Raster(w, h);
            byte[] edge = Blur.Mask(keep, w, h, 0.8, c);
            if (edge == null) return null;
            for (int i = 0; i < keep.Length; i++) small.P[i] = 0xFF000000u | edge[i];
            Raster big = Geometry.Resize(small, full.W, full.H, 1, c);
            if (big == null) return null;
            double hard = Math.Max(1, k * 0.6);
            for (int i = 0; i < o.Length; i++) o[i] = (byte)Compositor.Clamp((int)(((int)(big.P[i] & 255) - 127.5) * hard + 127.5));
            return o;
        }

        /// <summary>Drops small specks and fills enclosed gaps.</summary>
        static void FillHoles(byte[] m, int w, int h)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                byte want = pass == 0 ? (byte)0 : (byte)255;
                int[] label = new int[m.Length]; List<int> sizes = new List<int> { 0 }; List<bool> edge = new List<bool> { true };
                Stack<int> todo = new Stack<int>();
                for (int i = 0; i < m.Length; i++)
                {
                    if (m[i] != want || label[i] != 0) continue;
                    int id = sizes.Count, n = 0; bool touches = false;
                    todo.Push(i); label[i] = id;
                    while (todo.Count > 0)
                    {
                        int j = todo.Pop(), x = j % w, y = j / w; n++;
                        if (x == 0 || y == 0 || x == w - 1 || y == h - 1) touches = true;
                        if (x > 0 && m[j - 1] == want && label[j - 1] == 0) { label[j - 1] = id; todo.Push(j - 1); }
                        if (x < w - 1 && m[j + 1] == want && label[j + 1] == 0) { label[j + 1] = id; todo.Push(j + 1); }
                        if (y > 0 && m[j - w] == want && label[j - w] == 0) { label[j - w] = id; todo.Push(j - w); }
                        if (y < h - 1 && m[j + w] == want && label[j + w] == 0) { label[j + w] = id; todo.Push(j + w); }
                    }
                    sizes.Add(n); edge.Add(touches);
                }
                int most = 0;
                foreach (int n in sizes) most = Math.Max(most, n);
                for (int i = 0; i < m.Length; i++) if (m[i] == want && (pass == 0 ? !edge[label[i]] && sizes[label[i]] < m.Length / 50 : sizes[label[i]] < most / 12)) m[i] = (byte)(255 - want);
            }
        }
    }
}
