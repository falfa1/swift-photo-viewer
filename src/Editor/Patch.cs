using System;
using System.Collections.Generic;
using System.Drawing;

namespace SwiftPhoto.Editing
{
    /// <summary>Filling holes: content-aware fill (borrows matching pieces from around the hole) and healing.</summary>
    internal static unsafe class Patch
    {
        const int R = 3;        // pieces are 7 x 7

        /// <summary>Fills every pixel where hole is 128 or more, using the rest of the picture.</summary>
        public static Raster Fill(Raster s, byte[] hole, Cancel c)
        {
            List<Raster> imgs = new List<Raster>();
            List<byte[]> holes = new List<byte[]>();
            imgs.Add(s); holes.Add(hole);
            while (true)
            {
                Raster a = imgs[imgs.Count - 1]; byte[] m = holes[holes.Count - 1];
                if (Math.Min(a.W, a.H) < 32 || Deepest(m, a.W, a.H) <= 2) break;
                Raster b; byte[] n;
                Shrink(a, m, out b, out n);
                imgs.Add(b); holes.Add(n);
            }
            int[] map = null; int mw = 0, mh = 0;
            Raster cur = null;
            for (int level = imgs.Count - 1; level >= 0 && !c.Stop; level--)
            {
                Raster src = imgs[level]; byte[] m = holes[level];
                int w = src.W, h = src.H;
                bool[] ok = Usable(m, w, h);
                List<int> good = new List<int>();
                for (int i = 0; i < ok.Length; i++) if (ok[i]) good.Add(i);
                if (good.Count == 0) { Raster p = Diffuse(src, m); return level == 0 ? p : Geometry.Resize(p, s.W, s.H, 1, c); }
                int[] todo = Affected(m, w, h);
                int[] next = new int[w * h];
                int lw = mw, lh = mh, seed = level * 7919;
                int[] last = map;
                foreach (int i in todo)
                {
                    int t = -1;
                    if (last != null)
                    {   // carry over the match found at the smaller size
                        int x = i % w, y = i / w, px = Math.Min(lw - 1, x / 2), py = Math.Min(lh - 1, y / 2), q = last[py * lw + px];
                        if (q > 0) { int tx = (q - 1) % lw * 2 + (x & 1), ty = (q - 1) / lw * 2 + (y & 1); if (tx < w && ty < h && ok[ty * w + tx]) t = ty * w + tx; }
                    }
                    next[i] = (t >= 0 ? t : good[(int)(Rnd(i, seed) % (uint)good.Count)]) + 1;
                }
                if (cur == null) cur = Diffuse(src, m); else cur = Vote(src, m, next, todo, c);
                // Big holes at full size only need touching up: the matches are already right.
                int rounds = todo.Length > 400000 ? 0 : todo.Length > 90000 ? 1 : level == 0 ? 2 : 6;
                for (int k = 0; k < rounds && !c.Stop; k++) { Search(src, cur, next, todo, ok, good, seed + k * 31, c); cur = Vote(src, m, next, todo, c); }
                map = next; mw = w; mh = h;
            }
            return c.Stop ? null : cur;
        }

        static uint Rnd(int i, int seed) { uint h = (uint)i * 2654435761 + (uint)seed * 2246822519; h = (h ^ (h >> 15)) * 1274126177; return h ^ (h >> 13); }

        static float Deepest(byte[] m, int w, int h) { float best = 0; foreach (float d in Distance.To(m, w, h, false, Cancel.Never)) if (d < 1e9f && d > best) best = d; return best; }

        static void Shrink(Raster a, byte[] m, out Raster b, out byte[] n)
        {
            int w = a.W / 2, h = a.H / 2;
            b = new Raster(w, h); n = new byte[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    uint r = 0, g = 0, bl = 0, k = 0, al = 0;
                    for (int j = 0; j < 4; j++) { int i = (y * 2 + (j >> 1)) * a.W + x * 2 + (j & 1); if (m[i] >= 128) continue; uint p = a.P[i]; al += p >> 24; r += p >> 16 & 255; g += p >> 8 & 255; bl += p & 255; k++; }
                    if (k == 0) n[y * w + x] = 255; else b.P[y * w + x] = al / k << 24 | r / k << 16 | g / k << 8 | bl / k;
                }
        }

        /// <summary>Centres of pieces that lie fully outside the hole.</summary>
        static bool[] Usable(byte[] m, int w, int h)
        {
            bool[] ok = new bool[w * h];
            int[] sum = new int[(w + 1) * (h + 1)];
            for (int y = 0; y < h; y++) for (int x = 0, run = 0; x < w; x++) { run += m[y * w + x] >= 128 ? 1 : 0; sum[(y + 1) * (w + 1) + x + 1] = sum[y * (w + 1) + x + 1] + run; }
            for (int y = R; y < h - R; y++) for (int x = R; x < w - R; x++) ok[y * w + x] = sum[(y + R + 1) * (w + 1) + x + R + 1] - sum[(y - R) * (w + 1) + x + R + 1] - sum[(y + R + 1) * (w + 1) + x - R] + sum[(y - R) * (w + 1) + x - R] == 0;
            return ok;
        }

