using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SwiftPhoto.Editing
{
    internal enum Tool
    {
        Move, Rect, Ellipse, Lasso, Poly, Wand, SelBrush, Crop, Eyedrop, Spot, Heal, Clone, RedEye, Brush, Pencil, History, Eraser, Gradient, Bucket,
        Blur, Sharpen, Smudge, Liquify, Dodge, Burn, Sponge, Text, Shape, Hand, Zoom
    }

    internal sealed class ToolDef
    {
        public Tool T; public string Icon, Name, Hint; public char Key; public Param[] Ps; public Values V;

        static ToolDef D(Tool t, string icon, char key, string name, string hint, params Param[] ps) { return new ToolDef { T = t, Icon = icon, Key = key, Name = name, Hint = hint, Ps = ps, V = new Values(ps) }; }
        static Param Size(double d) { return Param.Size("size", "Size", 1, 2000, d); }
        static Param Hard(double d) { return Param.Pct("hard", "Hardness", d); }
        static Param Opacity() { return Param.Num("op", "Opacity", 1, 100, 100, 0, "%"); }
        static Param Strength(double d) { return Param.Num("op", "Strength", 1, 100, d, 0, "%"); }
        static Param Flow() { return Param.Num("flow", "Flow", 1, 100, 100, 0, "%"); }
        static Param Smooth() { return Param.Num("smooth", "Smoothing", 0, 90, 0, 0, "%"); }
        static Param Mode() { return Param.Pick("mode", "", 0, Compositor.BlendNames); }
        static Param SelMode() { return Param.Pick("sel", "", 0, "New selection", "Add to selection", "Take away", "Keep overlap"); }
        static Param Feather() { return Param.Num("feather", "Feather", 0, 250, 0, 0, " px"); }
        static Param All(bool on) { return Param.Bool("all", "All layers", on); }

        public static ToolDef[] Make()
        {
            return new ToolDef[] {
                D(Tool.Move, "move", 'V', "Move", "Drag to move the layer, or the selected part of it. Arrow keys nudge it.", Param.Bool("pick", "Pick the layer under the pointer", true)),
                D(Tool.Rect, "rect", 'M', "Rectangle select", "Drag to select. Shift adds, Alt takes away. Drag inside a selection to move it.", SelMode(), Feather(), Param.Pick("ratio", "Shape", 0, "Free", "Square", "3 : 2", "4 : 3", "16 : 9")),
                D(Tool.Ellipse, "ellipse", 'M', "Ellipse select", "Drag to select. Shift adds, Alt takes away.", SelMode(), Feather(), Param.Pick("ratio", "Shape", 0, "Free", "Circle", "3 : 2", "4 : 3", "16 : 9")),
                D(Tool.Lasso, "lasso", 'L', "Lasso", "Draw around something to select it.", SelMode(), Feather()),
                D(Tool.Poly, "poly", 'L', "Polygon lasso", "Click corner by corner. Double-click or press Enter to finish.", SelMode(), Feather()),
                D(Tool.Wand, "wand", 'W', "Magic wand", "Click to select an area of similar color.", SelMode(), Param.Num("tol", "Tolerance", 0, 255, 32), Param.Bool("near", "Connected only", true), All(true), Param.Bool("soft", "Smooth edge", true)),
                D(Tool.SelBrush, "selbrush", 'W', "Selection brush", "Paint to select. Hold Alt to take away.", Size(60), Hard(90)),
                D(Tool.Crop, "crop", 'C', "Crop and straighten", "Drag the frame, then press Enter."),
                D(Tool.Eyedrop, "eyedrop", 'I', "Eyedropper", "Click to pick a color. Alt picks the background color.", Param.Pick("area", "Average", 1, "1 pixel", "3 × 3", "5 × 5", "11 × 11")),
                D(Tool.Spot, "spot", 'J', "Spot healing", "Paint over a spot, a wire or a person to remove it.", Size(40), Hard(80)),
                D(Tool.Heal, "heal", 'J', "Healing brush", "Alt+click where to copy from, then paint. Colors blend with the surroundings.", Size(40), Hard(60), All(false)),
                D(Tool.Clone, "clone", 'S', "Clone stamp", "Alt+click where to copy from, then paint.", Size(60), Hard(50), Opacity(), Flow(), Mode(), All(false)),
                D(Tool.RedEye, "redeye", 'J', "Red eye", "Paint over the red part of an eye.", Size(40), Hard(60)),
                D(Tool.Brush, "brush", 'B', "Brush", "Paint with the front color. Alt picks a color, Shift+click draws a line, [ and ] change the size.", Size(30), Hard(80), Opacity(), Flow(), Mode(), Smooth()),
                D(Tool.Pencil, "pencil", 'B', "Pencil", "Draws hard, pixel-sharp lines.", Size(3), Opacity(), Mode()),
                D(Tool.History, "history", 'Y', "History brush", "Paints back how the picture looked when it was opened.", Size(60), Hard(50), Opacity(), Flow()),
                D(Tool.Eraser, "eraser", 'E', "Eraser", "Erases to transparent.", Size(50), Hard(80), Opacity(), Flow()),
                D(Tool.Gradient, "gradient", 'G', "Gradient", "Drag from where the gradient starts to where it ends.", Param.Pick("kind", "", 0, Ops.Gradients), Param.Pick("colors", "", 0, "Front to back color", "Front color to transparent"), Param.Bool("rev", "Reverse", false), Opacity(), Mode()),
                D(Tool.Bucket, "bucket", 'G', "Paint bucket", "Click to fill an area of similar color.", Param.Num("tol", "Tolerance", 0, 255, 32), Param.Bool("near", "Connected only", true), All(true), Opacity(), Mode()),
                D(Tool.Blur, "blur", 'R', "Blur brush", "Paint to soften.", Size(60), Hard(50), Strength(60)),
                D(Tool.Sharpen, "sharpen", 'R', "Sharpen brush", "Paint to sharpen.", Size(60), Hard(50), Strength(30)),
                D(Tool.Smudge, "smudge", 'R', "Smudge", "Drag to smear colors.", Size(40), Hard(60), Strength(70)),
                D(Tool.Liquify, "liquify", 'R', "Liquify", "Drag to push things around.", Param.Pick("kind", "", 0, "Push", "Grow", "Shrink", "Twirl"), Size(200), Strength(60)),
                D(Tool.Dodge, "dodge", 'O', "Dodge", "Paint to lighten.", Size(80), Hard(20), Param.Pick("range", "", 1, "Shadows", "Midtones", "Highlights"), Strength(40)),
                D(Tool.Burn, "burn", 'O', "Burn", "Paint to darken.", Size(80), Hard(20), Param.Pick("range", "", 1, "Shadows", "Midtones", "Highlights"), Strength(40)),
                D(Tool.Sponge, "sponge", 'O', "Sponge", "Paint to make colors duller or stronger.", Size(80), Hard(20), Param.Pick("more", "", 0, "Less color", "More color"), Strength(50)),
                D(Tool.Text, "text", 'T', "Text", "Click where the text should go. Click existing text to change it."),
                D(Tool.Shape, "shape", 'U', "Shapes", "Drag to draw. Shift keeps it even.", Param.Pick("kind", "", 0, Vector.Shapes), Param.Pick("fill", "", 0, "Filled", "Outline", "Filled, back color outline"), Param.Num("width", "Line", 1, 200, 6, 0, " px"), Param.Num("corner", "Corners", 1, 300, 24, 0, " px"), Param.Num("sides", "Sides", 3, 24, 5)),
                D(Tool.Hand, "hand", 'H', "Hand", "Drag to move around. The wheel zooms. Holding Space does the same with any tool."),
                D(Tool.Zoom, "zoom", 'Z', "Zoom", "Click to zoom in, Alt+click to zoom out.") };
        }

        public static bool Paints(Tool t) { return t == Tool.SelBrush || (t >= Tool.Spot && t <= Tool.Eraser) || (t >= Tool.Blur && t <= Tool.Sponge); }
    }

    /// <summary>The picture itself: shows it and turns mouse movement into tool actions.</summary>
    internal sealed unsafe class CanvasView : Control
    {
        readonly EditorForm ed;
        readonly Surface surface = new Surface();
        readonly Renderer renderer = new Renderer();
        readonly BackBuffer back = new BackBuffer();
        readonly Timer antsTimer = new Timer { Interval = 130 };
        public double Zoom = 1;
        double offX, offY;
        bool fitted = true, painting;
        public bool ShowGrid;
        Point mouse = new Point(-9999, -9999);
        bool inside;

        public CanvasView(EditorForm e)
        {
            ed = e;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            AllowDrop = true;
            AccessibleName = "Picture";
            antsTimer.Tick += delegate { if (View != null && View.Sel != null && ed.ContainsFocus) { phase = (phase + 1) & 7; Invalidate(); } };
            antsTimer.Start();
        }

        protected override void Dispose(bool d) { if (d) { antsTimer.Dispose(); surface.Dispose(); back.Dispose(); } base.Dispose(d); }

        // ---- what is shown ------------------------------------------------------------------------------------------

        public DocState View { get; private set; }

        public void Show(DocState s)
        {
            bool first = View == null || (s != null && (View.W != s.W || View.H != s.H));
            View = s;
            antsKey = null;
            if (s != null) { surface.Show(s); if (first) Fit(); }
            Invalidate();
        }

        /// <summary>A brush stroke changed this part of the picture on screen.</summary>
        void Touch(DocState live, Rectangle dirty) { View = live; surface.Show(live); surface.Invalidate(dirty); antsKey = null; Invalidate(); }

        double FitZoom() { return View == null ? 1 : Math.Max(0.005, Math.Min(1, Math.Min((Width - Ui.S(48)) / (double)View.W, (Height - Ui.S(48)) / (double)View.H))); }
        public void Fit() { if (View == null) return; Zoom = FitZoom(); offX = (Width - View.W * Zoom) / 2; offY = (Height - View.H * Zoom) / 2; fitted = true; Changed(); }
        public void ZoomTo(double z, Point at)
        {
            if (View == null) return;
            z = Math.Max(Math.Min(0.01, FitZoom()), Math.Min(64, z));
            offX = at.X - (at.X - offX) * z / Zoom; offY = at.Y - (at.Y - offY) * z / Zoom;
            Zoom = z; fitted = false;
            Clamp(); Changed();
        }
        public Point Middle { get { return new Point(Width / 2, Height / 2); } }
        void Clamp()
        {
            double w = View.W * Zoom, h = View.H * Zoom, m = Ui.S(80);
            offX = Math.Max(m - w, Math.Min(Width - m, offX)); offY = Math.Max(m - h, Math.Min(Height - m, offY));
        }
        void Changed() { antsKey = null; ed.StatusChanged(); Invalidate(); }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (View == null) return;
            if (fitted) Fit(); else { Clamp(); Changed(); }
        }

        public PointF ToDoc(Point p) { return new PointF((float)((p.X + 0.5 - offX) / Zoom), (float)((p.Y + 0.5 - offY) / Zoom)); }
        PointF ToClient(double x, double y) { return new PointF((float)(offX + x * Zoom), (float)(offY + y * Zoom)); }

        // ---- painting ---------------------------------------------------------------------------------------------------

        protected override void OnPaint(PaintEventArgs e)
        {
            if (painting) return;
            painting = true;
            try
            {
                if (Width < 1 || Height < 1) return;
                if (!back.Ensure(Width, Height)) { e.Graphics.Clear(Ui.Canvas); return; }
                DrawPicture();
                Ui.Prepare(back.Graphics);
                DrawOverlays(back.Graphics);
                back.Graphics.Flush(FlushIntention.Sync);
                Native.GdiFlush();
                IntPtr dc = e.Graphics.GetHdc();
                try { Native.BitBlt(dc, 0, 0, Width, Height, back.Dc, 0, 0, 0x00CC0020); } finally { e.Graphics.ReleaseHdc(dc); }
            }
            catch (Exception x) { Log.Write("Canvas: " + x); back.Dispose(); }
            finally { painting = false; }
        }

        void DrawPicture()
        {
            Rectangle all = new Rectangle(0, 0, back.Width, back.Height);
            uint bg = (uint)Ui.Canvas.ToArgb();
            if (View == null || !surface.Ready) { Renderer.Fill(back.Bits, back.Width, all, bg); return; }
            double w = Math.Max(1, Math.Round(View.W * Zoom)), h = Math.Max(1, Math.Round(View.H * Zoom)), x = Math.Round(offX), y = Math.Round(offY);
            Rectangle visible = Rectangle.FromLTRB((int)Math.Floor((0 - x) / Zoom) - 2, (int)Math.Floor((0 - y) / Zoom) - 2, (int)Math.Ceiling((Width - x) / Zoom) + 2, (int)Math.Ceiling((Height - y) / Zoom) + 2);
            surface.Update(View, visible);
            int level = 0, sw, sh, lw, lh;
            uint* src = surface.GetPixels(0, out sw, out sh);
            while (level + 1 < surface.Levels) { uint* p = surface.GetPixels(level + 1, out lw, out lh); if (lw < w * 0.999) break; src = p; sw = lw; sh = lh; level++; }
            double scale = w / sw;
            Renderer.Quality q = (w == sw && h == sh) || scale >= 2 ? Renderer.Quality.Nearest : scale < 1 ? Renderer.Quality.Best : Renderer.Quality.Smooth;
            renderer.Draw(back.Bits, back.Width, all, x, y, w, h, src, sw, sh, true, 0, false, q, bg, Math.Max(4, Ui.S(8)));
            DrawAnts();
        }

        // ---- the moving outline of a selection -----------------------------------------------------------------------------

        object antsKey; int phase; int[] ants = new int[0]; int antsCount; Point antsShift;

        void DrawAnts()
        {
            MaskMap sel = View.Sel;
            if (sel == null || ed.HideAnts) return;
            int w = back.Width, h = back.Height;
            if (antsKey != (object)sel)
            {
                int shiftX = antsShift.X, shiftY = antsShift.Y, dw = View.W, dh = View.H;
                int[] dx = new int[w + 1];
                for (int x = 0; x <= w; x++) { double d = (x - 1 + 0.5 - Math.Round(offX)) / Zoom; dx[x] = d < 0 || d >= dw ? -1 : (int)d; }
                byte[] on = new byte[(w + 1) * (h + 1)];
                Par.Rows(h + 1, Cancel.Never, delegate(int from, int to)
                {
                    for (int y = from; y < to; y++)
                    {
                        double d = (y - 1 + 0.5 - Math.Round(offY)) / Zoom;
                        if (d < 0 || d >= dh) continue;
                        int sy = (int)d - shiftY, lastTile = int.MinValue; byte[] t = null;
                        for (int x = 0; x <= w; x++)
                        {
                            if (dx[x] < 0) continue;
                            int sx = dx[x] - shiftX, tx = sx >> Tile.Shift;
                            if (tx != lastTile) { t = sel.Get(tx, sy >> Tile.Shift); lastTile = tx; }
                            if (t != null && t[(sy & Tile.Mask) * Tile.Size + (sx & Tile.Mask)] >= 128) on[y * (w + 1) + x] = 1;
                        }
                    }
                });
                antsCount = 0;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = (y + 1) * (w + 1) + x + 1;
                        if (on[i] == on[i - 1] && on[i] == on[i - w - 1]) continue;
                        if (antsCount == ants.Length) Array.Resize(ref ants, Math.Max(4096, ants.Length * 2));
                        ants[antsCount++] = y * w + x;
                    }
                antsKey = sel;
            }
            for (int i = 0; i < antsCount; i++) { int p = ants[i]; if (p < w * h) back.Bits[p] = ((p % w + p / w + phase) & 7) < 4 ? 0xFF000000 : 0xFFFFFFFF; }
        }

        // ---- overlays ------------------------------------------------------------------------------------------------------------

        void Dashed(Graphics g, GraphicsPath p) { using (Pen a = new Pen(Color.Black)) using (Pen b = new Pen(Color.White) { DashPattern = new float[] { 4, 4 } }) { g.DrawPath(a, p); g.DrawPath(b, p); } }

        void DrawOverlays(Graphics g)
        {
            if (View == null) { ed.DrawStart(g, ClientRectangle); return; }
            if (ShowGrid || Zoom >= 12) DrawGrid(g);
            g.PixelOffsetMode = PixelOffsetMode.None;
            Tool t = ed.ToolNow.T;
            Pending pend = ed.PendingNow;
            if (pend != null)
            {
                if (pend.Mode == PendingMode.Crop) DrawCrop(g);
                else if (pend.Mode == PendingMode.Transform) DrawTransform(g);
            }
            else if (dragging && (t == Tool.Rect || t == Tool.Ellipse) && !movingSel)
                using (GraphicsPath p = new GraphicsPath()) { RectangleF r = ClientRect(Marquee()); if (r.Width > 0 && r.Height > 0) { if (t == Tool.Rect) p.AddRectangle(r); else p.AddEllipse(r); Dashed(g, p); } }
            else if (points.Count > 1 || (points.Count == 1 && t == Tool.Poly))
                using (GraphicsPath p = new GraphicsPath())
                {
                    List<PointF> c = points.ConvertAll<PointF>(delegate(PointF q) { return ToClient(q.X, q.Y); });
                    if (t == Tool.Poly) c.Add(mouse);
                    if (c.Count > 1) { p.AddLines(c.ToArray()); Dashed(g, p); }
                }
            else if (dragging && t == Tool.Gradient) { PointF a = ToClient(start.X, start.Y); using (Pen k = new Pen(Color.Black, 3)) using (Pen w = new Pen(Color.White, 1)) { g.DrawLine(k, a, mouse); g.DrawLine(w, a, mouse); g.DrawEllipse(k, a.X - 4, a.Y - 4, 8, 8); g.DrawEllipse(w, a.X - 4, a.Y - 4, 8, 8); } }
            else if (dragging && t == Tool.Shape)
                using (GraphicsPath p = ShapePath()) using (Matrix m = new Matrix((float)Zoom, 0, 0, (float)Zoom, (float)offX, (float)offY)) using (SolidBrush b = new SolidBrush(Color.FromArgb(150, Ui.Of(ed.Front)))) { if (p.PointCount > 0) { p.Transform(m); if (ed.ToolNow.V.Int("fill") != 1) g.FillPath(b, p); Dashed(g, p); } }

            if (pend == null && inside && ToolDef.Paints(t) && !panning && !space)
            {
                float d = (float)Math.Max(2, ed.ToolNow.V["size"] * Zoom);
                using (Pen k = new Pen(Color.FromArgb(160, 0, 0, 0), 2.5f)) using (Pen w = new Pen(Color.FromArgb(230, 255, 255, 255), 1)) { RectangleF r = new RectangleF(mouse.X - d / 2, mouse.Y - d / 2, d, d); g.DrawEllipse(k, r); g.DrawEllipse(w, r); }
            }
            if (pend == null && hasSource && (t == Tool.Clone || t == Tool.Heal))
            {
                PointF s = stroke != null ? ToClient(ToDoc(mouse).X + cloneOff.X, ToDoc(mouse).Y + cloneOff.Y) : ToClient(source.X, source.Y); int r = Ui.S(7);
                using (Pen k = new Pen(Color.Black, 3)) using (Pen w = new Pen(Color.White, 1)) foreach (Pen p in new Pen[] { k, w }) { g.DrawLine(p, s.X - r, s.Y, s.X + r, s.Y); g.DrawLine(p, s.X, s.Y - r, s.X, s.Y + r); }
            }
            g.PixelOffsetMode = PixelOffsetMode.Half;
            string say = ed.Message;
            if (say != null)
            {
                int w = Math.Min(Width - Ui.S(20), (int)g.MeasureString(say, Ui.Font).Width + Ui.S(34));
                Rectangle r = new Rectangle((Width - w) / 2, Height - Ui.S(56), w, Ui.S(36));
                using (GraphicsPath p = Ui.Round(r, Ui.S(8))) using (SolidBrush b = new SolidBrush(Color.FromArgb(235, 0x2A, 0x2A, 0x2A))) using (Pen o = new Pen(Color.FromArgb(70, 255, 255, 255))) { g.FillPath(b, p); g.DrawPath(o, p); }
                Ui.Write(g, say, Ui.Font, Ui.Text, r, Ui.Center);
            }
        }

        RectangleF ClientRect(RectangleF d) { PointF a = ToClient(d.Left, d.Top), b = ToClient(d.Right, d.Bottom); return RectangleF.FromLTRB(a.X, a.Y, b.X, b.Y); }

        void DrawGrid(Graphics g)
        {
            double step = Zoom >= 12 ? 1 : 100;
            while (step * Zoom < 24 && step > 1) step *= 2;
            using (Pen p = new Pen(Color.FromArgb(Zoom >= 12 ? 40 : 90, 128, 128, 128)))
            {
                RectangleF c = ClientRect(View.Area);
                for (double x = Math.Max(0, Math.Floor(-offX / Zoom / step) * step); x <= View.W; x += step) { float cx = (float)(offX + x * Zoom); if (cx > Width) break; g.DrawLine(p, cx, Math.Max(0, c.Top), cx, Math.Min(Height, c.Bottom)); }
                for (double y = Math.Max(0, Math.Floor(-offY / Zoom / step) * step); y <= View.H; y += step) { float cy = (float)(offY + y * Zoom); if (cy > Height) break; g.DrawLine(p, Math.Max(0, c.Left), cy, Math.Min(Width, c.Right), cy); }
            }
        }

        static void Knob(Graphics g, PointF p) { int r = Ui.S(4); RectangleF q = new RectangleF(p.X - r, p.Y - r, r * 2, r * 2); g.FillRectangle(Brushes.White, q); using (Pen k = new Pen(Color.FromArgb(0x10, 0x60, 0x90), Ui.S(1.4))) g.DrawRectangle(k, q.X, q.Y, q.Width, q.Height); }

        // ---- mouse ------------------------------------------------------------------------------------------------------------------

        bool dragging, panning, space, movingSel, constrain;
        Point panFrom; double panX, panY;
        PointF start, now;
        int mode;
        readonly List<PointF> points = new List<PointF>();
        Stroke stroke; PointF p0, p1, smooth, lastEnd; bool hasLast;
        PointF source; Point cloneOff; bool hasSource, offsetKnown;
        DocState moveBase; Layer floating; Point moveBy;

        public bool Interacting { get { return dragging || stroke != null || points.Count > 0; } }

        /// <summary>Drops whatever is half done, for example after Esc or an error.</summary>
        public void Abandon()
        {
            dragging = panning = movingSel = false; stroke = null; points.Clear(); floating = null; moveBase = null; antsShift = Point.Empty; antsKey = null; grab = 0;
            Invalidate();
        }

        public void SetSpace(bool on) { if (space == on) return; space = on; SetCursor(); Invalidate(); }
        public void ForgetSource() { hasSource = offsetKnown = hasLast = false; }

        void SetCursor()
        {
            Tool t = ed.ToolNow.T; Cursor c = Cursors.Cross;
            if (View == null) c = Cursors.Default;
            else if (ed.Busy) c = Cursors.WaitCursor;
            else if (space || panning) c = Cursors.SizeAll;
            else if (ed.PendingNow != null) c = ed.PendingNow.Mode == PendingMode.None ? Cursors.SizeAll : HandleCursor(mouse);
            else if (t == Tool.Hand || t == Tool.Move) c = Cursors.SizeAll;
            else if (t == Tool.Text) c = Cursors.IBeam;
            if (Cursor != c) Cursor = c;
        }

        static bool Shift { get { return (ModifierKeys & Keys.Shift) != 0; } }
        static bool Alt { get { return (ModifierKeys & Keys.Alt) != 0; } }
        static bool Ctrl { get { return (ModifierKeys & Keys.Control) != 0; } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            mouse = e.Location;
            if (Alt) ed.AltWasUsed();
            if (View == null) { ed.StartClick(e.Location); return; }
            if (stroke != null || dragging || panning) return;
            bool pan = e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && (space || (ed.PendingNow == null ? ed.ToolNow.T == Tool.Hand : ed.PendingNow.Mode == PendingMode.None)));
            if (pan) { panning = true; panFrom = e.Location; panX = offX; panY = offY; SetCursor(); return; }
            if (e.Button == MouseButtons.Right && ed.PendingNow == null && !ed.Busy) { ed.ShowContext(this, e.Location); return; }
            if (e.Button != MouseButtons.Left || ed.Busy) return;
            start = now = ToDoc(e.Location);
            if (ed.PendingNow != null) { GrabHandle(e); return; }
            ToolDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Location == mouse) return;
            mouse = e.Location; inside = true;
            SetCursor();
            if (View == null) return;
            if (panning) { offX = panX + e.X - panFrom.X; offY = panY + e.Y - panFrom.Y; fitted = false; Clamp(); Changed(); return; }
            now = ToDoc(e.Location);
            ed.PointerAt(now);
            if (grab != 0) { DragHandle(); return; }
            if (stroke != null) { Follow(now, false); return; }
            if (dragging) ToolDrag();
            if (dragging || points.Count > 0 || ToolDef.Paints(ed.ToolNow.T)) Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (panning) { panning = false; SetCursor(); return; }
            if (e.Button != MouseButtons.Left) return;
            if (grab != 0) { grab = 0; ed.PreviewChanged(); return; }
            if (stroke != null) { Follow(ToDoc(e.Location), true); EndStroke(); return; }
            if (dragging) { now = ToDoc(e.Location); dragging = false; ToolUp(); Invalidate(); }
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (Capture) return;
            // Losing the mouse halfway (another window popped up) keeps what was painted so far.
            panning = false; grab = 0;
            if (stroke != null) EndStroke();
            if (dragging) { dragging = false; if (moveBase != null) ToolUp(); else if (ed.ToolNow.T != Tool.Poly) { points.Clear(); movingSel = false; antsShift = Point.Empty; antsKey = null; } Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); inside = false; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); inside = true; }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (View == null || e.Delta == 0) return;
            if (stroke != null) return;
            if (Alt) ed.AltWasUsed();
            if (Alt && ToolDef.Paints(ed.ToolNow.T)) { ed.ResizeBrush(e.Delta > 0); return; }
            ZoomTo(Zoom * Math.Pow(1.25, Math.Max(-8, Math.Min(8, e.Delta / 120.0))), e.Location);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (View == null || e.Button != MouseButtons.Left) return;
            if (ed.PendingNow != null) { if (ed.PendingNow.Mode == PendingMode.Crop) ed.Apply(); }
            else if (ed.ToolNow.T == Tool.Poly) FinishPoly();
        }

        protected override bool IsInputKey(Keys k) { return true; }

        protected override void OnDragEnter(DragEventArgs e) { base.OnDragEnter(e); e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; }
        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (f != null && f.Length > 0) { string first = f[0]; BeginInvoke((Action)delegate { ed.Activate(); ed.Dropped(first); }); }
        }

        // ---- tools ---------------------------------------------------------------------------------------------------------------------

        int SelectMode() { bool s = Shift, a = Alt; return s && a ? 3 : s ? 1 : a ? 2 : ed.ToolNow.V.Int("sel"); }

        void ToolDown(MouseEventArgs e)
        {
            Tool t = ed.ToolNow.T; Values v = ed.ToolNow.V;
            DocState doc = ed.Doc;
            if (ToolDef.Paints(t)) { StartStroke(t, v, doc); return; }
            switch (t)
            {
                case Tool.Zoom: ZoomTo(Zoom * (Alt ? 1 / 1.5 : 1.5), e.Location); return;
                case Tool.Eyedrop: dragging = true; Pick(); return;
                case Tool.Rect: case Tool.Ellipse: case Tool.Lasso:
                    mode = SelectMode(); constrain = Shift;
                    movingSel = mode == 0 && doc.Sel != null && doc.Sel.At((int)Math.Floor(start.X), (int)Math.Floor(start.Y)) >= 128;
                    points.Clear();
                    if (t == Tool.Lasso && !movingSel) points.Add(start);
                    dragging = true; return;
                case Tool.Poly:
                    if (points.Count == 0) mode = SelectMode();
                    if (points.Count > 2) { PointF f = ToClient(points[0].X, points[0].Y); if (Math.Abs(f.X - e.X) < Ui.S(7) && Math.Abs(f.Y - e.Y) < Ui.S(7)) { FinishPoly(); return; } }
                    if (points.Count == 0 || points[points.Count - 1] != start) points.Add(start);
                    Invalidate(); return;
                case Tool.Wand: { int x = (int)Math.Floor(start.X), y = (int)Math.Floor(start.Y); if (doc.Area.Contains(x, y)) ed.DoWand(x, y, v.Clone(), SelectMode()); return; }
                case Tool.Bucket: { int x = (int)Math.Floor(start.X), y = (int)Math.Floor(start.Y); if (doc.Area.Contains(x, y)) ed.DoBucket(x, y, v.Clone()); return; }
                case Tool.Gradient: case Tool.Shape: dragging = true; return;
                case Tool.Text: ed.StartText(start); return;
                case Tool.Move: StartMove(v, doc); return;
            }
        }

        void StartMove(Values v, DocState doc)
        {
            if (v.On("pick") && doc.Sel == null && !Ctrl)
            {
                int x = (int)Math.Floor(start.X), y = (int)Math.Floor(start.Y);
                for (int i = doc.Layers.Length - 1; i >= 0; i--)
                {
                    Layer l = doc.Layers[i];
                    if (!l.Visible || l.Adjust != null) continue;
                    uint[] t = l.Px.Get((x - l.X) >> Tile.Shift, (y - l.Y) >> Tile.Shift);
                    if (t == null || t[((y - l.Y) & Tile.Mask) * Tile.Size + ((x - l.X) & Tile.Mask)] >> 24 < 40) continue;
                    ed.Activate(i); doc = ed.Doc;
                    break;
                }
            }
            Layer c = doc.Current;
            if (c == null || c.Adjust != null) { ed.Say("There is nothing to move on this layer"); return; }
            if (!c.Visible) { ed.Say("This layer is hidden"); return; }
            moveBase = doc; moveBy = Point.Empty; floating = null;
            if (doc.Sel != null)
            {
                floating = Ops.CopyOut(doc, false);
                if (floating == null) { moveBase = null; ed.Say("Nothing on this layer is selected"); return; }
                if (!Alt) moveBase = Ops.Clear(doc);        // Alt moves a copy
            }
            else if (Alt) { Layer copy = c.Copy(); copy.Name = Ops.FreeName(doc, c.Name + " copy"); moveBase = doc.InsertAbove(copy); }
            dragging = true;
        }

        DocState Moved()
        {
            if (floating == null) { Layer l = moveBase.Current.Clone(); l.X += moveBy.X; l.Y += moveBy.Y; return moveBase.WithCurrent(l); }
            Layer f = floating.Clone(); f.X += moveBy.X; f.Y += moveBy.Y;
            DocState s = moveBase.Clone(); s.Sel = null;
            return s.InsertAbove(f);
        }

        void ToolDrag()
        {
            Tool t = ed.ToolNow.T;
            if (t == Tool.Move && moveBase != null)
            {
                int dx = (int)Math.Round(now.X - start.X), dy = (int)Math.Round(now.Y - start.Y);
                if (Shift) { if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; }
                if (moveBy == new Point(dx, dy)) return;
                moveBy = new Point(dx, dy);
                View = Moved(); surface.Show(View); antsKey = null;
            }
            else if (movingSel) { antsShift = new Point((int)Math.Round(now.X - start.X), (int)Math.Round(now.Y - start.Y)); antsKey = null; }
            else if (t == Tool.Lasso && points.Count < 50000) points.Add(now);
            else if (t == Tool.Eyedrop) Pick();
        }

        RectangleF Marquee()
        {
            float x = now.X, y = now.Y;
            int r = ed.ToolNow.V.Int("ratio");
            double ratio = r == 0 ? (Shift && !constrain ? 1 : 0) : r == 1 ? 1 : r == 2 ? 1.5 : r == 3 ? 4 / 3.0 : 16 / 9.0;
            float w = Math.Abs(x - start.X), h = Math.Abs(y - start.Y);
            if (ratio > 0) { if (h > w && r > 1) ratio = 1 / ratio; if (w / Math.Max(0.01, h) > ratio) h = (float)(w / ratio); else w = (float)(h * ratio); }
            w = (float)Math.Round(w); h = (float)Math.Round(h);
            float sx = (float)Math.Round(start.X), sy = (float)Math.Round(start.Y);
            return new RectangleF(x < start.X ? sx - w : sx, y < start.Y ? sy - h : sy, w, h);
        }

        GraphicsPath ShapePath()
        {
            Values v = ed.ToolNow.V; int kind = v.Int("kind"); PointF b = now;
            if (Shift)
            {
                float dx = b.X - start.X, dy = b.Y - start.Y;
                if (kind == 3 || kind == 4) { double a = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 12)) * Math.PI / 12, l = Math.Sqrt(dx * dx + dy * dy); b = new PointF((float)(start.X + Math.Cos(a) * l), (float)(start.Y + Math.Sin(a) * l)); }
                else { float m = Math.Max(Math.Abs(dx), Math.Abs(dy)); b = new PointF(start.X + (dx < 0 ? -m : m), start.Y + (dy < 0 ? -m : m)); }
            }
            return Vector.Shape(kind, start, b, v["width"], v.Int("sides"), v["corner"]);
        }

        void ToolUp()
        {
            Tool t = ed.ToolNow.T; Values v = ed.ToolNow.V;
            DocState doc = ed.Doc;
            if (t == Tool.Move && moveBase != null)
            {
                DocState b = moveBase; Layer f = floating; Point by = moveBy;
                moveBase = null; floating = null;
                if (by == Point.Empty) { Show(doc); return; }
                moveBase = b; moveBy = by;
                if (f == null) { DocState r = Moved(); moveBase = null; ed.Commit("Move", r, null); return; }
                moveBase = null;
                f = f.Clone(); f.X += by.X; f.Y += by.Y;
                ed.Commit("Move selection", ed.DropFloat(b, f, by), null);
                return;
            }
            if (movingSel)
            {
                movingSel = false; Point by = antsShift; antsShift = Point.Empty; antsKey = null;
                if (by != Point.Empty) { Rectangle a = doc.Sel.Bounds(); Rectangle to = a; to.Offset(by.X, by.Y); DocState r = doc.WithSel(Selection.Combine(MaskMap.Rect(doc.Area), MaskMap.From(to, doc.Sel.Read(a)), 3, doc.Area)); ed.Commit("Move outline", r, null); }
                else if (Math.Abs(now.X - start.X) * Zoom < 3) ed.Commit("Deselect", doc.WithSel(null), null);
                return;
            }
            if (t == Tool.Rect || t == Tool.Ellipse)
            {
                RectangleF r = Marquee();
                if (r.Width < 1 || r.Height < 1) { if (mode == 0 && doc.Sel != null) ed.Commit("Deselect", doc.WithSel(null), null); return; }
                using (GraphicsPath p = new GraphicsPath()) { if (t == Tool.Rect) p.AddRectangle(r); else p.AddEllipse(r); ed.SelectPath(p, mode, v["feather"], t == Tool.Ellipse); }
            }
            else if (t == Tool.Lasso) { PointF[] q = points.ToArray(); points.Clear(); if (q.Length > 2) using (GraphicsPath p = new GraphicsPath()) { p.AddPolygon(q); ed.SelectPath(p, mode, v["feather"], true); } else if (mode == 0 && doc.Sel != null) ed.Commit("Deselect", doc.WithSel(null), null); }
            else if (t == Tool.Gradient) { if (Math.Abs(now.X - start.X) + Math.Abs(now.Y - start.Y) > 1) ed.DoGradient(start, now, v.Clone()); }
            else if (t == Tool.Shape) using (GraphicsPath p = ShapePath()) if (p.PointCount > 0) ed.AddShape(p, v);
        }

        public void FinishPoly()
        {
            PointF[] q = points.ToArray(); points.Clear(); Invalidate();
            if (q.Length > 2) using (GraphicsPath p = new GraphicsPath()) { p.AddPolygon(q); ed.SelectPath(p, mode, ed.ToolNow.V["feather"], true); }
        }
        public bool PolyOpen { get { return points.Count > 0 && ed.ToolNow.T == Tool.Poly; } }
        public void PolyBack() { if (points.Count > 0) points.RemoveAt(points.Count - 1); Invalidate(); }

        void Pick()
        {
            int k = new int[] { 0, 1, 2, 5 }[Math.Max(0, Math.Min(3, ed.ToolNow.T == Tool.Eyedrop ? ed.ToolNow.V.Int("area") : 0))], x = (int)Math.Floor(now.X), y = (int)Math.Floor(now.Y);
            Rectangle r = Rectangle.Intersect(View.Area, new Rectangle(x - k, y - k, 2 * k + 1, 2 * k + 1));
            if (!View.Area.Contains(x, y) || r.IsEmpty) return;
            Raster f = Compositor.Flatten(ed.Doc, r);
            uint cr = 0, cg = 0, cb = 0, n = 0;
            foreach (uint p in f.P) { if (p >> 24 == 0) continue; cr += p >> 16 & 255; cg += p >> 8 & 255; cb += p & 255; n++; }
            if (n > 0) ed.SetColor((cr + n / 2) / n << 16 | (cg + n / 2) / n << 8 | (cb + n / 2) / n, Alt && ed.ToolNow.T == Tool.Eyedrop);
        }

        // ---- brush strokes ------------------------------------------------------------------------------------------------------------------

        void StartStroke(Tool t, Values v, DocState doc)
        {
            if (Alt && (t == Tool.Brush || t == Tool.Pencil)) { Pick(); return; }
            if (Alt && (t == Tool.Clone || t == Tool.Heal)) { source = start; hasSource = true; offsetKnown = false; Invalidate(); return; }
            BrushKind kind;
            switch (t)
            {
                case Tool.SelBrush: kind = Alt ? BrushKind.SelectRemove : BrushKind.SelectAdd; break;
                case Tool.Spot: kind = BrushKind.SpotHeal; break;
                case Tool.Liquify: kind = BrushKind.Push + Math.Max(0, Math.Min(3, v.Int("kind"))); break;
                default: kind = (BrushKind)Enum.Parse(typeof(BrushKind), t.ToString()); break;
            }
            string no = Stroke.Problem(doc, kind);
            if (no != null) { ed.Say(no); return; }
            if (kind == BrushKind.Clone || kind == BrushKind.Heal)
            {
                if (!hasSource) { ed.Say("First hold Alt and click the place to copy from"); return; }
                if (!offsetKnown) { cloneOff = new Point((int)Math.Round(source.X - start.X), (int)Math.Round(source.Y - start.Y)); offsetKnown = true; }
            }
            BrushSpec b = new BrushSpec { Kind = kind, Size = Math.Max(1, v["size"]), Hardness = t == Tool.Pencil ? 1 : v["hard"] / 100, Opacity = t == Tool.Spot || t == Tool.SelBrush || t == Tool.Heal || t == Tool.RedEye ? 1 : v["op"] / 100, Flow = t == Tool.Brush || t == Tool.Clone || t == Tool.History || t == Tool.Eraser ? v["flow"] / 100 : 1,
                Mode = t == Tool.Brush || t == Tool.Pencil || t == Tool.Clone ? (Blend)v.Int("mode") : Blend.Normal, Color = ed.Front, Range = v.Int("range"), More = v.Int("more") == 1, AllLayers = v.On("all"), OffX = cloneOff.X, OffY = cloneOff.Y, Past = ed.FirstState };
            stroke = new Stroke(doc, b);
            bool line = Shift && hasLast;
            Rectangle d = Rectangle.Empty;
            if (line) { stroke.To(lastEnd.X, lastEnd.Y); d = stroke.To(start.X, start.Y); d = Rectangle.Union(d, Rectangle.FromLTRB((int)Math.Min(lastEnd.X, start.X) - (int)b.Size, (int)Math.Min(lastEnd.Y, start.Y) - (int)b.Size, (int)Math.Max(lastEnd.X, start.X) + (int)b.Size, (int)Math.Max(lastEnd.Y, start.Y) + (int)b.Size)); }
            else d = stroke.To(start.X, start.Y);
            p0 = p1 = smooth = start;
            Touch(stroke.Live, d);
        }

        /// <summary>Draws a curve through the pointer positions, so fast strokes stay round.</summary>
        void Follow(PointF p, bool end)
        {
            double s = ed.ToolNow.V["smooth"] / 100;
            if (s > 0 && !end) { smooth = new PointF((float)(smooth.X + (p.X - smooth.X) * (1 - s)), (float)(smooth.Y + (p.Y - smooth.Y) * (1 - s))); p = smooth; }
            Rectangle d = Rectangle.Empty;
            PointF a = new PointF((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2), c = new PointF((p1.X + p.X) / 2, (p1.Y + p.Y) / 2);
            double len = Math.Abs(p.X - p0.X) + Math.Abs(p.Y - p0.Y);
            int n = (int)Math.Max(1, Math.Min(40, len / 4));
            for (int i = 1; i <= n; i++) { float t = i / (float)n, u = 1 - t; Add(ref d, stroke.To(u * u * a.X + 2 * u * t * p1.X + t * t * c.X, u * u * a.Y + 2 * u * t * p1.Y + t * t * c.Y)); }
            if (end) Add(ref d, stroke.To(p.X, p.Y));
            p0 = p1; p1 = p;
            if (!d.IsEmpty) Touch(stroke.Live, d); else Invalidate();
        }
        static void Add(ref Rectangle a, Rectangle b) { if (!b.IsEmpty) a = a.IsEmpty ? b : Rectangle.Union(a, b); }

        void EndStroke()
        {
            Stroke s = stroke;
            stroke = null;
            lastEnd = p1; hasLast = true;
            ed.FinishStroke(s, ed.ToolNow);
        }

        // ---- crop frame and free transform ------------------------------------------------------------------------------------------------------

        public RectangleF CropFrame;
        public PointF[] Quad;
        public Rectangle QuadBase;
        int grab;                   // 0 none, 1-4 corners, 5-8 sides, 9 inside, 10 turn
        RectangleF cropFrom; PointF[] quadFrom;

        static PointF Mid(PointF a, PointF b) { return new PointF((a.X + b.X) / 2, (a.Y + b.Y) / 2); }
        PointF[] Corners() { Pending p = ed.PendingNow; if (p.Mode == PendingMode.Transform) return Quad; RectangleF r = CropFrame; return new PointF[] { new PointF(r.Left, r.Top), new PointF(r.Right, r.Top), new PointF(r.Right, r.Bottom), new PointF(r.Left, r.Bottom) }; }

        int HitHandle(Point m)
        {
            Pending p = ed.PendingNow;
            if (p == null || p.Mode == PendingMode.None) return 0;
            if (p.Mode == PendingMode.Text) return 9;
            PointF[] q = Corners();
            int reach = Ui.S(9);
            for (int i = 0; i < 8; i++) { PointF d = i < 4 ? q[i] : Mid(q[i - 4], q[(i - 3) % 4]), c = ToClient(d.X, d.Y); if (Math.Abs(c.X - m.X) <= reach && Math.Abs(c.Y - m.Y) <= reach) return i + 1; }
            PointF at = ToDoc(m);
            bool ins = false;
            for (int i = 0, j = 3; i < 4; j = i++) if ((q[i].Y > at.Y) != (q[j].Y > at.Y) && at.X < (q[j].X - q[i].X) * (at.Y - q[i].Y) / (q[j].Y - q[i].Y) + q[i].X) ins = !ins;
            return ins ? 9 : p.Mode == PendingMode.Transform ? 10 : 0;
        }

        Cursor HandleCursor(Point m)
        {
            int h = grab != 0 ? grab : HitHandle(m);
            if (h == 0) return Cursors.Default;
            if (h == 9) return Cursors.SizeAll;
            if (h == 10) return Cursors.Hand;
            PointF[] q = Corners(); PointF c = new PointF((q[0].X + q[2].X) / 2, (q[0].Y + q[2].Y) / 2), d = h <= 4 ? q[h - 1] : Mid(q[h - 5], q[(h - 4) % 4]);
            double a = Math.Atan2(d.Y - c.Y, d.X - c.X) * 180 / Math.PI; int k = ((int)Math.Round(a / 45) % 4 + 4) % 4;
            return k == 0 ? Cursors.SizeWE : k == 1 ? Cursors.SizeNWSE : k == 2 ? Cursors.SizeNS : Cursors.SizeNESW;
        }

        void GrabHandle(MouseEventArgs e)
        {
            grab = HitHandle(e.Location);
            cropFrom = CropFrame; quadFrom = Quad == null ? null : (PointF[])Quad.Clone();
            if (grab == 9 && ed.PendingNow.Mode == PendingMode.Text) cropFrom = new RectangleF((float)ed.PendingNow.V["x"], (float)ed.PendingNow.V["y"], 0, 0);
        }

        void DragHandle()
        {
            Pending p = ed.PendingNow;
            if (p == null) { grab = 0; return; }
            float dx = now.X - start.X, dy = now.Y - start.Y;
            if (p.Mode == PendingMode.Text) { p.V["x"] = Math.Round(cropFrom.X + dx); p.V["y"] = Math.Round(cropFrom.Y + dy); ed.PreviewChanged(); return; }
            if (p.Mode == PendingMode.Crop) { DragCrop(dx, dy); Invalidate(); ed.StatusChanged(); return; }
            PointF[] q = (PointF[])quadFrom.Clone();
            PointF mid = new PointF((q[0].X + q[1].X + q[2].X + q[3].X) / 4, (q[0].Y + q[1].Y + q[2].Y + q[3].Y) / 4);
            if (grab == 9) { float mx = (float)Math.Round(dx), my = (float)Math.Round(dy); if (Shift) { if (Math.Abs(mx) > Math.Abs(my)) my = 0; else mx = 0; } for (int i = 0; i < 4; i++) q[i] = new PointF(q[i].X + mx, q[i].Y + my); }
            else if (grab == 10)
            {
                double a = Math.Atan2(now.Y - mid.Y, now.X - mid.X) - Math.Atan2(start.Y - mid.Y, start.X - mid.X);
                if (Shift) a = Math.Round(a / (Math.PI / 12)) * Math.PI / 12;
                q = EditorForm.Turned(q, mid, a);
            }
            else if (grab <= 4)
            {
                int c = grab - 1, o = (c + 2) % 4;
                if (Ctrl) q[c] = new PointF(q[c].X + dx, q[c].Y + dy);
                else
                {
                    PointF fix = Alt ? mid : q[o];
                    bool keep = p.V.On("keep") != Shift;
                    if (keep)
                    {
                        double vx = q[c].X - fix.X, vy = q[c].Y - fix.Y, k = ((q[c].X + dx - fix.X) * vx + (q[c].Y + dy - fix.Y) * vy) / Math.Max(1e-6, vx * vx + vy * vy);
                        if (Math.Abs(k) < 0.005) k = 0.005;
                        for (int i = 0; i < 4; i++) q[i] = new PointF((float)(fix.X + (q[i].X - fix.X) * k), (float)(fix.Y + (q[i].Y - fix.Y) * k));
                    }
                    else
                    {   // stretch along the two sides that meet at the opposite corner
                        int a = (o + 1) % 4, b = (o + 3) % 4;
                        double ax = q[a].X - q[o].X, ay = q[a].Y - q[o].Y, bx = q[b].X - q[o].X, by = q[b].Y - q[o].Y, det = ax * by - ay * bx, wx = q[c].X + dx - q[o].X, wy = q[c].Y + dy - q[o].Y;
                        if (Math.Abs(det) < 1e-6) return;
                        double u = (wx * by - wy * bx) / det, v = (ax * wy - ay * wx) / det;
                        if (Math.Abs(u) < 0.005) u = 0.005; if (Math.Abs(v) < 0.005) v = 0.005;
                        q[a] = new PointF((float)(q[o].X + ax * u), (float)(q[o].Y + ay * u)); q[b] = new PointF((float)(q[o].X + bx * v), (float)(q[o].Y + by * v));
                        q[c] = new PointF((float)(q[o].X + ax * u + bx * v), (float)(q[o].Y + ay * u + by * v));
                    }
                }
            }
            else
            {
                int a = grab - 5, b = (a + 1) % 4;
                float mx = dx, my = dy;
                if (!Ctrl)
                {   // only in the direction away from the opposite side
                    double nx = q[a].X - q[(a + 3) % 4].X, ny = q[a].Y - q[(a + 3) % 4].Y, l2 = Math.Max(1e-6, nx * nx + ny * ny), k = (dx * nx + dy * ny) / l2;
                    if (Math.Abs(1 + k) < 0.005) k = -0.995;
                    mx = (float)(nx * k); my = (float)(ny * k);
                }
                q[a] = new PointF(q[a].X + mx, q[a].Y + my); q[b] = new PointF(q[b].X + mx, q[b].Y + my);
            }
            Quad = q;
            ed.QuadDragged();
            Invalidate();
        }

        void DragCrop(float dx, float dy)
        {
            RectangleF r = cropFrom;
            Rectangle lim = ed.Doc.Area;
            float l = r.Left, t = r.Top, rr = r.Right, b = r.Bottom;
            if (grab == 9) { dx = Math.Max(lim.Left - l, Math.Min(lim.Right - rr, dx)); dy = Math.Max(lim.Top - t, Math.Min(lim.Bottom - b, dy)); CropFrame = new RectangleF(l + dx, t + dy, r.Width, r.Height); return; }
            bool left = grab == 1 || grab == 4 || grab == 8, right = grab == 2 || grab == 3 || grab == 6, top = grab == 1 || grab == 2 || grab == 5, bottom = grab == 3 || grab == 4 || grab == 7;
            if (left) l = Math.Max(lim.Left, Math.Min(rr - 1, l + dx)); if (right) rr = Math.Min(lim.Right, Math.Max(l + 1, rr + dx));
            if (top) t = Math.Max(lim.Top, Math.Min(b - 1, t + dy)); if (bottom) b = Math.Min(lim.Bottom, Math.Max(t + 1, b + dy));
            double ratio = ed.CropRatio();
            if (ratio > 0)
            {
                float w = rr - l, h = b - t;
                if (!left && !right) w = (float)(h * ratio); else if (!top && !bottom) h = (float)(w / ratio); else if (w / h > ratio) w = (float)(h * ratio); else h = (float)(w / ratio);
                // Stay inside the picture without losing the shape.
                float roomW = left ? rr - lim.Left : lim.Right - l, roomH = top ? b - lim.Top : lim.Bottom - t, k = Math.Min(1, Math.Min(roomW / w, roomH / h)); w *= k; h *= k;
                if (left) l = rr - w; else rr = l + w; if (top) t = b - h; else b = t + h;
            }
            CropFrame = RectangleF.FromLTRB(l, t, rr, b);
        }

        void DrawCrop(Graphics g)
        {
            RectangleF r = ClientRect(CropFrame);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(165, 0, 0, 0))) using (Region o = new Region(ClientRectangle)) { o.Exclude(r); g.FillRegion(b, o); }
            using (Pen p = new Pen(Color.FromArgb(120, 255, 255, 255))) for (int i = 1; i < 3; i++) { g.DrawLine(p, r.X + r.Width * i / 3, r.Y, r.X + r.Width * i / 3, r.Bottom); g.DrawLine(p, r.X, r.Y + r.Height * i / 3, r.Right, r.Y + r.Height * i / 3); }
            using (Pen p = new Pen(Color.White, Ui.S(1.5))) g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
            PointF[] q = Corners();
            for (int i = 0; i < 4; i++) { Knob(g, ToClient(q[i].X, q[i].Y)); PointF m = Mid(q[i], q[(i + 1) % 4]); Knob(g, ToClient(m.X, m.Y)); }
        }

        void DrawTransform(Graphics g)
        {
            if (Quad == null) return;
            PointF[] c = Array.ConvertAll(Quad, delegate(PointF p) { PointF q = ToClient(p.X, p.Y); return new PointF(Math.Max(-30000, Math.Min(30000, q.X)), Math.Max(-30000, Math.Min(30000, q.Y))); });
            using (Pen k = new Pen(Color.FromArgb(150, 0, 0, 0), Ui.S(3))) using (Pen w = new Pen(Ui.Accent, Ui.S(1.4))) { g.DrawPolygon(k, c); g.DrawPolygon(w, c); }
            for (int i = 0; i < 4; i++) { Knob(g, c[i]); Knob(g, Mid(c[i], c[(i + 1) % 4])); }
        }
    }
}
