using System;
using System.Collections.Generic;
using System.Globalization;

namespace SwiftPhoto.Editing
{
    /// <summary>Changes colours in place, one pixel at a time. Alpha is left alone. Must be safe to run on many threads.</summary>
    internal unsafe delegate void PixelFn(uint* p, int n);

    internal sealed class AdjustDef
    {
        public string Id, Name;
        public Param[] Params;
        public Func<Values, PixelFn> Build;
    }

    /// <summary>An adjustment with its settings filled in.</summary>
    internal sealed class Adjust
    {
        public readonly AdjustDef Def;
        public readonly Values V;
        public readonly PixelFn Fn;
        public Adjust(AdjustDef d, Values v) { Def = d; V = v.Checked(d.Params); Fn = d.Build(V); }
    }

    internal static unsafe class Adjusts
    {
        public static readonly List<AdjustDef> All = new List<AdjustDef>();
        public static AdjustDef Find(string id) { foreach (AdjustDef d in All) if (d.Id == id) return d; return null; }

        static void Add(string id, string name, Func<Values, PixelFn> build, params Param[] ps) { All.Add(new AdjustDef { Id = id, Name = name, Build = build, Params = ps }); }

        static byte B(double v) { return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5); }
        static double C1(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        public static byte[] Table(Func<double, double> f) { byte[] t = new byte[256]; for (int i = 0; i < 256; i++) t[i] = B(f(i / 255.0) * 255); return t; }

        public static PixelFn Lut(byte[] r, byte[] g, byte[] b)
        {
            return delegate(uint* p, int n)
            {
                fixed (byte* lr = r) fixed (byte* lg = g) fixed (byte* lb = b)
                    for (int i = 0; i < n; i++) { uint v = p[i]; p[i] = (v & 0xFF000000) | (uint)lr[v >> 16 & 255] << 16 | (uint)lg[v >> 8 & 255] << 8 | lb[v & 255]; }
            };
        }

        static double ToLinear(double v) { return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        static double FromLinear(double v) { return v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055; }

        static PixelFn OnChannel(int channel, byte[] t)
        {
            byte[] same = Table(delegate(double v) { return v; });
            return channel == 0 ? Lut(t, t, t) : Lut(channel == 1 ? t : same, channel == 2 ? t : same, channel == 3 ? t : same);
        }

        /// <summary>Smooth curve through the points that never overshoots between them.</summary>
        public static byte[] CurveTable(string points)
        {
            List<double> xs = new List<double>(), ys = new List<double>();
            foreach (string s in points.Split(';'))
            {
                string[] q = s.Split(',');
                double x, y;
                if (q.Length == 2 && double.TryParse(q[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) && double.TryParse(q[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                    && x >= 0 && x <= 255 && y >= 0 && y <= 255 && (xs.Count == 0 || x > xs[xs.Count - 1])) { xs.Add(x); ys.Add(y); }
            }
            int n = xs.Count;
            byte[] t = new byte[256];
            if (n < 2) { for (int i = 0; i < 256; i++) t[i] = n == 1 ? B(ys[0]) : (byte)i; return t; }
            double[] d = new double[n - 1], m = new double[n];
            for (int i = 0; i < n - 1; i++) d[i] = (ys[i + 1] - ys[i]) / (xs[i + 1] - xs[i]);
            m[0] = d[0]; m[n - 1] = d[n - 2];
            for (int i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0 ? 0 : 2 * d[i - 1] * d[i] / (d[i - 1] + d[i]);
            for (int i = 0, k = 0; i < 256; i++)
            {
                if (i <= xs[0]) { t[i] = B(ys[0]); continue; }
                if (i >= xs[n - 1]) { t[i] = B(ys[n - 1]); continue; }
                while (i > xs[k + 1]) k++;
                double h = xs[k + 1] - xs[k], u = (i - xs[k]) / h, u2 = u * u, u3 = u2 * u;
                t[i] = B((2 * u3 - 3 * u2 + 1) * ys[k] + (u3 - 2 * u2 + u) * h * m[k] + (3 * u2 - 2 * u3) * ys[k + 1] + (u3 - u2) * h * m[k + 1]);
            }
            return t;
        }

        // ---- hue, saturation, lightness: h 0..6, s and l 0..1 ------------------------------------------

        public static void ToHsl(uint v, out float h, out float s, out float l)
        {
            float r = (v >> 16 & 255) / 255f, g = (v >> 8 & 255) / 255f, b = (v & 255) / 255f;
            float hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b)), d = hi - lo;
            l = (hi + lo) / 2;
            if (d <= 0) { h = s = 0; return; }
            s = l > 0.5f ? d / (2 - hi - lo) : d / (hi + lo);
            h = hi == r ? (g - b) / d + (g < b ? 6 : 0) : hi == g ? (b - r) / d + 2 : (r - g) / d + 4;
        }

        static float HueTo(float p, float q, float t)
        {
            if (t < 0) t += 6; else if (t >= 6) t -= 6;
            return t < 1 ? p + (q - p) * t : t < 3 ? q : t < 4 ? p + (q - p) * (4 - t) : p;
        }

        public static uint FromHsl(float h, float s, float l)
        {
            if (s <= 0) { uint g = (uint)(l * 255 + 0.5f); return g << 16 | g << 8 | g; }
            float q = l < 0.5f ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            return (uint)(HueTo(p, q, h + 2) * 255 + 0.5f) << 16 | (uint)(HueTo(p, q, h) * 255 + 0.5f) << 8 | (uint)(HueTo(p, q, h - 2) * 255 + 0.5f);
        }

        static readonly string[] Channels = { "All colors", "Red", "Green", "Blue" };
        static readonly string[] HueRanges = { "All colors", "Reds", "Yellows", "Greens", "Cyans", "Blues", "Magentas" };

        static Adjusts()
        {
            Add("brightness", "Brightness/Contrast", delegate(Values v)
            {
                double b = v["b"] / 100, c = v["c"] / 100;
                // Brightness bends the midtones, so black stays black and white stays white.
                double gamma = Math.Pow(2, -b * 1.5), k = c >= 0 ? 1 + c * 2 : 1 + c;
                byte[] t = Table(delegate(double x) { return 0.5 + (Math.Pow(x, gamma) - 0.5) * k; });
                return Lut(t, t, t);
            }, Param.Num("b", "Brightness", -100, 100, 0), Param.Num("c", "Contrast", -100, 100, 0));

            Add("levels", "Levels", delegate(Values v)
            {
                double lo = v["inlo"] / 255, hi = Math.Max(lo + 1 / 255.0, v["inhi"] / 255), g = 1 / v["gamma"], a = v["outlo"] / 255, z = v["outhi"] / 255;
                return OnChannel(v.Int("ch"), Table(delegate(double x) { return a + (z - a) * Math.Pow(C1((x - lo) / (hi - lo)), g); }));
            }, Param.Pick("ch", "Channel", 0, Channels), Param.Num("inlo", "Shadows", 0, 253, 0), Param.Num("gamma", "Midtones", 0.1, 9.99, 1, 2, ""), Param.Num("inhi", "Highlights", 2, 255, 255),
                Param.Num("outlo", "Output black", 0, 255, 0), Param.Num("outhi", "Output white", 0, 255, 255));

            Add("curves", "Curves", delegate(Values v)
            {
                byte[] all = CurveTable(v.Text("c0")), r = CurveTable(v.Text("c1")), g = CurveTable(v.Text("c2")), b = CurveTable(v.Text("c3"));
                for (int i = 0; i < 256; i++) { r[i] = all[r[i]]; g[i] = all[g[i]]; b[i] = all[b[i]]; }
                return Lut(r, g, b);
            }, Param.Pick("ch", "Channel", 0, Channels), new Param { Key = "c0", Label = "Curve", Type = PType.Curve, TextDef = "0,0;255,255" }, new Param { Key = "c1", Type = PType.Curve, TextDef = "0,0;255,255" },
                new Param { Key = "c2", Type = PType.Curve, TextDef = "0,0;255,255" }, new Param { Key = "c3", Type = PType.Curve, TextDef = "0,0;255,255" });

            Add("exposure", "Exposure", delegate(Values v)
            {
                double m = Math.Pow(2, v["e"]), o = v["o"], g = 1 / v["g"];
                byte[] t = Table(delegate(double x) { return FromLinear(Math.Pow(Math.Max(0, ToLinear(x) * m + o), g)); });
                return Lut(t, t, t);
            }, Param.Num("e", "Exposure", -5, 5, 0, 2, ""), Param.Num("o", "Offset", -0.5, 0.5, 0, 3, ""), Param.Num("g", "Gamma", 0.1, 5, 1, 2, ""));

            Add("vibrance", "Vibrance", delegate(Values v)
            {
                float vib = (float)v["v"] / 100, sat = (float)v["s"] / 100;
                return delegate(uint* p, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint c = p[i];
                        int r = (int)(c >> 16 & 255), g = (int)(c >> 8 & 255), b = (int)(c & 255), hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
                        if (hi == lo) continue;
                        float s = (hi - lo) / (float)hi, y = r * 0.299f + g * 0.587f + b * 0.114f;
                        float k = (1 + sat) * (1 + vib * (vib > 0 ? (1 - s) * (1 - s) * 1.6f : 1 - s * 0.5f));     // muted colours change most
                        p[i] = (c & 0xFF000000) | (uint)Compositor.Clamp((int)(y + (r - y) * k + 0.5f)) << 16 | (uint)Compositor.Clamp((int)(y + (g - y) * k + 0.5f)) << 8 | (uint)Compositor.Clamp((int)(y + (b - y) * k + 0.5f));
                    }
                };
            }, Param.Num("v", "Vibrance", -100, 100, 0), Param.Num("s", "Saturation", -100, 100, 0));

            Add("huesat", "Hue/Saturation", delegate(Values v)
            {
                float dh = (float)v["h"] / 60, ds = (float)v["s"] / 100, dl = (float)v["l"] / 100;
                bool colorize = v.On("colorize");
                int range = v.Int("range");
                float ch = ((float)v["h"] + 360) % 360 / 60, cs = Math.Max(0, Math.Min(1, 0.25f + ds * 0.75f));
                return delegate(uint* p, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint c = p[i];
                        float h, s, l;
                        ToHsl(c, out h, out s, out l);
                        float w = 1;
                        if (colorize) { h = ch; s = cs; }
                        else
                        {
                            if (range > 0)
                            {
                                if (s <= 0) continue;
                                float d = Math.Abs(h - (range - 1)); if (d > 3) d = 6 - d;
                                w = d < 0.5f ? 1 : d < 1 ? (1 - d) * 2 : 0;
                                if (w <= 0) continue;
                            }
                            h += dh * w; if (h < 0) h += 6; else if (h >= 6) h -= 6;
                            s = ds > 0 ? Math.Min(1, s * (1 + ds * w * 2)) : s * (1 + ds * w);
                        }
                        l = dl > 0 ? l + (1 - l) * dl * w : l * (1 + dl * w);
                        p[i] = (c & 0xFF000000) | FromHsl(h, s, l);
                    }
                };
            }, Param.Pick("range", "Edit", 0, HueRanges), Param.Num("h", "Hue", -180, 180, 0, 0, "°"), Param.Num("s", "Saturation", -100, 100, 0), Param.Num("l", "Lightness", -100, 100, 0), Param.Bool("colorize", "Colorize", false));

            Add("balance", "Color Balance", delegate(Values v)
            {
                byte[][] t = new byte[3][];
                string[] axis = { "r", "g", "b" };
                for (int c = 0; c < 3; c++)
                {
                    double s = v["s" + axis[c]] / 100, m = v["m" + axis[c]] / 100, h = v["h" + axis[c]] / 100;
                    t[c] = Table(delegate(double x) { double lo = (1 - x) * (1 - x), hi = x * x, mid = 1 - lo - hi; return x + 0.35 * (s * lo * Math.Min(1, x * 6) + m * mid * 1.4 + h * hi * Math.Min(1, (1 - x) * 6)); });
                }
                PixelFn lut = Lut(t[0], t[1], t[2]);
                if (!v.On("keep")) return lut;
                return delegate(uint* p, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint c = p[i], d = c;
                        lut(&d, 1);
                        if (d == c) continue;
                        int y = ((int)(c >> 16 & 255) * 77 + (int)(c >> 8 & 255) * 151 + (int)(c & 255) * 28) >> 8;
                        p[i] = (c & 0xFF000000) | (Compositor.SetLum((int)(d >> 16 & 255), (int)(d >> 8 & 255), (int)(d & 255), y) & 0xFFFFFF);
                    }
                };
            }, Param.Note("Midtones"), Param.Num("mr", "Cyan – Red", -100, 100, 0), Param.Num("mg", "Magenta – Green", -100, 100, 0), Param.Num("mb", "Yellow – Blue", -100, 100, 0),
                Param.Note("Shadows"), Param.Num("sr", "Cyan – Red", -100, 100, 0), Param.Num("sg", "Magenta – Green", -100, 100, 0), Param.Num("sb", "Yellow – Blue", -100, 100, 0),
                Param.Note("Highlights"), Param.Num("hr", "Cyan – Red", -100, 100, 0), Param.Num("hg", "Magenta – Green", -100, 100, 0), Param.Num("hb", "Yellow – Blue", -100, 100, 0), Param.Bool("keep", "Preserve luminosity", true));

            Add("temperature", "Temperature/Tint", delegate(Values v)
            {
                double t = v["t"] / 100, g = v["g"] / 100;
                double r = 1 + 0.35 * t + 0.12 * g, gg = 1 - 0.18 * g, b = 1 - 0.35 * t + 0.12 * g, y = r * 0.299 + gg * 0.587 + b * 0.114;
                return Lut(Table(delegate(double x) { return FromLinear(ToLinear(x) * r / y); }), Table(delegate(double x) { return FromLinear(ToLinear(x) * gg / y); }), Table(delegate(double x) { return FromLinear(ToLinear(x) * b / y); }));
            }, Param.Num("t", "Cool – Warm", -100, 100, 0), Param.Num("g", "Green – Magenta", -100, 100, 0));

            Add("bw", "Black & White", delegate(Values v)
            {
                float[] w = { (float)v["r"] / 100, (float)v["y"] / 100, (float)v["g"] / 100, (float)v["c"] / 100, (float)v["b"] / 100, (float)v["m"] / 100, (float)v["r"] / 100 };
                bool tint = v.On("tint");
                float th, ts, tl;
                ToHsl(v.Color("tc"), out th, out ts, out tl);
                return delegate(uint* p, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint q = p[i];
                        int r = (int)(q >> 16 & 255), g = (int)(q >> 8 & 255), b = (int)(q & 255), hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
                        float y = lo;
                        if (hi > lo)
                        {
                            float h, s, l;
                            ToHsl(q, out h, out s, out l);
                            int k = Math.Min(5, (int)h);
                            float mid = r + g + b - hi - lo;
                            // Split the colour into a primary part and a secondary part, each with its own weight.
                            int major = hi == r ? 0 : hi == g ? 2 : 4, second = k == 0 || k == 1 ? 1 : k == 2 || k == 3 ? 3 : 5;
                            y = lo + (mid - lo) * w[second] + (hi - mid) * w[major];
                        }
                        uint o = (uint)Compositor.Clamp((int)(y + 0.5f));
                        p[i] = (q & 0xFF000000) | (tint ? FromHsl(th, ts, o / 255f) : o << 16 | o << 8 | o);
                    }
                };
            }, Param.Num("r", "Reds", -200, 300, 40), Param.Num("y", "Yellows", -200, 300, 60), Param.Num("g", "Greens", -200, 300, 40), Param.Num("c", "Cyans", -200, 300, 60), Param.Num("b", "Blues", -200, 300, 20), Param.Num("m", "Magentas", -200, 300, 80),
                Param.Bool("tint", "Tint", false), Param.Color("tc", "Tint color", 0xFFC8A878));

            Add("photofilter", "Photo Filter", delegate(Values v)
            {
                uint[] preset = { 0, 0xFFEC8A00, 0xFF006DFF, 0xFFAC7A33, 0xFF1AC91A, 0xFFE21C3C };
                uint c = v.Int("kind") == 0 ? v.Color("c") : preset[v.Int("kind")];
                double d = v["d"] / 100;
                double[] k = { (c >> 16 & 255) / 255.0, (c >> 8 & 255) / 255.0, (c & 255) / 255.0 };
                PixelFn lut = Lut(Table(delegate(double x) { return x * (1 - d + d * k[0]); }), Table(delegate(double x) { return x * (1 - d + d * k[1]); }), Table(delegate(double x) { return x * (1 - d + d * k[2]); }));
                return delegate(uint* p, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint q = p[i], e = q;
                        lut(&e, 1);
                        int y = ((int)(q >> 16 & 255) * 77 + (int)(q >> 8 & 255) * 151 + (int)(q & 255) * 28) >> 8;
                        p[i] = (q & 0xFF000000) | (Compositor.SetLum((int)(e >> 16 & 255), (int)(e >> 8 & 255), (int)(e & 255), y) & 0xFFFFFF);
                    }
                };
            }, Param.Pick("kind", "Filter", 1, "Custom color", "Warming", "Cooling", "Sepia", "Green", "Red"), Param.Color("c", "Color", 0xFFEC8A00), Param.Pct("d", "Density", 25));