        /// <summary>Centres of pieces that touch the hole, in reading order.</summary>
        static int[] Affected(byte[] m, int w, int h)
        {
            bool[] on = new bool[w * h];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (m[y * w + x] >= 128) for (int yy = Math.Max(0, y - R); yy <= Math.Min(h - 1, y + R); yy++) for (int xx = Math.Max(0, x - R); xx <= Math.Min(w - 1, x + R); xx++) on[yy * w + xx] = true;
            List<int> l = new List<int>();
            for (int i = 0; i < on.Length; i++) if (on[i]) l.Add(i);
            return l.ToArray();
        }

        static int Cost(uint* a, uint* b, int w, int h, int i, int j, int stop)
        {
            int x = i % w, y = i / w, sum = 0;
            for (int dy = -R; dy <= R; dy++)
            {
                if ((uint)(y + dy) >= (uint)h) continue;
                uint* p = a + i + dy * w, q = b + j + dy * w;
                int l = Math.Max(-R, -x), r = Math.Min(R, w - 1 - x);
                for (int dx = l; dx <= r; dx++)
                {
                    uint u = p[dx], v = q[dx];
                    int d0 = (int)(u & 255) - (int)(v & 255), d1 = (int)(u >> 8 & 255) - (int)(v >> 8 & 255), d2 = (int)(u >> 16 & 255) - (int)(v >> 16 & 255);
                    sum += d0 * d0 + d1 * d1 + d2 * d2;
                }
                if (sum >= stop) return sum;
            }
            return sum;
        }

        static void Search(Raster src, Raster cur, int[] map, int[] todo, bool[] ok, List<int> good, int seed, Cancel c)
        {
            int w = src.W, h = src.H;
            for (int pass = 0; pass < 2 && !c.Stop; pass++)
            {
                bool back = pass == 1;
                Par.Rows(todo.Length, Math.Max(256, todo.Length / (Environment.ProcessorCount * 2) + 1), c, delegate(int from, int to)
                {
                    fixed (uint* sp = src.P) fixed (uint* cp = cur.P)
                        for (int n = 0; n < to - from; n++)
                        {
                            int i = todo[back ? to - 1 - n : from + n], best = map[i] - 1, cost = Cost(cp, sp, w, h, i, best, int.MaxValue), step = back ? 1 : -1, x = i % w;
                            // A neighbour's match, shifted by one, is usually a good guess.
                            for (int k = 0; k < 2; k++)
                            {
                                int nb = k == 0 ? i + step : i + step * w;
                                if (nb < 0 || nb >= map.Length || (k == 0 && (x + step < 0 || x + step >= w)) || map[nb] == 0) continue;
                                int t = map[nb] - 1 - (k == 0 ? step : step * w);
                                if (t < 0 || t >= ok.Length || !ok[t]) continue;
                                int e = Cost(cp, sp, w, h, i, t, cost);
                                if (e < cost) { cost = e; best = t; }
                            }
                            // And so are random tries, ever closer to the best match so far.
                            int bx = best % w, by = best / w;
                            for (int reach = Math.Max(w, h), k = 0; reach > 1; reach /= 2, k++)
                            {
                                uint r = Rnd(i, seed + k * 101 + pass * 7);
                                int tx = bx + (int)(r % (uint)(2 * reach + 1)) - reach, ty = by + (int)((r >> 12) * 7 % (uint)(2 * reach + 1)) - reach;
                                if (tx < 0 || ty < 0 || tx >= w || ty >= h || !ok[ty * w + tx]) continue;
                                int e = Cost(cp, sp, w, h, i, ty * w + tx, cost);
                                if (e < cost) { cost = e; best = ty * w + tx; bx = tx; by = ty; }
                            }
                            map[i] = best + 1;
                        }
                });
            }
        }

        /// <summary>Each missing pixel becomes the average of what all overlapping pieces say it should be.</summary>
        static Raster Vote(Raster src, byte[] m, int[] map, int[] todo, Cancel c)
        {
            int w = src.W, h = src.H;
            Raster o = new Raster(w, h, (uint[])src.P.Clone());
            Par.Rows(h, c, delegate(int from, int to)
            {
                for (int y = from; y < to; y++)
                    for (int x = 0; x < w; x++)
                    {
                        if (m[y * w + x] < 128) continue;
                        int r = 0, g = 0, b = 0, a = 0, n = 0;
                        for (int dy = -R; dy <= R; dy++)
                            for (int dx = -R; dx <= R; dx++)
                            {
                                int px = x + dx, py = y + dy;
                                if ((uint)px >= (uint)w || (uint)py >= (uint)h) continue;
                                int t = map[py * w + px];
                                if (t == 0) continue;
                                int k = (R + 1 - Math.Abs(dx)) * (R + 1 - Math.Abs(dy));
                                k *= k;
                                uint p = src.P[t - 1 - dy * w - dx];
                                a += (int)(p >> 24) * k; r += (int)(p >> 16 & 255) * k; g += (int)(p >> 8 & 255) * k; b += (int)(p & 255) * k; n += k;
                            }
                        if (n > 0) o.P[y * w + x] = (uint)((a + n / 2) / n) << 24 | (uint)((r + n / 2) / n) << 16 | (uint)((g + n / 2) / n) << 8 | (uint)((b + n / 2) / n);
                    }
            });
            return o;
        }

