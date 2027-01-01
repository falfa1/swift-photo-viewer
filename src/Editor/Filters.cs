using System;
using System.Collections.Generic;
using System.Drawing;

namespace SwiftPhoto.Editing
{
    internal sealed class FilterDef
    {
        public string Id, Name, Category;
        public Param[] Params;
        public Func<Values, int> Margin;                        // how far outside the selection it needs to look
        public Func<Raster, Values, Cancel, Raster> Run;        // returns a new raster, or null when cancelled
    }

    /// <summary>Gaussian blur as three running averages with fractional edges: the same speed at any size.</summary>
    internal static unsafe class Blur
    {
        struct Box
        {
            public int R; public double Edge, Norm;
            public Box(double sigma)
            {
                double v = sigma * sigma / 3;
                R = Math.Max(0, (int)Math.Floor((Math.Sqrt(12 * v + 1) - 1) / 2));
                Edge = (2 * R + 1) * (R * (R + 1.0) - 3 * v) / (6 * (v - (R + 1.0) * (R + 1)));
                Norm = 1 / (2 * R + 1 + 2 * Edge);
            }
        }

        public static Raster Gaussian(Raster s, double radius, Cancel c)
        {
            if (radius < 0.05) return new Raster(s.W, s.H, (uint[])s.P.Clone());
            Box box = new Box(radius);
            // 16 bits per channel in between, so smooth skies stay smooth.
            ulong[] a = new ulong[s.P.Length];
            Par.Rows(s.H, 16, c, delegate(int from, int to)
            {
                int n = to - from;
                int[] t = new int[s.W * 4], u = new int[s.W * 4];
                ulong[] rows = new ulong[n * s.W];
                fixed (uint* sp = s.P) fixed (int* tp = t) fixed (int* up = u) fixed (ulong* rp = rows) fixed (ulong* ap = a)
                {
                    for (int y = 0; y < n; y++)
                    {
                        uint* row = sp + (long)(from + y) * s.W;
                        for (int x = 0; x < s.W; x++) { uint p = Compositor.Multiply(row[x]); tp[x * 4] = (int)(p & 255) * 256; tp[x * 4 + 1] = (int)(p >> 8 & 255) * 256; tp[x * 4 + 2] = (int)(p >> 16 & 255) * 256; tp[x * 4 + 3] = (int)(p >> 24) * 256; }
                        Line(tp, up, s.W, box); Line(up, tp, s.W, box); Line(tp, up, s.W, box);
                        for (int x = 0; x < s.W; x++) rp[y * s.W + x] = (ulong)(uint)up[x * 4] | (ulong)(uint)up[x * 4 + 1] << 16 | (ulong)(uint)up[x * 4 + 2] << 32 | (ulong)(uint)up[x * 4 + 3] << 48;
                    }
                    for (int x = 0; x < s.W; x++) { ulong* d = ap + (long)x * s.H + from; for (int y = 0; y < n; y++) d[y] = rp[y * s.W + x]; }
                }
            });
            if (c.Stop) return null;
            Raster r = new Raster(s.W, s.H);
            Par.Rows(s.W, 16, c, delegate(int from, int to)
            {
                int n = to - from;
                int[] t = new int[s.H * 4], u = new int[s.H * 4];
                uint[] cols = new uint[n * s.H];
                fixed (int* tp = t) fixed (int* up = u) fixed (ulong* ap = a) fixed (uint* cp = cols) fixed (uint* rp = r.P)
                {
                    for (int x = 0; x < n; x++)
                    {
                        ulong* col = ap + (long)(from + x) * s.H;
                        for (int y = 0; y < s.H; y++) { ulong p = col[y]; tp[y * 4] = (int)(p & 0xFFFF); tp[y * 4 + 1] = (int)(p >> 16 & 0xFFFF); tp[y * 4 + 2] = (int)(p >> 32 & 0xFFFF); tp[y * 4 + 3] = (int)(p >> 48); }
                        Line(tp, up, s.H, box); Line(up, tp, s.H, box); Line(tp, up, s.H, box);
                        for (int y = 0; y < s.H; y++)
                        {
                            uint al = (uint)Math.Min(255, (up[y * 4 + 3] + 128) >> 8);
                            uint p = al << 24 | Math.Min(al, (uint)(up[y * 4 + 2] + 128) >> 8) << 16 | Math.Min(al, (uint)(up[y * 4 + 1] + 128) >> 8) << 8 | Math.Min(al, (uint)(up[y * 4] + 128) >> 8);
                            cp[x * s.H + y] = Compositor.Unmultiply(p);
                        }
                    }
                    for (int y = 0; y < s.H; y++) { uint* d = rp + (long)y * s.W + from; for (int x = 0; x < n; x++) d[x] = cp[x * s.H + y]; }
                }
            });
            return c.Stop ? null : r;
        }

        static void Line(int* s, int* d, int n, Box b)
        {
            int r = b.R, last = (n - 1) * 4;
            for (int ch = 0; ch < 4; ch++)
            {
                long sum = 0;
                int* q = s + ch;
                for (int i = -r; i <= r; i++) sum += q[i <= 0 ? 0 : i * 4 > last ? last : i * 4];
                for (int i = 0; i < n; i++)
                {
                    int o = (i - r - 1) * 4, e = (i + r + 1) * 4;
                    int vo = q[o < 0 ? 0 : o], ve = q[e > last ? last : e];
                    d[i * 4 + ch] = (int)((sum + b.Edge * (vo + ve)) * b.Norm + 0.5);
                    int f = (i - r) * 4;
                    sum += ve - q[f < 0 ? 0 : f];
                }
            }
        }

        /// <summary>Blurs one channel (masks, selections, shadows).</summary>
        public static byte[] Mask(byte[] m, int w, int h, double radius, Cancel c)
        {
            Raster s = new Raster(w, h);
            Par.Rows(h, c, delegate(int from, int to) { for (int i = from * w; i < to * w; i++) s.P[i] = 0xFF000000u | m[i]; });
            Raster r = Gaussian(s, radius, c);
            if (r == null) return null;
            byte[] o = new byte[m.Length];
            Par.Rows(h, c, delegate(int from, int to) { for (int i = from * w; i < to * w; i++) o[i] = (byte)r.P[i]; });
            return o;
        }
    }

    internal static class Distance
    {
        /// <summary>Exact distance from every pixel to the nearest pixel where inside(value) holds.</summary>
        public static float[] To(byte[] m, int w, int h, bool toInside, Cancel c)
        {
            const float Far = 1e12f;
            float[] g = new float[m.Length];
            Par.Rows(w, 32, c, delegate(int from, int to)
            {
                for (int x = from; x < to; x++)
                {
                    float d = Far;
                    for (int y = 0; y < h; y++) { int i = y * w + x; d = (m[i] >= 128) == toInside ? 0 : d >= Far ? Far : d + 1; g[i] = d; }
                    d = Far;
                    for (int y = h - 1; y >= 0; y--) { int i = y * w + x; d = g[i] == 0 ? 0 : d >= Far ? Far : d + 1; if (d < g[i]) g[i] = d; }
                }
            });
            Par.Rows(h, c, delegate(int from, int to)
            {
                float[] f = new float[w];
                int[] v = new int[w];
                float[] z = new float[w + 1];
                for (int y = from; y < to; y++)
                {
                    int k = -1, o = y * w;
                    for (int x = 0; x < w; x++) { float q = g[o + x]; f[x] = q >= Far ? Far : q * q; }
                    for (int x = 0; x < w; x++)
                    {
                        if (f[x] >= Far) continue;
                        float s = float.NegativeInfinity;
                        while (k >= 0) { int p = v[k]; s = (float)(((double)f[x] - f[p] + (double)x * x - (double)p * p) / (2.0 * (x - p))); if (s > z[k]) break; k--; }
                        if (k < 0) s = float.NegativeInfinity;
                        k++; v[k] = x; z[k] = s; z[k + 1] = float.PositiveInfinity;
                    }
                    if (k < 0) { for (int x = 0; x < w; x++) g[o + x] = Far; continue; }
                    for (int x = 0, j = 0; x < w; x++) { while (z[j + 1] < x) j++; float dx = x - v[j]; g[o + x] = (float)Math.Sqrt(dx * dx + f[v[j]]); }
                }
            });
            return g;
        }
    }

