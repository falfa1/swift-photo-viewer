using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

namespace SwiftPhoto.Editing
{
    /// <summary>Tests for the editor. Usage: EditorTests.exe SwiftPhoto.exe work-folder part [seconds] — parts: engine, ops, files, window, mash, speed, shots</summary>
    internal static unsafe class EditorTests
    {
        static int passed, failed, heard;
        static string work, exe;
        static Random rnd = new Random(7);

        static void Check(string name, bool ok) { Check(name, ok, ""); }
        static void Check(string name, bool ok, string more) { if (ok) passed++; else { failed++; Console.WriteLine("  FAILED  " + name + "  " + more); } }
        static void NoThrow(string name, Action a) { try { a(); passed++; } catch (Exception e) { failed++; Console.WriteLine("  FAILED  " + name + "  " + e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace.Split('\n')[0]); } }

        [STAThread]
        static int Main(string[] a)
        {
            Log.Quiet = true; Dialogs.Testing = true;
            // Problems the program recovers from by itself still count as failures here.
            Log.Heard = delegate(string s) { if (s.StartsWith("Paint ") || s.StartsWith("Canvas") || s.StartsWith("Key") || s.StartsWith("Editor:") || s.StartsWith("Recovered")) { lock (work ?? "") { failed++; if (++heard < 6) Console.WriteLine("  FAILED  logged: " + s.Substring(0, Math.Min(900, s.Length))); } } };
            exe = Path.GetFullPath(a[0]); work = Path.GetFullPath(a[1]); Files.HelperExe = exe;
            Directory.CreateDirectory(work);
            Recovery.Folder = Path.Combine(work, "recovery-" + a[2]);
            int seconds; if (a.Length < 4 || !int.TryParse(a[3], out seconds)) seconds = 30;
            WindowsFormsSynchronizationContext.AutoInstall = false;
            SynchronizationContext.SetSynchronizationContext(new NoPumpContext());
            Stopwatch w = Stopwatch.StartNew();
            switch (a[2])
            {
                case "engine": Engine(); break;
                case "ops": Operations(); break;
                case "files": FileTests(); break;
                case "window": Window(); break;
                case "mash": Mash(seconds); break;
                case "speed": Speed(); break;
                case "shots": Shots(a[3]); break;
                case "sheet": Sheet(a[3]); break;
                case "subject": for (int i = 3; i < a.Length; i++) Subject(a[i], i - 3); break;
            }
            Console.WriteLine(a[2] + " (" + (IntPtr.Size * 8) + "-bit): " + passed + " passed, " + failed + " failed, " + w.Elapsed.TotalSeconds.ToString("0.0") + " s");
            return failed == 0 ? 0 : 1;
        }

        // ---- pictures to work on ------------------------------------------------------------------------------------

        static Raster Noise(int w, int h, bool clear) { Raster r = new Raster(w, h); for (int i = 0; i < r.P.Length; i++) { uint v = (uint)rnd.Next(1 << 24); r.P[i] = clear ? (uint)rnd.Next(256) << 24 | v : 0xFF000000 | v; } return r; }
        static Raster Scene(int w, int h)
        {
            Raster r = new Raster(w, h);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int g = (int)(40 + 150.0 * x / w), b = (int)(60 + 150.0 * y / h), t = ((x / 9 + y / 9) & 1) * 12; r.P[y * w + x] = 0xFF000000 | (uint)(120 + t) << 16 | (uint)(g + t) << 8 | (uint)b; }
            return r;
        }
        static DocState One(Raster r) { DocState s = new DocState { W = r.W, H = r.H }; s.Layers = new Layer[] { Layer.FromRaster("Background", s.Area, r) }; return s; }

        /// <summary>Several layers with everything that can go on them.</summary>
        static DocState Rich(int w, int h)
        {
            DocState s = One(Scene(w, h));
            Layer a = Layer.FromRaster("Noise", new Rectangle(w / 5, -h / 7, w, h), Noise(w, h, true)); a.Mode = Blend.Overlay; a.Opacity = 70;
            s = s.InsertAbove(a);
            s = Ops.MaskFromSelection(s.WithSel(MaskMap.Rect(new Rectangle(w / 3, h / 4, Math.Max(1, w / 2), Math.Max(1, h / 2)))), false);
            s = s.InsertAbove(new Layer { Name = "Levels", Adjust = new Adjust(Adjusts.Find("huesat"), new Values(Adjusts.Find("huesat").Params).Set("h", 40).Set("s", 20)) });
            Layer t = Vector.TextLayer(new TextSpec { Text = "Ab\nc", Size = Math.Max(6, h / 4), Color = 0xFFFF2020, X = w / 8, Y = h / 8 }, null);
            s = s.InsertAbove(t);
            Layer c = Layer.FromRaster("Clipped", s.Area, Noise(w, h, false)); c.Clip = true; c.Mode = Blend.Multiply;
            s = s.InsertAbove(c);
            s.Active = 1;
            return s;
        }

        static ulong Hash(DocState s)
        {
            ulong h = 1469598103934665603;
            Action<ulong> add = delegate(ulong v) { h = (h ^ v) * 1099511628211; };
            add((ulong)s.W); add((ulong)s.H);
            foreach (Layer l in s.Layers)
            {
                add((ulong)(long)l.X); add((ulong)(long)l.Y); add((ulong)l.Opacity); add((ulong)l.Mode); add(l.Visible ? 1u : 0);
                List<long> k = new List<long>(l.Px.Tiles.ToKeys()); k.Sort();
                foreach (long q in k) { add((ulong)q); foreach (uint p in l.Px.Get(Tile.X(q), Tile.Y(q))) add(p); }
                if (l.Mask == null) continue;
                k = new List<long>(l.Mask.Tiles.ToKeys()); k.Sort();
                foreach (long q in k) { add((ulong)q); foreach (byte p in l.Mask.Get(Tile.X(q), Tile.Y(q))) add(p); }
            }
            return h;
        }
        static IEnumerable<long> ToKeys<T>(this IEnumerable<KeyValuePair<long, T>> d) { foreach (KeyValuePair<long, T> k in d) yield return k.Key; }

        static double Diff(Raster a, Raster b) { if (a.W != b.W || a.H != b.H) return 999; double m = 0; for (int i = 0; i < a.P.Length; i++) { uint p = Compositor.Multiply(a.P[i]), q = Compositor.Multiply(b.P[i]); for (int s = 0; s < 32; s += 8) m += Math.Abs((int)(p >> s & 255) - (int)(q >> s & 255)); } return m / a.P.Length / 4; }
        static int Most(Raster a, Raster b) { if (a.W != b.W || a.H != b.H) return 999; int m = 0; for (int i = 0; i < a.P.Length; i++) { uint p = Compositor.Multiply(a.P[i]), q = Compositor.Multiply(b.P[i]); for (int s = 0; s < 32; s += 8) m = Math.Max(m, Math.Abs((int)(p >> s & 255) - (int)(q >> s & 255))); } return m; }
        static Raster Flat(DocState s) { return Compositor.Flatten(s, s.Area); }

        // ---- blending and compositing, compared with the textbook formulas -----------------------------------------------------

