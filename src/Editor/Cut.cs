using System;
using System.Collections.Generic;

namespace SwiftPhoto.Editing
{
    /// <summary>
    /// Separates a subject from its background ("GrabCut", Rother, Kolmogorov and Blake, 2004): learns
    /// what colours each side is made of, then finds the cheapest outline, which runs along real edges.
    /// </summary>
    internal static class Cut
    {
        /// <summary>A handful of colour clouds that together describe one side.</summary>
        sealed class Colors
        {
            const int K = 5;
            readonly double[] weight = new double[K], norm = new double[K];
            readonly double[,] mean = new double[K, 3];
            readonly double[][] inv = new double[K][];

            public int Nearest(double r, double g, double b) { int best = 0; double low = double.MaxValue; for (int k = 0; k < K; k++) { double d = Cloud(k, r, g, b); if (d < low) { low = d; best = k; } } return best; }

            /// <summary>Minus the logarithm of how well the colour fits cloud k.</summary>
            double Cloud(int k, double r, double g, double b)
            {
                if (weight[k] <= 0) return 1e6;
                double x = r - mean[k, 0], y = g - mean[k, 1], z = b - mean[k, 2]; double[] i = inv[k];
                return norm[k] + 0.5 * (x * (i[0] * x + i[1] * y + i[2] * z) + y * (i[1] * x + i[3] * y + i[4] * z) + z * (i[2] * x + i[4] * y + i[5] * z));
            }

            public double Cost(double r, double g, double b) { double s = 0; for (int k = 0; k < K; k++) s += Math.Exp(-Cloud(k, r, g, b)); return s < 1e-30 ? 69 : -Math.Log(s); }

            /// <summary>First guess: split the colours again and again where they vary most.</summary>
            public static int[] Split(List<double[]> c)
            {
                int[] id = new int[c.Count];
                for (int n = 1; n < K; n++)
                {
                    double worst = -1, at = 0; int which = 0, axis = 0;
                    for (int k = 0; k < n; k++)
                        for (int a = 0; a < 3; a++)
                        {
                            double s = 0, q = 0; int m = 0;
                            for (int i = 0; i < id.Length; i++) if (id[i] == k) { s += c[i][a]; q += c[i][a] * c[i][a]; m++; }
                            if (m < 2) continue;
                            double v = q - s * s / m;
                            if (v > worst) { worst = v; which = k; axis = a; at = s / m; }
                        }
                    for (int i = 0; i < id.Length; i++) if (id[i] == which && c[i][axis] > at) id[i] = n;
                }
                return id;
            }

            public void Learn(List<double[]> c, int[] id)
            {
                double[] n = new double[K]; double[,] s = new double[K, 3]; double[,] q = new double[K, 6];
                for (int i = 0; i < id.Length; i++) { int k = id[i]; double[] v = c[i]; n[k]++; for (int a = 0; a < 3; a++) s[k, a] += v[a]; q[k, 0] += v[0] * v[0]; q[k, 1] += v[0] * v[1]; q[k, 2] += v[0] * v[2]; q[k, 3] += v[1] * v[1]; q[k, 4] += v[1] * v[2]; q[k, 5] += v[2] * v[2]; }
                for (int k = 0; k < K; k++)
                {
                    weight[k] = n[k] / Math.Max(1, id.Length);
                    if (n[k] < 1) { weight[k] = 0; continue; }
                    double x = mean[k, 0] = s[k, 0] / n[k], y = mean[k, 1] = s[k, 1] / n[k], z = mean[k, 2] = s[k, 2] / n[k];
                    const double Floor = 12;        // never trust a colour to be exact
                    double a = q[k, 0] / n[k] - x * x + Floor, b = q[k, 1] / n[k] - x * y, d = q[k, 2] / n[k] - x * z, e = q[k, 3] / n[k] - y * y + Floor, f = q[k, 4] / n[k] - y * z, g = q[k, 5] / n[k] - z * z + Floor;
                    double det = Math.Max(1e-9, a * (e * g - f * f) - b * (b * g - f * d) + d * (b * f - e * d));
                    inv[k] = new double[] { (e * g - f * f) / det, (d * f - b * g) / det, (b * f - d * e) / det, (a * g - d * d) / det, (b * d - a * f) / det, (a * e - b * b) / det };
                    norm[k] = -Math.Log(weight[k]) + 0.5 * Math.Log(det) + 2.7568;
                }
            }
        }