    internal static unsafe class Filters
    {
        public static readonly List<FilterDef> All = new List<FilterDef>();
        public static FilterDef Find(string id) { foreach (FilterDef d in All) if (d.Id == id) return d; return null; }

        delegate void PairFn(uint* a, uint* b, uint* d, int n);
        delegate void MapFn(double x, double y, out double sx, out double sy);

        static void Add(string id, string cat, string name, Func<Values, int> margin, Func<Raster, Values, Cancel, Raster> run, params Param[] ps)
        { All.Add(new FilterDef { Id = id, Category = cat, Name = name, Margin = margin ?? (Func<Values, int>)delegate { return 0; }, Run = run, Params = ps }); }

        static uint Pack(uint a, double r, double g, double b) { return a << 24 | (uint)Compositor.Clamp((int)(r + 0.5)) << 16 | (uint)Compositor.Clamp((int)(g + 0.5)) << 8 | (uint)Compositor.Clamp((int)(b + 0.5)); }
        static int Lum(uint q) { return (int)(((q >> 16 & 255) * 77 + (q >> 8 & 255) * 151 + (q & 255) * 28) >> 8); }

        static Raster Pair(Raster a, Raster b, Cancel c, PairFn fn)
        {
            if (b == null || c.Stop) return null;
            Raster r = new Raster(a.W, a.H);
            Par.Rows(a.H, c, delegate(int from, int to)
            { fixed (uint* ap = a.P) fixed (uint* bp = b.P) fixed (uint* rp = r.P) for (int y = from; y < to; y++) { long o = (long)y * a.W; fn(ap + o, bp + o, rp + o, a.W); } });
            return c.Stop ? null : r;
        }

        /// <summary>A new raster where each pixel is computed from its position.</summary>
        static Raster Each(Raster s, Cancel c, Func<int, int, uint> fn)
        {
            Raster r = new Raster(s.W, s.H);
            Par.Rows(s.H, c, delegate(int from, int to) { for (int y = from; y < to; y++) for (int x = 0, o = y * s.W; x < s.W; x++) r.P[o + x] = fn(x, y); });
            return c.Stop ? null : r;
        }

        /// <summary>Colour between pixels. clear: outside the picture is transparent instead of repeating the edge.</summary>
        public static uint Sample(uint* p, int w, int h, double x, double y, bool clear)
        {
            if (double.IsNaN(x) || double.IsNaN(y)) return 0;
            x = Math.Max(-2, Math.Min(w + 1, x - 0.5)); y = Math.Max(-2, Math.Min(h + 1, y - 0.5));
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            uint fx = (uint)((x - x0) * 256), fy = (uint)((y - y0) * 256);
            uint a = At(p, w, h, x0, y0, clear), b = At(p, w, h, x0 + 1, y0, clear), d = At(p, w, h, x0, y0 + 1, clear), e = At(p, w, h, x0 + 1, y0 + 1, clear);
            uint wa = (256 - fx) * (256 - fy), wb = fx * (256 - fy), wd = (256 - fx) * fy, we = fx * fy;
            if ((a & b & d & e) >> 24 != 255)
            {
                uint al = (uint)(((ulong)(a >> 24) * wa + (ulong)(b >> 24) * wb + (ulong)(d >> 24) * wd + (ulong)(e >> 24) * we + 32768) >> 16);
                if (al == 0) return 0;
                double ka = (double)wa * (a >> 24), kb = (double)wb * (b >> 24), kd = (double)wd * (d >> 24), ke = (double)we * (e >> 24), sum = ka + kb + kd + ke;
                return Pack(al, ((a >> 16 & 255) * ka + (b >> 16 & 255) * kb + (d >> 16 & 255) * kd + (e >> 16 & 255) * ke) / sum,
                    ((a >> 8 & 255) * ka + (b >> 8 & 255) * kb + (d >> 8 & 255) * kd + (e >> 8 & 255) * ke) / sum, ((a & 255) * ka + (b & 255) * kb + (d & 255) * kd + (e & 255) * ke) / sum);
            }
            return 0xFF000000 | ((a >> 16 & 255) * wa + (b >> 16 & 255) * wb + (d >> 16 & 255) * wd + (e >> 16 & 255) * we + 32768) >> 16 << 16
                | ((a >> 8 & 255) * wa + (b >> 8 & 255) * wb + (d >> 8 & 255) * wd + (e >> 8 & 255) * we + 32768) >> 16 << 8 | ((a & 255) * wa + (b & 255) * wb + (d & 255) * wd + (e & 255) * we + 32768) >> 16;
        }
        static uint At(uint* p, int w, int h, int x, int y, bool clear)
        {
            if ((uint)x >= (uint)w || (uint)y >= (uint)h) { if (clear) return 0; x = x < 0 ? 0 : x >= w ? w - 1 : x; y = y < 0 ? 0 : y >= h ? h - 1 : y; }
            return p[(long)y * w + x];
        }

        static Raster Distort(Raster s, Cancel c, MapFn map)
        {
            Raster r = new Raster(s.W, s.H);
            Par.Rows(s.H, c, delegate(int from, int to)
            {
                fixed (uint* sp = s.P) fixed (uint* rp = r.P)
                    for (int y = from; y < to; y++) { uint* d = rp + (long)y * s.W; for (int x = 0; x < s.W; x++) { double sx, sy; map(x + 0.5, y + 0.5, out sx, out sy); d[x] = Sample(sp, s.W, s.H, sx, sy, false); } }
            });
            return c.Stop ? null : r;
        }

        /// <summary>Averages pixels at fixed offsets (motion blur).</summary>
        static Raster Average(Raster s, Cancel c, List<Point> at)
        {
            Raster r = new Raster(s.W, s.H);
            int[] dx = new int[at.Count], dy = new int[at.Count];
            for (int i = 0; i < at.Count; i++) { dx[i] = at[i].X; dy[i] = at[i].Y; }
            Par.Rows(s.H, 4, c, delegate(int from, int to)
            {
                fixed (uint* sp = s.P) fixed (uint* rp = r.P)
                    for (int y = from; y < to; y++)
                        for (int x = 0; x < s.W; x++)
                        {
                            uint a = 0, cr = 0, cg = 0, cb = 0;
                            for (int i = 0; i < dx.Length; i++) { uint q = At(sp, s.W, s.H, x + dx[i], y + dy[i], false), al = q >> 24; a += al; cr += (q >> 16 & 255) * al; cg += (q >> 8 & 255) * al; cb += (q & 255) * al; }
                            if (a != 0) rp[(long)y * s.W + x] = (uint)((a + dx.Length / 2) / dx.Length) << 24 | (cr + a / 2) / a << 16 | (cg + a / 2) / a << 8 | (cb + a / 2) / a;
                        }
            });
            return c.Stop ? null : r;
        }