        static double Ref(Blend m, double b, double s)
        {
            switch (m)
            {
                case Blend.Normal: return s;
                case Blend.Darken: return Math.Min(b, s);
                case Blend.Multiply: return b * s;
                case Blend.ColorBurn: return b >= 1 ? 1 : s <= 0 ? 0 : 1 - Math.Min(1, (1 - b) / s);
                case Blend.LinearBurn: return Math.Max(0, b + s - 1);
                case Blend.Lighten: return Math.Max(b, s);
                case Blend.Screen: return b + s - b * s;
                case Blend.ColorDodge: return b <= 0 ? 0 : s >= 1 ? 1 : Math.Min(1, b / (1 - s));
                case Blend.LinearDodge: return Math.Min(1, b + s);
                case Blend.Overlay: return b <= 0.5 ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s);
                case Blend.HardLight: return s <= 0.5 ? 2 * b * s : 1 - 2 * (1 - b) * (1 - s);
                case Blend.LinearLight: return Math.Max(0, Math.Min(1, b + 2 * s - 1));
                case Blend.PinLight: return s < 0.5 ? Math.Min(b, 2 * s) : Math.Max(b, 2 * s - 1);
                case Blend.Difference: return Math.Abs(b - s);
                case Blend.Exclusion: return b + s - 2 * b * s;
                case Blend.Subtract: return Math.Max(0, b - s);
                case Blend.Divide: return s <= 0 ? (b <= 0 ? 0 : 1) : Math.Min(1, b / s);
            }
            return -1;
        }

        static void Engine()
        {
            foreach (Blend m in Enum.GetValues(typeof(Blend)))
            {
                int worst = 0;
                const int N = 20000;
                uint[] acc = new uint[N], src = new uint[N], under = new uint[N];
                for (int i = 0; i < N; i++) { under[i] = (uint)rnd.Next(256) << 24 | (uint)rnd.Next(1 << 24); if (i % 3 == 0) under[i] |= 0xFF000000; src[i] = (uint)rnd.Next(256) << 24 | (uint)rnd.Next(1 << 24); if (i % 5 == 0) src[i] |= 0xFF000000; acc[i] = Compositor.Multiply(under[i]); }
                uint[] before = (uint[])acc.Clone();
                fixed (uint* a = acc) fixed (uint* s = src) Compositor.Span(a, s, null, N, 80, m, false);
                if (Ref(m, 0.5, 0.5) >= 0)
                    for (int i = 0; i < N; i++)
                    {
                        double ab = (before[i] >> 24) / 255.0, sa = (src[i] >> 24) / 255.0 * 0.8, ao = ab + sa - ab * sa;
                        if (ab < 0.1) continue;       // colours of nearly invisible pixels are only known roughly
                        worst = Math.Max(worst, (int)Math.Abs((acc[i] >> 24) - ao * 255));
                        for (int k = 0; k < 24; k += 8)
                        {
                            double pb = (before[i] >> k & 255) / 255.0, cb = Math.Min(1, pb / ab), cs = (src[i] >> k & 255) / 255.0, want = (1 - sa) * pb + sa * (1 - ab) * cs + sa * ab * Ref(m, cb, cs), got = (acc[i] >> k & 255) / 255.0;
                            bool steep = m == Blend.ColorBurn || m == Blend.ColorDodge || m == Blend.Divide;
                            if (!(steep && ab < 1))      // these divide, which magnifies the rounding of see-through colours
                                worst = Math.Max(worst, (int)(Math.Abs(want - got) * 255));
                        }
                    }
                Check("Blend " + m, worst <= 3, "off by " + worst);
                bool legal = true;
                for (int i = 0; i < N; i++) { uint al = acc[i] >> 24; legal &= (acc[i] & 255) <= al && (acc[i] >> 8 & 255) <= al && (acc[i] >> 16 & 255) <= al; }
                Check("Blend " + m + " stays within range", legal);
            }
            Check("Blend names", Compositor.BlendNames.Length == Enum.GetValues(typeof(Blend)).Length);

            // The picture on screen must match a fresh calculation after any change.
            using (Surface sf = new Surface())
            {
                DocState s = Rich(700, 420);
                for (int i = 0; i < 14; i++)
                {
                    if (i == 3) s = Ops.Fill(s.WithSel(MaskMap.Rect(new Rectangle(40, 50, 300, 120))), 0xFF00FF00, 50, Blend.Normal, Cancel.Never);
                    if (i == 5) { Layer l = s.Layers[2].Clone(); l.Visible = false; s = s.WithLayer(2, l); }
                    if (i == 7) { Layer l = s.Layers[3].Clone(); l.X += 90; l.Y -= 33; s = s.WithLayer(3, l); }
                    if (i == 9) s = s.Remove(1);
                    if (i == 11) s = Geometry.Crop(s, new Rectangle(33, 21, 500, 300), true);
                    sf.Show(s);
                    if (i % 2 == 1 && i < 10) sf.Update(s, new Rectangle(100, 100, 200, 150));
                    sf.Update(s, s.Area);
                    Raster want = Flat(s); int w, h; uint* p = sf.GetPixels(0, out w, out h);
                    bool same = w == s.W && h == s.H;
                    for (int y = 0; same && y < h; y++) for (int x = 0; x < w; x++) { uint q = Compositor.Multiply(want.P[y * w + x]), g = p[y * w + x]; for (int k = 0; k < 32; k += 8) if (Math.Abs((int)(q >> k & 255) - (int)(g >> k & 255)) > 1) { same = false; break; } }
                    Check("Screen matches the picture, step " + i, same);
                    for (int lv = 1; lv < sf.Levels; lv++) { uint* d = sf.GetPixels(lv, out w, out h); uint z = 0; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) z |= d[y * w + x]; Check("Smaller copy " + lv, z >> 24 != 0); }
                }
            }

            // History keeps memory in check and always allows going back.
            History hi = new History { MaxBytes = 30 << 20 };
            DocState d0 = One(Noise(1000, 700, false)); hi.Reset("Open", d0);
            for (int i = 0; i < 40; i++) { d0 = Ops.Fill(d0, (uint)(i * 9999), 30, Blend.Normal, Cancel.Never); hi.Push("Fill", d0); }
            Check("History is limited", hi.Steps.Count >= 2 && hi.Steps.Count <= 12, hi.Steps.Count + " steps"); Check("History ends at the newest", hi.Steps[hi.At].State == d0);

            // Adjustments
            foreach (AdjustDef a in Adjusts.All)
                foreach (int how in new int[] { 0, 1, 2, 3 })
                {
                    Values v = Settings(a.Params, how);
                    NoThrow("Adjust " + a.Id + " " + how, delegate
                    {
                        Raster r = Noise(257, 3, true); uint[] was = (uint[])r.P.Clone(); PixelFn fn = new Adjust(a, v).Fn;
                        fixed (uint* p = r.P) fn(p, r.P.Length);
                        for (int i = 0; i < was.Length; i++) if (was[i] >> 24 != r.P[i] >> 24) throw new Exception("changed transparency");
                        Values again = Values.Load(v.Save()); foreach (Param q in a.Params) if (q.Type != PType.Curve && q.Type != PType.Note && Math.Abs(again[q.Key] - v[q.Key]) > 1e-9) throw new Exception("settings changed when saved: " + q.Key);
                    });
                }
            foreach (string id in new string[] { "brightness", "levels", "curves", "exposure", "vibrance", "huesat", "balance", "temperature", "selective" })
            {
                Raster r = Noise(400, 50, false); uint[] was = (uint[])r.P.Clone(); AdjustDef a = Adjusts.Find(id);
                fixed (uint* p = r.P) new Adjust(a, new Values(a.Params)).Fn(p, r.P.Length);
                int most = Most(r, new Raster(400, 50, was)); Check("Neutral settings change nothing: " + id, most <= 1, "off by " + most);
            }
            { Raster r = Noise(100, 100, false), o = new Raster(100, 100, (uint[])r.P.Clone()); PixelFn inv = Adjusts.Find("invert").Build(new Values()); fixed (uint* p = r.P) { inv(p, 10000); inv(p, 10000); } Check("Inverting twice gives the original", Most(r, o) == 0); }
        }

        static Values Settings(Param[] ps, int how)
        {
            Values v = new Values(ps);
            foreach (Param p in ps) if (p.Type != PType.Note && p.Type != PType.Text && p.Type != PType.Curve && p.Type != PType.Font) v[p.Key] = how == 0 ? p.Def : how == 1 ? p.Min : how == 2 ? p.Max : p.Limit(p.Min + rnd.NextDouble() * (p.Max - p.Min));
            return v;
        }

        // ---- operations ----------------------------------------------------------------------------------------------------------------

        static void Operations()
        {
            int[][] sizes = { new int[] { 1, 1 }, new int[] { 2, 7 }, new int[] { 131, 5 }, new int[] { 190, 140 } };
            foreach (FilterDef f in Filters.All)
                foreach (int[] z in sizes)
                    for (int how = 0; how < 4; how++)
                    {
                        Values v = Settings(f.Params, how); FilterDef k = f;
                        NoThrow("Filter " + f.Id + " " + z[0] + "x" + z[1] + " " + how, delegate
                        {
                            DocState s = One(Noise(z[0], z[1], how == 3)); ulong h = Hash(s);
                            DocState r = Ops.Filter(s, k, v, Cancel.Never);
                            if (r == null || r.W != s.W || r.H != s.H) throw new Exception("no result");
                            if (Hash(s) != h) throw new Exception("changed the original");
                            if (z[0] > 100 && how == 3)
                            {
                                s = s.WithSel(MaskMap.Rect(new Rectangle(20, 2, 60, 3))); r = Ops.Filter(s, k, v, Cancel.Never);
                                Raster a = Flat(s), b = Flat(r); for (int y = 0; y < a.H; y++) for (int x = 0; x < a.W; x++) if ((x < 20 || x >= 80 || y < 2 || y >= 5) && Most(new Raster(1, 1, new uint[] { a.P[y * a.W + x] }), new Raster(1, 1, new uint[] { b.P[y * a.W + x] })) > 1) throw new Exception("changed pixels outside the selection");
                                Cancel c = new Cancel(); c.Stop = true; if (Ops.Filter(s, k, v, c) != null) throw new Exception("stopping gave a result");
                            }
                        });
                    }

            DocState rich = Rich(300, 220); ulong hash = Hash(rich); Raster flat = Flat(rich);
            // Turning and mirroring
            DocState t = rich; for (int i = 0; i < 4; i++) t = Geometry.TurnImage(t, 1); Check("Four right turns", Most(Flat(t), flat) <= 1);
            t = Geometry.TurnImage(Geometry.TurnImage(rich, 1), 3); Check("Right then left", Most(Flat(t), flat) <= 1);
            t = Geometry.TurnImage(Geometry.TurnImage(rich, 4), 4); Check("Mirrored twice", Most(Flat(t), flat) <= 1);
            t = Geometry.TurnImage(Geometry.TurnImage(rich, 5), 5); Check("Upside-down twice", Most(Flat(t), flat) <= 1);
            t = Geometry.TurnImage(rich, 1); Check("Turning swaps the sides", t.W == rich.H && t.H == rich.W);
            { Raster a = Scene(61, 40), b = Geometry.Turn(a, 1); Check("Right turn puts the left edge on top", b.P[0] == a.P[39 * 61] && b.P[39] == a.P[0]); }
            // Size
            Raster sc = Scene(640, 400); foreach (int m in new int[] { 0, 1, 2 }) { Raster up = Geometry.Resize(sc, 1280, 800, m, Cancel.Never), back = Geometry.Resize(up, 640, 400, m, Cancel.Never); Check("Twice the size and back, method " + m, Diff(sc, back) < 1.5, Diff(sc, back).ToString("0.00")); }
            { Raster one = new Raster(50, 50); for (int i = 0; i < 2500; i++) one.P[i] = 0xFF336699; foreach (int m in new int[] { 0, 1, 2 }) foreach (int[] z in new int[][] { new int[] { 1, 1 }, new int[] { 7, 133 }, new int[] { 400, 3 } }) { Raster q = Geometry.Resize(one, z[0], z[1], m, Cancel.Never); bool ok = true; foreach (uint p in q.P) ok &= p == 0xFF336699; Check("Resizing keeps a plain color " + z[0] + "x" + z[1] + " method " + m, ok); } }
            t = Geometry.ResizeImage(rich, 150, 110, 0, Cancel.Never); Check("Resizing all layers", t.W == 150 && t.H == 110 && t.Layers.Length == rich.Layers.Length);
            // Transform
            { Rectangle b = rich.Layers[0].Bounds; PointF[] q = { new PointF(b.Left, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, b.Bottom), new PointF(b.Left, b.Bottom) }; Layer l = Geometry.TransformLayer(rich.Layers[0], b, q, rich.Area, Cancel.Never); Check("Transform that moves nothing", Diff(l.ToRaster(rich.Area), rich.Layers[0].ToRaster(rich.Area)) < 0.6); 
              q = EditorForm.Turned(q, new PointF(150, 110), Math.PI); l = Geometry.TransformLayer(rich.Layers[0], b, q, rich.Area, Cancel.Never); Check("Turning by 180° matches a half turn", Diff(l.ToRaster(rich.Area), Geometry.Turn(rich.Layers[0].ToRaster(rich.Area), 2)) < 1.2); }
            t = Geometry.RotateAll(rich, 7.5, Cancel.Never); Check("Straighten keeps the size", t.W == rich.W && t.H == rich.H);
            t = Geometry.RevealTurn(rich, 90, Cancel.Never); Check("Turning by 90° makes room", t.W == rich.H && t.H == rich.W, t.W + "x" + t.H);
            t = Geometry.Crop(rich, new Rectangle(50, 40, 100, 90), true); { Raster want = Compositor.Flatten(rich, new Rectangle(50, 40, 100, 90)); Check("Crop", t.W == 100 && t.H == 90 && Most(Flat(t), want) <= 1); }
            t = Ops.RevealAll(Geometry.Crop(rich, new Rectangle(50, 40, 100, 90), false)); Check("Cropped parts can come back", t.W >= 300 && t.H >= 220);
            // Merging must not change how things look
            t = rich.Clone(); t.Active = t.Layers.Length - 1; Check("Flatten looks the same", Most(Flat(Ops.FlattenAll(t)), flat) <= 1);
            Check("Merge all looks the same", Most(Flat(Ops.Merge(t, 0, t.Layers.Length - 1, "m")), flat) <= 1);
            { DocState two = rich.Clone(); two.Layers = new Layer[] { rich.Layers[0], rich.Layers[1] }; two.Active = 1; Check("Merge down looks the same", Most(Flat(Ops.MergeDown(two)), Flat(two)) <= 2); }
            { DocState k = rich.Clone(); k.Active = 1; Check("Applying a mask looks the same", Most(Flat(Ops.ApplyMask(k)), flat) <= 1); }
            { Layer f = Ops.CopyOut(rich, true); Check("Copying everything", Most(f.ToRaster(rich.Area), flat) <= 1); }
            for (int k = 0; k < 5; k++) { int q = k; NoThrow("Effect " + k, delegate { DocState e = rich.Clone(); e.Active = 3; DocState o = Ops.Effect(e, q, new Values().Set("size", 9).Set("dist", 7).Set("angle", 120).Set("color", 0xFF0000FF).Set("opacity", 70), Cancel.Never); if (o.Layers.Length != e.Layers.Length + 1 || o.Current.Id != e.Current.Id) throw new Exception("wrong layers"); }); }
            for (int k = 0; k < 6; k++) { DocState e = rich.Clone(); e.Active = 3; e = Ops.Align(e, k); Rectangle b = e.Current.Bounds; Check("Align " + k, k == 0 ? b.Left == 0 : k == 2 ? b.Right == 300 : k == 3 ? b.Top == 0 : k == 5 ? b.Bottom == 220 : k == 1 ? Math.Abs(b.Left + b.Right - 300) <= 1 : Math.Abs(b.Top + b.Bottom - 220) <= 1); }

            // Selections
            DocState sel = rich.WithSel(MaskMap.Rect(new Rectangle(100, 80, 60, 50)));
            Func<MaskMap, long> sum = delegate(MaskMap m) { long n = 0; foreach (byte q in m.Read(rich.Area)) n += q; return n / 255; };
            Check("Selection area", sum(sel.Sel) == 3000); Check("Invert", sum(Selection.Invert(sel.Sel, rich.Area)) == 300 * 220 - 3000);
            Check("Expand", Selection.Grow(sel, 10, Cancel.Never).Bounds() == new Rectangle(90, 70, 80, 70), Selection.Grow(sel, 10, Cancel.Never).Bounds().ToString()); Check("Contract", sum(Selection.Grow(sel, -10, Cancel.Never)) == 1200, sum(Selection.Grow(sel, -10, Cancel.Never)).ToString());
            Check("Feather keeps the amount", Math.Abs(sum(Selection.Feather(sel, 6, Cancel.Never)) - 3000) < 60); Check("Border", sum(Selection.Border(sel, 4, Cancel.Never)) > 300); Check("Smooth", sum(Selection.Smooth(sel, 5, Cancel.Never)) > 2800);
            MaskMap other = MaskMap.Rect(new Rectangle(130, 80, 60, 50)); Check("Add", sum(Selection.Combine(sel.Sel, other, 1, rich.Area)) == 4500); Check("Take away", sum(Selection.Combine(sel.Sel, other, 2, rich.Area)) == 1500); Check("Overlap", sum(Selection.Combine(sel.Sel, other, 3, rich.Area)) == 1500); Check("Take away from nothing selected", sum(Selection.Combine(null, other, 2, rich.Area)) == 300 * 220 - 3000);
            { Raster w = new Raster(100, 80); for (int i = 0; i < 8000; i++) w.P[i] = 0xFFFFFFFF; for (int y = 10; y < 30; y++) for (int x = 10; x < 40; x++) { w.P[y * 100 + x] = 0xFFFF0000; w.P[(y + 40) * 100 + x + 40] = 0xFFFF0000; } Func<byte[], int> n = delegate(byte[] m) { int c = 0; foreach (byte q in m) if (q != 0) c++; return c; }; Check("Wand, connected", n(Selection.Wand(w, 15, 15, 20, true)) == 600); Check("Wand, everywhere", n(Selection.Wand(w, 15, 15, 20, false)) == 1200); Check("Wand, background", n(Selection.Wand(w, 0, 0, 20, true)) == 6800); }
            { Raster w = Scene(600, 400); bool[] truth = new bool[240000]; for (int y = 0; y < 400; y++) for (int x = 0; x < 600; x++) if ((x - 300) * (x - 300) / 8100.0 + (y - 210) * (y - 210) / 14400.0 < 1) { truth[y * 600 + x] = true; w.P[y * 600 + x] = 0xFF000000 | (uint)(200 + (x * 7 + y * 3) % 40) << 16 | (uint)(150 + (x + y) % 20) << 8 | 40; }
              byte[] rough; using (GraphicsPath p = new GraphicsPath()) { p.AddEllipse(150, 50, 300, 320); rough = Vector.ToMask(p, new Rectangle(0, 0, 600, 400), true).Read(new Rectangle(0, 0, 600, 400)); }
              byte[] m2 = Selection.Subject(w, rough, Cancel.Never); int both = 0, any = 0; for (int i = 0; i < truth.Length; i++) { bool g = m2[i] >= 128; if (g && truth[i]) both++; if (g || truth[i]) any++; } Check("Select subject finds a clear shape", both > any * 0.93, (100.0 * both / any).ToString("0") + "% match"); }

            // Brushes
            foreach (BrushKind k in Enum.GetValues(typeof(BrushKind)))
                for (int layer = 0; layer < 2; layer++)
                    for (int set = 0; set < 3; set++)
                    {
                        BrushKind kind = k; int la = layer, st = set;
                        NoThrow("Brush " + k + " layer " + layer + " set " + set, delegate
                        {
                            DocState s = rich.Clone(); s.Active = la; s.OnMask = st == 2 && la == 1; if (st == 1) s = s.WithSel(MaskMap.Rect(new Rectangle(60, 60, 80, 80)));
                            if (Stroke.Problem(s, kind) != null) return;
                            Stroke b = new Stroke(s, new BrushSpec { Kind = kind, Size = st == 0 ? 1 : 24, Hardness = st * 0.5, Opacity = 0.8, Flow = st == 1 ? 0.3 : 1, Color = 0xFF00FFFF, OffX = 40, OffY = -10, Past = s, AllLayers = st == 1, Range = st });
                            Rectangle all = Rectangle.Empty;
                            foreach (PointF p in new PointF[] { new PointF(-20, -5), new PointF(70, 75), new PointF(110, 90), new PointF(330, 260), new PointF(100, 100) }) { Rectangle d = b.To(p.X, p.Y); if (!d.IsEmpty) all = all.IsEmpty ? d : Rectangle.Union(all, d); Flat(b.Live); }
                            DocState r = b.Finish(Cancel.Never);
                            if (r == null) throw new Exception("no result");
                            Flat(r);
                            if (st == 1 && kind < BrushKind.SelectAdd) { Raster x0 = s.Current.ToRaster(s.Area), x1 = r.Current.ToRaster(s.Area); for (int y = 0; y < s.H; y++) for (int x = 0; x < s.W; x++) if ((x < 60 || y < 60 || x >= 140 || y >= 140) && x0.P[y * s.W + x] != x1.P[y * s.W + x] && (x0.P[y * s.W + x] >> 24 != 0 || x1.P[y * s.W + x] >> 24 != 0)) throw new Exception("painted outside the selection at " + x + "," + y); }
                        });
                    }
            Check("No operation changed its input", Hash(rich) == hash);
            { DocState s = One(Scene(200, 200)); Stroke b = new Stroke(s, new BrushSpec { Kind = BrushKind.Brush, Size = 20, Hardness = 1, Color = 0xFFFF0000 }); b.To(100, 100); DocState r = b.Finish(Cancel.Never); Raster f = Flat(r); int n = 0; foreach (uint p in f.P) if (p == 0xFFFF0000) n++; Check("A 20 px dot has the right area", Math.Abs(n - 314) < 40, n.ToString()); Check("The dot is where it was clicked", f.P[100 * 200 + 100] == 0xFFFF0000 && f.P[100 * 200 + 115] != 0xFFFF0000); }
            { DocState s = One(Scene(200, 200)); Stroke b = new Stroke(s, new BrushSpec { Kind = BrushKind.Brush, Size = 20, Hardness = 1, Opacity = 0.5, Color = 0xFFFFFFFF }); for (int i = 0; i < 6; i++) { b.To(60, 100); b.To(140, 100); } uint p = Flat(b.Finish(Cancel.Never)).P[100 * 200 + 100], o = Flat(s).P[100 * 200 + 100]; int want = ((int)(o & 255) + 255) / 2; Check("Going over a spot again doesn't add up", Math.Abs((int)(p & 255) - want) <= 2, (p & 255) + " vs " + want); }

            // Filling in the background
            {
                Raster w = Scene(500, 360), o = new Raster(500, 360, (uint[])w.P.Clone()); Rectangle hole = new Rectangle(200, 130, 90, 70);
                for (int y = hole.Top; y < hole.Bottom; y++) for (int x = hole.Left; x < hole.Right; x++) w.P[y * 500 + x] = 0xFFFF00FF;
                DocState s = One(w).WithSel(MaskMap.Rect(hole)); Raster r = Flat(Ops.ContentFill(s, Cancel.Never)); double e = 0; int pink = 0;
                for (int y = hole.Top; y < hole.Bottom; y++) for (int x = hole.Left; x < hole.Right; x++) { uint p = r.P[y * 500 + x], q = o.P[y * 500 + x]; for (int k = 0; k < 24; k += 8) e += Math.Abs((int)(p >> k & 255) - (int)(q >> k & 255)); if ((p >> 16 & 255) > 180) pink++; }
                e /= hole.Width * hole.Height * 3; Check("Content-aware fill matches the surroundings", e < 14 && pink == 0, "average difference " + e.ToString("0.0") + ", leftovers " + pink);
                s = One(Noise(30, 20, false)).WithSel(MaskMap.Rect(new Rectangle(0, 0, 30, 20))); NoThrow("Filling everything", delegate { Ops.ContentFill(s, Cancel.Never); });
            }
            // Random mixtures
            for (int i = 0; i < 60; i++) { int w = rnd.Next(1, 90), h = rnd.Next(1, 90); NoThrow("Mixture " + i + " " + w + "x" + h, delegate { DocState s = Rich(w, h); s = Ops.Filter(s, Filters.All[rnd.Next(Filters.All.Count)], new Values(), Cancel.Never); s = Geometry.RotateAll(s, rnd.Next(-180, 180), Cancel.Never); s = Geometry.ResizeImage(s, rnd.Next(1, 200), rnd.Next(1, 200), rnd.Next(3), Cancel.Never); s = Ops.Trim(s); Flat(s); }); }
        }

        // ---- files -----------------------------------------------------------------------------------------------------------------------------

        static void FileTests()
        {
            string note;
            DocState s = Rich(333, 271); s = s.WithSel(MaskMap.Rect(new Rectangle(5, 6, 100, 50))); Raster flat = Flat(s);
            string p = Path.Combine(work, "a.sphoto");
            Files.Save(s, p, 90, null); DocState r = Files.Open(p, out note);
            Check("Project: same picture", Most(Flat(r), flat) == 0); Check("Project: same contents", Hash(r) == Hash(s)); Check("Project: selection", r.Sel != null && r.Sel.Bounds() == s.Sel.Bounds()); Check("Project: text", r.Layers[3].Text != null && r.Layers[3].Text.Text == "Ab\nc" && r.Layers[3].Text.Size == s.Layers[3].Text.Size); Check("Project: adjustment", r.Layers[2].Adjust != null && r.Layers[2].Adjust.V["h"] == 40);

            DocState plain = s.Remove(2);      // adjustment layers are merged in PSD files
            p = Path.Combine(work, "a.psd"); Files.Save(plain, p, 90, null); r = Files.Open(p, out note);
            Check("PSD: layers", r.Layers.Length == plain.Layers.Length); Check("PSD: same picture", Most(Flat(r), Flat(plain)) <= 2, "off by " + Most(Flat(r), Flat(plain)));
            for (int i = 0; i < r.Layers.Length; i++) Check("PSD: layer " + i, r.Layers[i].Name == plain.Layers[i].Name && r.Layers[i].Mode == plain.Layers[i].Mode && r.Layers[i].Clip == plain.Layers[i].Clip && Math.Abs(r.Layers[i].Opacity - plain.Layers[i].Opacity) <= 1 && (r.Layers[i].Mask == null) == (plain.Layers[i].Mask == null), r.Layers[i].Name);
            Files.Save(s, p, 90, null); r = Files.Open(p, out note); Check("PSD: adjustments are merged and look the same", Most(Flat(r), flat) <= 2, "off by " + Most(Flat(r), flat));
            byte[] good = File.ReadAllBytes(p); Check("PSD: header", good[0] == '8' && good[1] == 'B' && good[2] == 'P' && good[3] == 'S');

            foreach (string e in new string[] { ".png", ".tif", ".bmp", ".jpg" })
            {
                DocState q = e == ".png" || e == ".tif" ? plain.Remove(0) : One(Scene(333, 271)); p = Path.Combine(work, "b" + e); Files.Save(q, p, 95, null);
                r = Files.Open(p, out note); double d = Diff(Flat(r), Flat(q)); Check("Save and open " + e, r.W == 333 && r.H == 271 && d < (e == ".jpg" ? 3 : 0.3), d.ToString("0.00"));
            }
            // Camera details survive, rotation is not applied twice
            string cam = Path.Combine(work, "camera.jpg");
            using (Bitmap b = Files.ToBitmap(Scene(120, 80), true))
            {
                ConstructorInfo make = typeof(PropertyItem).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
                PropertyItem a = (PropertyItem)make.Invoke(null); a.Id = 0x110; a.Type = 2; a.Value = System.Text.Encoding.ASCII.GetBytes("Test Camera\0"); a.Len = a.Value.Length; b.SetPropertyItem(a);
                PropertyItem o = (PropertyItem)make.Invoke(null); o.Id = 0x112; o.Type = 3; o.Value = new byte[] { 6, 0 }; o.Len = 2; b.SetPropertyItem(o);
                PropertyItem t = (PropertyItem)make.Invoke(null); t.Id = 0x9003; t.Type = 2; t.Value = System.Text.Encoding.ASCII.GetBytes("2024:05:06 07:08:09\0"); t.Len = t.Value.Length; b.SetPropertyItem(t);
                b.Save(cam, ImageFormat.Jpeg);
            }
            r = Files.Open(cam, out note); Check("Rotated photo opens upright", r.W == 80 && r.H == 120);
            p = Path.Combine(work, "out.jpg"); Files.Save(r, p, 90, cam);
            using (Image i = Image.FromFile(p)) { List<int> ids = new List<int>(i.PropertyIdList); Check("Camera name and date are kept", ids.Contains(0x110) && ids.Contains(0x9003)); Check("Old rotation is dropped", !ids.Contains(0x112) && i.Width == 80); }
            Files.Save(r, cam, 90, cam); r = Files.Open(cam, out note); Check("Saving over the original", r.W == 80 && r.H == 120);
            // Failed saves leave the old file alone
            string locked = Path.Combine(work, "locked.png"); File.WriteAllText(locked, "precious"); bool threw = false;
            using (FileStream hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read)) try { Files.Save(s, locked, 90, null); } catch (Exception) { threw = true; }
            Check("A save that fails keeps the old file", threw && File.ReadAllText(locked) == "precious"); Check("No leftovers", Directory.GetFiles(work, "*.tmp").Length == 0);

            // Damaged files: a clear message, never anything else
            byte[][] seeds = { File.ReadAllBytes(Path.Combine(work, "a.sphoto")), good };
            for (int kind = 0; kind < 2; kind++)
            {
                int opened = 0, refused = 0, wrong = 0; string what = ""; Stopwatch w = Stopwatch.StartNew();
                for (int i = 0; i < 1500 && w.ElapsedMilliseconds < 25000; i++)
                {
                    byte[] b = (byte[])seeds[kind].Clone(); int how = rnd.Next(4);
                    if (how == 0) Array.Resize(ref b, rnd.Next(b.Length)); else for (int k = rnd.Next(1, 12); k > 0; k--) b[how == 1 ? rnd.Next(Math.Min(b.Length, 1200)) : rnd.Next(b.Length)] = how == 3 ? (byte)255 : (byte)rnd.Next(256);
                    try { DocState o = kind == 0 ? Files.ReadProject(new MemoryStream(b)) : Psd.Read(b, out note); if (o.W < 3000 && o.H < 3000) Flat(o); opened++; }
                    catch (FriendlyException) { refused++; }
                    catch (Exception e) { wrong++; what = e.GetType().Name + " " + e.StackTrace.Split('\n')[0]; }
                }
                Check((kind == 0 ? "Damaged projects" : "Damaged PSD files"), wrong == 0 && refused > 100, wrong + " wrong: " + what);
                Console.WriteLine("    " + (kind == 0 ? "projects" : "PSD files") + ": " + opened + " still opened, " + refused + " refused cleanly");
            }
            threw = false; try { Files.Open(Path.Combine(work, "nothing-here.jpg"), out note); } catch (FriendlyException) { threw = true; } Check("Missing photo gives a message", threw);
            File.WriteAllText(Path.Combine(work, "fake.jpg"), "not a photo"); threw = false; try { Files.Open(Path.Combine(work, "fake.jpg"), out note); } catch (FriendlyException) { threw = true; } Check("Broken photo gives a message", threw);
        }

        // ---- the window ----------------------------------------------------------------------------------------------------------------------------

        static EditorForm Form(int w, int h)
        {
            EditorForm f = new EditorForm(null) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual };
            f.Bounds = new Rectangle(-30000, -30000, w, h);
            f.Show(); f.Bounds = new Rectangle(-30000, -30000, w, h); Pump(f);
            return f;
        }
        static void Pump(EditorForm f) { Stopwatch w = Stopwatch.StartNew(); do { Application.DoEvents(); if (f.IsDisposed || f.Idle) break; Thread.Sleep(1); } while (w.ElapsedMilliseconds < 60000); Application.DoEvents(); if (!f.IsDisposed && !f.Idle) throw new Exception("still busy after a minute"); }
        static void Load(EditorForm f, DocState s) { typeof(EditorForm).GetMethod("ResetDoc", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(f, new object[] { s, null, "Open" }); Pump(f); }
        static void Call(Control c, string m, EventArgs e) { try { c.GetType().GetMethod(m, BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { e.GetType() }, null).Invoke(c, new object[] { e }); } catch (TargetInvocationException x) { throw new Exception(x.InnerException.GetType().Name + ": " + x.InnerException.Message + x.InnerException.StackTrace.Split('\n')[0]); } }
        static void Mouse(EditorForm f, string what, int x, int y, MouseButtons b) { Call(f.Canvas, "OnMouse" + what, new MouseEventArgs(b, 1, x, y, 0)); }
        static Bitmap Grab(Form f) { Bitmap b = new Bitmap(f.ClientSize.Width, f.ClientSize.Height); f.Refresh(); foreach (Control c in f.Controls) if (c.Visible && c.Width > 0 && c.Height > 0) using (Bitmap t = new Bitmap(c.Width, c.Height)) { c.DrawToBitmap(t, new Rectangle(0, 0, c.Width, c.Height)); using (Graphics g = Graphics.FromImage(b)) g.DrawImageUnscaled(t, c.Location); } return b; }
        static void Drag(EditorForm f, params int[] p) { Mouse(f, "Down", p[0], p[1], MouseButtons.Left); for (int i = 2; i < p.Length; i += 2) Mouse(f, "Move", p[i], p[i + 1], MouseButtons.Left); Mouse(f, "Up", p[p.Length - 2], p[p.Length - 1], MouseButtons.Left); Pump(f); }

        static void Window()
        {
            EditorForm f = Form(1200, 800);
            foreach (Cmd c in f.Commands) if (!c.Dialog) NoThrow("With nothing open: " + c.Id, delegate { f.Do(c); Pump(f); Grab(f).Dispose(); f.CancelPending(); if (c.Id == "view.screen" || c.Id == "view.panels") f.Do(c); });
            // Every command, on pictures that differ in every way that matters, kept and dropped; then undo must give back exactly what was there.
            DocState blank = new DocState { W = 64, H = 48, Layers = new Layer[] { new Layer { Name = "Empty" } } };
            DocState onText = Rich(230, 170).Clone(); onText.Active = 3; DocState onAdjust = Rich(230, 170).Clone(); onAdjust.Active = 2; DocState onMask = Rich(230, 170).Clone(); onMask.OnMask = true;
            DocState[] docs = { One(Noise(1, 1, false)), blank, onMask, onText, onAdjust, Rich(260, 180).WithSel(MaskMap.Rect(new Rectangle(30, 30, 90, 70))) };
            int ran = 0;
            foreach (DocState d in docs)
                foreach (Cmd c in f.Commands)
                {
                    if (c.Dialog || c.Id == "-") continue;
                    NoThrow("Command " + c.Id + " on " + d.W + "x" + d.H, delegate
                    {
                        Load(f, d); ulong h = Hash(f.Doc);
                        f.Do(c); Pump(f);
                        if (f.PendingNow != null) { LabelsFit(f, c.Id); f.CancelPending(); Pump(f); if (Hash(f.Doc) != h) throw new Exception("Cancel did not bring the picture back"); f.Do(c); Pump(f); Grab(f).Dispose(); f.Apply(); Pump(f); }
                        if (f.PendingNow != null) throw new Exception("the panel stayed open");
                        ran++;
                        Flat(f.Doc);
                        if (c.Id == "view.screen" || c.Id == "view.panels" || c.Id == "view.ants" || c.Id == "view.grid") f.Do(c);
                        if (c.Id == "file.new") return;
                        while (f.History.At > 0) f.GoTo(f.History.At - 1);
                        if (Hash(f.Doc) != h) throw new Exception("Undo did not bring the picture back");
                    });
                }
            Console.WriteLine("    " + ran + " command runs");

            // Each tool, with the mouse
            DocState big = One(Scene(600, 400));
            foreach (ToolDef t in f.Tools)
            {
                ToolDef k = t;
                NoThrow("Tool " + t.T, delegate
                {
                    Load(f, big); f.PickTool(k.T); Pump(f); if (f.ToolNow.T != k.T) throw new Exception("not chosen");
                    int cx = f.Canvas.Width / 2, cy = f.Canvas.Height / 2;
                    if (k.T == Tool.Clone || k.T == Tool.Heal) { typeof(CanvasView).GetField("source", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(f.Canvas, new PointF(100, 100)); typeof(CanvasView).GetField("hasSource", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(f.Canvas, true); }
                    int steps = f.History.Steps.Count;
                    if (k.T == Tool.Poly) { Drag(f, cx, cy, cx, cy); Drag(f, cx + 90, cy, cx + 90, cy); Drag(f, cx, cy + 80, cx, cy + 80); f.HandleKey(Keys.Enter); }
                    else if (k.T == Tool.Crop) { int x = (int)(cx - 300 * f.Canvas.Zoom), y = (int)(cy - 200 * f.Canvas.Zoom); Drag(f, x, y, x + 40, y + 30, x + 90, y + 60); f.Apply(); }
                    else if (k.T == Tool.Text) { Drag(f, cx, cy, cx, cy); f.PendingNow.V.Set("text", "Hello"); f.PreviewChanged(); f.Apply(); }
                    else Drag(f, cx, cy, cx + 20, cy + 15, cx + 60, cy + 5, cx + 80, cy + 50);
                    Pump(f); Grab(f).Dispose();
                    bool quiet = k.T == Tool.Hand || k.T == Tool.Zoom || k.T == Tool.Eyedrop || k.T == Tool.History || k.T == Tool.RedEye;
                    if (!quiet && f.History.Steps.Count != steps + 1) throw new Exception("made " + (f.History.Steps.Count - steps) + " steps");
                    if (f.PendingNow != null) throw new Exception("panel left open");
                });
            }
            // Keys
            Load(f, big); f.PickTool(Tool.Move);
            f.HandleKey(Keys.B); Check("B picks the brush", f.ToolNow.T == Tool.Brush); f.HandleKey(Keys.B); Check("B again picks the pencil", f.ToolNow.T == Tool.Pencil); f.HandleKey(Keys.B); Check("and the brush again", f.ToolNow.T == Tool.Brush);
            f.HandleKey(Keys.D5); Check("5 sets 50%", f.ToolNow.V["op"] == 50); f.HandleKey(Keys.D0); double z = f.ToolNow.V["size"]; f.HandleKey(Keys.OemCloseBrackets); Check("] enlarges the brush", f.ToolNow.V["size"] > z);
            f.HandleKey(Keys.Control | Keys.A); Pump(f); Check("Ctrl+A selects all", f.Doc.Sel != null); f.HandleKey(Keys.Control | Keys.Z); Check("Ctrl+Z undoes it", f.Doc.Sel == null); f.HandleKey(Keys.Control | Keys.Y); Check("Ctrl+Y brings it back", f.Doc.Sel != null);
            f.HandleKey(Keys.Control | Keys.D); f.HandleKey(Keys.V); f.HandleKey(Keys.Right); f.HandleKey(Keys.Shift | Keys.Down); Check("Arrow keys move the layer, as one step", f.Doc.Current.X == 1 && f.Doc.Current.Y == 10 && f.History.Steps[f.History.At - 1].Name != "Move");
            f.HandleKey(Keys.Control | Keys.C); f.HandleKey(Keys.Control | Keys.V); Pump(f); Check("Copy and paste", f.Doc.Layers.Length == 2);
            // Saving through the window
            string p = Path.Combine(work, "window.jpg"); Dialogs.NextFile = p; File.Delete(p);
            f.Do("file.save"); Check("Saving a JPEG asks nothing more", f.PendingNow == null); Pump(f); Check("Saved", File.Exists(p) && !f.Text.StartsWith("•"), f.Text);
            long usual = new FileInfo(p).Length; f.Do("file.quality"); Pump(f); Check("JPEG quality is in the menu", f.PendingNow != null && f.PendingNow.Title == "JPEG quality" && f.PendingNow.V["q"] == 92);
            f.PendingNow.V.Set("q", 20); f.Apply(); Pump(f); f.Do("file.save"); Pump(f); Check("and is used for the next save", new FileInfo(p).Length < usual && f.PendingNow == null, usual + " then " + new FileInfo(p).Length);
            f.HandleKey(Keys.Control | Keys.J); Pump(f); Check("Changes are marked", f.Text.StartsWith("•"));
            Dialogs.NextAnswer = DialogResult.Cancel; f.Close(); Application.DoEvents(); Check("Cancel keeps the window open", !f.IsDisposed);
            string q = Path.Combine(work, "window.sphoto"); File.Delete(q); Dialogs.NextFile = q; f.Do("file.saveas"); Pump(f); Check("Project saved", File.Exists(q));
            // Safety copy
            f.HandleKey(Keys.Control | Keys.J); Pump(f); f.KeepSafeNow(); Pump(f); Check("Safety copy is written", Directory.GetFiles(Recovery.Folder, "*.sphoto").Length == 1); Check("It belongs to this window", Recovery.Left().Count == 0);
            int layers = f.Doc.Layers.Length; string copy = Directory.GetFiles(Recovery.Folder, "*.sphoto")[0], stray = Path.Combine(Recovery.Folder, "stray"); File.Copy(copy, stray + ".sphoto", true); File.WriteAllText(stray + ".txt", p);
            Dialogs.NextAnswer = DialogResult.No; f.Close(); Application.DoEvents(); Check("Closing removes the safety copy", f.IsDisposed && !File.Exists(copy));
            Dialogs.NextAnswer = DialogResult.Yes; f = Form(900, 700); Pump(f); Check("Work is offered back after a crash", f.Doc != null && f.Doc.Layers.Length == layers && f.Text.StartsWith("•")); Check("The old copy is gone once there is a new one", !File.Exists(stray + ".sphoto") && Directory.GetFiles(Recovery.Folder, "*.sphoto").Length == 1);
            Dialogs.NextAnswer = DialogResult.No; f.Close(); Application.DoEvents();
            f = Form(900, 700); f.Open(Path.Combine(work, "fake-too.jpg")); Pump(f); Check("A photo that can't be opened leaves the window usable", f.Doc == null && f.Message != null); f.Close(); f.Dispose();
        }

        // ---- random use ------------------------------------------------------------------------------------------------------------------------------------

        static void Mash(int seconds)
        {
            int seed = (int)(DateTime.Now.Ticks ^ Process.GetCurrentProcess().Id * 7919L) & 0x7FFFFFFF; rnd = new Random(seed);
            Console.WriteLine("    seed " + seed);
            int errors = 0, n = 0, drawn = 0; string trail = "";
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { errors++; if (errors < 6) Console.WriteLine("  ERROR after " + trail + "\n" + e.Exception); };
            EditorForm f = Form(1100, 760); Load(f, Rich(500, 380));

            Stopwatch w = Stopwatch.StartNew(); List<Cmd> cmds = f.Commands.FindAll(delegate(Cmd c) { return !c.Dialog && c.Id != "-" && c.Id != "view.screen"; });
            Keys[] keys = { Keys.Escape, Keys.Enter, Keys.Tab, Keys.X, Keys.D, Keys.Left, Keys.Down, Keys.Delete, Keys.OemOpenBrackets, Keys.OemCloseBrackets, Keys.D3, Keys.Control | Keys.Z, Keys.Control | Keys.Z, Keys.Control | Keys.Shift | Keys.Z, Keys.Control | Keys.D, Keys.Back };
            while (w.Elapsed.TotalSeconds < seconds)
            {
                n++;
                int what = rnd.Next(100); string did = "";
                try
                {
                    Control cv = f.Canvas; int x = rnd.Next(-20, cv.Width + 20), y = rnd.Next(-20, cv.Height + 20);
                    if (what < 35) { did = "mouse " + f.ToolNow.T; Mouse(f, "Down", x, y, rnd.Next(12) == 0 ? MouseButtons.Middle : MouseButtons.Left); int k = rnd.Next(6); for (int i = 0; i < k; i++) { Mouse(f, "Move", x += rnd.Next(-60, 60), y += rnd.Next(-60, 60), MouseButtons.Left); if (rnd.Next(4) == 0) Application.DoEvents(); } if (rnd.Next(12) != 0) Mouse(f, "Up", x, y, MouseButtons.Left); else if (rnd.Next(2) == 0) f.HandleKey(Keys.Escape); }
                    else if (what < 50) { ToolDef t = f.Tools[rnd.Next(f.Tools.Length)]; did = "tool " + t.T; f.PickTool(t.T); foreach (Param p in t.Ps) if (p.Type == PType.Number || p.Type == PType.Choice || p.Type == PType.Bool) if (rnd.Next(2) == 0) t.V[p.Key] = p.Key == "size" ? rnd.Next(1, 90) : p.Limit(p.Min + rnd.NextDouble() * (p.Max - p.Min)); }
                    else if (what < 68) { Cmd c = cmds[rnd.Next(cmds.Count)]; if (c.Id == "image.size" && rnd.Next(4) != 0) continue; did = c.Id; f.Do(c); }
                    else if (what < 80 && f.PendingNow != null) { List<ParamRow> rows = f.Box.Rows; if (rows.Count > 0) { ParamRow r = rows[rnd.Next(rows.Count)]; did = "set " + r.P.Key; if (r.P.Type == PType.Text) r.TextBox.Text = "abc " + rnd.Next(99); else if (r.P.Type != PType.Font && r.P.Type != PType.Note && r.P.Type != PType.Curve) { double v = r.P.Limit(r.P.Min + rnd.NextDouble() * (r.P.Max - r.P.Min)); if (r.P.Key == "w" || r.P.Key == "h" || r.P.Key == "pct" || (r.P.Key == "size" && f.PendingNow.Mode == PendingMode.Text)) v = rnd.Next(1, 600); r.Set(v); } } if (rnd.Next(3) == 0) f.Apply(); else if (rnd.Next(4) == 0) f.CancelPending(); }
                    else if (what < 90) { Keys k = keys[rnd.Next(keys.Length)]; did = "key " + k; f.HandleKey(k); }
                    else if (what < 94) { did = "size"; f.Size = new Size(rnd.Next(300, 1500), rnd.Next(200, 1000)); }
                    else if (what < 97) { did = "wheel"; Call(f.Canvas, "OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, x, y, rnd.Next(-3, 4) * 120)); }
                    else if (f.Doc != null) { did = "layer"; f.Activate(rnd.Next(f.Doc.Layers.Length), rnd.Next(3) == 0); f.MoveLayer(rnd.Next(f.Doc.Layers.Length), rnd.Next(f.Doc.Layers.Length)); }
                    trail = (trail.Length > 300 ? trail.Substring(trail.Length - 300) : trail) + " | " + did;
                    Application.DoEvents();
                    if (rnd.Next(5) == 0) { Pump(f); }
                    if (rnd.Next(12) == 0) { Grab(f).Dispose(); drawn++; }
                }
                catch (Exception e) { errors++; if (errors < 6) Console.WriteLine("  ERROR in \"" + did + "\" after " + trail + "\n    " + e); }
                // Keep it small and varied, so there are many steps rather than a few slow ones.
                if (f.Doc == null || f.Doc.W * (long)f.Doc.H > 1500000 || f.Doc.Layers.Length > 14 || n % 400 == 0) { for (int i = 0; i < 5 && f.PendingNow != null; i++) { f.CancelPending(); Pump(f); } Pump(f); Load(f, rnd.Next(5) == 0 ? One(Noise(rnd.Next(1, 40), rnd.Next(1, 40), true)) : Rich(rnd.Next(60, 700), rnd.Next(60, 500))); }
            }
            Pump(f); Check("Random use", errors == 0, errors + " errors"); Console.WriteLine("    " + n + " random actions, window drawn " + drawn + " extra times"); Dialogs.NextAnswer = DialogResult.No; f.Close();
            Process me = Process.GetCurrentProcess(); Check("Memory stays reasonable", me.PeakWorkingSet64 < 3L << 30, (me.PeakWorkingSet64 >> 20) + " MB"); Check("No handles lost", GetGuiResources(me.Handle, 0) < 3000, GetGuiResources(me.Handle, 0) + " drawing handles");
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetGuiResources(IntPtr p, int f);

        // ---- speed at 12 megapixels --------------------------------------------------------------------------------------------------------------------------------

        static void Speed()
        {
            DocState s = One(Scene(4000, 3000)); Layer l = Layer.FromRaster("Top", s.Area, Noise(4000, 3000, true)); DocState two = s.InsertAbove(l);
            Action<string, Action> time = delegate(string n, Action a) { a(); Stopwatch w = Stopwatch.StartNew(); a(); Console.WriteLine("    " + w.ElapsedMilliseconds.ToString().PadLeft(6) + " ms  " + n); };
            time("flatten 2 layers", delegate { Flat(two); });
            using (Surface sf = new Surface()) { sf.Show(two); sf.Update(two, two.Area); time("whole picture to screen", delegate { sf.InvalidateAll(); sf.Update(two, two.Area); }); }
            foreach (AdjustDef a in Adjusts.All) { AdjustDef d = a; PixelFn fn = new Adjust(d, new Values(d.Params)).Fn; time("adjust " + a.Id, delegate { Ops.Recolor(s, fn, Cancel.Never); }); }
            foreach (FilterDef k in Filters.All) { FilterDef d = k; time("filter " + k.Id, delegate { Ops.Filter(s, d, new Values(d.Params), Cancel.Never); }); }
            time("brush 200 px, 100 moves", delegate { Stroke b = new Stroke(s, new BrushSpec { Size = 200 }); for (int i = 0; i < 100; i++) b.To(500 + i * 20, 500 + i * 10); b.Finish(Cancel.Never); });
            time("liquify 300 px, 30 moves", delegate { Stroke b = new Stroke(s, new BrushSpec { Kind = BrushKind.Push, Size = 300 }); for (int i = 0; i < 30; i++) b.To(500 + i * 20, 500 + i * 10); b.Finish(Cancel.Never); });
            time("content-aware fill 500 x 400", delegate { Ops.ContentFill(s.WithSel(MaskMap.Rect(new Rectangle(1500, 1200, 500, 400))), Cancel.Never); });
            time("select subject", delegate { Selection.Subject(Flat(s), MaskMap.Rect(new Rectangle(800, 600, 2400, 1800)).Read(s.Area), Cancel.Never); });
            time("feather 50", delegate { Selection.Feather(s.WithSel(MaskMap.Rect(new Rectangle(800, 600, 2400, 1800))), 50, Cancel.Never); });
            time("grow 50", delegate { Selection.Grow(s.WithSel(MaskMap.Rect(new Rectangle(800, 600, 2400, 1800))), 50, Cancel.Never); });
            time("resize to half", delegate { Geometry.ResizeImage(s, 2000, 1500, 0, Cancel.Never); }); time("turn by 5 degrees", delegate { Geometry.RotateAll(s, 5, Cancel.Never); });
            string p = Path.Combine(work, "speed"); time("save project", delegate { Files.Save(two, p + ".sphoto", 0, null); }); time("open project", delegate { string n; Files.Open(p + ".sphoto", out n); }); time("save PSD", delegate { Files.Save(two, p + ".psd", 0, null); }); time("open PSD", delegate { string n; Files.Open(p + ".psd", out n); }); time("save JPEG", delegate { Files.Save(s, p + ".jpg", 92, null); }); time("open JPEG", delegate { string n; Files.Open(p + ".jpg", out n); });
            foreach (string x in Directory.GetFiles(work, "speed.*")) File.Delete(x);
        }

        static void Sheet(string photo)
        {
            string note; DocState s = Files.Open(photo, out note); s = Geometry.ResizeImage(s, 960, 960 * s.H / s.W, 0, Cancel.Never); int n = 0;
            Action<string, DocState> keep = delegate(string name, DocState r) { Raster f = Geometry.Resize(Flat(r), 480, 300, 0, Cancel.Never); using (Bitmap b = Files.ToBitmap(f, true)) { using (Graphics g = Graphics.FromImage(b)) { g.FillRectangle(Brushes.Black, 0, 0, 150, 22); g.DrawString(name, Ui.Bold, Brushes.White, 4, 3); } b.Save(Path.Combine(work, "sheet-" + (n++).ToString("00") + ".png"), ImageFormat.Png); } };
            foreach (string old in Directory.GetFiles(work, "sheet-*.png")) File.Delete(old);
            keep("original", s); foreach (FilterDef d in Filters.All) keep(d.Id, Ops.Filter(s, d, new Values(d.Params), Cancel.Never));
            passed++;
        }

        /// <summary>No label in a side panel may be cut off or run into its value.</summary>
        static void LabelsFit(EditorForm f, string id)
        {
            foreach (ParamRow r in f.PanelRows)
            {
                if (!r.Visible || r.P.Label == null) continue;
                int need = TextRenderer.MeasureText(r.P.Label, r.P.Type == PType.Note ? Ui.Bold : Ui.Font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                if (r.P.Type == PType.Bool) need += Ui.S(24);
                if (r.P.Type == PType.Number) need += Ui.S(24) + Math.Max(TextRenderer.MeasureText(r.P.Min.ToString("F" + r.P.Decimals) + r.P.Unit, Ui.Font, Size.Empty, TextFormatFlags.NoPadding).Width, TextRenderer.MeasureText(r.P.Max.ToString("F" + r.P.Decimals) + r.P.Unit, Ui.Font, Size.Empty, TextFormatFlags.NoPadding).Width);
                if (r.P.Type == PType.Choice) { int most = 0; foreach (string s in r.P.Choices) most = Math.Max(most, TextRenderer.MeasureText(s, Ui.Font, Size.Empty, TextFormatFlags.NoPadding).Width); need += most + Ui.S(40); }
                if (need > r.Width) throw new Exception("text cut off in the panel: \"" + r.P.Label + "\" needs " + need + " of " + r.Width);
            }
        }

        static void Subject(string photo, int k)
        {
            string note; DocState s = Files.Open(photo, out note); byte[] rough;
            using (GraphicsPath p = new GraphicsPath()) { p.AddEllipse(s.W * 0.08f, s.H * 0.06f, s.W * 0.84f, s.H * 0.9f); rough = Vector.ToMask(p, s.Area, true).Read(s.Area); }
            Raster f = Flat(s); Stopwatch w = Stopwatch.StartNew(); byte[] m = Selection.Subject(f, rough, Cancel.Never); Console.WriteLine("    " + Path.GetFileName(photo) + " " + s.W + "x" + s.H + ": " + w.ElapsedMilliseconds + " ms"); passed++;
            for (int i = 0; i < m.Length; i++) if (m[i] < 128) f.P[i] = 0xFF000000 | (f.P[i] >> 2 & 0x3F3F3F) + 0x600000;
            f = Geometry.Resize(f, 480, Math.Max(1, 480 * f.H / f.W), 0, Cancel.Never); using (Bitmap b = Files.ToBitmap(f, true)) b.Save(Path.Combine(work, "subject-" + k + ".png"), ImageFormat.Png);
        }

        // ---- pictures of the window, to look at ------------------------------------------------------------------------------------------------------------------------

        static void Shots(string photo)
        {
            EditorForm f = Form(1500, 920); Action<string> shot = delegate(string n) { Pump(f); using (Bitmap b = Grab(f)) b.Save(Path.Combine(work, "shot-" + n + ".png"), ImageFormat.Png); passed++; };
            shot("0-start"); f.Open(photo); shot("1-open");
            int cx = f.Canvas.Width / 2, cy = f.Canvas.Height / 2;
            f.ToolNow.V["size"] = 120; f.SetColor(0xFFE03050, false); Drag(f, cx - 200, cy, cx - 100, cy - 90, cx, cy, cx + 120, cy + 90, cx + 240, cy); shot("2-brush");
            f.PickTool(Tool.Text); Drag(f, cx - 250, cy - 200, cx - 250, cy - 200); f.PendingNow.V.Set("text", "Summer 2026"); f.PreviewChanged(); shot("3-text"); f.Apply(); Pump(f);
            f.Do("fx.shadow"); shot("4-shadow"); f.Apply(); Pump(f); f.Activate(0);
            f.Do("adj.curves"); f.PendingNow.V.Set("c0", "0,0;70,45;190,215;255,255"); f.PreviewChanged(); shot("5-curves"); f.Apply(); Pump(f);
            f.Do("adj.levels"); shot("6-levels"); f.CancelPending(); f.Do("new.huesat"); shot("7-adjlayer"); f.Apply(); Pump(f);
            f.PickTool(Tool.Lasso); Drag(f, cx - 150, cy - 150, cx + 100, cy - 170, cx + 220, cy, cx + 50, cy + 140, cx - 180, cy + 60); f.Do("mask.add"); shot("8-mask");
            f.Activate(0); f.Do("edit.transform"); f.Canvas.Quad = EditorForm.Turned(f.Canvas.Quad, new PointF(f.Doc.W / 2f, f.Doc.H / 2f), 0.2); f.QuadDragged(); shot("9-transform"); f.CancelPending();
            f.PickTool(Tool.Crop); f.PendingNow.V["angle"] = 6; f.PendingNow.Edited(f.PendingNow.Ps[2]); f.PreviewChanged(); shot("a-crop"); f.HandleKey(Keys.Escape);
            f.Do("filter.oil"); shot("b-oil"); f.CancelPending(); f.Do("edit.fill"); shot("c-fill"); f.CancelPending();
            f.Size = new Size(760, 560); shot("d-small"); f.Rescale(1.5f); f.Size = new Size(1700, 1050); shot("e-150"); f.Do("adj.selective"); shot("f-selective"); f.CancelPending(); f.Do("file.quality"); shot("g-quality"); f.CancelPending(); Dialogs.NextAnswer = DialogResult.No; f.Close();
        }
    }
}
