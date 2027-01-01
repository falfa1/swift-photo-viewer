using System;
using System.Collections.Generic;
using System.Drawing;

namespace SwiftPhoto.Editing
{
    /// <summary>Whole-picture and whole-layer commands. Each takes a state and returns a new one.</summary>
    internal static unsafe class Ops
    {
        // ---- running pixel work on the current layer, within the selection -----------------------------------

        /// <summary>Runs fn on the current layer (or its mask) and blends the result in through the selection.</summary>
        public static DocState OnPixels(DocState s, int margin, Cancel c, Func<Raster, Raster> fn)
        {
            Layer l = s.Current;
            Rectangle area = s.SelArea;
            if (l == null || area.IsEmpty) return s;
            bool mask = s.OnMask && l.Mask != null;
            if (!mask && l.Adjust != null) return s;
            Rectangle wide = s.Sel == null ? area : Rectangle.Intersect(s.Area, Rectangle.Inflate(area, margin, margin));
            Rectangle local = wide; local.Offset(-l.X, -l.Y);
            Raster src;
            if (mask) { byte[] m = l.Mask.Read(local); src = new Raster(wide.Width, wide.Height); for (int i = 0; i < m.Length; i++) src.P[i] = 0xFF000000u | (uint)m[i] * 0x10101; }
            else src = l.ToRaster(wide);
            Raster r = fn(src);
            if (r == null || c.Stop) return null;
            if (s.Sel != null) r = Through(src, r, s.Sel.Read(wide), c);
            if (!mask) return s.WithCurrent(l.WithRaster(wide, r));
            byte[] o = new byte[r.P.Length];
            for (int i = 0; i < o.Length; i++) o[i] = (byte)(r.P[i] >> 8);
            Layer n = l.Clone(); n.Mask = l.Mask.With(local, o);
            return s.WithCurrent(n);
        }

        /// <summary>Mixes two rasters by a mask.</summary>
        static Raster Through(Raster a, Raster b, byte[] m, Cancel c)
        {
            Raster o = new Raster(a.W, a.H);
            Par.Rows(a.H, c, delegate(int from, int to)
            {
                for (int i = from * a.W; i < to * a.W; i++)
                {
                    uint k = m[i];
                    if (k == 0) { o.P[i] = a.P[i]; continue; }
                    if (k == 255) { o.P[i] = b.P[i]; continue; }
                    uint p = Compositor.Multiply(a.P[i]), q = Compositor.Multiply(b.P[i]), ik = 255 - k;
                    o.P[i] = Compositor.Unmultiply(Compositor.Div255((p >> 24) * ik + (q >> 24) * k) << 24 | Compositor.Div255((p >> 16 & 255) * ik + (q >> 16 & 255) * k) << 16 | Compositor.Div255((p >> 8 & 255) * ik + (q >> 8 & 255) * k) << 8 | Compositor.Div255((p & 255) * ik + (q & 255) * k));
                }
            });
            return o;
        }

        public static DocState Filter(DocState s, FilterDef f, Values v, Cancel c)
        {
            v = v.Checked(f.Params);
            return OnPixels(s, f.Margin(v), c, delegate(Raster r) { return f.Run(r, v, c); });
        }

        public static DocState Recolor(DocState s, PixelFn fn, Cancel c)
        {
            return OnPixels(s, 0, c, delegate(Raster r)
            {
                Raster o = new Raster(r.W, r.H, (uint[])r.P.Clone());
                Par.Rows(r.H, c, delegate(int from, int to) { fixed (uint* p = o.P) for (int y = from; y < to; y++) fn(p + (long)y * r.W, r.W); });
                return o;
            });
        }

        // ---- filling -----------------------------------------------------------------------------------------------

        public static DocState Fill(DocState s, uint color, int opacity, Blend mode, Cancel c)
        {
            return OnPixels(s, 0, c, delegate(Raster r)
            {
                Raster o = new Raster(r.W, r.H);
                Par.Rows(r.H, c, delegate(int from, int to)
                {
                    uint[] line = new uint[r.W];
                    for (int i = 0; i < line.Length; i++) line[i] = color | 0xFF000000;
                    fixed (uint* src = line) fixed (uint* p = r.P) fixed (uint* q = o.P)
                        for (int y = from; y < to; y++)
                        {
                            uint* a = p + (long)y * r.W, d = q + (long)y * r.W;
                            for (int x = 0; x < r.W; x++) d[x] = Compositor.Multiply(a[x]);
                            Compositor.Span(d, src, null, r.W, opacity, mode, false);
                            for (int x = 0; x < r.W; x++) d[x] = Compositor.Unmultiply(d[x]);
                        }
                });
                return o;
            });
        }