        /// <summary>Slides a square window over the picture keeping a histogram per channel, and lets fn pick the result.</summary>
        static Raster Window(Raster s, int radius, Cancel c, Func<int[], int, int, int> fn)
        {
            Raster r = new Raster(s.W, s.H);
            int area = (2 * radius + 1) * (2 * radius + 1);
            Par.Rows(s.H, 8, c, delegate(int from, int to)
            {
                int[] hist = new int[256];
                fixed (uint* sp = s.P) fixed (uint* rp = r.P) fixed (int* h = hist)
                    for (int y = from; y < to; y++)
                        for (int ch = 0; ch < 24; ch += 8)
                        {
                            if (c.Stop) return;
                            for (int i = 0; i < 256; i++) h[i] = 0;
                            for (int yy = -radius; yy <= radius; yy++) for (int xx = -radius; xx <= radius; xx++) h[At(sp, s.W, s.H, xx, y + yy, false) >> ch & 255]++;
                            uint* d = rp + (long)y * s.W, mid = sp + (long)y * s.W;
                            for (int x = 0; x < s.W; x++)
                            {
                                d[x] |= (uint)fn(hist, area, (int)(mid[x] >> ch & 255)) << ch;
                                for (int yy = -radius; yy <= radius; yy++) { h[At(sp, s.W, s.H, x - radius, y + yy, false) >> ch & 255]--; h[At(sp, s.W, s.H, x + radius + 1, y + yy, false) >> ch & 255]++; }
                            }
                        }
                for (long i = (long)from * s.W; i < (long)to * s.W; i++) r.P[i] |= s.P[i] & 0xFF000000;
            });
            return c.Stop ? null : r;
        }

        static int MedianOf(int[] h, int area, int v) { int k = area / 2, i = 0; while ((k -= h[i]) >= 0) i++; return i; }

        static Raster Surface(Raster s, int radius, double threshold, Cancel c)
        {
            int reach = Math.Max(1, (int)(threshold * 2.5));
            float[] w = new float[256];
            for (int i = 0; i < 256; i++) w[i] = Math.Max(0, 1 - i / (float)reach);
            return Window(s, radius, c, delegate(int[] h, int area, int v)
            {
                float sum = 0, n = 0;
                for (int i = Math.Max(0, v - reach), z = Math.Min(255, v + reach); i <= z; i++) { float k = h[i] * w[i < v ? v - i : i - v]; n += k; sum += k * i; }
                return n > 0 ? (int)(sum / n + 0.5f) : v;
            });
        }

        /// <summary>Blur shaped like an open lens: bright points turn into discs.</summary>
        static Raster Lens(Raster s, int radius, double bright, Cancel c)
        {
            int[] half = new int[2 * radius + 1];
            int area = 0;
            for (int i = -radius; i <= radius; i++) { half[i + radius] = (int)Math.Sqrt(radius * radius + radius * 0.5 - i * i); area += 2 * half[i + radius] + 1; }
            uint[] up = new uint[256];
            for (int i = 0; i < 256; i++) up[i] = (uint)(Math.Pow(i / 255.0, 1 + bright * 3) * 4095 + 0.5);
            Raster r = new Raster(s.W, s.H);
            int band = Math.Max(32, radius);
            Par.Rows(s.H, band, c, delegate(int from, int to)
            {
                int w = s.W, rows = to - from + 2 * radius, stride = (w + 1) * 4;
                long[] pre = new long[rows * stride];
                fixed (long* pp = pre) fixed (uint* sp = s.P) fixed (uint* rp = r.P)
                {
                    for (int y = 0; y < rows; y++)
                    {
                        uint* row = sp + (long)Math.Max(0, Math.Min(s.H - 1, from - radius + y)) * w;
                        long* q = pp + y * stride;
                        for (int x = 0; x < w; x++, q += 4)
                        {
                            uint v = row[x], a = v >> 24;
                            q[4] = q[0] + up[v & 255] * a; q[5] = q[1] + up[v >> 8 & 255] * a; q[6] = q[2] + up[v >> 16 & 255] * a; q[7] = q[3] + a;
                        }
                    }
                    double inv = 1 / (1 + bright * 3);
                    for (int y = from; y < to && !c.Stop; y++)
                        for (int x = 0; x < w; x++)
                        {
                            long b = 0, g = 0, rr = 0, a = 0; int used = 0;
                            for (int i = 0; i <= 2 * radius; i++)
                            {
                                int l = Math.Max(0, x - half[i]), e = Math.Min(w, x + half[i] + 1);
                                long* q = pp + (y - from + i) * stride;
                                b += q[e * 4] - q[l * 4]; g += q[e * 4 + 1] - q[l * 4 + 1]; rr += q[e * 4 + 2] - q[l * 4 + 2]; a += q[e * 4 + 3] - q[l * 4 + 3]; used += e - l;
                            }
                            if (a == 0) continue;
                            double k = 1.0 / (a * 4095.0);
                            if (bright == 0) rp[(long)y * w + x] = Pack((uint)((a + used / 2) / used), rr * k * 255, g * k * 255, b * k * 255);
                            else rp[(long)y * w + x] = Pack((uint)((a + used / 2) / used), Math.Pow(rr * k, inv) * 255, Math.Pow(g * k, inv) * 255, Math.Pow(b * k, inv) * 255);
                        }
                }
            });
            return c.Stop ? null : r;
        }

        /// <summary>Largest or smallest value in a square around each pixel.</summary>
        static Raster Extreme(Raster s, int radius, bool max, Cancel c)
        {
            Raster a = s;
            for (int pass = 0; pass < 2; pass++)
            {
                Raster src = a, r = new Raster(s.W, s.H);
                bool across = pass == 0;
                int lines = across ? s.H : s.W, n = across ? s.W : s.H, step = across ? 1 : s.W;
                Par.Rows(lines, c, delegate(int from, int to)
                {
                    int[] q = new int[n];
                    fixed (uint* sp = src.P) fixed (uint* rp = r.P)
                        for (int l = from; l < to; l++)
                        {
                            uint* sl = sp + (across ? (long)l * s.W : l), rl = rp + (across ? (long)l * s.W : l);
                            for (int ch = 0; ch < 32; ch += 8)
                            {
                                int head = 0, tail = 0;
                                for (int i = 0; i < n + radius; i++)
                                {
                                    if (i < n)
                                    {
                                        uint v = sl[(long)i * step] >> ch & 255;
                                        while (tail > head && (max ? (sl[(long)q[tail - 1] * step] >> ch & 255) <= v : (sl[(long)q[tail - 1] * step] >> ch & 255) >= v)) tail--;
                                        q[tail++] = i;
                                    }
                                    int o = i - radius;
                                    if (o < 0) continue;
                                    while (q[head] < o - radius) head++;
                                    rl[(long)o * step] |= (sl[(long)q[head] * step] >> ch & 255) << ch;
                                }
                            }
                        }
                });
                if (c.Stop) return null;
                a = r;
            }
            return a;
        }

        // ---- repeatable randomness that depends only on position ---------------------------------------------

        static uint Hash(int x, int y, int seed)
        {
            uint h = (uint)x * 374761393 + (uint)y * 668265263 + (uint)seed * 2246822519;
            h = (h ^ (h >> 13)) * 1274126177;
            h ^= h >> 16; h *= 2654435769; return h ^ (h >> 15);
        }
        static double Rand(int x, int y, int seed) { return Hash(x, y, seed) / 4294967296.0; }