            Add("mixer", "Channel Mixer", delegate(Values v)
            {
                int[] m = new int[9], k = new int[3];
                string rgb = "rgb";
                bool mono = v.On("mono");
                for (int o = 0; o < 3; o++) { for (int i = 0; i < 3; i++) m[o * 3 + i] = (int)(v["" + rgb[mono ? 0 : o] + rgb[i]] * 655.36); k[o] = (int)(v["k"] * 255 * 655.36) + 32768; }
                return delegate(uint* p, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint q = p[i];
                        int r = (int)(q >> 16 & 255), g = (int)(q >> 8 & 255), b = (int)(q & 255);
                        p[i] = (q & 0xFF000000) | (uint)Compositor.Clamp((r * m[0] + g * m[1] + b * m[2] + k[0]) >> 16) << 16
                            | (uint)Compositor.Clamp((r * m[3] + g * m[4] + b * m[5] + k[1]) >> 16) << 8 | (uint)Compositor.Clamp((r * m[6] + g * m[7] + b * m[8] + k[2]) >> 16);
                    }
                };
            }, Param.Note("Red output"), Param.Num("rr", "Red", -200, 200, 100), Param.Num("rg", "Green", -200, 200, 0), Param.Num("rb", "Blue", -200, 200, 0), Param.Note("Green output"), Param.Num("gr", "Red", -200, 200, 0), Param.Num("gg", "Green", -200, 200, 100), Param.Num("gb", "Blue", -200, 200, 0),
                Param.Note("Blue output"), Param.Num("br", "Red", -200, 200, 0), Param.Num("bg", "Green", -200, 200, 0), Param.Num("bb", "Blue", -200, 200, 100), Param.Num("k", "Constant", -100, 100, 0), Param.Bool("mono", "Monochrome (uses red output)", false));

            Add("selective", "Selective Color", delegate(Values v)
            {
                int range = v.Int("range");
                float c0 = (float)v["c"] / 100, m0 = (float)v["m"] / 100, y0 = (float)v["y"] / 100, k0 = (float)v["k"] / 100;
                return delegate(uint* p, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        uint q = p[i];
                        float h, s, l, w;
                        ToHsl(q, out h, out s, out l);
                        int hi = (int)Math.Max(q >> 16 & 255, Math.Max(q >> 8 & 255, q & 255)), lo = (int)Math.Min(q >> 16 & 255, Math.Min(q >> 8 & 255, q & 255));
                        if (range < 6) { float d = Math.Abs(h - range); if (d > 3) d = 6 - d; w = d >= 1 ? 0 : (1 - d) * (hi - lo) / 255f; }
                        else if (range == 6) w = lo > 127 ? (lo - 127) / 128f : 0;
                        else if (range == 7) w = 1 - (Math.Abs(hi - 127.5f) + Math.Abs(lo - 127.5f)) / 255f;
                        else w = hi < 128 ? (128 - hi) / 128f : 0;
                        if (w <= 0) continue;
                        float r = (q >> 16 & 255) - 255 * w * (c0 + k0), g = (q >> 8 & 255) - 255 * w * (m0 + k0), b = (q & 255) - 255 * w * (y0 + k0);
                        p[i] = (q & 0xFF000000) | (uint)Compositor.Clamp((int)(r + 0.5f)) << 16 | (uint)Compositor.Clamp((int)(g + 0.5f)) << 8 | (uint)Compositor.Clamp((int)(b + 0.5f));
                    }
                };
            }, Param.Pick("range", "Colors", 0, "Reds", "Yellows", "Greens", "Cyans", "Blues", "Magentas", "Whites", "Neutrals", "Blacks"), Param.Num("c", "Cyan", -100, 100, 0), Param.Num("m", "Magenta", -100, 100, 0), Param.Num("y", "Yellow", -100, 100, 0), Param.Num("k", "Black", -100, 100, 0));

            Add("gradientmap", "Gradient Map", delegate(Values v)
            {
                uint a = v.Color("a"), b = v.Color("b");
                bool rev = v.On("rev");
                uint[] t = new uint[256];
                for (int i = 0; i < 256; i++) { double f = (rev ? 255 - i : i) / 255.0; t[i] = (uint)B((a >> 16 & 255) * (1 - f) + (b >> 16 & 255) * f) << 16 | (uint)B((a >> 8 & 255) * (1 - f) + (b >> 8 & 255) * f) << 8 | B((a & 255) * (1 - f) + (b & 255) * f); }
                return delegate(uint* p, int n) { for (int i = 0; i < n; i++) { uint q = p[i]; p[i] = (q & 0xFF000000) | t[((q >> 16 & 255) * 77 + (q >> 8 & 255) * 151 + (q & 255) * 28) >> 8]; } };
            }, Param.Color("a", "Shadows", 0xFF10104A), Param.Color("b", "Highlights", 0xFFFFD27A), Param.Bool("rev", "Reverse", false));

            Add("posterize", "Posterize", delegate(Values v)
            {
                int k = v.Int("n");
                byte[] t = Table(delegate(double x) { return Math.Min(k - 1, Math.Floor(x * k)) / (k - 1); });
                return Lut(t, t, t);
            }, Param.Num("n", "Levels", 2, 64, 4));

            Add("threshold", "Threshold", delegate(Values v)
            {
                uint k = (uint)v.Int("t");
                return delegate(uint* p, int n) { for (int i = 0; i < n; i++) { uint q = p[i]; p[i] = (q & 0xFF000000) | (((q >> 16 & 255) * 77 + (q >> 8 & 255) * 151 + (q & 255) * 28) >> 8 >= k ? 0xFFFFFFu : 0); } };
            }, Param.Num("t", "Threshold", 1, 255, 128));

            Add("invert", "Invert", delegate(Values v) { return delegate(uint* p, int n) { for (int i = 0; i < n; i++) p[i] ^= 0xFFFFFF; }; });
            Add("desaturate", "Desaturate", delegate(Values v)
            {
                return delegate(uint* p, int n) { for (int i = 0; i < n; i++) { uint q = p[i], r = q >> 16 & 255, g = q >> 8 & 255, b = q & 255, y = (Math.Max(r, Math.Max(g, b)) + Math.Min(r, Math.Min(g, b))) / 2; p[i] = (q & 0xFF000000) | y << 16 | y << 8 | y; } };
            });
        }

        // ---- automatic corrections ------------------------------------------------------------------------

        public static int[][] Histogram(Raster r)
        {
            int[][] h = { new int[256], new int[256], new int[256], new int[256] };
            object gate = new object();
            Par.Rows(r.H, 64, Cancel.Never, delegate(int from, int to)
            {
                int[] a = new int[1024];
                fixed (uint* p = r.P)
                    for (long i = (long)from * r.W, end = (long)to * r.W; i < end; i++)
                    {
                        uint q = p[i];
                        if (q >> 24 < 128) continue;
                        uint cr = q >> 16 & 255, cg = q >> 8 & 255, cb = q & 255;
                        a[(cr * 77 + cg * 151 + cb * 28) >> 8]++; a[256 + cr]++; a[512 + cg]++; a[768 + cb]++;
                    }
                lock (gate) for (int i = 0; i < 1024; i++) h[i >> 8][i & 255] += a[i];
            });
            return h;
        }

        static void Ends(int[] h, double clip, out int lo, out int hi)
        {
            long total = 0, sum = 0;
            foreach (int v in h) total += v;
            long cut = (long)(total * clip);
            lo = 0; hi = 255;
            while (lo < 255 && (sum += h[lo]) <= cut) lo++;
            sum = 0;
            while (hi > 0 && (sum += h[hi]) <= cut) hi--;
            if (hi <= lo) { lo = 0; hi = 255; }
        }

        /// <param name="kind">0 contrast (all channels alike), 1 tone (each channel), 2 colour (each channel, and neutral midtones)</param>
        public static PixelFn Auto(Raster r, int kind)
        {
            int[][] h = Histogram(r);
            byte[][] t = new byte[3][];
            int lo, hi;
            double[] mean = new double[3];
            for (int c = 0; c < 3; c++)
            {
                Ends(h[kind == 0 ? 0 : c + 1], 0.001, out lo, out hi);
                int a = lo, z = hi;
                t[c] = Table(delegate(double x) { return (x * 255 - a) / (z - a); });
                long n = 0; double sum = 0;
                for (int i = 0; i < 256; i++) { n += h[c + 1][i]; sum += (double)h[c + 1][i] * t[c][i]; }
                mean[c] = n == 0 ? 0.5 : sum / n / 255;
            }
            if (kind == 2)
            {
                double all = C1((mean[0] + mean[1] + mean[2]) / 3);
                for (int c = 0; c < 3; c++)
                {
                    if (mean[c] < 0.02 || mean[c] > 0.98 || all < 0.02 || all > 0.98) continue;
                    double g = Math.Max(0.6, Math.Min(1.7, Math.Log(all) / Math.Log(mean[c])));
                    byte[] old = t[c];
                    t[c] = Table(delegate(double x) { return Math.Pow(old[(int)(x * 255 + 0.5)] / 255.0, g); });
                }
            }
            return Lut(t[0], t[1], t[2]);
        }

        public static PixelFn Equalize(Raster r)
        {
            int[] h = Histogram(r)[0];
            long total = 0, sum = 0;
            foreach (int v in h) total += v;
            byte[] t = new byte[256];
            for (int i = 0; i < 256; i++) { sum += h[i]; t[i] = total == 0 ? (byte)i : B(sum * 255.0 / total); }
            return Lut(t, t, t);
        }

        /// <summary>
        /// Turns a scanned colour negative into a positive: inverts each channel and removes the film's orange mask
        /// by stretching each channel on its own. The balance is measured from the middle of the picture, so a black
        /// scan border or the orange film edge does not throw it off. The stock (0 balanced, 1 Kodak 400,
        /// 2 Fujifilm 400, 3 cool blue) adds that look's characteristic warm or cool cast on top of the balanced result.
        /// </summary>
        public static PixelFn FilmNegative(Raster r) { return FilmNegative(r, 0); }

        public static PixelFn FilmNegative(Raster r, int stock)
        {
            // Histogram of the inverted value of each channel, taken from the central 60%.
            int x0 = r.W / 5, x1 = r.W - r.W / 5, y0 = r.H / 5, y1 = r.H - r.H / 5;
            if (x1 <= x0 || y1 <= y0) { x0 = 0; x1 = r.W; y0 = 0; y1 = r.H; }
            long[] hr = new long[256], hg = new long[256], hb = new long[256];
            long tot = 0;
            fixed (uint* p = r.P)
                for (int y = y0; y < y1; y++)
                {
                    long row = (long)y * r.W;
                    for (int x = x0; x < x1; x++)
                    {
                        uint q = p[row + x];
                        if (q >> 24 < 128) continue;
                        hr[255 - (int)(q >> 16 & 255)]++; hg[255 - (int)(q >> 8 & 255)]++; hb[255 - (int)(q & 255)]++; tot++;
                    }
                }
            if (tot == 0) return delegate(uint* p, int n) { for (int i = 0; i < n; i++) p[i] ^= 0xFFFFFF; };
            int rl, rh, gl, gh, bl, bh;
            Span(hr, tot, 0.002, out rl, out rh); Span(hg, tot, 0.002, out gl, out gh); Span(hb, tot, 0.002, out bl, out bh);
            const double gamma = 1.06;     // a gentle midtone lift, the way a print from a negative is made
            const double contrast = 0.18;  // soft S-curve, for the punch a printed photo has
            // A look's characteristic cast, applied as channel gains. Pure white stays white (clamps to 255);
            // only the midtones lean. Kodak 400 runs warm and golden, Fujifilm 400 cool and green, cool blue
            // a stronger blue cast with the green pulled back (matched to a hand-tuned reference scan).
            double gr = 1, gg = 1, gb = 1;
            if (stock == 1) { gr = 1.05; gg = 1.00; gb = 0.95; }
            else if (stock == 2) { gr = 0.97; gg = 1.015; gb = 1.04; }
            else if (stock == 3) { gr = 1.11; gg = 0.95; gb = 1.07; }
            return Lut(NegLut(rl, rh, gamma, contrast, gr), NegLut(gl, gh, gamma, contrast, gg), NegLut(bl, bh, gamma, contrast, gb));
        }

        static void Span(long[] h, long total, double clip, out int lo, out int hi)
        {
            long cut = (long)(total * clip), sum = 0;
            lo = 0; hi = 255;
            while (lo < 255 && (sum += h[lo]) <= cut) lo++;
            sum = 0;
            while (hi > 0 && (sum += h[hi]) <= cut) hi--;
            if (hi <= lo) { lo = 0; hi = 255; }
        }

        static byte[] NegLut(int lo, int hi, double gamma, double contrast, double gain)
        {
            if (hi <= lo) hi = lo + 1;
            double g = 1 / gamma;
            byte[] t = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                double x = Math.Pow(C1((255 - i - lo) / (double)(hi - lo)), g);
                double s = x * x * (3 - 2 * x);         // smoothstep: lifts lights, deepens darks, no clipping
                t[i] = B(255 * (x + (s - x) * contrast) * gain);
            }
            return t;
        }
    }
}