        static readonly int[] DX = { 1, 0, 1, -1, -1, 0, -1, 1 }, DY = { 0, 1, 1, 1, 0, -1, -1, -1 };      // direction d + 4 points back

        /// <param name="maybe">0 = certainly background</param>
        /// <returns>255 where the subject is, or null if stopped</returns>
        public static byte[] Find(Raster s, byte[] maybe, Cancel c)
        {
            int w = s.W, h = s.H, n = w * h;
            double[][] v = new double[n][];
            for (int i = 0; i < n; i++) { uint p = s.P[i]; v[i] = new double[] { p >> 16 & 255, p >> 8 & 255, p & 255 }; }
            byte[] on = new byte[n];
            for (int i = 0; i < n; i++) on[i] = maybe[i] >= 128 ? (byte)255 : (byte)0;

            // Cutting between two alike neighbours is expensive, cutting along an edge is cheap.
            double sum = 0; long pairs = 0;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) for (int d = 0; d < 4; d++) { int q = Next(x, y, d, w, h); if (q >= 0) { sum += Apart(v[y * w + x], v[q]); pairs++; } }
            double beta = sum <= 0 ? 0 : 1 / (2 * sum / pairs);
            float[] link = new float[n * 8];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) for (int d = 0; d < 4; d++) { int i = y * w + x, q = Next(x, y, d, w, h); if (q >= 0) link[i * 8 + d] = link[q * 8 + d + 4] = (float)(50 * Math.Exp(-beta * Apart(v[i], v[q])) / (DX[d] != 0 && DY[d] != 0 ? 1.4142 : 1)); }