        static double Cloud(double x, double y, int seed)
        {
            double sum = 0, amp = 0.5;
            for (int o = 0; o < 8; o++)
            {
                int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
                double fx = x - ix, fy = y - iy;
                fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
                double a = Rand(ix, iy, seed + o), b = Rand(ix + 1, iy, seed + o), d = Rand(ix, iy + 1, seed + o), e = Rand(ix + 1, iy + 1, seed + o);
                sum += amp * (a + (b - a) * fx + (d - a) * fy + (a - b - d + e) * fx * fy);
                x *= 2; y *= 2; amp *= 0.5;
            }
            return sum;
        }

        static Raster Unsharp(Raster s, double amount, double radius, int threshold, Cancel c)
        {
            return Pair(s, Blur.Gaussian(s, radius, c), c, delegate(uint* a, uint* b, uint* d, int n)
            {
                int k = (int)(amount * 256);
                for (int i = 0; i < n; i++)
                {
                    uint p = a[i], q = b[i], o = p & 0xFF000000;
                    for (int ch = 0; ch < 24; ch += 8)
                    {
                        int v = (int)(p >> ch & 255), e = v - (int)(q >> ch & 255);
                        if (e < threshold && e > -threshold) { o |= (uint)v << ch; continue; }
                        o |= (uint)Compositor.Clamp(v + ((e * k + 128) >> 8)) << ch;
                    }
                    d[i] = o;
                }
            });
        }

        static Raster Mix(Raster a, Raster b, Cancel c, Func<int, int, double> weight)
        {
            if (b == null) return null;
            return Each(a, c, delegate(int x, int y)
            {
                double w = weight(x, y);
                uint p = a.P[y * a.W + x], q = b.P[y * a.W + x];
                if (w <= 0) return p;
                if (w >= 1) return q;
                uint al = (uint)((p >> 24) * (1 - w) + (q >> 24) * w + 0.5);
                return Pack(al, (p >> 16 & 255) * (1 - w) + (q >> 16 & 255) * w, (p >> 8 & 255) * (1 - w) + (q >> 8 & 255) * w, (p & 255) * (1 - w) + (q & 255) * w);
            });
        }

        static double Smooth(double e0, double e1, double x) { double t = Math.Max(0, Math.Min(1, (x - e0) / (e1 - e0))); return t * t * (3 - 2 * t); }

        static Filters()
        {
            // ---- blur ----
            Add("gaussian", "Blur", "Gaussian Blur", delegate(Values v) { return (int)(v["r"] * 3) + 2; }, delegate(Raster s, Values v, Cancel c) { return Blur.Gaussian(s, v["r"], c); }, Big("r", "Radius", 0.1, 250, 4));
            Add("motion", "Blur", "Motion Blur", delegate(Values v) { return v.Int("d") + 1; }, delegate(Raster s, Values v, Cancel c)
            {
                double a = v["a"] * Math.PI / 180, d = v["d"];
                List<Point> at = new List<Point>();
                for (double t = -d / 2; t <= d / 2; t += 1) { Point p = new Point((int)Math.Round(Math.Cos(a) * t), (int)Math.Round(-Math.Sin(a) * t)); if (at.Count == 0 || at[at.Count - 1] != p) at.Add(p); }
                return Average(s, c, at);
            }, Param.Num("a", "Angle", -90, 90, 0, 0, "°"), Size("d", "Distance", 1, 400, 30));
            Add("radial", "Blur", "Radial Blur", null, delegate(Raster s, Values v, Cancel c)
            {
                double cx = s.W * v["x"] / 100, cy = s.H * v["y"] / 100, k = v["k"] / 100;
                bool zoom = v.Int("kind") == 1;
                int n = 32;
                double[] sin = new double[n], cos = new double[n];
                for (int i = 0; i < n; i++) { double t = ((i + 0.5) / n - 0.5) * k * (zoom ? 0.6 : 0.5); sin[i] = Math.Sin(t); cos[i] = Math.Cos(t); if (zoom) { cos[i] = 1 + t; sin[i] = 0; } }
                Raster r = new Raster(s.W, s.H);
                Par.Rows(s.H, 4, c, delegate(int from, int to)
                {
                    fixed (uint* sp = s.P)
                        for (int y = from; y < to; y++)
                            for (int x = 0; x < s.W; x++)
                            {
                                double dx = x + 0.5 - cx, dy = y + 0.5 - cy, jit = Rand(x, y, 5) * 0.03 * k;
                                uint a = 0, cr = 0, cg = 0, cb = 0;
                                for (int i = 0; i < n; i++)
                                {
                                    double co = cos[i], si = sin[i];
                                    if (zoom) co += jit; else { si += jit * co; }
                                    uint q = At(sp, s.W, s.H, (int)(cx + dx * co - dy * si), (int)(cy + dx * si + dy * co), false), al = q >> 24;
                                    a += al; cr += (q >> 16 & 255) * al; cg += (q >> 8 & 255) * al; cb += (q & 255) * al;
                                }
                                if (a != 0) r.P[y * s.W + x] = (uint)(a / n) << 24 | cr / a << 16 | cg / a << 8 | cb / a;
                            }
                });
                return c.Stop ? null : r;
            }, Param.Pick("kind", "Method", 1, "Spin", "Zoom"), Param.Num("k", "Amount", 1, 100, 25), Param.Pct("x", "Center across", 50), Param.Pct("y", "Center down", 50));
            Add("lens", "Blur", "Lens Blur", delegate(Values v) { return v.Int("r") + 1; }, delegate(Raster s, Values v, Cancel c) { return Lens(s, v.Int("r"), v["b"] / 100, c); }, Size("r", "Radius", 1, 80, 12), Param.Pct("b", "Bright highlights", 30));
            Add("surface", "Blur", "Surface Blur", delegate(Values v) { return v.Int("r") + 1; }, delegate(Raster s, Values v, Cancel c) { return Surface(s, v.Int("r"), v["t"], c); }, Size("r", "Radius", 1, 40, 6), Param.Num("t", "Threshold", 2, 100, 15));
            Add("tilt", "Blur", "Tilt-Shift", null, delegate(Raster s, Values v, Cancel c)
            {
                double mid = s.H * v["y"] / 100, half = s.H * v["w"] / 200, soft = Math.Max(1, s.H * v["s"] / 100), a = v["a"] * Math.PI / 180, sa = Math.Sin(a), ca = Math.Cos(a);
                return Mix(s, Lens(s, v.Int("r"), 0.15, c), c, delegate(int x, int y) { return Smooth(0, soft, Math.Abs((y - mid) * ca + (x - s.W / 2.0) * sa) - half); });
            }, Size("r", "Blur", 1, 60, 12), Param.Pct("y", "Focus line", 55), Param.Pct("w", "Sharp width", 20), Param.Pct("s", "Transition", 20), Param.Num("a", "Angle", -90, 90, 0, 0, "°"));

            // ---- sharpen ----
            Add("sharpen", "Sharpen", "Sharpen", delegate { return 4; }, delegate(Raster s, Values v, Cancel c) { return Unsharp(s, 0.8, 0.8, 0, c); });
            Add("unsharp", "Sharpen", "Unsharp Mask", delegate(Values v) { return (int)(v["r"] * 3) + 2; }, delegate(Raster s, Values v, Cancel c) { return Unsharp(s, v["a"] / 100, v["r"], v.Int("t"), c); }, Param.Num("a", "Amount", 1, 500, 100, 0, "%"), Big("r", "Radius", 0.1, 250, 1.5), Param.Num("t", "Threshold", 0, 255, 2));
            Add("smart", "Sharpen", "Smart Sharpen", delegate(Values v) { return (int)(v["r"] * 3) + 6; }, delegate(Raster s, Values v, Cancel c)
            {
                // Sharpens what stands out from a noise-free copy, so grain in flat areas stays put.
                Raster calm = v["n"] > 0 ? Surface(s, 2, 2 + v["n"] / 5, c) : s;
                return calm == null ? null : Unsharp(calm, v["a"] / 100, v["r"], 1, c);
            }, Param.Num("a", "Amount", 1, 500, 150, 0, "%"), Big("r", "Radius", 0.1, 64, 1.2), Param.Pct("n", "Reduce noise", 10));
            Add("clarity", "Sharpen", "Clarity", delegate { return 120; }, delegate(Raster s, Values v, Cancel c)
            {
                float k = (float)v["a"] / 100;
                return Pair(s, Blur.Gaussian(s, Math.Max(8, Math.Min(40, Math.Min(s.W, s.H) / 40.0)), c), c, delegate(uint* a, uint* b, uint* d, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint p = a[i];
                        int y = Lum(p), e = y - Lum(b[i]);
                        float w = 1 - Math.Abs(y - 128) / 128f, add = e * k * w * 1.3f;
                        d[i] = Pack(p >> 24, (p >> 16 & 255) + add, (p >> 8 & 255) + add, (p & 255) + add);
                    }
                });
            }, Param.Num("a", "Amount", -100, 100, 40));

