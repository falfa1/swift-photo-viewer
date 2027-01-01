using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace SwiftPhoto.Editing
{
    /// <summary>A 3 x 3 perspective transform: covers moving, scaling, turning, slanting and free corners.</summary>
    internal sealed class Warp
    {
        readonly double[] m;
        Warp(double[] v) { m = v; }

        /// <summary>Maps the unit square to four corners: top left, top right, bottom right, bottom left.</summary>
        public static Warp ToQuad(PointF[] q)
        {
            double x0 = q[0].X, y0 = q[0].Y, x1 = q[1].X, y1 = q[1].Y, x2 = q[2].X, y2 = q[2].Y, x3 = q[3].X, y3 = q[3].Y;
            double sx = x0 - x1 + x2 - x3, sy = y0 - y1 + y2 - y3, dx1 = x1 - x2, dy1 = y1 - y2, dx2 = x3 - x2, dy2 = y3 - y2, det = dx1 * dy2 - dx2 * dy1;
            if (Math.Abs(det) < 1e-9) return null;
            double g = (sx * dy2 - dx2 * sy) / det, h = (dx1 * sy - sx * dy1) / det;
            return new Warp(new double[] { x1 - x0 + g * x1, x3 - x0 + h * x3, x0, y1 - y0 + g * y1, y3 - y0 + h * y3, y0, g, h, 1 });
        }

        public Warp Inverse()
        {
            double a = m[0], b = m[1], c = m[2], d = m[3], e = m[4], f = m[5], g = m[6], h = m[7], i = m[8];
            double det = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
            if (Math.Abs(det) < 1e-12 || double.IsNaN(det)) return null;
            return new Warp(new double[] { (e * i - f * h) / det, (c * h - b * i) / det, (b * f - c * e) / det, (f * g - d * i) / det, (a * i - c * g) / det, (c * d - a * f) / det, (d * h - e * g) / det, (b * g - a * h) / det, (a * e - b * d) / det });
        }

        /// <summary>Returns false for points on or behind the horizon.</summary>
        public bool Map(double x, double y, out double u, out double v)
        {
            double w = m[6] * x + m[7] * y + m[8];
            if (w <= 1e-9) { u = v = 0; return false; }
            u = (m[0] * x + m[1] * y + m[2]) / w; v = (m[3] * x + m[4] * y + m[5]) / w;
            return true;
        }
    }

    internal static unsafe class Geometry
    {
        // ---- resizing ------------------------------------------------------------------------------------

        public static readonly string[] Methods = { "Automatic (sharpest)", "Smooth", "Hard edges (pixel art)" };

        static double Kernel(int method, double x)
        {
            x = Math.Abs(x);
            if (method == 0) { if (x < 1e-8) return 1; if (x >= 3) return 0; double p = Math.PI * x; return 3 * Math.Sin(p) * Math.Sin(p / 3) / (p * p); }   // Lanczos
            return x < 1 ? 1 - x : 0;
        }

        static void Weights(int from, int to, int method, out int[] start, out float[][] w)
        {
            double scale = (double)from / to, wide = Math.Max(1, scale), reach = (method == 0 ? 3 : 1) * wide;
            start = new int[to]; w = new float[to][];
            for (int i = 0; i < to; i++)
            {
                double c = (i + 0.5) * scale;
                if (method == 2) { start[i] = Math.Min(from - 1, (int)c); w[i] = new float[] { 1 }; continue; }
                int a = Math.Max(0, (int)Math.Floor(c - reach)), b = Math.Min(from - 1, (int)Math.Ceiling(c + reach));
                float[] k = new float[b - a + 1];
                double sum = 0;
                for (int j = a; j <= b; j++) sum += k[j - a] = (float)Kernel(method, (j + 0.5 - c) / wide);
                if (Math.Abs(sum) < 1e-6) { k[k.Length / 2] = 1; sum = 1; }
                for (int j = 0; j < k.Length; j++) k[j] = (float)(k[j] / sum);
                start[i] = a; w[i] = k;
            }
        }

        public static Raster Resize(Raster s, int w, int h, int method, Cancel c)
        {
            if (w == s.W && h == s.H) return s;
            int[] xs, ys; float[][] xw, yw;
            Weights(s.W, w, method, out xs, out xw);
            Weights(s.H, h, method, out ys, out yw);
            Raster r = new Raster(w, h);
            Par.Rows(h, 16, c, delegate(int from, int to)
            {
                int top = int.MaxValue, bottom = 0;
                for (int y = from; y < to; y++) { top = Math.Min(top, ys[y]); bottom = Math.Max(bottom, ys[y] + yw[y].Length); }
                float[] mid = new float[(bottom - top) * w * 4];
                fixed (uint* sp = s.P) fixed (float* mp = mid) fixed (uint* rp = r.P)
                {
                    for (int y = top; y < bottom; y++)
                    {
                        uint* row = sp + (long)y * s.W;
                        float* d = mp + (long)(y - top) * w * 4;
                        for (int x = 0; x < w; x++, d += 4)
                        {
                            float[] k = xw[x]; uint* q = row + xs[x];
                            float b = 0, g = 0, rr = 0, a = 0;
                            fixed (float* kp = k) for (int i = 0; i < k.Length; i++) { uint v = q[i]; float al = (v >> 24) * kp[i]; a += al; b += (v & 255) * al; g += (v >> 8 & 255) * al; rr += (v >> 16 & 255) * al; }
                            d[0] = b; d[1] = g; d[2] = rr; d[3] = a;
                        }
                    }
                    for (int y = from; y < to; y++)
                    {
                        float[] k = yw[y]; uint* o = rp + (long)y * w;
                        fixed (float* kp = k)
                            for (int x = 0; x < w; x++)
                            {
                                float b = 0, g = 0, rr = 0, a = 0;
                                float* q = mp + ((long)(ys[y] - top) * w + x) * 4;
                                for (int i = 0; i < k.Length; i++, q += w * 4) { float f = kp[i]; b += q[0] * f; g += q[1] * f; rr += q[2] * f; a += q[3] * f; }
                                if (a < 0.5f) continue;
                                o[x] = (uint)Compositor.Clamp((int)(a + 0.5f)) << 24 | (uint)Compositor.Clamp((int)(rr / a + 0.5f)) << 16 | (uint)Compositor.Clamp((int)(g / a + 0.5f)) << 8 | (uint)Compositor.Clamp((int)(b / a + 0.5f));
                            }
                    }
                }
            });
            return c.Stop ? null : r;
        }

        static Raster Gray(byte[] m, int w, int h) { Raster r = new Raster(w, h); for (int i = 0; i < m.Length; i++) r.P[i] = 0xFF000000u | m[i]; return r; }
        static byte[] Gray(Raster r) { byte[] m = new byte[r.W * r.H]; for (int i = 0; i < m.Length; i++) m[i] = (byte)r.P[i]; return m; }

        static MaskMap MapMask(MaskMap m, Rectangle from, Rectangle to, Func<Raster, Raster> fn)
        {
            if (m == null) return null;
            Raster r = fn(Gray(m.Read(from), from.Width, from.Height));
            return r == null ? null : (m.Outside == 0 ? MaskMap.None : MaskMap.All).With(to, Gray(r));
        }

        public static DocState ResizeImage(DocState s, int w, int h, int method, Cancel c)
        {
            double fx = (double)w / s.W, fy = (double)h / s.H;
            DocState r = s.Clone();
            r.W = w; r.H = h;
            r.Layers = new Layer[s.Layers.Length];
            for (int i = 0; i < s.Layers.Length && !c.Stop; i++)
            {
                Layer l = s.Layers[i], n = l.Clone();
                Rectangle b = Rectangle.Union(l.Bounds, s.Area);          // keep what hangs over the edge
                if (l.Bounds.IsEmpty) b = s.Area;
                int nx = (int)Math.Floor(b.X * fx), ny = (int)Math.Floor(b.Y * fy), nw = Math.Max(1, (int)Math.Round(b.Width * fx)), nh = Math.Max(1, (int)Math.Round(b.Height * fy));
                Rectangle local = b; local.Offset(-l.X, -l.Y);
                Rectangle target = new Rectangle(0, 0, nw, nh);
                n.X = b.X == 0 ? 0 : nx; n.Y = b.Y == 0 ? 0 : ny;
                if (l.Adjust == null) { Raster q = Resize(l.ToRaster(b), nw, nh, method, c); if (q == null) return null; n.Px = PixelMap.From(target, q); n.Text = null; }
                n.Mask = MapMask(l.Mask, local, target, delegate(Raster q) { return Resize(q, nw, nh, method == 0 ? 1 : method, c); });
                r.Layers[i] = n;
            }
            if (c.Stop) return null;
            r.Sel = MapMask(s.Sel, s.Area, r.Area, delegate(Raster q) { return Resize(q, w, h, 1, c); });
            return r;
        }

        // ---- quarter turns and mirrors: exact, no quality loss ------------------------------------------------

        /// <param name="kind">1 right, 2 upside down, 3 left, 4 mirror sideways, 5 mirror top to bottom</param>
        public static Raster Turn(Raster s, int kind)
        {
            bool swap = kind == 1 || kind == 3;
            Raster r = swap ? new Raster(s.H, s.W) : new Raster(s.W, s.H);
            Par.Rows(r.H, 16, Cancel.Never, delegate(int from, int to)
            {
                for (int y = from; y < to; y++)
                    for (int x = 0, o = y * r.W; x < r.W; x++)
                    {
                        int sx = x, sy = y;
                        if (kind == 1) { sx = y; sy = s.H - 1 - x; } else if (kind == 2) { sx = s.W - 1 - x; sy = s.H - 1 - y; } else if (kind == 3) { sx = s.W - 1 - y; sy = x; } else if (kind == 4) sx = s.W - 1 - x; else sy = s.H - 1 - y;
                        r.P[o + x] = s.P[sy * s.W + sx];
                    }
            });
            return r;
        }

        static Rectangle TurnRect(Rectangle b, int w, int h, int kind)
        {
            switch (kind)
            {
                case 1: return new Rectangle(h - b.Bottom, b.X, b.Height, b.Width);
                case 2: return new Rectangle(w - b.Right, h - b.Bottom, b.Width, b.Height);
                case 3: return new Rectangle(b.Y, w - b.Right, b.Height, b.Width);
                case 4: return new Rectangle(w - b.Right, b.Y, b.Width, b.Height);
                default: return new Rectangle(b.X, h - b.Bottom, b.Width, b.Height);
            }
        }

        static Layer TurnLayer(Layer l, int w, int h, int kind)
        {
            Layer n = l.Clone();
            Rectangle b = l.Bounds;
            if (l.Mask != null || b.IsEmpty) b = b.IsEmpty ? new Rectangle(0, 0, w, h) : Rectangle.Union(b, new Rectangle(0, 0, w, h));
            Rectangle t = TurnRect(b, w, h, kind), local = b; local.Offset(-l.X, -l.Y);
            n.X = t.X; n.Y = t.Y;
            Rectangle at = new Rectangle(0, 0, t.Width, t.Height);
            if (l.Adjust == null) { n.Px = PixelMap.From(at, Turn(l.ToRaster(b), kind)); n.Text = null; }
            n.Mask = MapMask(l.Mask, local, at, delegate(Raster q) { return Turn(q, kind); });
            return n;
        }

        public static DocState TurnImage(DocState s, int kind)
        {
            DocState r = s.Map(delegate(Layer l) { return TurnLayer(l, s.W, s.H, kind); });
            if (kind == 1 || kind == 3) { r.W = s.H; r.H = s.W; }
            r.Sel = MapMask(s.Sel, s.Area, r.Area, delegate(Raster q) { return Turn(q, kind); });
            return r;
        }

        /// <summary>Turns or mirrors just the current layer, about its own middle.</summary>
        public static DocState TurnCurrent(DocState s, int kind)
        {
            Layer l = s.Current;
            Rectangle b = l.Bounds;
            if (b.IsEmpty) return s;
            PointF[] q = { new PointF(b.Left, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, b.Bottom), new PointF(b.Left, b.Bottom) };
            double cx = b.X + b.Width / 2, cy = b.Y + b.Height / 2;
            Raster r = Turn(l.ToRaster(b), kind);
            Layer n = l.Clone();
            n.X = (int)(cx - r.W / 2); n.Y = (int)(cy - r.H / 2);
            n.Px = PixelMap.From(new Rectangle(0, 0, r.W, r.H), r);
            n.Text = null;
            if (l.Mask != null) { Rectangle local = b; local.Offset(-l.X, -l.Y); n.Mask = MapMask(l.Mask, local, new Rectangle(0, 0, r.W, r.H), delegate(Raster g) { return Turn(g, kind); }); }
            return s.WithCurrent(n);
        }

        public static DocState MoveAll(DocState s, int dx, int dy, int w, int h)
        {
            DocState r = s.Map(delegate(Layer l) { Layer n = l.Clone(); n.X += dx; n.Y += dy; return n; });
            r.W = w; r.H = h;
            if (s.Sel != null) { r.Sel = MaskMap.From(new Rectangle(dx, dy, s.W, s.H), s.Sel.Read(s.Area)); r.Sel = Selection.Combine(MaskMap.Rect(r.Area), r.Sel, 3, r.Area); if (r.Sel.Bounds().IsEmpty) r.Sel = null; }
            return r;
        }

        public static DocState Crop(DocState s, Rectangle r, bool discard)
        {
            DocState n = MoveAll(s.WithSel(null), -r.X, -r.Y, r.Width, r.Height);
            if (!discard) return n;
            return n.Map(delegate(Layer l)
            {
                if (l.Adjust != null || n.Area.Contains(l.Bounds)) return l;
                Layer k = Layer.FromRaster(l.Name, n.Area, l.ToRaster(n.Area)), o = l.Clone();
                o.Px = k.Px; o.X = o.Y = 0; o.Text = null;
                if (l.Mask != null) o.Mask = (l.Mask.Outside == 0 ? MaskMap.None : MaskMap.All).With(n.Area, l.Mask.Read(new Rectangle(-l.X, -l.Y, n.W, n.H)));
                return o;
            });
        }

        // ---- free transform ----------------------------------------------------------------------------------------

        static Raster Half(Raster s)
        {
            return Resize(s, Math.Max(1, (s.W + 1) / 2), Math.Max(1, (s.H + 1) / 2), 1, Cancel.Never);
        }

        /// <summary>Redraws a raster so that its corners land on q. limit keeps absurd enlargements within reason.</summary>
        public static Raster Transform(Raster s, PointF[] q, Rectangle limit, out Rectangle area, Cancel c)
        {
            float l = Math.Min(Math.Min(q[0].X, q[1].X), Math.Min(q[2].X, q[3].X)), t = Math.Min(Math.Min(q[0].Y, q[1].Y), Math.Min(q[2].Y, q[3].Y));
            float r = Math.Max(Math.Max(q[0].X, q[1].X), Math.Max(q[2].X, q[3].X)), b = Math.Max(Math.Max(q[0].Y, q[1].Y), Math.Max(q[2].Y, q[3].Y));
            area = Rectangle.Empty;
            if (float.IsNaN(l + t + r + b) || Math.Abs(l) > 1e6 || Math.Abs(t) > 1e6 || Math.Abs(r) > 1e6 || Math.Abs(b) > 1e6) return null;
            area = Rectangle.Intersect(limit, Rectangle.FromLTRB((int)Math.Floor(l), (int)Math.Floor(t), (int)Math.Ceiling(r), (int)Math.Ceiling(b)));
            Warp f = Warp.ToQuad(q), inv = f == null ? null : f.Inverse();
            if (area.Width <= 0 || area.Height <= 0 || inv == null) return null;

            // Shrinking a lot would skip pixels, so start from a half-size copy, as often as needed.
            double size = (Math.Sqrt(Sq(q[0], q[1])) + Math.Sqrt(Sq(q[3], q[2]))) / 2, tall = (Math.Sqrt(Sq(q[0], q[3])) + Math.Sqrt(Sq(q[1], q[2]))) / 2;
            while (s.W > 2 && s.H > 2 && Math.Min(s.W / Math.Max(1, size), s.H / Math.Max(1, tall)) >= 1.9) s = Half(s);
            Raster src = s, o = new Raster(area.Width, area.Height);
            int ax = area.X, ay = area.Y;
            bool dense = Math.Max(src.W / Math.Max(1, size), src.H / Math.Max(1, tall)) > 1.15;
            Par.Rows(o.H, c, delegate(int from, int to)
            {
                fixed (uint* sp = src.P) fixed (uint* rp = o.P)
                    for (int y = from; y < to; y++)
                        for (int x = 0; x < o.W; x++)
                        {
                            double u, v;
                            if (!dense) { if (inv.Map(ax + x + 0.5, ay + y + 0.5, out u, out v) && u > -0.1 && v > -0.1 && u < 1.1 && v < 1.1) rp[(long)y * o.W + x] = Filters.Sample(sp, src.W, src.H, u * src.W, v * src.H, true); continue; }
                            uint sa = 0, sr = 0, sg = 0, sb = 0;
                            for (int k = 0; k < 4; k++)
                            {
                                if (!inv.Map(ax + x + 0.25 + (k & 1) * 0.5, ay + y + 0.25 + (k >> 1) * 0.5, out u, out v) || u < -0.1 || v < -0.1 || u > 1.1 || v > 1.1) continue;
                                uint p = Filters.Sample(sp, src.W, src.H, u * src.W, v * src.H, true), a = p >> 24;
                                sa += a; sr += (p >> 16 & 255) * a; sg += (p >> 8 & 255) * a; sb += (p & 255) * a;
                            }
                            if (sa != 0) rp[(long)y * o.W + x] = (sa + 2) / 4 << 24 | (sr + sa / 2) / sa << 16 | (sg + sa / 2) / sa << 8 | (sb + sa / 2) / sa;
                        }
            });
            return c.Stop ? null : o;
        }
        static double Sq(PointF a, PointF b) { double x = a.X - b.X, y = a.Y - b.Y; return x * x + y * y; }

        /// <summary>Turns the whole picture by any angle about its middle. Used for straightening.</summary>
        public static DocState RotateAll(DocState s, double degrees, Cancel c)
        {
            if (Math.Abs(degrees) < 0.005) return s;
            double a = degrees * Math.PI / 180, co = Math.Cos(a), si = Math.Sin(a), cx = s.W / 2.0, cy = s.H / 2.0;
            int reach = s.W + s.H;
            Rectangle limit = new Rectangle(-reach, -reach, s.W + 2 * reach, s.H + 2 * reach);
            return s.Map(delegate(Layer l)
            {
                if (c.Stop) return l;
                Rectangle b = l.Bounds;
                if (l.Mask != null) b = b.IsEmpty ? s.Area : Rectangle.Union(b, s.Area);
                if (b.IsEmpty) return l;
                PointF[] q = { new PointF(b.Left, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, b.Bottom), new PointF(b.Left, b.Bottom) };
                for (int i = 0; i < 4; i++) { double x = q[i].X - cx, y = q[i].Y - cy; q[i] = new PointF((float)(cx + x * co - y * si), (float)(cy + x * si + y * co)); }
                return TransformLayer(l, b, q, limit, c) ?? l;
            });
        }

        /// <summary>Turns everything and makes the picture large enough to hold it.</summary>
        public static DocState RevealTurn(DocState s, double degrees, Cancel c)
        {
            double a = degrees * Math.PI / 180, co = Math.Abs(Math.Cos(a)), si = Math.Abs(Math.Sin(a));
            int w = Math.Max(1, (int)Math.Ceiling(s.W * co + s.H * si - 0.01)), h = Math.Max(1, (int)Math.Ceiling(s.W * si + s.H * co - 0.01));
            Files.CheckSize(w, h);
            DocState r = RotateAll(s.WithSel(null), degrees, c);
            return c.Stop ? null : Crop(r, new Rectangle(-(w - s.W) / 2, -(h - s.H) / 2, w, h), false);
        }

        /// <summary>Moves the corners of area b of a layer (and its mask) to q.</summary>
        public static Layer TransformLayer(Layer l, Rectangle b, PointF[] q, Rectangle limit, Cancel c)
        {
            Rectangle at = Rectangle.Empty, mat;
            Layer n = l.Clone();
            n.X = n.Y = 0;
            n.Text = null;
            if (l.Adjust == null)
            {
                Raster r = Transform(l.ToRaster(b), q, limit, out at, c);
                if (r == null) return null;
                n.Px = PixelMap.From(at, r);
            }
            if (l.Mask != null)
            {
                Rectangle local = b; local.Offset(-l.X, -l.Y);
                Raster m = Transform(Gray(l.Mask.Read(local), b.Width, b.Height), q, limit, out mat, c);
                if (m == null) return null;
                byte outside = l.Mask.Outside;
                byte[] g = new byte[m.W * m.H];
                for (int i = 0; i < g.Length; i++) { uint a = m.P[i] >> 24; g[i] = (byte)Compositor.Div255((m.P[i] & 255) * a + (uint)outside * (255 - a)); }
                n.Mask = (outside == 0 ? MaskMap.None : MaskMap.All).With(mat, g);
            }
            return n;
        }
    }

    /// <summary>Turns outlines (lassos, shapes, letters) into masks with smooth edges.</summary>
    internal static unsafe class Vector
    {
        /// <param name="clip">nothing outside this area is produced</param>
        public static MaskMap ToMask(GraphicsPath path, Rectangle clip, bool smooth)
        {
            if (path.PointCount == 0) return MaskMap.None;
            RectangleF f = path.GetBounds();
            if (float.IsNaN(f.Width) || f.Width > 1e6 || f.Height > 1e6 || Math.Abs(f.X) > 1e6 || Math.Abs(f.Y) > 1e6) return MaskMap.None;
            Rectangle b = Rectangle.Intersect(clip, Rectangle.FromLTRB((int)Math.Floor(f.Left) - 1, (int)Math.Floor(f.Top) - 1, (int)Math.Ceiling(f.Right) + 1, (int)Math.Ceiling(f.Bottom) + 1));
            if (b.Width <= 0 || b.Height <= 0) return MaskMap.None;
            byte[] m = new byte[checked(b.Width * b.Height)];
            const int Strip = 512;
            for (int y = 0; y < b.Height; y += Strip)
            {
                int h = Math.Min(Strip, b.Height - y);
                using (Bitmap bmp = new Bitmap(b.Width, h, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = smooth ? SmoothingMode.AntiAlias : SmoothingMode.None;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.TranslateTransform(-b.X, -b.Y - y);
                        g.FillPath(Brushes.White, path);
                    }
                    BitmapData d = bmp.LockBits(new Rectangle(0, 0, b.Width, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try { for (int yy = 0; yy < h; yy++) { uint* p = (uint*)((byte*)d.Scan0 + yy * d.Stride); for (int x = 0, o = (y + yy) * b.Width; x < b.Width; x++) m[o + x] = (byte)(p[x] >> 24); } }
                    finally { bmp.UnlockBits(d); }
                }
            }
            return MaskMap.From(b, m);
        }

        /// <summary>A solid colour seen through a mask.</summary>
        public static PixelMap Paint(MaskMap m, uint color)
        {
            PixelMap r = PixelMap.Empty.Edit();
            foreach (KeyValuePair<long, byte[]> t in m.Tiles)
            {
                uint[] d = new uint[Tile.Count];
                for (int i = 0; i < d.Length; i++) if (t.Value[i] != 0) d[i] = (uint)t.Value[i] << 24 | (color & 0xFFFFFF);
                r.Set(Tile.X(t.Key), Tile.Y(t.Key), d);
            }
            return r.Done();
        }

        public static GraphicsPath TextPath(TextSpec t)
        {
            GraphicsPath p = new GraphicsPath(FillMode.Winding);
            FontFamily fam;
            try { fam = new FontFamily(t.Font); } catch (ArgumentException) { fam = new FontFamily("Segoe UI"); }
            using (fam) using (StringFormat f = new StringFormat(StringFormat.GenericTypographic))
            {
                FontStyle st = (t.Bold ? FontStyle.Bold : 0) | (t.Italic ? FontStyle.Italic : 0) | (t.Underline ? FontStyle.Underline : 0);
                if (!fam.IsStyleAvailable(st)) foreach (FontStyle o in new FontStyle[] { FontStyle.Regular, FontStyle.Bold, FontStyle.Italic, FontStyle.Bold | FontStyle.Italic }) if (fam.IsStyleAvailable(o)) { st = o; break; }
                f.Alignment = t.Align == 1 ? StringAlignment.Center : t.Align == 2 ? StringAlignment.Far : StringAlignment.Near;
                f.FormatFlags |= StringFormatFlags.NoClip | StringFormatFlags.MeasureTrailingSpaces;
                float line = (float)(t.Size * fam.GetLineSpacing(st) / fam.GetEmHeight(st) * t.Spacing / 100), y = 0;
                foreach (string row in (t.Text ?? "").Replace("\r", "").Split('\n'))
                {
                    if (row.Length > 0) p.AddString(row, fam, (int)st, (float)t.Size, new PointF(0, y), f);
                    y += line;
                }
            }
            return p;
        }

        public static Layer TextLayer(TextSpec t, Layer old)
        {
            Layer l = old == null ? new Layer() : old.Clone();
            if (old == null) { l.X = t.X; l.Y = t.Y; }
            string name = (t.Text ?? "").Replace("\r", "").Replace('\n', ' ').Trim();
            l.Name = name.Length == 0 ? "Text" : name.Length > 24 ? name.Substring(0, 24) + "…" : name;
            l.Text = t;
            using (GraphicsPath p = TextPath(t)) l.Px = Paint(ToMask(p, new Rectangle(-30000, -30000, 60000, 60000), true), t.Color);
            return l;
        }

        public static readonly string[] Shapes = { "Rectangle", "Rounded rectangle", "Ellipse", "Line", "Arrow", "Triangle", "Polygon", "Star", "Heart", "Speech bubble" };

        public static GraphicsPath Shape(int kind, PointF a, PointF b, double width, int sides, double corner)
        {
            GraphicsPath p = new GraphicsPath(FillMode.Winding);
            RectangleF r = RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            if (kind == 3 || kind == 4)
            {
                double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 0.5) return p;
                dx /= len; dy /= len;
                double w = Math.Max(1, width) / 2, head = kind == 4 ? Math.Min(len, w * 7) : 0, hw = w * 3.2, e = len - head;
                Func<double, double, PointF> at = delegate(double u, double v) { return new PointF((float)(a.X + dx * u - dy * v), (float)(a.Y + dy * u + dx * v)); };
                p.AddPolygon(kind == 3 ? new PointF[] { at(0, -w), at(len, -w), at(len, w), at(0, w) } : new PointF[] { at(0, -w), at(e, -w), at(e, -hw), at(len, 0), at(e, hw), at(e, w), at(0, w) });
                return p;
            }
            if (r.Width < 0.5 || r.Height < 0.5) return p;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            switch (kind)
            {
                case 0: p.AddRectangle(r); break;
                case 1: Round(p, r, (float)Math.Max(1, corner)); break;
                case 2: p.AddEllipse(r); break;
                case 5: p.AddPolygon(new PointF[] { new PointF(cx, r.Top), new PointF(r.Right, r.Bottom), new PointF(r.Left, r.Bottom) }); break;
                case 6: case 7:
                    int n = Math.Max(3, sides) * (kind == 7 ? 2 : 1);
                    PointF[] q = new PointF[n];
                    for (int i = 0; i < n; i++) { double t = i * 2 * Math.PI / n - Math.PI / 2, k = kind == 7 && i % 2 == 1 ? 0.42 : 1; q[i] = new PointF((float)(cx + Math.Cos(t) * r.Width / 2 * k), (float)(cy + Math.Sin(t) * r.Height / 2 * k)); }
                    p.AddPolygon(q);
                    break;
                case 8:
                    float W = r.Width, H = r.Height;
                    p.AddBezier(cx, r.Y + H * 0.28f, cx - W * 0.08f, r.Y - H * 0.05f, r.X - W * 0.02f, r.Y - H * 0.05f, r.X, r.Y + H * 0.32f);
                    p.AddBezier(r.X, r.Y + H * 0.32f, r.X, r.Y + H * 0.6f, cx - W * 0.2f, r.Y + H * 0.8f, cx, r.Bottom);
                    p.AddBezier(cx, r.Bottom, cx + W * 0.2f, r.Y + H * 0.8f, r.Right, r.Y + H * 0.6f, r.Right, r.Y + H * 0.32f);
                    p.AddBezier(r.Right, r.Y + H * 0.32f, r.Right + W * 0.02f, r.Y - H * 0.05f, cx + W * 0.08f, r.Y - H * 0.05f, cx, r.Y + H * 0.28f);
                    p.CloseFigure();
                    break;
                case 9:
                    RectangleF box = new RectangleF(r.X, r.Y, r.Width, r.Height * 0.78f);
                    Round(p, box, (float)Math.Max(1, Math.Min(box.Width, box.Height) * 0.2));
                    p.AddPolygon(new PointF[] { new PointF(r.X + r.Width * 0.2f, box.Bottom - 1), new PointF(r.X + r.Width * 0.16f, r.Bottom), new PointF(r.X + r.Width * 0.42f, box.Bottom - 1) });
                    break;
            }
            return p;
        }

        static void Round(GraphicsPath p, RectangleF r, float radius)
        {
            float d = Math.Max(0.5f, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
        }
    }
}