        /// <summary>Fills the hole by spreading the surrounding colours smoothly inwards.</summary>
        public static Raster Diffuse(Raster s, byte[] m)
        {
            float[][] v = new float[4][];
            for (int k = 0; k < 4; k++) { v[k] = new float[s.P.Length]; for (int i = 0; i < s.P.Length; i++) v[k][i] = s.P[i] >> (k * 8) & 255; }
            for (int k = 0; k < 4; k++) Spread(v[k], m, s.W, s.H);
            Raster o = new Raster(s.W, s.H, (uint[])s.P.Clone());
            for (int i = 0; i < o.P.Length; i++) if (m[i] >= 128) o.P[i] = (uint)Compositor.Clamp((int)(v[3][i] + 0.5f)) << 24 | (uint)Compositor.Clamp((int)(v[2][i] + 0.5f)) << 16 | (uint)Compositor.Clamp((int)(v[1][i] + 0.5f)) << 8 | (uint)Compositor.Clamp((int)(v[0][i] + 0.5f));
            return o;
        }

        /// <summary>Replaces unknown values by a smooth surface that meets the known ones: coarse first, then finer.</summary>
        static void Spread(float[] v, byte[] m, int w, int h)
        {
            bool any = false;
            for (int i = 0; i < m.Length && !any; i++) any = m[i] >= 128;
            if (!any) return;
            if (w > 2 && h > 2)
            {
                int cw = (w + 1) / 2, ch = (h + 1) / 2;
                float[] cv = new float[cw * ch]; byte[] cm = new byte[cw * ch];
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        float sum = 0; int n = 0;
                        for (int yy = y * 2; yy < Math.Min(h, y * 2 + 2); yy++) for (int xx = x * 2; xx < Math.Min(w, x * 2 + 2); xx++) if (m[yy * w + xx] < 128) { sum += v[yy * w + xx]; n++; }
                        if (n > 0) cv[y * cw + x] = sum / n; else cm[y * cw + x] = 255;
                    }
                Spread(cv, cm, cw, ch);
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (m[y * w + x] >= 128) v[y * w + x] = cv[y / 2 * cw + x / 2];
            }
            else
            {
                float sum = 0; int n = 0;
                for (int i = 0; i < v.Length; i++) if (m[i] < 128) { sum += v[i]; n++; }
                for (int i = 0; i < v.Length; i++) if (m[i] >= 128) v[i] = n > 0 ? sum / n : 0;
            }
            List<int> todo = new List<int>();
            for (int i = 0; i < m.Length; i++) if (m[i] >= 128) todo.Add(i);
            for (int k = 0; k < 24; k++)
                for (int half = 0; half < 2; half++)
                    foreach (int i in todo)
                    {
                        int x = i % w, y = i / w;
                        if (((x + y) & 1) != half) continue;
                        float sum = 0; int n = 0;
                        if (x > 0) { sum += v[i - 1]; n++; } if (x < w - 1) { sum += v[i + 1]; n++; } if (y > 0) { sum += v[i - w]; n++; } if (y < h - 1) { sum += v[i + w]; n++; }
                        if (n > 0) v[i] += (sum / n - v[i]) * 1.5f;
                    }
        }

        /// <summary>Keeps the texture of patched, but shifts its colour so it meets orig at the edge of the hole.</summary>
        public static Raster Heal(Raster orig, Raster patched, byte[] hole)
        {
            int w = orig.W, h = orig.H;
            Raster o = new Raster(w, h, (uint[])orig.P.Clone());
            float[][] d = new float[3][];
            for (int k = 0; k < 3; k++)
            {
                d[k] = new float[w * h];
                for (int i = 0; i < d[k].Length; i++) d[k][i] = (int)(orig.P[i] >> (k * 8) & 255) - (int)(patched.P[i] >> (k * 8) & 255);
            }
            for (int k = 0; k < 3; k++) Spread(d[k], hole, w, h);
            for (int i = 0; i < o.P.Length; i++)
            {
                if (hole[i] < 128) continue;
                uint p = patched.P[i];
                o.P[i] = (orig.P[i] & 0xFF000000) | (uint)Compositor.Clamp((int)((p >> 16 & 255) + d[2][i] + 0.5f)) << 16 | (uint)Compositor.Clamp((int)((p >> 8 & 255) + d[1][i] + 0.5f)) << 8 | (uint)Compositor.Clamp((int)((p & 255) + d[0][i] + 0.5f));
            }
            return o;
        }
    }
}