            // ---- noise ----
            Add("addnoise", "Noise", "Add Noise", null, delegate(Raster s, Values v, Cancel c)
            {
                double k = v["a"] * 2.55; bool mono = v.On("mono"), gauss = v.Int("kind") == 1;
                return Each(s, c, delegate(int x, int y)
                {
                    uint p = s.P[y * s.W + x];
                    double a = Grain(x, y, 1, gauss) * k, b = mono ? a : Grain(x, y, 2, gauss) * k, d = mono ? a : Grain(x, y, 3, gauss) * k;
                    return Pack(p >> 24, (p >> 16 & 255) + a, (p >> 8 & 255) + b, (p & 255) + d);
                });
            }, Param.Num("a", "Amount", 0.5, 100, 8, 1, "%"), Param.Pick("kind", "Spread", 1, "Uniform", "Gaussian"), Param.Bool("mono", "One color only", false));
            Add("grain", "Noise", "Film Grain", null, delegate(Raster s, Values v, Cancel c)
            {
                Raster g = Each(s, c, delegate(int x, int y) { uint n = (uint)Compositor.Clamp((int)(128 + Grain(x, y, 9, true) * 110)); return 0xFF000000 | n; });
                if (g == null) return null;
                double size = v["s"], k = v["a"] / 100 * (0.5 + size);
                g = Blur.Gaussian(g, size * 0.6, c);
                return Pair(s, g, c, delegate(uint* a, uint* b, uint* d, int n)
                { for (int i = 0; i < n; i++) { uint p = a[i]; int y = Lum(p); double w = 1 - Math.Abs(y - 118) / 190.0, e = ((int)(b[i] & 255) - 128) * k * w; d[i] = Pack(p >> 24, (p >> 16 & 255) + e, (p >> 8 & 255) + e, (p & 255) + e); } });
            }, Param.Pct("a", "Amount", 30), Param.Num("s", "Size", 0.2, 5, 1, 1, ""));
            Add("denoise", "Noise", "Reduce Noise", delegate { return 8; }, delegate(Raster s, Values v, Cancel c)
            {
                Raster calm = Surface(s, 3, 3 + v["l"] * 0.3, c);
                if (calm == null) return null;
                Raster soft = Blur.Gaussian(calm, 0.3 + v["c"] / 20, c);
                float kl = (float)Math.Min(1, v["l"] / 30);
                return soft == null ? null : Pair(calm, soft, c, delegate(uint* a, uint* b, uint* d, int n)
                {   // colour from the softer copy, brightness from the sharper one
                    for (int i = 0; i < n; i++) { uint p = a[i], q = b[i]; int e = Lum(p) - Lum(q); d[i] = Pack(p >> 24, (int)(q >> 16 & 255) + e, (int)(q >> 8 & 255) + e, (int)(q & 255) + e); }
                });
            }, Param.Pct("l", "Strength", 40), Param.Pct("c", "Color noise", 40));
            Add("median", "Noise", "Median", delegate(Values v) { return v.Int("r") + 1; }, delegate(Raster s, Values v, Cancel c) { return Window(s, v.Int("r"), c, MedianOf); }, Size("r", "Radius", 1, 50, 3));
            Add("dust", "Noise", "Dust & Scratches", delegate(Values v) { return v.Int("r") + 1; }, delegate(Raster s, Values v, Cancel c)
            {
                int t = v.Int("t");
                return Pair(s, Window(s, v.Int("r"), c, MedianOf), c, delegate(uint* a, uint* b, uint* d, int n) { for (int i = 0; i < n; i++) d[i] = Math.Abs(Lum(a[i]) - Lum(b[i])) >= t ? b[i] : a[i]; });
            }, Size("r", "Radius", 1, 50, 4), Param.Num("t", "Threshold", 0, 128, 15));

            // ---- pixelate ----
            Add("mosaic", "Pixelate", "Mosaic", null, delegate(Raster s, Values v, Cancel c)
            {
                int z = v.Int("s"), cols = (s.W + z - 1) / z;
                Raster r = new Raster(s.W, s.H);
                Par.Rows((s.H + z - 1) / z, 1, c, delegate(int from, int to)
                {
                    for (int cy = from; cy < to; cy++)
                        for (int cx = 0; cx < cols; cx++)
                        {
                            int x1 = Math.Min(s.W, cx * z + z), y1 = Math.Min(s.H, cy * z + z);
                            ulong a = 0, cr = 0, cg = 0, cb = 0; uint n = 0;
                            for (int y = cy * z; y < y1; y++) for (int x = cx * z; x < x1; x++) { uint q = s.P[y * s.W + x], al = q >> 24; a += al; cr += (q >> 16 & 255) * al; cg += (q >> 8 & 255) * al; cb += (q & 255) * al; n++; }
                            uint o = a == 0 ? 0 : (uint)((a + n / 2) / n) << 24 | (uint)((cr + a / 2) / a) << 16 | (uint)((cg + a / 2) / a) << 8 | (uint)((cb + a / 2) / a);
                            for (int y = cy * z; y < y1; y++) for (int x = cx * z; x < x1; x++) r.P[y * s.W + x] = o;
                        }
                });
                return c.Stop ? null : r;
            }, Size("s", "Cell size", 2, 300, 16));
            Add("crystal", "Pixelate", "Crystallize", null, delegate(Raster s, Values v, Cancel c)
            {
                int z = v.Int("s");
                Raster soft = Blur.Gaussian(s, z / 3.0, c);
                if (soft == null) return null;
                return Each(s, c, delegate(int x, int y)
                {
                    int cx = x / z, cy = y / z, bx = 0, by = 0; double best = double.MaxValue;
                    for (int j = cy - 1; j <= cy + 1; j++) for (int i = cx - 1; i <= cx + 1; i++)
                    { double px = (i + Rand(i, j, 11)) * z, py = (j + Rand(i, j, 12)) * z, e = (px - x) * (px - x) + (py - y) * (py - y); if (e < best) { best = e; bx = (int)px; by = (int)py; } }
                    return soft.P[Math.Max(0, Math.Min(s.H - 1, by)) * s.W + Math.Max(0, Math.Min(s.W - 1, bx))];
                });
            }, Size("s", "Cell size", 3, 300, 20));
            Add("halftone", "Pixelate", "Color Halftone", null, delegate(Raster s, Values v, Cancel c)
            {
                double k = Math.PI / v["s"]; bool mono = v.On("mono");
                double[] ang = { 15 * Math.PI / 180, 75 * Math.PI / 180, 45 * Math.PI / 180 };
                Raster soft = Blur.Gaussian(s, v["s"] / 3, c);
                if (soft == null) return null;
                return Each(s, c, delegate(int x, int y)
                {
                    uint p = soft.P[y * s.W + x], o = s.P[y * s.W + x] & 0xFF000000;
                    for (int ch = 0; ch < 3; ch++)
                    {
                        double a = ang[mono ? 2 : ch], u = (x * Math.Cos(a) + y * Math.Sin(a)) * k, w = (y * Math.Cos(a) - x * Math.Sin(a)) * k;
                        double val = mono ? Lum(p) / 255.0 : (p >> (16 - ch * 8) & 255) / 255.0, dot = 0.5 + 0.5 * Math.Sin(u) * Math.Sin(w);
                        o |= (uint)Compositor.Clamp((int)(127.5 + (val - dot) * 255 * Math.Max(2, v["s"] * 0.5))) << (16 - ch * 8);
                    }
                    return o;
                });
            }, Size("s", "Dot size", 3, 100, 8), Param.Bool("mono", "Black and white", false));