        public static DocState Clear(DocState s) { return OnPixels(s, 0, Cancel.Never, delegate(Raster r) { return new Raster(r.W, r.H); }); }

        /// <summary>Paints over the selection with matching surroundings.</summary>
        public static DocState ContentFill(DocState s, Cancel c)
        {
            Rectangle hole = s.SelArea;
            if (s.Sel == null || hole.IsEmpty) return s;
            int margin = Math.Max(48, Math.Min(900, Math.Max(hole.Width, hole.Height)));
            return OnPixels(s, margin, c, delegate(Raster r)
            {
                Rectangle wide = Rectangle.Intersect(s.Area, Rectangle.Inflate(hole, margin, margin));
                byte[] m = s.Sel.Read(wide);
                for (int i = 0; i < m.Length; i++) m[i] = m[i] > 8 ? (byte)255 : (byte)0;
                return Patch.Fill(r, m, c);
            });
        }

        public static readonly string[] Gradients = { "Linear", "Radial", "Angle", "Reflected", "Diamond" };

        public static DocState Gradient(DocState s, PointF a, PointF b, int kind, uint c0, uint c1, bool fade, bool reverse, int opacity, Blend mode, Cancel c)
        {
            if (reverse) { uint t = c0; c0 = c1; c1 = t; }
            double dx = b.X - a.X, dy = b.Y - a.Y, len2 = Math.Max(0.01, dx * dx + dy * dy), len = Math.Sqrt(len2), turn = Math.Atan2(dy, dx);
            Rectangle area = s.SelArea;
            return OnPixels(s, 0, c, delegate(Raster r)
            {
                Raster o = new Raster(r.W, r.H);
                Par.Rows(r.H, c, delegate(int from, int to)
                {
                    uint[] line = new uint[r.W];
                    fixed (uint* src = line) fixed (uint* p = r.P) fixed (uint* q = o.P)
                        for (int y = from; y < to; y++)
                        {
                            for (int x = 0; x < r.W; x++)
                            {
                                double px = area.X + x + 0.5 - a.X, py = area.Y + y + 0.5 - a.Y, u = (px * dx + py * dy) / len2, v = (py * dx - px * dy) / len2, t;
                                switch (kind) { case 1: t = Math.Sqrt(px * px + py * py) / len; break; case 2: t = (Math.Atan2(py, px) - turn) / (2 * Math.PI); t -= Math.Floor(t); break; case 3: t = Math.Abs(u); break; case 4: t = Math.Abs(u) + Math.Abs(v); break; default: t = u; break; }
                                t = Math.Max(0, Math.Min(1, t));
                                // A little noise hides the steps between neighbouring shades.
                                uint h = (uint)(x * 1664525 + y * 22695477); h ^= h >> 13; h *= 1274126177; double j = ((h >> 24) / 255.0 - 0.5);
                                uint al = fade ? (uint)Compositor.Clamp((int)((1 - t) * 255 + 0.5 + j)) : 255;
                                src[x] = al << 24 | (uint)Compositor.Clamp((int)(Mix(c0 >> 16, c1 >> 16, fade ? 0 : t) + 0.5 + j)) << 16 | (uint)Compositor.Clamp((int)(Mix(c0 >> 8, c1 >> 8, fade ? 0 : t) + 0.5 + j)) << 8 | (uint)Compositor.Clamp((int)(Mix(c0, c1, fade ? 0 : t) + 0.5 + j));
                            }
                            uint* oa = p + (long)y * r.W, d = q + (long)y * r.W;
                            for (int x = 0; x < r.W; x++) d[x] = Compositor.Multiply(oa[x]);
                            Compositor.Span(d, src, null, r.W, opacity, mode, false);
                            for (int x = 0; x < r.W; x++) d[x] = Compositor.Unmultiply(d[x]);
                        }
                });
                return o;
            });
        }
        static double Mix(uint a, uint b, double t) { return (a & 255) + ((int)(b & 255) - (int)(a & 255)) * t; }

        // ---- layers ---------------------------------------------------------------------------------------------------

        public static string FreeName(DocState s, string stem)
        {
            for (int i = 1; ; i++) { string n = stem + " " + i; bool used = false; foreach (Layer l in s.Layers) used |= l.Name == n; if (!used) return n; }
        }

