using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace SwiftPhoto.Editing
{
    /// <summary>Lets a long calculation be abandoned when its result is no longer wanted.</summary>
    internal sealed class Cancel
    {
        public volatile bool Stop;
        public static Cancel Never { get { return new Cancel(); } }
    }

    internal static class Par
    {
        /// <summary>Runs body(from, to) over bands of rows on every core.</summary>
        public static void Rows(int count, Cancel cancel, Action<int, int> body) { Rows(count, 0, cancel, body); }

        public static void Rows(int count, int bandSize, Cancel cancel, Action<int, int> body)
        {
            if (count <= 0) return;
            int size = bandSize > 0 ? bandSize : Math.Max(4, Math.Min(64, count / (Environment.ProcessorCount * 4) + 1));
            int bands = (count + size - 1) / size;
            if (bands == 1) { if (!cancel.Stop) body(0, count); return; }
            Parallel.For(0, bands, delegate(int b) { if (!cancel.Stop) body(b * size, Math.Min(count, (b + 1) * size)); });
        }
    }

    internal static class Tile
    {
        public const int Shift = 7, Size = 128, Mask = 127, Count = Size * Size;   // 64 KB, below the large-object limit
        public static long Key(int tx, int ty) { return ((long)ty << 32) | (uint)tx; }
        public static int X(long key) { return (int)key; }
        public static int Y(long key) { return (int)(key >> 32); }
        /// <summary>Tiles touched by a rectangle, as a rectangle counted in tiles.</summary>
        public static Rectangle Cover(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) return Rectangle.Empty;
            return Rectangle.FromLTRB(r.Left >> Shift, r.Top >> Shift, ((r.Right - 1) >> Shift) + 1, ((r.Bottom - 1) >> Shift) + 1);
        }
    }

    /// <summary>A plain block of pixels: 32-bit BGRA, colour not multiplied by alpha.</summary>
    internal sealed class Raster
    {
        public readonly int W, H;
        public readonly uint[] P;
        public Raster(int w, int h) { W = w; H = h; P = new uint[checked(w * h)]; }
        public Raster(int w, int h, uint[] p) { W = w; H = h; P = p; if (p.Length < (long)w * h) throw new ArgumentException(); }
    }

    /// <summary>
    /// Pixels of a layer, kept in tiles of 128 x 128. Once finished (Done) a map never changes; editing makes a
    /// new map that shares every tile it did not touch. That is what makes undo cheap and lets previews and
    /// recovery copies run on other threads without locks.
    /// </summary>
    internal sealed unsafe class PixelMap
    {
        readonly Dictionary<long, uint[]> tiles;
        HashSet<long> mine;
        bool boundsKnown;
        Rectangle bounds;

        public static readonly PixelMap Empty = new PixelMap(new Dictionary<long, uint[]>());
        PixelMap(Dictionary<long, uint[]> t) { tiles = t; }

        public IEnumerable<KeyValuePair<long, uint[]>> Tiles { get { return tiles; } }
        public int Count { get { return tiles.Count; } }
        public uint[] Get(int tx, int ty) { uint[] t; tiles.TryGetValue(Tile.Key(tx, ty), out t); return t; }

        public PixelMap Edit() { PixelMap m = new PixelMap(new Dictionary<long, uint[]>(tiles)); m.mine = new HashSet<long>(); return m; }
        public PixelMap Done() { mine = null; return this; }

        /// <summary>A tile that may be written to. Not for use from several threads at once.</summary>
        public uint[] Write(int tx, int ty)
        {
            if (mine == null) throw new InvalidOperationException("finished map");
            long k = Tile.Key(tx, ty);
            uint[] t;
            if (!tiles.TryGetValue(k, out t)) t = new uint[Tile.Count];
            else if (mine.Contains(k)) return t;
            else t = (uint[])t.Clone();
            tiles[k] = t;
            mine.Add(k);
            return t;
        }

        public void Set(int tx, int ty, uint[] t)
        {
            if (mine == null) throw new InvalidOperationException("finished map");
            long k = Tile.Key(tx, ty);
            if (t == null) tiles.Remove(k); else tiles[k] = t;
            mine.Add(k);
        }

        /// <summary>Smallest rectangle holding every pixel that is not fully transparent.</summary>
        public Rectangle Bounds()
        {
            if (boundsKnown) return bounds;
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            foreach (KeyValuePair<long, uint[]> kv in tiles)
            {
                int ox = Tile.X(kv.Key) * Tile.Size, oy = Tile.Y(kv.Key) * Tile.Size;
                if (ox >= l && oy >= t && ox + Tile.Size <= r && oy + Tile.Size <= b) continue;
                fixed (uint* p = kv.Value)
                    for (int y = 0; y < Tile.Size; y++)
                    {
                        uint* row = p + y * Tile.Size;
                        int a = 0, z = Tile.Size - 1;
                        while (a < Tile.Size && row[a] >> 24 == 0) a++;
                        if (a == Tile.Size) continue;
                        while (row[z] >> 24 == 0) z--;
                        l = Math.Min(l, ox + a); r = Math.Max(r, ox + z + 1); t = Math.Min(t, oy + y); b = Math.Max(b, oy + y + 1);
                    }
            }
            bounds = l == int.MaxValue ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r, b);
            if (mine == null) boundsKnown = true;
            return bounds;
        }

        /// <summary>Copies an area out. Missing pixels come out transparent. Returns false if nothing is there at all.</summary>
        public bool Read(Rectangle r, uint* dst, int stride)
        {
            bool any = false;
            Rectangle c = Tile.Cover(r);
            for (int ty = c.Top; ty < c.Bottom; ty++)
                for (int tx = c.Left; tx < c.Right; tx++)
                {
                    Rectangle part = Rectangle.Intersect(r, new Rectangle(tx * Tile.Size, ty * Tile.Size, Tile.Size, Tile.Size));
                    uint[] t = Get(tx, ty);
                    uint* d = dst + (long)(part.Y - r.Y) * stride + part.X - r.X;
                    if (t == null) { for (int y = 0; y < part.Height; y++, d += stride) for (int x = 0; x < part.Width; x++) d[x] = 0; continue; }
                    any = true;
                    fixed (uint* p = t)
                    {
                        uint* s = p + (part.Y & Tile.Mask) * Tile.Size + (part.X & Tile.Mask);
                        for (int y = 0; y < part.Height; y++, d += stride, s += Tile.Size) Buffer.MemoryCopy(s, d, part.Width * 4, part.Width * 4);
                    }
                }
            return any;
        }

        /// <summary>A new map with this area replaced.</summary>
        public PixelMap With(Rectangle r, Raster src)
        {
            Rectangle c = Tile.Cover(r);
            uint[][] made = new uint[c.Width * c.Height][];
            Par.Rows(made.Length, 1, Cancel.Never, delegate(int from, int to)
            {
                for (int i = from; i < to; i++)
                {
                    int tx = c.Left + i % c.Width, ty = c.Top + i / c.Width;
                    Rectangle part = Rectangle.Intersect(r, new Rectangle(tx * Tile.Size, ty * Tile.Size, Tile.Size, Tile.Size));
                    uint[] old = Get(tx, ty), t = old == null || part.Width * part.Height == Tile.Count ? new uint[Tile.Count] : (uint[])old.Clone();
                    uint any = 0;
                    fixed (uint* p = t) fixed (uint* sp = src.P)
                    {
                        for (int y = part.Top; y < part.Bottom; y++)
                        {
                            uint* s = sp + (long)(y - r.Y) * src.W + part.X - r.X, d = p + (y & Tile.Mask) * Tile.Size + (part.X & Tile.Mask);
                            for (int x = 0; x < part.Width; x++) { uint v = s[x]; d[x] = v >> 24 == 0 ? 0 : v; }
                        }
                        for (int k = 0; k < Tile.Count; k++) any |= p[k];
                    }
                    made[i] = any == 0 ? null : t;
                }
            });
            PixelMap m = Edit();
            for (int i = 0; i < made.Length; i++) m.Set(c.Left + i % c.Width, c.Top + i / c.Width, made[i]);
            return m.Done();
        }

        /// <summary>A new map with fn run over every tile: fn(tile, x, y of the tile's corner).</summary>
        public PixelMap Each(Action<uint[], int, int> fn)
        {
            KeyValuePair<long, uint[]>[] list = new List<KeyValuePair<long, uint[]>>(tiles).ToArray();
            uint[][] made = new uint[list.Length][];
            Par.Rows(list.Length, 1, Cancel.Never, delegate(int from, int to)
            {
                for (int i = from; i < to; i++) { made[i] = (uint[])list[i].Value.Clone(); fn(made[i], Tile.X(list[i].Key) * Tile.Size, Tile.Y(list[i].Key) * Tile.Size); }
            });
            PixelMap m = Empty.Edit();
            for (int i = 0; i < list.Length; i++) m.Set(Tile.X(list[i].Key), Tile.Y(list[i].Key), made[i]);
            return m.Done();
        }

        public static PixelMap From(Rectangle r, Raster src) { return Empty.With(r, src); }
    }

    /// <summary>One byte per pixel in the same kind of tiles. Used for selections and layer masks.</summary>
    internal sealed unsafe class MaskMap
    {
        readonly Dictionary<long, byte[]> tiles;
        HashSet<long> mine;
        public readonly byte Outside;       // value wherever there is no tile
        bool boundsKnown;
        Rectangle bounds;

        public static readonly MaskMap None = new MaskMap(0), All = new MaskMap(255);
        MaskMap(byte outside) { tiles = new Dictionary<long, byte[]>(); Outside = outside; }
        MaskMap(Dictionary<long, byte[]> t, byte outside) { tiles = t; Outside = outside; }

        public IEnumerable<KeyValuePair<long, byte[]>> Tiles { get { return tiles; } }
        public byte[] Get(int tx, int ty) { byte[] t; tiles.TryGetValue(Tile.Key(tx, ty), out t); return t; }
        public MaskMap Edit() { MaskMap m = new MaskMap(new Dictionary<long, byte[]>(tiles), Outside); m.mine = new HashSet<long>(); return m; }
        public MaskMap Done() { mine = null; return this; }

        public byte[] Write(int tx, int ty)
        {
            if (mine == null) throw new InvalidOperationException("finished map");
            long k = Tile.Key(tx, ty);
            byte[] t;
            if (!tiles.TryGetValue(k, out t))
            {
                t = new byte[Tile.Count];
                if (Outside != 0) for (int i = 0; i < t.Length; i++) t[i] = Outside;
            }
            else if (mine.Contains(k)) return t;
            else t = (byte[])t.Clone();
            tiles[k] = t;
            mine.Add(k);
            return t;
        }

        public void Set(int tx, int ty, byte[] t)
        {
            if (mine == null) throw new InvalidOperationException("finished map");
            long k = Tile.Key(tx, ty);
            if (t == null) tiles.Remove(k); else tiles[k] = t;
            mine.Add(k);
        }

        public int At(int x, int y)
        {
            byte[] t = Get(x >> Tile.Shift, y >> Tile.Shift);
            return t == null ? Outside : t[(y & Tile.Mask) * Tile.Size + (x & Tile.Mask)];
        }

        /// <summary>Smallest rectangle holding every value other than zero (only for maps that are zero outside).</summary>
        public Rectangle Bounds()
        {
            if (boundsKnown) return bounds;
            int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
            foreach (KeyValuePair<long, byte[]> kv in tiles)
            {
                int ox = Tile.X(kv.Key) * Tile.Size, oy = Tile.Y(kv.Key) * Tile.Size;
                if (ox >= l && oy >= t && ox + Tile.Size <= r && oy + Tile.Size <= b) continue;
                fixed (byte* p = kv.Value)
                    for (int y = 0; y < Tile.Size; y++)
                    {
                        byte* row = p + y * Tile.Size;
                        int a = 0, z = Tile.Size - 1;
                        while (a < Tile.Size && row[a] == 0) a++;
                        if (a == Tile.Size) continue;
                        while (row[z] == 0) z--;
                        l = Math.Min(l, ox + a); r = Math.Max(r, ox + z + 1); t = Math.Min(t, oy + y); b = Math.Max(b, oy + y + 1);
                    }
            }
            bounds = l == int.MaxValue ? Rectangle.Empty : Rectangle.FromLTRB(l, t, r, b);
            if (mine == null) boundsKnown = true;
            return bounds;
        }

        public void Read(Rectangle r, byte* dst, int stride)
        {
            Rectangle c = Tile.Cover(r);
            for (int ty = c.Top; ty < c.Bottom; ty++)
                for (int tx = c.Left; tx < c.Right; tx++)
                {
                    Rectangle part = Rectangle.Intersect(r, new Rectangle(tx * Tile.Size, ty * Tile.Size, Tile.Size, Tile.Size));
                    byte[] t = Get(tx, ty);
                    byte* d = dst + (long)(part.Y - r.Y) * stride + part.X - r.X;
                    if (t == null) { for (int y = 0; y < part.Height; y++, d += stride) for (int x = 0; x < part.Width; x++) d[x] = Outside; continue; }
                    fixed (byte* p = t)
                    {
                        byte* s = p + (part.Y & Tile.Mask) * Tile.Size + (part.X & Tile.Mask);
                        for (int y = 0; y < part.Height; y++, d += stride, s += Tile.Size) Buffer.MemoryCopy(s, d, part.Width, part.Width);
                    }
                }
        }

        public byte[] Read(Rectangle r)
        {
            byte[] b = new byte[checked(r.Width * r.Height)];
            if (b.Length == 0) return b;
            Par.Rows(r.Height, Cancel.Never, delegate(int from, int to) { fixed (byte* p = b) Read(new Rectangle(r.X, r.Y + from, r.Width, to - from), p + (long)from * r.Width, r.Width); });
            return b;
        }

        public MaskMap With(Rectangle r, byte[] src)
        {
            Rectangle c = Tile.Cover(r);
            byte[][] made = new byte[c.Width * c.Height][];
            Par.Rows(made.Length, 1, Cancel.Never, delegate(int from, int to)
            {
                for (int i = from; i < to; i++)
                {
                    int tx = c.Left + i % c.Width, ty = c.Top + i / c.Width;
                    Rectangle part = Rectangle.Intersect(r, new Rectangle(tx * Tile.Size, ty * Tile.Size, Tile.Size, Tile.Size));
                    byte[] old = Get(tx, ty), t = old == null ? new byte[Tile.Count] : (byte[])old.Clone();
                    bool plain = true;
                    fixed (byte* p = t) fixed (byte* sp = src)
                    {
                        if (old == null && Outside != 0) for (int k = 0; k < Tile.Count; k++) p[k] = Outside;
                        for (int y = part.Top; y < part.Bottom; y++)
                            Buffer.MemoryCopy(sp + (long)(y - r.Y) * r.Width + part.X - r.X, p + (y & Tile.Mask) * Tile.Size + (part.X & Tile.Mask), part.Width, part.Width);
                        for (int k = 0; k < Tile.Count; k++) if (p[k] != Outside) { plain = false; break; }
                    }
                    made[i] = plain ? null : t;
                }
            });
            MaskMap m = Edit();
            for (int i = 0; i < made.Length; i++) m.Set(c.Left + i % c.Width, c.Top + i / c.Width, made[i]);
            return m.Done();
        }

        public static MaskMap From(Rectangle r, byte[] src) { return None.With(r, src); }
        public static MaskMap Rect(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0) return None;
            byte[] b = new byte[checked(r.Width * r.Height)];
            for (int i = 0; i < b.Length; i++) b[i] = 255;
            return From(r, b);
        }
    }

    internal sealed class TextSpec
    {
        public string Text = "", Font = "Segoe UI";
        public double Size = 72, Spacing = 100;
        public bool Bold, Italic, Underline;
        public int Align;               // 0 left, 1 centre, 2 right
        public uint Color = 0xFF000000;
        public int X, Y;                // where the text was placed, in layer coordinates
    }

    /// <summary>One layer. Treated as unchangeable: to edit it, clone it and put the clone in a new DocState.</summary>
    internal sealed class Layer
    {
        static int lastId;
        public int Id = Interlocked.Increment(ref lastId);
        public string Name = "Layer";
        public bool Visible = true, Clip, MaskOn = true;
        public int Opacity = 100;
        public Blend Mode = Blend.Normal;
        public int X, Y;                // the layer's own 0,0 on the picture
        public PixelMap Px = PixelMap.Empty;
        public MaskMap Mask;            // null = no mask; moves with the layer
        public TextSpec Text;           // set for text that can still be edited
        public Adjust Adjust;           // set for adjustment layers, which have no pixels

        public Layer Clone() { return (Layer)MemberwiseClone(); }
        public Layer Copy() { Layer l = Clone(); l.Id = Interlocked.Increment(ref lastId); return l; }

        public Rectangle Bounds { get { Rectangle b = Px.Bounds(); b.Offset(X, Y); return b; } }

        public unsafe Raster ToRaster(Rectangle doc)
        {
            Raster r = new Raster(doc.Width, doc.Height);
            Rectangle local = doc; local.Offset(-X, -Y);
            Par.Rows(r.H, Cancel.Never, delegate(int from, int to)
            {
                fixed (uint* p = r.P) Px.Read(new Rectangle(local.X, local.Y + from, r.W, to - from), p + (long)from * r.W, r.W);
            });
            return r;
        }

        public Layer WithRaster(Rectangle doc, Raster r)
        {
            Layer l = Clone();
            doc.Offset(-X, -Y);
            l.Px = Px.With(doc, r);
            l.Text = null;
            return l;
        }

        public static Layer FromRaster(string name, Rectangle doc, Raster r)
        {
            Layer l = new Layer();
            l.Name = name; l.X = doc.X; l.Y = doc.Y;
            l.Px = PixelMap.From(new Rectangle(0, 0, doc.Width, doc.Height), r);
            return l;
        }
    }

    /// <summary>The whole picture at one moment. Undo history is simply a list of these.</summary>
    internal sealed class DocState
    {
        public int W, H;
        public Layer[] Layers = new Layer[0];       // bottom first
        public int Active;
        public bool OnMask;                         // painting goes to the active layer's mask
        public MaskMap Sel;                         // null = nothing selected, so everything may be edited

        public DocState Clone() { return (DocState)MemberwiseClone(); }
        public Rectangle Area { get { return new Rectangle(0, 0, W, H); } }
        public Layer Current { get { return Active >= 0 && Active < Layers.Length ? Layers[Active] : null; } }
        /// <summary>The selected area, or the whole picture.</summary>
        public Rectangle SelArea { get { return Sel == null ? Area : Rectangle.Intersect(Area, Sel.Bounds()); } }

        public DocState WithLayer(int i, Layer l) { DocState s = Clone(); s.Layers = (Layer[])Layers.Clone(); s.Layers[i] = l; return s; }
        public DocState WithCurrent(Layer l) { return WithLayer(Active, l); }
        public DocState WithSel(MaskMap m) { DocState s = Clone(); s.Sel = m == null || m.Bounds().IsEmpty ? null : m; return s; }

        public DocState Insert(int at, Layer l)
        {
            DocState s = Clone();
            List<Layer> list = new List<Layer>(Layers);
            at = Math.Max(0, Math.Min(list.Count, at));
            list.Insert(at, l);
            s.Layers = list.ToArray(); s.Active = at; s.OnMask = false;
            return s;
        }
        public DocState InsertAbove(Layer l) { return Insert(Layers.Length == 0 ? 0 : Active + 1, l); }

        public DocState Remove(int at)
        {
            DocState s = Clone();
            List<Layer> list = new List<Layer>(Layers);
            list.RemoveAt(at);
            s.Layers = list.ToArray(); s.Active = Math.Max(0, Math.Min(list.Count - 1, at <= Active ? Active - 1 : Active)); s.OnMask = false;
            return s;
        }

        public DocState Map(Func<Layer, Layer> fn) { DocState s = Clone(); s.Layers = Array.ConvertAll(Layers, delegate(Layer l) { return fn(l); }); return s; }

        /// <summary>Adds the memory used by tiles not seen before.</summary>
        public long NewBytes(HashSet<object> seen)
        {
            long n = 0;
            foreach (Layer l in Layers)
            {
                if (seen.Add(l.Px)) foreach (KeyValuePair<long, uint[]> t in l.Px.Tiles) if (seen.Add(t.Value)) n += Tile.Count * 4 + 60;
                if (l.Mask != null && seen.Add(l.Mask)) foreach (KeyValuePair<long, byte[]> t in l.Mask.Tiles) if (seen.Add(t.Value)) n += Tile.Count + 60;
            }
            if (Sel != null && seen.Add(Sel)) foreach (KeyValuePair<long, byte[]> t in Sel.Tiles) if (seen.Add(t.Value)) n += Tile.Count + 60;
            return n;
        }
    }

    internal sealed class Step { public string Name; public DocState State; }

    /// <summary>Undo and redo, limited by number of steps and by memory.</summary>
    internal sealed class History
    {
        public readonly List<Step> Steps = new List<Step>();
        public int At = -1;
        public int MaxSteps = 100;
        public long MaxBytes = IntPtr.Size == 4 ? 500L << 20 : Math.Max(1L << 30, Math.Min(6L << 30, Native.TotalPhysicalMemory() / 3));

        public void Reset(string name, DocState s) { Steps.Clear(); Steps.Add(new Step { Name = name, State = s }); At = 0; }

        public void Push(string name, DocState s)
        {
            Steps.RemoveRange(At + 1, Steps.Count - At - 1);
            Steps.Add(new Step { Name = name, State = s });
            HashSet<object> seen = new HashSet<object>(Reference.Equality);
            long bytes = 0;
            int keep = 0;
            for (int i = Steps.Count - 1; i >= 0; i--)
            {
                bytes += Steps[i].State.NewBytes(seen);
                // Always keep the picture itself and one step to go back to.
                if (keep >= 2 && (bytes > MaxBytes || keep >= MaxSteps)) break;
                keep++;
            }
            Steps.RemoveRange(0, Steps.Count - keep);
            At = Steps.Count - 1;
        }
    }

    internal sealed class Reference : IEqualityComparer<object>
    {
        public static readonly Reference Equality = new Reference();
        bool IEqualityComparer<object>.Equals(object a, object b) { return ReferenceEquals(a, b); }
        int IEqualityComparer<object>.GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
    }
}