            // ---- stylize ----
            Add("edges", "Stylize", "Find Edges", delegate { return 2; }, delegate(Raster s, Values v, Cancel c) { bool dark = v.On("dark"); double k = v["k"] / 100; return Edges(s, c, delegate(int e, uint p, int sh) { int q = Compositor.Clamp((int)(e * k)); return dark ? q : 255 - q; }); }, Param.Num("k", "Strength", 10, 400, 100, 0, "%"), Param.Bool("dark", "Glow on black", false));
            Add("emboss", "Stylize", "Emboss", delegate(Values v) { return v.Int("h") + 1; }, delegate(Raster s, Values v, Cancel c)
            {
                double a = v["a"] * Math.PI / 180, k = v["k"] / 100; int dx = (int)Math.Round(Math.Cos(a) * v["h"]), dy = (int)Math.Round(-Math.Sin(a) * v["h"]);
                return Each(s, c, delegate(int x, int y)
                {
                    fixed (uint* p = s.P) { int e = Lum(At(p, s.W, s.H, x + dx, y + dy, false)) - Lum(At(p, s.W, s.H, x - dx, y - dy, false)); double g = 128 - e * k; return Pack(s.P[y * s.W + x] >> 24, g, g, g); }
                });
            }, Param.Num("a", "Angle", -180, 180, 135, 0, "°"), Param.Num("h", "Height", 1, 50, 2, 0, " px"), Param.Num("k", "Amount", 1, 500, 100, 0, "%"));
            Add("oil", "Stylize", "Oil Paint", delegate(Values v) { return v.Int("r") + 1; }, delegate(Raster s, Values v, Cancel c)
            {
                int rad = v.Int("r"), bins = v.Int("d");
                Raster r = new Raster(s.W, s.H);
                Par.Rows(s.H, 8, c, delegate(int from, int to)
                {
                    int[] acc = new int[bins * 4];
                    fixed (uint* sp = s.P) fixed (int* q = acc)
                        for (int y = from; y < to; y++)
                        {
                            if (c.Stop) return;
                            for (int i = 0; i < acc.Length; i++) q[i] = 0;
                            for (int yy = -rad; yy <= rad; yy++) for (int xx = -rad; xx <= rad; xx++) Put(q, bins, At(sp, s.W, s.H, xx, y + yy, false), 1);
                            for (int x = 0; x < s.W; x++)
                            {
                                int best = 0;
                                for (int i = 1; i < bins; i++) if (q[i * 4] > q[best * 4]) best = i;
                                int n = q[best * 4];
                                r.P[y * s.W + x] = (s.P[y * s.W + x] & 0xFF000000) | (uint)(q[best * 4 + 1] / n) << 16 | (uint)(q[best * 4 + 2] / n) << 8 | (uint)(q[best * 4 + 3] / n);
                                for (int yy = -rad; yy <= rad; yy++) { Put(q, bins, At(sp, s.W, s.H, x - rad, y + yy, false), -1); Put(q, bins, At(sp, s.W, s.H, x + rad + 1, y + yy, false), 1); }
                            }
                        }
                });
                return c.Stop ? null : r;
            }, Size("r", "Brush size", 1, 30, 5), Param.Num("d", "Detail", 4, 40, 16));
            Add("solarize", "Stylize", "Solarize", null, delegate(Raster s, Values v, Cancel c) { return Each(s, c, delegate(int x, int y) { uint p = s.P[y * s.W + x], o = p & 0xFF000000; for (int ch = 0; ch < 24; ch += 8) { uint q = p >> ch & 255; o |= (q > 127 ? 255 - q : q) << ch; } return o; }); });
            Add("sketch", "Stylize", "Pencil Sketch", delegate(Values v) { return (int)(v["r"] * 3) + 2; }, delegate(Raster s, Values v, Cancel c)
            {
                Raster neg = Each(s, c, delegate(int x, int y) { uint p = s.P[y * s.W + x], g = 255 - (uint)Lum(p); return (p & 0xFF000000) | g << 16 | g << 8 | g; });
                if (neg == null) return null;
                double k = v["k"] / 50;
                return Pair(s, Blur.Gaussian(neg, v["r"], c), c, delegate(uint* a, uint* b, uint* d, int n)
                { for (int i = 0; i < n; i++) { double q = Math.Min(1, Lum(a[i]) / Math.Max(1.0, 255 - (b[i] & 255))); q = Math.Pow(q, k) * 255; d[i] = Pack(a[i] >> 24, q, q, q); } });
            }, Big("r", "Line width", 0.5, 60, 8), Param.Pct("k", "Darkness", 60));