        /// <summary>Lays one raster over another.</summary>
        public static Raster Over(Raster under, Raster top)
        {
            Raster o = new Raster(under.W, under.H);
            Par.Rows(o.H, Cancel.Never, delegate(int from, int to)
            {
                fixed (uint* a = under.P) fixed (uint* b = top.P) fixed (uint* q = o.P)
                    for (int y = from; y < to; y++)
                    {
                        uint* d = q + (long)y * o.W, s = a + (long)y * o.W;
                        for (int x = 0; x < o.W; x++) d[x] = Compositor.Multiply(s[x]);
                        Compositor.Span(d, b + (long)y * o.W, null, o.W, 100, Blend.Normal, false);
                        for (int x = 0; x < o.W; x++) d[x] = Compositor.Unmultiply(d[x]);
                    }
            });
            return o;
        }

        /// <summary>Merges layers from..to (inclusive) into one.</summary>
        public static DocState Merge(DocState s, int from, int to, string name)
        {
            DocState part = s.Clone();
            part.Layers = new Layer[to - from + 1];
            Array.Copy(s.Layers, from, part.Layers, 0, part.Layers.Length);
            if (part.Layers[0].Clip) { part.Layers[0] = part.Layers[0].Clone(); part.Layers[0].Clip = false; }
            Rectangle area = s.Area;
            bool adjusts = false;
            foreach (Layer l in part.Layers) { adjusts |= l.Adjust != null; if (l.Visible && l.Adjust == null && !l.Bounds.IsEmpty) area = Rectangle.Union(area, l.Bounds); }
            Layer m = Layer.FromRaster(name, area, Compositor.Flatten(part, area));
            m.Clip = s.Layers[from].Clip && from > 0;
            List<Layer> list = new List<Layer>(s.Layers);
            list.RemoveRange(from, to - from + 1);
            list.Insert(from, m);
            DocState r = s.Clone();
            r.Layers = list.ToArray(); r.Active = from; r.OnMask = false;
            return r;
        }

        /// <summary>Merging only looks right if the lower layer's own mode and opacity are baked in, so those are kept on the result.</summary>
        public static DocState MergeDown(DocState s)
        {
            int i = s.Active;
            if (i < 1 || s.Layers[i - 1].Adjust != null) return s;
            Layer under = s.Layers[i - 1];
            if (under.Mode == Blend.Normal && under.Opacity == 100) return Merge(s, i - 1, i, under.Name);
            DocState t = s.Clone();
            t.Layers = (Layer[])s.Layers.Clone();
            Layer plain = under.Clone(); plain.Mode = Blend.Normal; plain.Opacity = 100;
            t.Layers[i - 1] = plain;
            DocState r = Merge(t, i - 1, i, under.Name);
            Layer m = r.Layers[i - 1].Clone(); m.Mode = under.Mode; m.Opacity = under.Opacity;
            return r.WithLayer(i - 1, m);
        }

        public static DocState FlattenAll(DocState s)
        {
            DocState r = s.Clone();
            Raster f = Compositor.Flatten(s, s.Area);
            Par.Rows(f.H, Cancel.Never, delegate(int from, int to) { for (int i = from * f.W; i < to * f.W; i++) { uint p = f.P[i], a = p >> 24; if (a != 255) f.P[i] = 0xFF000000 | Compositor.Div255((p >> 16 & 255) * a + 255 * (255 - a)) << 16 | Compositor.Div255((p >> 8 & 255) * a + 255 * (255 - a)) << 8 | Compositor.Div255((p & 255) * a + 255 * (255 - a)); } });
            r.Layers = new Layer[] { Layer.FromRaster("Background", s.Area, f) };
            r.Active = 0; r.OnMask = false;
            return r;
        }

        /// <summary>Copies the selected part of the current layer (or of everything) as a new layer, trimmed to what is there.</summary>
        public static Layer CopyOut(DocState s, bool merged)
        {
            Rectangle area = s.SelArea;
            Layer l = s.Current;
            if (area.IsEmpty || (!merged && (l == null || l.Adjust != null))) return null;
            if (!merged && s.Sel == null) { if (l.Bounds.IsEmpty) return null; area = l.Bounds; }
            Raster r = merged ? Compositor.Flatten(s, area) : l.ToRaster(area);
            if (s.Sel != null)
            {
                byte[] m = s.Sel.Read(area);
                for (int i = 0; i < m.Length; i++) { uint a = Compositor.Div255((r.P[i] >> 24) * m[i]); r.P[i] = a == 0 ? 0 : a << 24 | (r.P[i] & 0xFFFFFF); }
            }
            Layer n = Layer.FromRaster("Copy", area, r);
            return n.Px.Bounds().IsEmpty ? null : n;
        }