            Colors fg = new Colors(), bg = new Colors();
            Start(v, maybe, on, bg);
            for (int round = 0; round < 5; round++)
            {
                if (c.Stop) return null;
                List<double[]> a = new List<double[]>(), b = new List<double[]>();
                for (int i = 0; i < n; i++) (on[i] != 0 ? a : b).Add(v[i]);
                if (a.Count < 12 || b.Count < 12) break;
                int[] ia = round == 0 ? Colors.Split(a) : Sort(fg, a), ib = round == 0 ? Colors.Split(b) : Sort(bg, b);
                fg.Learn(a, ia); bg.Learn(b, ib);
                float[] pull = new float[n];
                Par.Rows(h, c, delegate(int from, int to) { for (int i = from * w; i < to * w; i++) pull[i] = maybe[i] < 128 ? -1e9f : (float)(bg.Cost(v[i][0], v[i][1], v[i][2]) - fg.Cost(v[i][0], v[i][1], v[i][2])); });
                byte[] r = new Flow(w, h, (float[])link.Clone(), pull).Solve(c);
                if (r == null) return null;
                int changed = 0;
                for (int i = 0; i < n; i++) if (r[i] != on[i]) changed++;
                on = r;
                if (changed < n / 2000) break;
            }
            return on;
        }

        /// <summary>Begins with the parts that look least like the surroundings, rather than with everything inside the outline.</summary>
        static void Start(double[][] v, byte[] maybe, byte[] on, Colors bg)
        {
            List<double[]> outside = new List<double[]>();
            for (int i = 0; i < v.Length; i++) if (maybe[i] < 128) outside.Add(v[i]);
            if (outside.Count < 200) return;
            bg.Learn(outside, Colors.Split(outside));
            double[] cost = new double[v.Length]; double low = double.MaxValue, high = double.MinValue;
            for (int i = 0; i < v.Length; i++) if (maybe[i] >= 128) { cost[i] = Math.Min(40, bg.Cost(v[i][0], v[i][1], v[i][2])); low = Math.Min(low, cost[i]); high = Math.Max(high, cost[i]); }
            if (high - low < 0.5) return;
            // The split that separates the two groups best (Otsu).
            int[] hist = new int[256]; int n = 0; double all = 0;
            for (int i = 0; i < v.Length; i++) if (maybe[i] >= 128) { int b = (int)((cost[i] - low) / (high - low) * 255); hist[b]++; n++; all += b; }
            double best = -1, sumB = 0; int nb = 0, cut = 0;
            for (int t = 0; t < 255; t++) { nb += hist[t]; sumB += t * (double)hist[t]; if (nb == 0 || nb == n) continue; double d = sumB / nb - (all - sumB) / (n - nb), q = nb * (double)(n - nb) * d * d; if (q > best) { best = q; cut = t; } }
            int kept = 0;
            for (int t = cut + 1; t < 256; t++) kept += hist[t];
            if (kept < n / 25) return;
            for (int i = 0; i < v.Length; i++) if (maybe[i] >= 128 && (int)((cost[i] - low) / (high - low) * 255) <= cut) on[i] = 0;
        }

        static int[] Sort(Colors m, List<double[]> c) { int[] id = new int[c.Count]; Par.Rows(id.Length, 4096, Cancel.Never, delegate(int from, int to) { for (int i = from; i < to; i++) id[i] = m.Nearest(c[i][0], c[i][1], c[i][2]); }); return id; }
        static double Apart(double[] a, double[] b) { double x = a[0] - b[0], y = a[1] - b[1], z = a[2] - b[2]; return x * x + y * y + z * z; }
        static int Next(int x, int y, int d, int w, int h) { x += DX[d]; y += DY[d]; return x < 0 || y < 0 || x >= w || y >= h ? -1 : y * w + x; }

        /// <summary>Cheapest cut through a grid (Boykov and Kolmogorov's two growing trees).</summary>
        sealed class Flow
        {
            const sbyte None = -1, Root = 8, Orphan = 9;
            readonly int w, h, n; readonly float[] cap, end;
            readonly sbyte[] up; readonly byte[] tree; readonly int[] stamp, dist; readonly bool[] queued;
            readonly Queue<int> active = new Queue<int>(); readonly Queue<int> orphans = new Queue<int>();
            readonly int[] step = new int[8]; int time;

            public Flow(int w, int h, float[] link, float[] pull)
            {
                this.w = w; this.h = h; n = w * h; cap = link; end = pull;
                up = new sbyte[n]; tree = new byte[n]; stamp = new int[n]; dist = new int[n]; queued = new bool[n];
                for (int d = 0; d < 8; d++) step[d] = DY[d] * w + DX[d];
                for (int i = 0; i < n; i++) { up[i] = None; if (end[i] != 0) { tree[i] = end[i] > 0 ? (byte)1 : (byte)2; up[i] = Root; dist[i] = 1; Wake(i); } }
            }

            void Wake(int i) { if (!queued[i]) { queued[i] = true; active.Enqueue(i); } }
            static int Back(int d) { return d < 4 ? d + 4 : d - 4; }

            public byte[] Solve(Cancel c)
            {
                int turns = 0;
                while (active.Count > 0)
                {
                    if ((++turns & 1023) == 0 && c.Stop) return null;
                    int p = active.Peek();
                    if (tree[p] == 0) { active.Dequeue(); queued[p] = false; continue; }
                    int from = -1, dir = 0;
                    // Unlinked directions have no capacity either way, so the grid's border needs no checks beyond range.
                    for (int d = 0; d < 8; d++)
                    {
                        int q = p + step[d];
                        if (q < 0 || q >= n) continue;
                        float room = tree[p] == 1 ? cap[p * 8 + d] : cap[q * 8 + Back(d)];
                        if (room <= 0) continue;
                        if (tree[q] == 0) { tree[q] = tree[p]; up[q] = (sbyte)Back(d); stamp[q] = stamp[p]; dist[q] = dist[p] + 1; Wake(q); }
                        else if (tree[q] != tree[p]) { if (tree[p] == 1) { from = p; dir = d; } else { from = q; dir = Back(d); } break; }
                        else if (stamp[q] <= stamp[p] && dist[q] > dist[p] + 1) { up[q] = (sbyte)Back(d); stamp[q] = stamp[p]; dist[q] = dist[p] + 1; }
                    }
                    if (from < 0) { active.Dequeue(); queued[p] = false; continue; }
                    time++;
                    Push(from, dir);
                    while (orphans.Count > 0) Adopt(orphans.Dequeue());
                }
                byte[] o = new byte[n];
                for (int i = 0; i < n; i++) o[i] = tree[i] == 1 ? (byte)255 : (byte)0;
                return o;
            }

            void Push(int from, int dir)
            {
                int to = from + step[dir], i; float f = cap[from * 8 + dir];
                for (i = from; up[i] != Root; i += step[up[i]]) f = Math.Min(f, cap[(i + step[up[i]]) * 8 + Back(up[i])]);
                f = Math.Min(f, end[i]);
                for (i = to; up[i] != Root; i += step[up[i]]) f = Math.Min(f, cap[i * 8 + up[i]]);
                f = Math.Min(f, -end[i]);
                cap[from * 8 + dir] -= f; cap[to * 8 + Back(dir)] += f;
                for (i = from; up[i] != Root; )
                {
                    int d = up[i], q = i + step[d];
                    cap[i * 8 + d] += f; cap[q * 8 + Back(d)] -= f;
                    if (cap[q * 8 + Back(d)] <= 1e-6f) { cap[q * 8 + Back(d)] = 0; up[i] = Orphan; orphans.Enqueue(i); }
                    i = q;
                }
                end[i] -= f; if (end[i] <= 1e-6f) { end[i] = 0; up[i] = Orphan; orphans.Enqueue(i); }
                for (i = to; up[i] != Root; )
                {
                    int d = up[i], q = i + step[d];
                    cap[q * 8 + Back(d)] += f; cap[i * 8 + d] -= f;
                    if (cap[i * 8 + d] <= 1e-6f) { cap[i * 8 + d] = 0; up[i] = Orphan; orphans.Enqueue(i); }
                    i = q;
                }
                end[i] += f; if (end[i] >= -1e-6f) { end[i] = 0; up[i] = Orphan; orphans.Enqueue(i); }
            }

            void Adopt(int p)
            {
                int best = None, low = int.MaxValue; byte t = tree[p];
                for (int d = 0; d < 8; d++)
                {
                    int q = p + step[d];
                    if (q < 0 || q >= n || tree[q] != t || (t == 1 ? cap[q * 8 + Back(d)] : cap[p * 8 + d]) <= 0) continue;
                    // Is q still connected to its root?
                    int len = 0, i = q; bool ok = false;
                    while (true)
                    {
                        if (stamp[i] == time && up[i] >= 0 && up[i] <= Root) { len += dist[i]; ok = true; break; }
                        int a = up[i]; len++;
                        if (a == Root) { stamp[i] = time; dist[i] = 1; ok = true; break; }
                        if (a == Orphan || a == None) break;
                        i += step[a];
                    }
                    if (!ok) continue;
                    if (len < low) { low = len; best = d; }
                    for (i = q; stamp[i] != time; i += step[up[i]]) { stamp[i] = time; dist[i] = len--; }
                }
                if (best != None) { up[p] = (sbyte)best; stamp[p] = time; dist[p] = low + 1; return; }
                for (int d = 0; d < 8; d++)
                {
                    int q = p + step[d];
                    if (q < 0 || q >= n || tree[q] != t) continue;
                    if ((t == 1 ? cap[q * 8 + Back(d)] : cap[p * 8 + d]) > 0) Wake(q);
                    if (up[q] >= 0 && up[q] < Root && q + step[up[q]] == p) { up[q] = Orphan; orphans.Enqueue(q); }
                }
                tree[p] = 0; up[p] = None;
            }
        }
    }
}
