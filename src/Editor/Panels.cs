using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SwiftPhoto.Editing
{
    internal enum PendingMode { None, Crop, Transform, Text }

    /// <summary>Something being set up in the side panel: shown live on the picture, kept with OK, dropped with Cancel.</summary>
    internal sealed class Pending
    {
        public string Title, Name, OkText = "OK";
        public PendingMode Mode;
        public Param[] Ps = new Param[0];
        public Values V = new Values();
        public Func<Values, Cancel, DocState> Make;     // runs on another thread
        public Action<Values> Use;                      // what OK does, if not simply keeping the result
        public Action<Param> Edited;
        public bool NoPreview;
        public int[][] Histogram;

        public DocState Result;
        public int Want, Have = -1;
        public Cancel Running;
        public long Since;
        public bool Closing, Hidden;
    }

    /// <summary>The side panel for whatever is pending.</summary>
    internal sealed class PanelBox : Control
    {
        sealed class Area : Panel { public Area() { AutoScroll = true; BackColor = Ui.Panel; Ui.DarkScroll(this); } }
        sealed class HistBox : Bare { public int[][] H; public Func<int> Ch; protected override void Draw(Graphics g) { Ui.Box(g, ClientRectangle, Color.FromArgb(0x1A, 0x1A, 0x1A)); ParamRow.DrawHistogram(g, H, Ch(), ClientRectangle); } }

        readonly EditorForm ed;
        readonly Area area = new Area();
        readonly IconButton ok, cancel, reset;
        readonly ParamRow preview;
        readonly Values pv = new Values().Set("on", 1);
        readonly List<ParamRow> rows = new List<ParamRow>();
        HistBox hist;
        Pending p;

        public PanelBox(EditorForm e)
        {
            ed = e;
            BackColor = Ui.Panel;
            SetStyle(ControlStyles.Selectable, false);
            ok = new IconButton("", "Keep the changes (Enter)", null, delegate { ed.Apply(); }) { Caption = "OK", Main = true };
            cancel = new IconButton("", "Drop the changes (Esc)", null, delegate { ed.CancelPending(); }) { Caption = "Cancel" };
            reset = new IconButton("", "Back to the starting settings", null, Reset) { Caption = "Reset" };
            preview = new ParamRow(Param.Bool("on", "Show on picture", true), pv) { Changed = delegate { if (p != null) { p.Hidden = !pv.On("on"); ed.ShowPending(); } } };
            Controls.AddRange(new Control[] { area, ok, cancel, reset, preview });
        }

        public List<ParamRow> Rows { get { return rows; } }

        public void Load(Pending n)
        {
            p = n;
            area.SuspendLayout();
            foreach (Control c in new System.Collections.ArrayList(area.Controls)) c.Dispose();
            area.Controls.Clear(); rows.Clear(); hist = null;
            if (p != null)
            {
                pv["on"] = 1;
                ok.Caption = p.OkText;
                bool curve = false;
                foreach (Param q in p.Ps) curve |= q.Type == PType.Curve;
                if (p.Histogram != null && !curve) { hist = new HistBox { H = p.Histogram, Ch = delegate { return p == null ? 0 : p.V.Int("ch"); } }; area.Controls.Add(hist); }
                foreach (Param q in p.Ps)
                {
                    if (q.Type == PType.Curve && string.IsNullOrEmpty(q.Label)) continue;     // the other channels share one box
                    ParamRow r = new ParamRow(q, p.V) { Histogram = p.Histogram };
                    r.Changed = delegate { Edited(r); };
                    rows.Add(r); area.Controls.Add(r);
                }
            }
            area.ResumeLayout(false);
            PerformLayout(); Invalidate();
            foreach (ParamRow r in rows) if (r.TextBox != null) { r.TextBox.Focus(); r.TextBox.SelectAll(); return; }
        }

        void Edited(ParamRow r)
        {
            if (p == null) return;
            if (p.Edited != null) p.Edited(r.P);
            bool relayout = false;
            foreach (ParamRow q in rows) { bool show = q.P.Shown == null || q.P.Shown(p.V); if (show != (q.Tag == null)) { q.Tag = show ? null : "off"; relayout = true; } if (q != r) q.Invalidate(); }
            if (hist != null) hist.Invalidate();
            if (relayout) PerformLayout();
            ed.PreviewChanged();
        }

        public void RefreshValues() { foreach (ParamRow r in rows) r.Invalidate(); }

        void Reset()
        {
            if (p == null) return;
            Values d = new Values(p.Ps);
            foreach (Param q in p.Ps) { if (q.Type == PType.Text) continue; p.V[q.Key] = d[q.Key]; if (q.Type == PType.Curve) p.V.Set(q.Key, d.Text(q.Key)); }
            if (p.Edited != null) foreach (Param q in p.Ps) p.Edited(q);
            RefreshValues();
            ed.PreviewChanged();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Ui.Prepare(e.Graphics);
            if (p != null) Ui.Write(e.Graphics, p.Title, Ui.Bold, Ui.Text, new RectangleF(Ui.S(12), Ui.S(6), Width - Ui.S(24), Ui.S(28)), Ui.Left);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int m = Ui.S(12), bh = Ui.S(30), foot = m + bh + (p != null && p.Make != null && !p.NoPreview ? Ui.S(32) : 0) + Ui.S(6);
            area.SetBounds(0, Ui.S(38), Width, Math.Max(0, Height - Ui.S(38) - foot));
            for (int pass = 0; pass < 2; pass++)
            {   // a second time if a scroll bar appeared and took some width
                int y = area.AutoScrollPosition.Y, w = Math.Max(20, area.ClientSize.Width - m * 2);
                if (hist != null) { hist.SetBounds(m, y, w, Ui.S(110)); y += Ui.S(118); }
                foreach (ParamRow r in rows)
                {
                    bool show = r.P.Shown == null || p == null || r.P.Shown(p.V);
                    r.Visible = show; r.Tag = show ? null : "off";
                    if (!show) continue;
                    int h = r.Want(w); r.SetBounds(m, y, w, h); y += h + Ui.S(6);
                }
            }
            int bw = (Width - m * 2 - Ui.S(12)) / 3, by = Height - m - bh;
            reset.SetBounds(m, by, bw, bh); cancel.SetBounds(m + bw + Ui.S(6), by, bw, bh); ok.SetBounds(m + 2 * (bw + Ui.S(6)), by, bw, bh);
            reset.Visible = p != null && p.Ps.Length > 0;
            preview.Visible = p != null && p.Make != null && !p.NoPreview;
            preview.SetBounds(m, by - Ui.S(32), Width - m * 2, Ui.S(26));
        }
    }

    /// <summary>The bar above the picture. Tools without settings show what they do there.</summary>
    internal sealed class HintBar : Bare
    {
        public string Hint;
        protected override void Draw(Graphics g) { if (Hint != null) Ui.Write(g, Hint, Ui.Font, Ui.Dim, new RectangleF(Ui.S(14), 0, Width - Ui.S(28), Height), Ui.Left); }
    }

    /// <summary>A list of rows with its own slim scroll bar.</summary>
    internal abstract class RowList : Bare
    {
        protected int Scroll; int barFrom = -1, barScroll;
        protected abstract int Count { get; }
        protected abstract int RowHeight { get; }
        int Max { get { return Math.Max(0, Count * RowHeight - Height); } }
        protected int RowAt(int y) { int i = (y + Scroll) / RowHeight; return y + Scroll < 0 || i >= Count ? -1 : i; }
        protected Rectangle RowRect(int i) { return new Rectangle(0, i * RowHeight - Scroll, Width - (Max > 0 ? Ui.S(8) : 0), RowHeight); }
        public void Reveal(int i) { if (i * RowHeight < Scroll) Scroll = i * RowHeight; else if ((i + 1) * RowHeight > Scroll + Height) Scroll = (i + 1) * RowHeight - Height; Fix(); }
        void Fix() { Scroll = Math.Max(0, Math.Min(Max, Scroll)); Invalidate(); }
        Rectangle Bar { get { int total = Count * RowHeight, h = Math.Max(Ui.S(24), (int)((long)Height * Height / Math.Max(1, total))); return new Rectangle(Width - Ui.S(7), Max == 0 ? 0 : (int)((long)(Height - h) * Scroll / Max), Ui.S(5), h); } }
        protected abstract void DrawRow(Graphics g, int i, Rectangle r);
        protected override void Draw(Graphics g)
        {
            Scroll = Math.Max(0, Math.Min(Max, Scroll));
            for (int i = Math.Max(0, Scroll / RowHeight); i < Count && i * RowHeight - Scroll < Height; i++) DrawRow(g, i, RowRect(i));
            if (Max > 0) Ui.Box(g, Bar, Hot ? Color.FromArgb(0x70, 0x70, 0x70) : Color.FromArgb(0x50, 0x50, 0x50));
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Scroll -= Math.Sign(e.Delta) * RowHeight; Fix(); HandledMouseEventArgs h = e as HandledMouseEventArgs; if (h != null) h.Handled = true; }
        protected sealed override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (Max > 0 && e.X >= Width - Ui.S(8)) { barFrom = e.Y; barScroll = Scroll; return; } Down(e, RowAt(e.Y)); }
        protected sealed override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (barFrom >= 0) { Scroll = barScroll + (int)((long)(e.Y - barFrom) * Max / Math.Max(1, Height - Bar.Height)); Fix(); return; }
            Moved(e);
        }
        protected sealed override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (barFrom >= 0) { barFrom = -1; return; } Up(e); }
        protected virtual void Down(MouseEventArgs e, int row) { }
        protected virtual void Moved(MouseEventArgs e) { }
        protected virtual void Up(MouseEventArgs e) { }
    }

    internal sealed class HistoryList : RowList
    {
        readonly EditorForm ed;
        public HistoryList(EditorForm e) { ed = e; AccessibleName = "History"; }
        protected override int Count { get { return ed.History.Steps.Count; } }
        protected override int RowHeight { get { return Ui.S(24); } }
        protected override void DrawRow(Graphics g, int i, Rectangle r)
        {
            bool now = i == ed.History.At;
            if (now) Ui.Box(g, Rectangle.Inflate(r, -Ui.S(4), -1), Color.FromArgb(0x1F, 0x4A, 0x66));
            Ui.Write(g, ed.History.Steps[i].Name, Ui.Font, i > ed.History.At ? Ui.Off : Ui.Text, new RectangleF(Ui.S(12), r.Y, r.Width - Ui.S(20), r.Height), Ui.Left);
        }
        protected override void Down(MouseEventArgs e, int row) { if (row >= 0 && e.Button == MouseButtons.Left) ed.GoTo(row); }
    }

    internal sealed class LayerList : RowList
    {
        readonly EditorForm ed;
        readonly Dictionary<object, Bitmap> thumbs = new Dictionary<object, Bitmap>(Reference.Equality);
        int from = -1, drop = -1, downY; bool moving;
        TextBox rename;

        public LayerList(EditorForm e) { ed = e; AccessibleName = "Layers"; }
        DocState D { get { return ed.Doc; } }
        protected override int Count { get { return D == null ? 0 : D.Layers.Length; } }
        protected override int RowHeight { get { return Ui.S(44); } }
        int Index(int row) { return Count - 1 - row; }

        Rectangle Eye(Rectangle r) { return new Rectangle(r.X + Ui.S(8), r.Y + (r.Height - Ui.S(18)) / 2, Ui.S(18), Ui.S(18)); }
        Rectangle Thumb(Rectangle r, Layer l) { int s = Ui.S(34); return new Rectangle(r.X + Ui.S(34) + (l.Clip ? Ui.S(14) : 0), r.Y + (r.Height - s) / 2, s, s); }
        Rectangle MaskAt(Rectangle r, Layer l) { Rectangle t = Thumb(r, l); t.X = t.Right + Ui.S(5); return t; }

        Bitmap Picture(object key, Func<int, int, int> pixel)
        {
            Bitmap b;
            if (thumbs.TryGetValue(key, out b)) return b;
            const int N = 40;
            b = new Bitmap(N, N, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            double k = Math.Max(D.W, D.H) / (double)N, ox = (N - D.W / k) / 2, oy = (N - D.H / k) / 2;
            for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) { int dx = (int)Math.Floor((x + 0.5 - ox) * k), dy = (int)Math.Floor((y + 0.5 - oy) * k); if (dx >= 0 && dy >= 0 && dx < D.W && dy < D.H) b.SetPixel(x, y, Color.FromArgb(pixel(dx, dy))); }
            thumbs[key] = b;
            return b;
        }

        /// <summary>Lets go of thumbnails of layers that changed.</summary>
        public void Tidy()
        {
            HashSet<object> live = new HashSet<object>(Reference.Equality);
            if (D != null) foreach (Layer l in D.Layers) { live.Add(l.Px); if (l.Mask != null) live.Add(l.Mask); }
            foreach (object k in new List<object>(thumbs.Keys)) if (!live.Contains(k)) { thumbs[k].Dispose(); thumbs.Remove(k); }
            Invalidate();
        }
        public void ForgetAll() { foreach (Bitmap b in thumbs.Values) b.Dispose(); thumbs.Clear(); EndRename(false); Invalidate(); }

        protected override void DrawRow(Graphics g, int row, Rectangle r)
        {
            int i = Index(row);
            Layer l = D.Layers[i];
            if (i == D.Active) Ui.Box(g, Rectangle.Inflate(r, -Ui.S(3), -1), Color.FromArgb(0x1F, 0x4A, 0x66));
            Ui.Icon(g, "eye", Eye(r), l.Visible ? Ui.Text : Color.FromArgb(0x4A, 0x4A, 0x4A));
            Rectangle t = Thumb(r, l);
            if (l.Clip) Ui.Icon(g, "clip", new Rectangle(r.X + Ui.S(30), t.Y + Ui.S(9), Ui.S(15), Ui.S(15)), Ui.Dim);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            if (l.Adjust != null) { Ui.Box(g, t, Ui.Field); Ui.Icon(g, "adjust", Rectangle.Inflate(t, -Ui.S(6), -Ui.S(6)), Ui.Text); }
            else
            {
                using (HatchBrush h = new HatchBrush(HatchStyle.LargeCheckerBoard, Color.FromArgb(0x58, 0x58, 0x58), Color.FromArgb(0x44, 0x44, 0x44))) g.FillRectangle(h, t);
                g.DrawImage(Picture(l.Px, delegate(int x, int y) { uint[] q = l.Px.Get((x - l.X) >> Tile.Shift, (y - l.Y) >> Tile.Shift); return q == null ? 0 : (int)q[((y - l.Y) & Tile.Mask) * Tile.Size + ((x - l.X) & Tile.Mask)]; }), t);
                if (l.Text != null) { Rectangle q = new Rectangle(t.Right - Ui.S(15), t.Bottom - Ui.S(15), Ui.S(15), Ui.S(15)); using (SolidBrush b = new SolidBrush(Color.FromArgb(200, 20, 20, 20))) g.FillRectangle(b, q); Ui.Icon(g, "text", q, Color.White); }
            }
            int right = t.Right;
            using (Pen sel = new Pen(Ui.Accent, Ui.S(1.5)))
            {
                if (l.Mask != null)
                {
                    Rectangle m = MaskAt(r, l);
                    g.DrawImage(Picture(l.Mask, delegate(int x, int y) { int v = l.Mask.At(x - l.X, y - l.Y); return unchecked((int)(0xFF000000 | (uint)(v * 0x10101))); }), m);
                    if (!l.MaskOn) using (Pen x = new Pen(Color.FromArgb(230, 70, 70), Ui.S(2))) { g.DrawLine(x, m.Left, m.Top, m.Right, m.Bottom); g.DrawLine(x, m.Left, m.Bottom, m.Right, m.Top); }
                    if (i == D.Active && D.OnMask) g.DrawRectangle(sel, m); else if (i == D.Active) g.DrawRectangle(sel, t);
                    right = m.Right;
                }
            }
            RectangleF name = new RectangleF(right + Ui.S(8), r.Y, r.Right - right - Ui.S(14), r.Height);
            bool extra = l.Mode != Blend.Normal || l.Opacity != 100;
            if (extra) { Ui.Write(g, (l.Mode != Blend.Normal ? Compositor.BlendNames[(int)l.Mode] + "  " : "") + (l.Opacity != 100 ? l.Opacity + "%" : ""), Ui.Font, Ui.Dim, new RectangleF(name.X, name.Y + Ui.S(21), name.Width, Ui.S(18)), Ui.Left); name.Height = Ui.S(26); }
            Ui.Write(g, l.Name, Ui.Font, l.Visible ? Ui.Text : Ui.Dim, name, Ui.Left);
            if (moving && drop >= 0) { int y = drop * RowHeight - Scroll; using (Pen p = new Pen(Ui.Accent, Ui.S(2))) { if (row == drop) g.DrawLine(p, r.X, y + 1, r.Right, y + 1); else if (drop == Count && row == Count - 1) g.DrawLine(p, r.X, y - 1, r.Right, y - 1); } }
        }

        protected override void Down(MouseEventArgs e, int row)
        {
            EndRename(true);
            if (row < 0 || ed.Busy) return;
            int i = Index(row); Layer l = D.Layers[i]; Rectangle r = RowRect(row);
            if (e.Button == MouseButtons.Left && Rectangle.Inflate(Eye(r), Ui.S(6), Ui.S(10)).Contains(e.Location)) { ed.LayerEdit(i, l.Visible ? "Hide layer" : "Show layer", false, delegate(Layer n) { n.Visible = !n.Visible; }); return; }
            bool mask = l.Mask != null && MaskAt(r, l).Contains(e.Location);
            if (mask && (ModifierKeys & Keys.Shift) != 0) { ed.LayerEdit(i, "Mask on or off", false, delegate(Layer n) { n.MaskOn = !n.MaskOn; }); return; }
            if (!mask && (ModifierKeys & Keys.Control) != 0 && Thumb(r, l).Contains(e.Location)) { ed.Activate(i); ed.Do("sel.layer"); return; }
            ed.Activate(i, mask);
            if (e.Button == MouseButtons.Right) { ed.ShowContext(this, e.Location); return; }
            if (e.Clicks == 2)
            {
                if (l.Adjust != null && !mask) ed.EditAdjustment(i); else if (l.Text != null && Thumb(r, l).Contains(e.Location)) ed.EditText(i); else if (!mask) StartRename(row);
                return;
            }
            from = row; downY = e.Y; moving = false; drop = -1;
        }

        protected override void Moved(MouseEventArgs e)
        {
            if (from < 0 || e.Button != MouseButtons.Left) return;
            if (!moving && Math.Abs(e.Y - downY) < Ui.S(6)) return;
            moving = true;
            if (e.Y < 0) Scroll = Math.Max(0, Scroll - RowHeight / 3); else if (e.Y > Height) Scroll += RowHeight / 3;
            drop = Math.Max(0, Math.Min(Count, (e.Y + Scroll + RowHeight / 2) / RowHeight));
            Invalidate();
        }

        protected override void Up(MouseEventArgs e)
        {
            int f = from, d = drop; bool m = moving;
            from = drop = -1; moving = false; Invalidate();
            if (!m || f < 0 || d < 0 || f >= Count || d == f || d == f + 1) return;
            ed.MoveLayer(Index(f), Index(d > f ? d - 1 : d));
        }

        public void StartRename() { if (D != null) { int row = Index(D.Active); Reveal(row); StartRename(row); } }
        void StartRename(int row)
        {
            EndRename(true);
            if (row < 0 || row >= Count) return;
            int i = Index(row); Layer l = D.Layers[i]; Rectangle r = RowRect(row), t = l.Mask == null ? Thumb(r, l) : MaskAt(r, l);
            rename = new TextBox { BorderStyle = BorderStyle.FixedSingle, BackColor = Ui.Field, ForeColor = Ui.Text, Font = Ui.Font, Text = l.Name, MaxLength = 100, Tag = l.Id };
            rename.SetBounds(t.Right + Ui.S(6), r.Y + (r.Height - rename.PreferredHeight) / 2, Math.Max(40, r.Right - t.Right - Ui.S(12)), rename.PreferredHeight);
            rename.KeyDown += delegate(object s, KeyEventArgs k) { if (k.KeyCode == Keys.Enter || k.KeyCode == Keys.Escape) { k.SuppressKeyPress = true; EndRename(k.KeyCode == Keys.Enter); ed.FocusCanvas(); } };
            rename.LostFocus += delegate { EndRename(true); };
            Controls.Add(rename); rename.Focus(); rename.SelectAll();
        }
        void EndRename(bool keep)
        {
            TextBox t = rename;
            if (t == null) return;
            rename = null;
            string name = t.Text.Trim(); int id = (int)t.Tag;
            if (IsHandleCreated) BeginInvoke((Action)delegate { t.Dispose(); }); else t.Dispose();
            Controls.Remove(t);
            if (keep && name.Length > 0 && D != null) for (int i = 0; i < Count; i++) if (D.Layers[i].Id == id && D.Layers[i].Name != name) { ed.LayerEdit(i, "Rename layer", false, delegate(Layer n) { n.Name = name; }); break; }
        }
        protected override void Dispose(bool d) { if (d) foreach (Bitmap b in thumbs.Values) b.Dispose(); base.Dispose(d); }
    }

    /// <summary>Zoom, size, pointer position and what the current tool does.</summary>
    internal sealed class StatusStrip2 : Bare
    {
        readonly EditorForm ed;
        public StatusStrip2(EditorForm e) { ed = e; BackColor = Ui.Bar; }
        protected override void Draw(Graphics g)
        {
            string l = ed.StatusLeft, r = ed.StatusRight;
            float w = g.MeasureString(l, Ui.Font).Width + Ui.S(28);
            Ui.Write(g, l, Ui.Font, Ui.Dim, new RectangleF(Ui.S(12), 0, w, Height), Ui.Left);
            Ui.Write(g, r, Ui.Font, Ui.Dim, new RectangleF(w, 0, Math.Max(10, Width - w - Ui.S(12)), Height), Ui.Right);
        }
    }
}