        public static DocState MaskFromSelection(DocState s, bool hide)
        {
            Layer l = s.Current.Clone();
            MaskMap sel = s.Sel;
            if (sel == null) l.Mask = hide ? MaskMap.None : MaskMap.All;
            else
            {
                byte[] m = sel.Read(s.Area);
                if (hide) for (int i = 0; i < m.Length; i++) m[i] = (byte)(255 - m[i]);
                l.Mask = (hide ? MaskMap.All : MaskMap.None).With(new Rectangle(-l.X, -l.Y, s.W, s.H), m);
            }
            l.MaskOn = true;
            DocState r = s.WithCurrent(l);
            r.Sel = null; r.OnMask = true;
            return r;
        }

        public static DocState ApplyMask(DocState s)
        {
            Layer l = s.Current.Clone();
            MaskMap m = l.Mask;
            l.Px = l.Px.Each(delegate(uint[] t, int x, int y)
            {
                byte[] k = m.Read(new Rectangle(x, y, Tile.Size, Tile.Size));
                for (int i = 0; i < t.Length; i++) { uint a = Compositor.Div255((t[i] >> 24) * k[i]); t[i] = a == 0 ? 0 : a << 24 | (t[i] & 0xFFFFFF); }
            });
            l.Mask = null; l.Text = null;
            DocState r = s.WithCurrent(l); r.OnMask = false;
            return r;
        }