            // ---- distort ----
            Add("twirl", "Distort", "Twirl", null, delegate(Raster s, Values v, Cancel c)
            {
                double cx = s.W / 2.0, cy = s.H / 2.0, R = Math.Min(cx, cy) * v["r"] / 100 * 1.42, a = v["a"] * Math.PI / 180;
                return Distort(s, c, delegate(double x, double y, out double sx, out double sy)
                {
                    double dx = x - cx, dy = y - cy, d = Math.Sqrt(dx * dx + dy * dy);
                    if (d >= R) { sx = x; sy = y; return; }
                    double t = a * (1 - d / R) * (1 - d / R), co = Math.Cos(t), si = Math.Sin(t);
                    sx = cx + dx * co + dy * si; sy = cy - dx * si + dy * co;
                });
            }, Param.Num("a", "Angle", -999, 999, 90, 0, "°"), Param.Pct("r", "Radius", 80));
            Add("pinch", "Distort", "Pinch/Bulge", null, delegate(Raster s, Values v, Cancel c)
            {
                double cx = s.W / 2.0, cy = s.H / 2.0, R = Math.Min(cx, cy) * v["r"] / 100 * 1.42, k = v["a"] / 100;
                return Distort(s, c, delegate(double x, double y, out double sx, out double sy)
                {
                    double dx = x - cx, dy = y - cy, d = Math.Sqrt(dx * dx + dy * dy) / R;
                    if (d >= 1) { sx = x; sy = y; return; }
                    double f = k >= 0 ? 1 - k * 0.75 * (1 - d) * (1 - d) * (1 + d) : 1 - k * 1.2 * (1 - d) * (1 - d);
                    sx = cx + dx * f; sy = cy + dy * f;
                });
            }, Param.Num("a", "Pinch – Bulge", -100, 100, 50), Param.Pct("r", "Radius", 80));
            Add("wave", "Distort", "Wave", null, delegate(Raster s, Values v, Cancel c)
            {
                double ax = v["ax"], ay = v["ay"], k = 2 * Math.PI / v["l"];
                return Distort(s, c, delegate(double x, double y, out double sx, out double sy) { sx = x + ax * Math.Sin(y * k); sy = y + ay * Math.Sin(x * k); });
            }, Size("l", "Wavelength", 4, 1000, 120), Size("ax", "Sideways", 0, 300, 10), Size("ay", "Up and down", 0, 300, 10));
            Add("ripple", "Distort", "Water Ripples", null, delegate(Raster s, Values v, Cancel c)
            {
                double cx = s.W / 2.0, cy = s.H / 2.0, R = Math.Sqrt(cx * cx + cy * cy), k = v["n"] * 2 * Math.PI / R, a = v["a"] / 100 * R * 0.08;
                return Distort(s, c, delegate(double x, double y, out double sx, out double sy)
                { double dx = x - cx, dy = y - cy, d = Math.Max(0.001, Math.Sqrt(dx * dx + dy * dy)), e = a * Math.Sin(d * k) * (1 - d / R); sx = x + dx / d * e; sy = y + dy / d * e; });
            }, Param.Num("n", "Rings", 1, 40, 10), Param.Pct("a", "Amount", 30));
            Add("polar", "Distort", "Polar Coordinates", null, delegate(Raster s, Values v, Cancel c)
            {
                double cx = s.W / 2.0, cy = s.H / 2.0; bool to = v.Int("kind") == 0;
                return Distort(s, c, delegate(double x, double y, out double sx, out double sy)
                {
                    if (to) { double dx = (x - cx) / cx, dy = (y - cy) / cy; sy = Math.Sqrt(dx * dx + dy * dy) * s.H; sx = (Math.Atan2(dx, -dy) / (2 * Math.PI) + 0.5) * s.W; }
                    else { double t = (x / s.W - 0.5) * 2 * Math.PI, d = y / s.H; sx = cx + Math.Sin(t) * d * cx; sy = cy - Math.Cos(t) * d * cy; }
                });
            }, Param.Pick("kind", "Direction", 0, "Flat to round (tiny planet)", "Round to flat"));
            Add("lenscorrect", "Distort", "Lens Correction", null, delegate(Raster s, Values v, Cancel c)
            {
                double cx = s.W / 2.0, cy = s.H / 2.0, R2 = cx * cx + cy * cy, k = v["d"] / 100 * 0.45, z = 100 / v["z"], vig = v["v"] / 100, h = v["h"] / 100 * 0.4, u = v["p"] / 100 * 0.4;
                Raster r = Distort(s, c, delegate(double x, double y, out double sx, out double sy)
                {
                    double dx = (x - cx) * z, dy = (y - cy) * z, f = 1 + k * (dx * dx + dy * dy) / R2, q = Math.Max(0.2, 1 + h * dx / cx + u * dy / cy);
                    sx = cx + dx * f / q; sy = cy + dy * f / q;
                });
                if (r == null || vig == 0) return r;
                return Each(r, c, delegate(int x, int y) { double d = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) / R2, f = Math.Max(0, 1 + vig * d * 1.2); uint p = r.P[y * s.W + x]; return Pack(p >> 24, (p >> 16 & 255) * f, (p >> 8 & 255) * f, (p & 255) * f); });
            }, Param.Num("d", "Straighten curves", -100, 100, 0), Param.Num("h", "Perspective across", -100, 100, 0), Param.Num("p", "Perspective upright", -100, 100, 0), Param.Num("v", "Corner brightness", -100, 100, 0), Param.Num("z", "Scale", 50, 200, 100, 0, "%"));