        /// <param name="kind">0 drop shadow, 1 outer glow, 2 stroke, 3 inner shadow, 4 bevel</param>
        public static DocState Effect(DocState s, int kind, Values v, Cancel c)
        {
            Layer l = s.Current;
            Rectangle b = l.Bounds;
            if (b.IsEmpty) return s;
            double size = v["size"], dist = v["dist"], ang = v["angle"] * Math.PI / 180;
            int pad = (int)(size * 3 + dist) + 4, dx = (int)Math.Round(-Math.Cos(ang) * dist), dy = (int)Math.Round(Math.Sin(ang) * dist);
            Rectangle area = Rectangle.Intersect(Rectangle.Inflate(b, pad, pad), Rectangle.Inflate(s.Area, 400, 400));
            if (area.Width <= 0 || area.Height <= 0) return s;
            int w = area.Width, h = area.Height;
            Raster src = l.ToRaster(area);
            byte[] a = new byte[w * h];
            for (int i = 0; i < a.Length; i++) a[i] = (byte)(src.P[i] >> 24);
            if (l.Mask != null && l.MaskOn) { Rectangle local = area; local.Offset(-l.X, -l.Y); byte[] m = l.Mask.Read(local); for (int i = 0; i < a.Length; i++) a[i] = (byte)Compositor.Div255((uint)a[i] * m[i]); }
            Raster o = new Raster(w, h);
            uint color = v.Color("color") & 0xFFFFFF;
            Blend mode = Blend.Normal;
            bool above = false;
            byte[] shape;
            if (kind == 2)
            {
                int where = v.Int("where");
                float[] outside = Distance.To(a, w, h, true, c), inside = Distance.To(a, w, h, false, c);
                shape = new byte[a.Length];
                double reachOut = where == 0 ? size : where == 1 ? size / 2 : 0, reachIn = where == 2 ? size : where == 1 ? size / 2 : 0;
                for (int i = 0; i < shape.Length; i++) shape[i] = (byte)Compositor.Clamp((int)(Math.Min(reachOut + 0.5 - outside[i], where == 0 ? 1 : reachIn + 0.5 - inside[i]) * 255));
                above = where != 0;
            }
            else if (kind == 4)
            {
                byte[] soft = Blur.Mask(a, w, h, Math.Max(0.5, size / 2), c);
                if (soft == null) return null;
                int ex = (int)Math.Round(Math.Cos(ang) * Math.Max(1, size / 2)), ey = (int)Math.Round(-Math.Sin(ang) * Math.Max(1, size / 2));
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int p = soft[Math.Max(0, Math.Min(h - 1, y - ey)) * w + Math.Max(0, Math.Min(w - 1, x - ex))], q = soft[Math.Max(0, Math.Min(h - 1, y + ey)) * w + Math.Max(0, Math.Min(w - 1, x + ex))], e = p - q;
                        uint al = Compositor.Div255((uint)Math.Min(255, Math.Abs(e) * 3 / 2) * a[y * w + x]);
                        if (al != 0) o.P[y * w + x] = al << 24 | (e > 0 ? 0xFFFFFFu : 0u);
                    }
                shape = null; above = true;
            }
            else
            {
                byte[] moved = new byte[a.Length];
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int sx = x - dx, sy = y - dy; byte q = sx < 0 || sy < 0 || sx >= w || sy >= h ? (byte)0 : a[sy * w + sx]; moved[y * w + x] = kind == 3 ? (byte)(255 - q) : q; }
                shape = Blur.Mask(moved, w, h, Math.Max(0.3, size / 2), c);
                if (shape == null) return null;
                if (kind == 1) { for (int i = 0; i < shape.Length; i++) shape[i] = (byte)Math.Min(255, shape[i] * 2); mode = Blend.Screen; }
                if (kind == 0) mode = Blend.Multiply;
                if (kind == 3) { for (int i = 0; i < shape.Length; i++) shape[i] = (byte)Compositor.Div255((uint)shape[i] * a[i]); above = true; mode = Blend.Multiply; }
            }
            if (c.Stop) return null;
            if (shape != null) for (int i = 0; i < shape.Length; i++) if (shape[i] != 0) o.P[i] = (uint)shape[i] << 24 | color;
            string[] names = { "shadow", "glow", "stroke", "inner shadow", "bevel" };
            Layer e2 = Layer.FromRaster(l.Name + " " + names[kind], area, o);
            e2.Mode = mode; e2.Opacity = v.Int("opacity");
            DocState r = s.Insert(above ? s.Active + 1 : s.Active, e2);
            r.Active = above ? s.Active : s.Active + 1;         // stay on the layer itself
            return r;
        }

        /// <summary>Draws along the edge of the selection.</summary>
        public static DocState StrokeSelection(DocState s, double width, uint color, int opacity, Cancel c)
        {
            if (s.Sel == null) return s;
            DocState t = s.Clone();
            t.Sel = Selection.Border(s, width, c);
            if (t.Sel == null || c.Stop) return null;
            t = Fill(t, color, opacity, Blend.Normal, c);
            if (t == null) return null;
            t = t.Clone(); t.Sel = s.Sel;
            return t;
        }

        /// <param name="how">0 left, 1 centre, 2 right, 3 top, 4 middle, 5 bottom</param>
        public static DocState Align(DocState s, int how)
        {
            Layer l = s.Current;
            Rectangle b = l.Bounds, to = s.SelArea;
            if (b.IsEmpty) return s;
            l = l.Clone();
            switch (how)
            {
                case 0: l.X += to.Left - b.Left; break;
                case 1: l.X += to.Left + (to.Width - b.Width) / 2 - b.Left; break;
                case 2: l.X += to.Right - b.Right; break;
                case 3: l.Y += to.Top - b.Top; break;
                case 4: l.Y += to.Top + (to.Height - b.Height) / 2 - b.Top; break;
                case 5: l.Y += to.Bottom - b.Bottom; break;
            }
            return s.WithCurrent(l);
        }

        /// <summary>Cuts away empty borders: transparent ones, or ones in the colour of the top left corner.</summary>
        public static DocState Trim(DocState s)
        {
            Raster f = Compositor.Flatten(s, s.Area);
            uint key = f.P[0];
            bool clear = key >> 24 < 8;
            int l = s.W, t = s.H, r = -1, b = -1;
            for (int y = 0; y < s.H; y++)
                for (int x = 0; x < s.W; x++)
                {
                    uint p = f.P[y * s.W + x];
                    bool empty = clear ? p >> 24 < 8 : p >> 24 >= 8 && Math.Abs((int)(p >> 16 & 255) - (int)(key >> 16 & 255)) < 10 && Math.Abs((int)(p >> 8 & 255) - (int)(key >> 8 & 255)) < 10 && Math.Abs((int)(p & 255) - (int)(key & 255)) < 10;
                    if (empty) continue;
                    if (x < l) l = x; if (x > r) r = x; if (y < t) t = y; if (y > b) b = y;
                }
            return r < l ? s : Geometry.Crop(s, Rectangle.FromLTRB(l, t, r + 1, b + 1), false);
        }

        public static DocState RevealAll(DocState s)
        {
            Rectangle a = s.Area;
            foreach (Layer l in s.Layers) if (!l.Bounds.IsEmpty) a = Rectangle.Union(a, l.Bounds);
            return a == s.Area ? s : Geometry.Crop(s, a, false);
        }
    }
}