            // ---- light and render ----
            Add("shadows", "Light", "Shadows/Highlights", delegate { return 160; }, delegate(Raster s, Values v, Cancel c)
            {
                double ks = v["s"] / 100, kh = v["h"] / 100, sat = v["c"] / 100;
                return Pair(s, Blur.Gaussian(s, Math.Max(4, Math.Min(50, Math.Min(s.W, s.H) / 30.0)), c), c, delegate(uint* a, uint* b, uint* d, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint p = a[i];
                        double y = Lum(p) / 255.0, m = Lum(b[i]) / 255.0, lo = Math.Max(0, 1 - m * 2), hi = Math.Max(0, m * 2 - 1);
                        double o = Math.Pow(y, 1 / (1 + ks * lo * 1.6)); o = 1 - Math.Pow(1 - o, 1 / (1 + kh * hi * 1.6));
                        double f = y > 0.002 ? o / y : 1, g = o * 255, e = 1 + sat * (lo * ks + hi * kh);
                        d[i] = Pack(p >> 24, g + ((p >> 16 & 255) * f - g) * e, g + ((p >> 8 & 255) * f - g) * e, g + ((p & 255) * f - g) * e);
                    }
                });
            }, Param.Pct("s", "Brighten shadows", 35), Param.Pct("h", "Darken highlights", 0), Param.Num("c", "Color", -100, 100, 15));
            Add("dehaze", "Light", "Dehaze", delegate { return 90; }, delegate(Raster s, Values v, Cancel c)
            {
                // Haze lifts the darkest channel; estimate it around each pixel and take it away.
                Raster dark = Each(s, c, delegate(int x, int y) { uint p = s.P[y * s.W + x], m = Math.Min(p >> 16 & 255, Math.Min(p >> 8 & 255, p & 255)); return 0xFF000000 | m; });
                if (dark == null) return null;
                Raster low = Extreme(dark, 7, false, c);
                if (low == null) return null;
                double k = v["a"] / 100;
                return Pair(s, Blur.Gaussian(low, 25, c), c, delegate(uint* a, uint* b, uint* d, int n)
                { for (int i = 0; i < n; i++) { uint p = a[i]; double t = Math.Max(0.15, 1 - k * 0.95 * (b[i] & 255) / 255.0), A = 245; d[i] = Pack(p >> 24, ((p >> 16 & 255) - A) / t + A, ((p >> 8 & 255) - A) / t + A, ((p & 255) - A) / t + A); } });
            }, Param.Num("a", "Amount", -100, 100, 50));
            Add("vignette", "Light", "Vignette", null, delegate(Raster s, Values v, Cancel c)
            {
                double cx = s.W / 2.0, cy = s.H / 2.0, k = v["a"] / 100, e0 = v["m"] / 100 * 1.2, e1 = e0 + 0.05 + v["f"] / 100 * 1.2;
                return Each(s, c, delegate(int x, int y)
                {
                    double dx = (x + 0.5 - cx) / cx, dy = (y + 0.5 - cy) / cy, w = Smooth(e0, e1, Math.Sqrt(dx * dx + dy * dy)) * k; uint p = s.P[y * s.W + x];
                    double r = p >> 16 & 255, g = p >> 8 & 255, b = p & 255;
                    return w < 0 ? Pack(p >> 24, r * (1 + w), g * (1 + w), b * (1 + w)) : Pack(p >> 24, r + (255 - r) * w, g + (255 - g) * w, b + (255 - b) * w);
                });
            }, Param.Num("a", "Darker – Lighter", -100, 100, -45), Param.Pct("m", "Midpoint", 45), Param.Pct("f", "Feather", 60));
            Add("glow", "Light", "Soft Glow", delegate(Values v) { return (int)(v["r"] * 3) + 2; }, delegate(Raster s, Values v, Cancel c)
            {
                double k = v["a"] / 100;
                return Pair(s, Blur.Gaussian(s, v["r"], c), c, delegate(uint* a, uint* b, uint* d, int n)
                { for (int i = 0; i < n; i++) { uint p = a[i], q = b[i], o = p & 0xFF000000; for (int ch = 0; ch < 24; ch += 8) { double x = p >> ch & 255, y = q >> ch & 255, sc = 255 - (255 - x) * (255 - y * y / 255) / 255; o |= (uint)Compositor.Clamp((int)(x + (sc - x) * k + 0.5)) << ch; } d[i] = o; } });
            }, Big("r", "Radius", 1, 200, 15), Param.Pct("a", "Amount", 50));
            Add("flare", "Render", "Lens Flare", null, delegate(Raster s, Values v, Cancel c)
            {
                double fx = s.W * v["x"] / 100, fy = s.H * v["y"] / 100, z = Math.Max(s.W, s.H), k = v["b"] / 100;
                double[] at = { 0.45, 0.7, 1.25, 1.6, 2.0 }, rad = { 0.02, 0.012, 0.035, 0.018, 0.06 };
                return Each(s, c, delegate(int x, int y)
                {
                    double dx = (x - fx) / z, dy = (y - fy) / z, d = Math.Sqrt(dx * dx + dy * dy), g = k * (Math.Exp(-d * 28) * 1.1 + Math.Exp(-d * 6) * 0.35);
                    double ray = Math.Pow(Math.Abs(Math.Cos(Math.Atan2(dy, dx) * 4)), 40) * Math.Exp(-d * 9) * 0.5 * k, r = g + ray, gr = g * 0.92 + ray, b = g * 0.75 + ray, ring = Math.Exp(-Math.Pow((d - 0.13) * 90, 2)) * 0.12 * k; r += ring; b += ring * 0.3;
                    for (int i = 0; i < 5; i++) { double gx = fx + (s.W / 2.0 - fx) * at[i], gy = fy + (s.H / 2.0 - fy) * at[i], e = Math.Sqrt((x - gx) * (x - gx) + (y - gy) * (y - gy)) / z / rad[i]; if (e < 1) { double q = 0.12 * k * (0.4 + 0.6 * e * e); r += q * (i % 2 == 0 ? 0.5 : 1); gr += q * 0.8; b += q * (i % 2 == 0 ? 1 : 0.4); } }
                    uint p = s.P[y * s.W + x];
                    return Pack(p >> 24, 255 - (255 - (p >> 16 & 255)) * (1 - Math.Min(1, r)), 255 - (255 - (p >> 8 & 255)) * (1 - Math.Min(1, gr)), 255 - (255 - (p & 255)) * (1 - Math.Min(1, b)));
                });
            }, Param.Pct("x", "Across", 25), Param.Pct("y", "Down", 25), Param.Num("b", "Brightness", 10, 200, 100, 0, "%"));
            Add("clouds", "Render", "Clouds", null, delegate(Raster s, Values v, Cancel c)
            {
                uint a = v.Color("a"), b = v.Color("b"); double z = 1 / Math.Max(1, v["s"]); int seed = v.Int("seed") * 97;
                return Each(s, c, delegate(int x, int y) { double f = Smooth(0.25, 0.75, Cloud(x * z, y * z, seed)); return Pack(255, (a >> 16 & 255) * (1 - f) + (b >> 16 & 255) * f, (a >> 8 & 255) * (1 - f) + (b >> 8 & 255) * f, (a & 255) * (1 - f) + (b & 255) * f); });
            }, Param.Color("a", "Color 1", 0xFF2E6FB7), Param.Color("b", "Color 2", 0xFFFFFFFF), Size("s", "Size", 10, 3000, 400), Param.Num("seed", "Pattern", 1, 100, 1));

            // ---- other ----
            Add("highpass", "Other", "High Pass", delegate(Values v) { return (int)(v["r"] * 3) + 2; }, delegate(Raster s, Values v, Cancel c)
            {
                return Pair(s, Blur.Gaussian(s, v["r"], c), c, delegate(uint* a, uint* b, uint* d, int n) { for (int i = 0; i < n; i++) { uint p = a[i], q = b[i]; d[i] = Pack(p >> 24, 128 + (int)(p >> 16 & 255) - (int)(q >> 16 & 255), 128 + (int)(p >> 8 & 255) - (int)(q >> 8 & 255), 128 + (int)(p & 255) - (int)(q & 255)); } });
            }, Big("r", "Radius", 0.1, 250, 10));
            Add("maximum", "Other", "Maximum (grow light areas)", delegate(Values v) { return v.Int("r") + 1; }, delegate(Raster s, Values v, Cancel c) { return Extreme(s, v.Int("r"), true, c); }, Size("r", "Radius", 1, 100, 2));
            Add("minimum", "Other", "Minimum (grow dark areas)", delegate(Values v) { return v.Int("r") + 1; }, delegate(Raster s, Values v, Cancel c) { return Extreme(s, v.Int("r"), false, c); }, Size("r", "Radius", 1, 100, 2));
            Add("offset", "Other", "Offset (wrap around)", null, delegate(Raster s, Values v, Cancel c)
            {
                int dx = (int)(s.W * v["x"] / 100), dy = (int)(s.H * v["y"] / 100);
                return Each(s, c, delegate(int x, int y) { return s.P[((y - dy) % s.H + s.H) % s.H * s.W + ((x - dx) % s.W + s.W) % s.W]; });
            }, Param.Num("x", "Across", -100, 100, 50, 0, "%"), Param.Num("y", "Down", -100, 100, 50, 0, "%"));
        }

        static void Put(int* q, int bins, uint p, int k)
        {
            int i = Lum(p) * bins >> 8;
            q[i * 4] += k; q[i * 4 + 1] += k * (int)(p >> 16 & 255); q[i * 4 + 2] += k * (int)(p >> 8 & 255); q[i * 4 + 3] += k * (int)(p & 255);
        }

        static double Grain(int x, int y, int seed, bool gauss)
        {
            if (!gauss) return Rand(x, y, seed) * 2 - 1;
            return (Rand(x, y, seed) + Rand(x, y, seed + 50) + Rand(x, y, seed + 100) + Rand(x, y, seed + 150) - 2) * 1.2;
        }

        static Raster Edges(Raster s, Cancel c, Func<int, uint, int, int> fn)
        {
            return Each(s, c, delegate(int x, int y)
            {
                int w = s.W, xm = Math.Max(0, x - 1), xp = Math.Min(w - 1, x + 1), a = Math.Max(0, y - 1) * w, b = y * w, d = Math.Min(s.H - 1, y + 1) * w;
                uint p = s.P[b + x], o = p & 0xFF000000;
                for (int ch = 0; ch < 24; ch += 8)
                {
                    int tl = (int)(s.P[a + xm] >> ch & 255), t = (int)(s.P[a + x] >> ch & 255), tr = (int)(s.P[a + xp] >> ch & 255), l = (int)(s.P[b + xm] >> ch & 255), r = (int)(s.P[b + xp] >> ch & 255), bl = (int)(s.P[d + xm] >> ch & 255), bm = (int)(s.P[d + x] >> ch & 255), br = (int)(s.P[d + xp] >> ch & 255);
                    int gx = tr + 2 * r + br - tl - 2 * l - bl, gy = bl + 2 * bm + br - tl - 2 * t - tr;
                    o |= (uint)fn((int)Math.Sqrt(gx * gx + gy * gy), p, ch) << ch;
                }
                return o;
            });
        }

        static Param Big(string key, string label, double min, double max, double def) { Param p = Param.Num(key, label, min, max, def, 1, " px"); p.Curved = true; return p; }
        static Param Size(string key, string label, double min, double max, double def) { return Param.Size(key, label, min, max, def); }
    }
}
