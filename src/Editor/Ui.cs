using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SwiftPhoto.Editing
{
    /// <summary>Colours, fonts, icons and sizes shared by the whole editor window.</summary>
    internal static class Ui
    {
        public static readonly Color Bar = Color.FromArgb(0x20, 0x20, 0x20), Panel = Color.FromArgb(0x26, 0x26, 0x26), Field = Color.FromArgb(0x34, 0x34, 0x34), FieldHot = Color.FromArgb(0x3E, 0x3E, 0x3E),
            Fill = Color.FromArgb(0x2C, 0x56, 0x72), Line = Color.FromArgb(0x3C, 0x3C, 0x3C), Text = Color.FromArgb(0xE8, 0xE8, 0xE8), Dim = Color.FromArgb(0x9E, 0x9E, 0x9E), Off = Color.FromArgb(0x62, 0x62, 0x62), Accent = Color.FromArgb(0x4C, 0xB8, 0xFF), Canvas = Color.FromArgb(0x16, 0x16, 0x16);
        public static float Scale = 1;
        public static Font Font = new Font("Segoe UI", 12.5f, GraphicsUnit.Pixel), Bold = new Font("Segoe UI Semibold", 12.5f, GraphicsUnit.Pixel);
        public static int S(double v) { return (int)Math.Round(v * Scale); }

        public static void SetScale(float s)
        {
            if (s == Scale) return;
            Scale = s;
            Font = new Font("Segoe UI", S(12.5), GraphicsUnit.Pixel); Bold = new Font("Segoe UI Semibold", S(12.5), GraphicsUnit.Pixel);
        }

        public static readonly StringFormat Left = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };
        public static readonly StringFormat Right = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter };
        public static readonly StringFormat Center = new StringFormat(StringFormatFlags.NoWrap) { LineAlignment = StringAlignment.Center, Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter };

        public static void Prepare(Graphics g) { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit; g.PixelOffsetMode = PixelOffsetMode.Half; }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
        public static void Box(Graphics g, RectangleF r, Color c) { if (r.Width < 1 || r.Height < 1) return; using (GraphicsPath p = Round(r, S(4))) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p); }
        public static void Write(Graphics g, string s, Font f, Color c, RectangleF r, StringFormat how) { using (SolidBrush b = new SolidBrush(c)) g.DrawString(s, f, b, r, how); }
        public static Color Of(uint c) { return Color.FromArgb((int)(c | 0xFF000000)); }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr h, string app, string ids);
        public static void DarkScroll(Control c) { c.HandleCreated += delegate { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch (Exception) { } }; }

        static ContextMenuStrip lastMenu;
        /// <summary>A pop-up menu. Only one is ever open, so the one before it can go.</summary>
        public static ContextMenuStrip Menu()
        {
            if (lastMenu != null) lastMenu.Dispose();
            return lastMenu = new ContextMenuStrip { Renderer = new ViewerForm.DarkRenderer(), ForeColor = Text, Font = Font, ShowImageMargin = true };
        }
        public static void Add(ToolStripItemCollection items, string text, bool check, bool enabled, Action act)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text.Replace("&", "&&")) { ForeColor = Text, Checked = check, Enabled = enabled };
            i.Click += delegate { act(); };
            items.Add(i);
        }

        // ---- icons: a tiny drawing language on a 24 x 24 grid ---------------------------------------------------
        // M move, L lines, C curve, Z close, O circle (x y r), D dashed from here on, S solid, F fill from here on

        static readonly Dictionary<string, string> icons = new Dictionary<string, string> {
            { "move", "M12 3 L12 21 M3 12 L21 12 M9 6 L12 3 L15 6 M9 18 L12 21 L15 18 M6 9 L3 12 L6 15 M18 9 L21 12 L18 15" },
            { "rect", "D M4 5 L20 5 L20 19 L4 19 Z" }, { "ellipse", "D O12 12 8.5" },
            { "lasso", "M12 4 C20 4 23 11 18 14 C14 16.5 5 16 4 10.5 C3.3 6.5 7 4 12 4 M7 14.5 C4.5 16 6.5 19 9 18 C10.5 17 9.5 14.5 7 14.5 M7.5 18 L6 21.5" },
            { "poly", "M6 17 L4 7 L13 4 L20 10 L15 16 M6 17 L10 20" },
            { "wand", "M3.5 20.5 L13.5 10.5 M17 3 L17 7.5 M14.8 5.2 L19.2 5.2 M20 11 L20 14.5 M18.2 12.8 L21.8 12.8 M9 3.5 L9 7 M7.2 5.2 L10.8 5.2" },
            { "selbrush", "D O9.5 14 6.5 S M13 10.5 L20.5 3" }, { "crop", "M7 2 L7 17 L22 17 M2 7 L17 7 L17 22" },
            { "eyedrop", "M4 20 L5 16 L12.5 8.5 L15.5 11.5 L8 19 Z M11 7 L17 13 M14.5 9.5 L18 6 C20.5 3.5 20 3 17.5 5.5 L14 9" },
            { "spot", "M5 12.5 L12.5 5 C14.5 3 18 3 19.5 4.5 C21 6 21 9.5 19 11.5 L11.5 19 C9.5 21 6 21 4.5 19.5 C3 18 3 14.5 5 12.5 Z F O12 9.6 0.9 O14.4 12 0.9 O9.6 12 0.9 O12 14.4 0.9" },
            { "heal", "M4 14 L11 7 C13 5 16 5 17.5 6.5 C19 8 19 11 17 13 L10 20 C8 22 5.5 21.5 4 20 C2.5 18.5 2.5 15.5 4 14 Z M19 2 L19 6 M17 4 L21 4 F O10.6 13.4 1.1" },
            { "clone", "M4.5 20.5 L19.5 20.5 M6 17 L18 17 L18 13.5 L14 13.5 C13 11 15.5 9.5 15.5 6.5 C15.5 4 13.8 3 12 3 C10.2 3 8.5 4 8.5 6.5 C8.5 9.5 11 11 10 13.5 L6 13.5 Z" },
            { "redeye", "M2.5 12 C7 5.5 17 5.5 21.5 12 C17 18.5 7 18.5 2.5 12 Z M9.5 9.5 L14.5 14.5 M14.5 9.5 L9.5 14.5" },
            { "brush", "M20.5 3.5 L12.5 13.5 L10 11.2 Z M9.5 12.5 C6.5 12.5 7 16 6.3 17.8 C5.8 19 4.8 19.6 3.5 19.6 C7 22 12 20 12 14.8 Z" },
            { "pencil", "M4 20 L5 16 L16 5 L19 8 L8 19 Z M14 7 L17 10" },
            { "history", "M20.5 5.5 L13.5 14.5 L11 12.2 Z M10.5 13.5 C8 13.5 8 16.5 7.5 18 C7 19 6.3 19.6 5 19.6 C8 21.8 12.5 20 12.8 15.6 Z M3.5 8.5 C4.5 4.5 8.5 2.5 12 4 M3.5 4 L3.5 8.5 L8 8.5" },
            { "eraser", "M9 20 L3.8 14.8 L14.3 4.3 L20.5 10.5 L11 20 Z M8.5 10 L14.8 16.3 M11 20 L20.5 20" },
            { "gradient", "M3.5 5 L20.5 5 L20.5 19 L3.5 19 Z M6 5 L6 19 M8 5 L8 19 M10.5 5 L10.5 19 M14 5 L14 19" },
            { "bucket", "M4.5 12 L11.5 5 L18.5 12 L11.5 19 Z M9 7.5 L6.5 3 M4.5 12 L18.5 12 F M20.5 14.5 C22.5 18 22 20 20.5 20 C19 20 18.5 18 20.5 14.5 Z" },
            { "blur", "M12 3 C16 9 18 11.5 18 15 C18 18.5 15.5 21 12 21 C8.5 21 6 18.5 6 15 C6 11.5 8 9 12 3 Z" }, { "sharpen", "M12 3.5 L20 20 L4 20 Z M12 3.5 L12 20" },
            { "smudge", "M9 21 L9 15 L5.8 12.5 C4.8 11.3 6 9.8 7.5 10.4 L10 12 L10 4.7 C10 3 12.7 3 12.7 4.7 L12.7 10 L17 11 C18.6 11.5 19 12.6 18.7 14 L17.2 21 Z" },
            { "liquify", "M3 7 C7 2.5 10 11.5 14 7 C17 4 19 5 21 7 M3 13 C7 8.5 10 17.5 14 13 C17 10 19 11 21 13 M3 19 C7 14.5 10 23.5 14 19 C17 16 19 17 21 19" },
            { "dodge", "O12 12 4.2 M12 2.5 L12 5 M12 19 L12 21.5 M2.5 12 L5 12 M19 12 L21.5 12 M5.3 5.3 L7 7 M17 17 L18.7 18.7 M5.3 18.7 L7 17 M17 7 L18.7 5.3" }, { "burn", "M12 2.5 C13 8 18.5 10 18.5 15 C18.5 19 15.5 21.5 12 21.5 C8.5 21.5 5.5 19 5.5 15 C5.5 12 8 11 8.7 7.5 C10 9 10.8 10 11 11.5 C12.7 9 12.7 6 12 2.5 Z" },
            { "sponge", "M5 7 C4 4.5 7 3.5 9 5 C11 3 14 3 15.5 5 C18 3.5 20.5 5 19.5 7.5 C21.5 10 21 13 19.5 15 C20.5 18.5 18 20 15.5 19 C13 21 10 21 8.5 19 C5.5 20.5 3.5 18.5 4.5 15.5 C2.5 13 3 9.5 5 7 Z O9 10 1.2 O14.5 9 1 O12 14 1.4 O16 14.5 0.9" },
            { "text", "M5 7.5 L5 4 L19 4 L19 7.5 M12 4 L12 20 M9 20 L15 20" }, { "shape", "M3.5 10 L14 10 L14 20.5 L3.5 20.5 Z O15 8.5 5.5" },
            { "hand", "M6 14 L6 8 C6 6.3 8.2 6.3 8.2 8 L8.2 11 L8.2 5 C8.2 3.3 10.5 3.3 10.5 5 L10.5 10.5 L10.5 4 C10.5 2.3 12.8 2.3 12.8 4 L12.8 10.5 L12.8 5.5 C12.8 3.8 15 3.8 15 5.5 L15 13 L17 10.5 C18.2 9.3 20 10.5 19 12.2 L15.6 18.5 C14.6 20.5 13 21.3 11 21.3 C8 21.3 6 19 6 14 Z" },
            { "zoom", "O10 10 6.5 M15 15 L21 21" }, { "eye", "M2.5 12 C7 6 17 6 21.5 12 C17 18 7 18 2.5 12 Z F O12 12 2.8" }, { "plus", "M12 5 L12 19 M5 12 L19 12" },
            { "trash", "M4 6.5 L20 6.5 M9 6.5 L9.5 3.5 L14.5 3.5 L15 6.5 M6 6.5 L7 20.5 L17 20.5 L18 6.5 M10 10 L10.3 17 M14 10 L13.7 17" }, { "copy", "M8 8 L20 8 L20 20 L8 20 Z M16 8 L16 4 L4 4 L4 16 L8 16" },
            { "mask", "M3.5 5 L20.5 5 L20.5 19 L3.5 19 Z F O12 12 4" }, { "adjust", "O12 12 8 F M12 4 C22.5 4 22.5 20 12 20 Z" }, { "up", "M5 15 L12 8 L19 15" }, { "down", "M5 9 L12 16 L19 9" },
            { "clip", "M7 4 L7 14 L17 14 M13.5 10.5 L17 14 L13.5 17.5" }, { "swap", "M7 17 L17 7 M11 7 L17 7 L17 13 M7 11 L7 17 L13 17" }, { "check", "M5 12.5 L10 17.5 L19.5 7" } };

        public static void Icon(Graphics g, string name, RectangleF r, Color color)
        {
            string code;
            if (!icons.TryGetValue(name, out code)) return;
            float k = Math.Min(r.Width, r.Height) / 24f, ox = r.X + (r.Width - 24 * k) / 2, oy = r.Y + (r.Height - 24 * k) / 2;
            string[] t = code.Replace("M", " M ").Replace("L", " L ").Replace("C", " C ").Replace("Z", " Z ").Replace("O", " O ").Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Func<string, float> num = delegate(string s) { return float.Parse(s, CultureInfo.InvariantCulture); };
            using (Pen pen = new Pen(color, Math.Max(1f, 1.55f * k)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round }) using (SolidBrush fill = new SolidBrush(color))
            {
                bool filled = false;
                GraphicsPath p = new GraphicsPath();
                PointF at = PointF.Empty;
                Action flush = delegate { if (p.PointCount > 0) { if (filled) g.FillPath(fill, p); else g.DrawPath(pen, p); } p.Dispose(); p = new GraphicsPath(); };
                for (int i = 0; i < t.Length; i++)
                {
                    switch (t[i])
                    {
                        case "D": pen.DashStyle = DashStyle.Dash; pen.DashPattern = new float[] { 1.7f, 1.7f }; pen.StartCap = pen.EndCap = LineCap.Flat; break;
                        case "S": flush(); pen.DashStyle = DashStyle.Solid; pen.StartCap = pen.EndCap = LineCap.Round; break;
                        case "F": flush(); filled = true; break;
                        case "M": p.StartFigure(); at = new PointF(ox + num(t[i + 1]) * k, oy + num(t[i + 2]) * k); i += 2; break;
                        case "L": { PointF q = new PointF(ox + num(t[i + 1]) * k, oy + num(t[i + 2]) * k); p.AddLine(at, q); at = q; i += 2; break; }
                        case "C": { PointF a = new PointF(ox + num(t[i + 1]) * k, oy + num(t[i + 2]) * k), b = new PointF(ox + num(t[i + 3]) * k, oy + num(t[i + 4]) * k), q = new PointF(ox + num(t[i + 5]) * k, oy + num(t[i + 6]) * k); p.AddBezier(at, a, b, q); at = q; i += 6; break; }
                        case "Z": p.CloseFigure(); break;
                        case "O": { float x = ox + num(t[i + 1]) * k, y = oy + num(t[i + 2]) * k, rad = num(t[i + 3]) * k; p.StartFigure(); p.AddEllipse(x - rad, y - rad, rad * 2, rad * 2); p.StartFigure(); i += 3; break; }
                    }
                }
                flush(); p.Dispose();
            }
        }
    }

    /// <summary>Base for the editor's own controls: no flicker, dark, redraws on hover.</summary>
    internal class Bare : Control
    {
        protected bool Hot;
        public Bare()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Ui.Panel;
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); Hot = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); Hot = false; Invalidate(); }

        protected sealed override void OnPaint(PaintEventArgs e)
        {
            // A paint error must never escape: WinForms would stop drawing the control for good.
            try { e.Graphics.Clear(BackColor); Ui.Prepare(e.Graphics); Draw(e.Graphics); }
            catch (Exception x) { Log.Write("Paint " + GetType().Name + ": " + x); }
        }
        protected virtual void Draw(Graphics g) { }
    }

    internal sealed class IconButton : Bare
    {
        public string Icon; public Func<bool> On, CanUse; public Action Do; public string Caption; public bool Main;
        public IconButton(string icon, string tip, ToolTip tips, Action act) { Icon = icon; Do = act; if (tips != null) tips.SetToolTip(this, tip); AccessibleName = tip; }
        bool Usable { get { return Enabled && (CanUse == null || CanUse()); } }
        protected override void Draw(Graphics g)
        {
            bool ok = Usable, on = On != null && On();
            if (Caption != null)
            {
                Ui.Box(g, ClientRectangle, Main ? (Hot && ok ? ControlPaint.Light(Ui.Accent, 0.3f) : Ui.Accent) : Hot && ok ? Ui.FieldHot : Ui.Field);
                Ui.Write(g, Caption, Main ? Ui.Bold : Ui.Font, !ok ? Ui.Off : Main ? Color.FromArgb(0x10, 0x20, 0x2C) : Ui.Text, ClientRectangle, Ui.Center);
                return;
            }
            if (on) Ui.Box(g, ClientRectangle, Color.FromArgb(0x1F, 0x4A, 0x66)); else if (Hot && ok) Ui.Box(g, ClientRectangle, Ui.FieldHot);
            int pad = (int)(Math.Min(Width, Height) * 0.2);
            Ui.Icon(g, Icon, Rectangle.Inflate(ClientRectangle, -pad, -pad), !ok ? Ui.Off : on ? Ui.Accent : Ui.Text);
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location) && Usable) Do(); }
    }

    /// <summary>One setting: a slider, menu, check box, colour, text box or curve, depending on its Param.</summary>
    internal sealed class ParamRow : Bare
    {
        public readonly Param P;
        public readonly Values V;
        public Action Changed;
        public int[][] Histogram;
        readonly TextBox box;
        TextBox typing;
        bool dragging;
        int point = -1;

        public ParamRow(Param p, Values v)
        {
            P = p; V = v;
            AccessibleName = p.Label;
            if (p.Type == PType.Text)
            {
                box = new TextBox { Multiline = true, AcceptsReturn = true, BorderStyle = BorderStyle.FixedSingle, BackColor = Ui.Field, ForeColor = Ui.Text, Font = Ui.Font, ScrollBars = ScrollBars.Vertical, Text = v.Text(p.Key).Replace("\n", "\r\n"), MaxLength = 5000 };
                Ui.DarkScroll(box);
                box.TextChanged += delegate { V.Set(P.Key, box.Text.Replace("\r\n", "\n")); Fire(); };
                Controls.Add(box);
            }
        }

        public TextBox TextBox { get { return box; } }
        public int Want(int width) { return P.Type == PType.Curve ? Math.Min(width, Ui.S(260)) : P.Type == PType.Text ? Ui.S(96) : P.Type == PType.Note ? Ui.S(24) : Ui.S(27); }

        void Fire() { if (Changed != null) Changed(); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (box != null) { box.Font = Ui.Font; box.Bounds = ClientRectangle; }
        }

        // Small values get more room on sliders that cover a huge range.
        double ToPos(double v) { double t = (v - P.Min) / (P.Max - P.Min); return P.Curved ? Math.Pow(Math.Max(0, t), 1 / 2.5) : t; }
        double FromPos(double t) { t = Math.Max(0, Math.Min(1, t)); return P.Limit(P.Min + (P.Max - P.Min) * (P.Curved ? Math.Pow(t, 2.5) : t)); }
        string Shown { get { return V[P.Key].ToString(P.Decimals == 0 ? "0" : "0." + new string('0', P.Decimals), CultureInfo.CurrentCulture) + P.Unit; } }

        protected override void Draw(Graphics g)
        {
            Rectangle r = ClientRectangle;
            Color text = Enabled ? Ui.Text : Ui.Off, dim = Enabled ? Ui.Dim : Ui.Off;
            int pad = Ui.S(8);
            switch (P.Type)
            {
                case PType.Number:
                    Ui.Box(g, r, Hot || dragging ? Ui.FieldHot : Ui.Field);
                    float at = (float)(ToPos(V[P.Key]) * r.Width), zero = P.Min < 0 && P.Max > 0 ? (float)(ToPos(0) * r.Width) : 0;
                    using (GraphicsPath clip = Ui.Round(r, Ui.S(4))) { g.SetClip(clip); using (SolidBrush b = new SolidBrush(Enabled ? Ui.Fill : Ui.Field)) g.FillRectangle(b, Math.Min(at, zero), 0, Math.Abs(at - zero), r.Height); using (SolidBrush b = new SolidBrush(Ui.Accent)) if (Enabled) g.FillRectangle(b, Math.Max(0, Math.Min(r.Width - Ui.S(2), at - Ui.S(1))), 0, Ui.S(2), r.Height); g.ResetClip(); }
                    float vw = g.MeasureString(Shown, Ui.Font).Width + 2;
                    Ui.Write(g, P.Label, Ui.Font, dim, new RectangleF(pad, 0, r.Width - pad * 2 - vw, r.Height), Ui.Left);
                    Ui.Write(g, Shown, Ui.Font, text, new RectangleF(0, 0, r.Width - pad + 2, r.Height), Ui.Right);
                    break;
                case PType.Choice: case PType.Font:
                    Ui.Box(g, r, Hot ? Ui.FieldHot : Ui.Field);
                    string c = P.Type == PType.Font ? V.Text(P.Key) : P.Choices[Math.Max(0, Math.Min(P.Choices.Length - 1, V.Int(P.Key)))];
                    float lw = P.Label.Length == 0 ? 0 : g.MeasureString(P.Label, Ui.Font).Width + Ui.S(4);
                    if (lw > 0) Ui.Write(g, P.Label, Ui.Font, dim, new RectangleF(pad, 0, lw + 2, r.Height), Ui.Left);
                    Ui.Write(g, c, Ui.Font, text, new RectangleF(pad + lw, 0, r.Width - pad - lw - Ui.S(20), r.Height), lw > 0 ? Ui.Right : Ui.Left);
                    Ui.Icon(g, "down", new RectangleF(r.Right - Ui.S(19), (r.Height - Ui.S(13)) / 2f, Ui.S(13), Ui.S(13)), dim);
                    break;
                case PType.Bool:
                    int q = Ui.S(16);
                    RectangleF k = new RectangleF(Ui.S(2), (r.Height - q) / 2f, q, q);
                    bool on = V.On(P.Key);
                    Ui.Box(g, k, on && Enabled ? Ui.Accent : Hot ? Ui.FieldHot : Ui.Field);
                    if (on) Ui.Icon(g, "check", k, Color.FromArgb(0x10, 0x20, 0x2C));
                    Ui.Write(g, P.Label, Ui.Font, text, new RectangleF(q + Ui.S(8), 0, r.Width - q - Ui.S(8), r.Height), Ui.Left);
                    break;
                case PType.Color:
                    Ui.Box(g, r, Hot ? Ui.FieldHot : Ui.Field);
                    Ui.Box(g, new RectangleF(r.Right - Ui.S(46), Ui.S(4), Ui.S(42), r.Height - Ui.S(8)), Ui.Of(V.Color(P.Key)));
                    Ui.Write(g, P.Label, Ui.Font, dim, new RectangleF(pad, 0, r.Width - Ui.S(56), r.Height), Ui.Left);
                    break;
                case PType.Note: Ui.Write(g, P.Label, Ui.Bold, Ui.Dim, new RectangleF(0, 0, r.Width, r.Height), Ui.Left); break;
                case PType.Curve: DrawCurve(g); break;
            }
        }

        // ---- curve --------------------------------------------------------------------------------------------------

        string CurveKey { get { return "c" + Math.Max(0, Math.Min(3, V.Int("ch"))); } }
        List<PointF> Points()
        {
            List<PointF> l = new List<PointF>();
            foreach (string s in V.Text(CurveKey).Split(';')) { string[] q = s.Split(','); float x, y; if (q.Length == 2 && float.TryParse(q[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) && float.TryParse(q[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)) l.Add(new PointF(x, y)); }
            return l;
        }
        void Keep(List<PointF> l)
        {
            List<string> s = new List<string>();
            foreach (PointF p in l) s.Add(((int)p.X).ToString(CultureInfo.InvariantCulture) + "," + ((int)p.Y).ToString(CultureInfo.InvariantCulture));
            V.Set(CurveKey, string.Join(";", s.ToArray()));
            Invalidate(); Fire();
        }
        PointF ToScreen(PointF p) { return new PointF(p.X / 255 * (Width - 1), (1 - p.Y / 255) * (Height - 1)); }

        void DrawCurve(Graphics g)
        {
            int ch = V.Int("ch");
            Color[] tint = { Ui.Text, Color.FromArgb(255, 110, 110), Color.FromArgb(120, 220, 120), Color.FromArgb(120, 170, 255) };
            Ui.Box(g, ClientRectangle, Color.FromArgb(0x1A, 0x1A, 0x1A));
            DrawHistogram(g, Histogram, ch, ClientRectangle);
            using (Pen p = new Pen(Ui.Line)) { for (int i = 1; i < 4; i++) { g.DrawLine(p, Width * i / 4, 0, Width * i / 4, Height); g.DrawLine(p, 0, Height * i / 4, Width, Height * i / 4); } g.DrawLine(p, 0, Height, Width, 0); }
            byte[] t = Adjusts.CurveTable(V.Text(CurveKey));
            PointF[] line = new PointF[256];
            for (int i = 0; i < 256; i++) line[i] = ToScreen(new PointF(i, t[i]));
            using (Pen p = new Pen(tint[Math.Max(0, Math.Min(3, ch))], Ui.S(1.6))) g.DrawLines(p, line);
            List<PointF> pts = Points();
            for (int i = 0; i < pts.Count; i++) { PointF s = ToScreen(pts[i]); int r = Ui.S(4); using (SolidBrush b = new SolidBrush(i == point ? Ui.Accent : Ui.Text)) g.FillEllipse(b, s.X - r, s.Y - r, r * 2, r * 2); }
        }

        public static void DrawHistogram(Graphics g, int[][] h, int ch, Rectangle r)
        {
            if (h == null) return;
            int[] v = h[Math.Max(0, Math.Min(3, ch))];
            int[] sorted = (int[])v.Clone(); Array.Sort(sorted);
            double top = Math.Max(1, sorted[250] * 1.15);         // a few extreme bars shouldn't flatten the rest
            PointF[] p = new PointF[258];
            for (int i = 0; i < 256; i++) p[i] = new PointF(r.X + i / 255f * r.Width, (float)(r.Bottom - Math.Min(1, v[i] / top) * r.Height * 0.92));
            p[256] = new PointF(r.Right, r.Bottom); p[257] = new PointF(r.X, r.Bottom);
            using (SolidBrush b = new SolidBrush(Color.FromArgb(0x50, 0x50, 0x50))) g.FillPolygon(b, p);
        }

        void CurveDown(Point m)
        {
            List<PointF> l = Points();
            point = -1;
            for (int i = 0; i < l.Count; i++) { PointF s = ToScreen(l[i]); if (Math.Abs(s.X - m.X) < Ui.S(9) && Math.Abs(s.Y - m.Y) < Ui.S(9)) point = i; }
            if (point < 0 && l.Count < 16)
            {
                PointF n = new PointF(Math.Max(0, Math.Min(255, (float)Math.Round(m.X * 255.0 / Width))), Math.Max(0, Math.Min(255, (float)Math.Round(255 - m.Y * 255.0 / Height))));
                int at = 0;
                while (at < l.Count && l[at].X < n.X) at++;
                if (at < l.Count && l[at].X == n.X) { point = at; return; }
                l.Insert(at, n); point = at;
                Keep(l);
            }
        }

        void CurveDrag(Point m)
        {
            List<PointF> l = Points();
            if (point < 0 || point >= l.Count) return;
            bool inner = point > 0 && point < l.Count - 1;
            if (inner && (m.X < -Ui.S(24) || m.Y < -Ui.S(24) || m.X > Width + Ui.S(24) || m.Y > Height + Ui.S(24))) { l.RemoveAt(point); point = -1; Keep(l); return; }
            float lo = point == 0 ? 0 : l[point - 1].X + 1, hi = point == l.Count - 1 ? 255 : l[point + 1].X - 1;
            l[point] = new PointF(Math.Max(lo, Math.Min(hi, (float)Math.Round(m.X * 255.0 / Width))), Math.Max(0, Math.Min(255, (float)Math.Round(255 - m.Y * 255.0 / Height))));
            Keep(l);
        }

        // ---- input --------------------------------------------------------------------------------------------------------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (typing != null) EndTyping(true);
            if (P.Type == PType.Number) { if (e.Clicks == 2) { dragging = false; StartTyping(); return; } dragging = true; Move(e.X); }
            else if (P.Type == PType.Curve) { dragging = true; CurveDown(e.Location); Invalidate(); }
        }
        new void Move(int x) { double v = FromPos(x / (double)Math.Max(1, Width)); if (v != V[P.Key]) Set(v); }
        public void Set(double v) { V[P.Key] = P.Limit(v); Invalidate(); Fire(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!dragging) return;
            if (P.Type == PType.Number) Move(e.X); else if (P.Type == PType.Curve) CurveDrag(e.Location);
        }

        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); dragging = false; Invalidate(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
            if (e.Button == MouseButtons.Right && P.Type == PType.Number) { Set(P.Def); return; }
            if (e.Button != MouseButtons.Left || !ClientRectangle.Contains(e.Location)) return;
            if (P.Type == PType.Bool) Set(V.On(P.Key) ? 0 : 1);
            else if (P.Type == PType.Color)
            {
                uint c;
                if (PickColor(FindForm(), V.Color(P.Key), out c)) Set(c);
            }
            else if (P.Type == PType.Font) ShowFonts();
            else if (P.Type == PType.Choice)
            {
                ContextMenuStrip m = Ui.Menu();
                for (int i = 0; i < P.Choices.Length; i++) { int k = i; Ui.Add(m.Items, P.Choices[i], i == V.Int(P.Key), true, delegate { Set(k); }); }
                m.Show(this, new Point(0, Height));
            }
        }

        void ShowFonts()
        {
            ListBox l = new ListBox { BorderStyle = BorderStyle.None, BackColor = Ui.Panel, ForeColor = Ui.Text, Font = Ui.Font, IntegralHeight = false, Size = new Size(Width - 2, Ui.S(340)) };
            Ui.DarkScroll(l);
            foreach (FontFamily f in FontFamily.Families) { if (f.Name.Length > 0) l.Items.Add(f.Name); f.Dispose(); }
            l.SelectedItem = V.Text(P.Key);
            ToolStripDropDown d = new ToolStripDropDown { Renderer = new ViewerForm.DarkRenderer(), Padding = new Padding(1), AutoClose = true };
            d.Items.Add(new ToolStripControlHost(l) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false, Size = l.Size });
            l.SelectedIndexChanged += delegate { if (l.SelectedItem != null) { V.Set(P.Key, (string)l.SelectedItem); Invalidate(); Fire(); } };
            l.MouseUp += delegate { d.Close(); };
            l.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) d.Close(); };
            d.Closed += delegate { BeginInvoke((Action)delegate { d.Dispose(); }); };
            d.Show(this, new Point(0, Height));
            l.Focus();
        }

        public static bool PickColor(IWin32Window owner, uint c, out uint result)
        {
            using (ColorDialog d = new ColorDialog { FullOpen = true, AnyColor = true, Color = Ui.Of(c) })
            {
                result = c;
                if (d.ShowDialog(owner) != DialogResult.OK) return false;
                result = (uint)d.Color.ToArgb() | 0xFF000000;
                return true;
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (P.Type != PType.Number || e.Delta == 0) return;
            double step = Math.Pow(10, -P.Decimals) * (P.Max - P.Min > 400 && V[P.Key] >= 100 ? 10 : 1);
            Set(V[P.Key] + Math.Sign(e.Delta) * step);
            HandledMouseEventArgs h = e as HandledMouseEventArgs;
            if (h != null) h.Handled = true;
        }

        void StartTyping()
        {
            typing = new TextBox { BorderStyle = BorderStyle.None, BackColor = Ui.FieldHot, ForeColor = Ui.Text, Font = Ui.Font, TextAlign = HorizontalAlignment.Right, Text = V[P.Key].ToString(CultureInfo.CurrentCulture) };
            typing.SetBounds(Width / 2, (Height - typing.PreferredHeight) / 2, Width / 2 - Ui.S(8), typing.PreferredHeight);
            typing.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Tab) { e.SuppressKeyPress = true; EndTyping(true); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndTyping(false); }
            };
            typing.LostFocus += delegate { EndTyping(true); };
            Controls.Add(typing);
            typing.Focus(); typing.SelectAll();
        }

        void EndTyping(bool keep)
        {
            TextBox t = typing;
            if (t == null) return;
            typing = null;
            double v;
            if (keep && double.TryParse(t.Text.Trim().TrimEnd('%', '°').Replace("px", ""), NumberStyles.Float, CultureInfo.CurrentCulture, out v)) Set(v);
            BeginInvoke((Action)delegate { t.Dispose(); });
            Controls.Remove(t);
            EditorForm f = FindForm() as EditorForm;
            if (f != null) f.FocusCanvas();
        }
    }

    /// <summary>Colour square, hue strip and the two working colours.</summary>
    internal sealed class ColorBox : Bare
    {
        public uint Front = 0xFF000000, Back = 0xFFFFFFFF;
        public Action Changed;
        float h, s, v;
        int drag;
        Bitmap square; float squareHue = -1;

        public void Set(uint c)
        {
            Front = c | 0xFF000000;
            float r = (c >> 16 & 255) / 255f, g = (c >> 8 & 255) / 255f, b = (c & 255) / 255f, hi = Math.Max(r, Math.Max(g, b)), d = hi - Math.Min(r, Math.Min(g, b));
            v = hi; s = hi <= 0 ? 0 : d / hi;
            if (d > 0) { h = hi == r ? (g - b) / d : hi == g ? (b - r) / d + 2 : (r - g) / d + 4; if (h < 0) h += 6; }
            Invalidate();
            if (Changed != null) Changed();
        }
        public void Swap() { uint t = Back; Back = Front; Set(t); }
        public void Default() { Back = 0xFFFFFFFF; Set(0xFF000000); }

        static uint FromHsv(float h, float s, float v)
        {
            int i = (int)h % 6; float f = h - (int)h, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f)), r, g, b;
            switch (i) { case 0: r = v; g = t; b = p; break; case 1: r = q; g = v; b = p; break; case 2: r = p; g = v; b = t; break; case 3: r = p; g = q; b = v; break; case 4: r = t; g = p; b = v; break; default: r = v; g = p; b = q; break; }
            return 0xFF000000 | (uint)(r * 255 + 0.5f) << 16 | (uint)(g * 255 + 0.5f) << 8 | (uint)(b * 255 + 0.5f);
        }

        Rectangle Sq { get { int p = Ui.S(10); return new Rectangle(p, p, Width - p * 3 - Ui.S(16), Height - p * 2 - Ui.S(38)); } }
        Rectangle Strip { get { Rectangle q = Sq; return new Rectangle(q.Right + Ui.S(10), q.Y, Ui.S(16), q.Height); } }
        Rectangle FrontAt { get { return new Rectangle(Ui.S(10), Height - Ui.S(40), Ui.S(34), Ui.S(26)); } }
        Rectangle BackAt { get { return new Rectangle(Ui.S(34), Height - Ui.S(32), Ui.S(34), Ui.S(26)); } }
        Rectangle SwapAt { get { return new Rectangle(Ui.S(74), Height - Ui.S(33), Ui.S(20), Ui.S(20)); } }
        Rectangle HexAt { get { return new Rectangle(Width - Ui.S(92), Height - Ui.S(36), Ui.S(82), Ui.S(26)); } }

        protected override void Draw(Graphics g)
        {
            Rectangle q = Sq, t = Strip;
            if (q.Width < 4 || q.Height < 4) return;
            if (square == null || squareHue != h)
            {
                if (square == null) square = new Bitmap(64, 64, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                for (int y = 0; y < 64; y++) for (int x = 0; x < 64; x++) square.SetPixel(x, y, Color.FromArgb((int)FromHsv(h, x / 63f, 1 - y / 63f)));
                squareHue = h;
            }
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.SetClip(q); g.DrawImage(square, new Rectangle(q.X - q.Width / 126, q.Y - q.Height / 126, q.Width + q.Width / 63 + 1, q.Height + q.Height / 63 + 1)); g.ResetClip();
            for (int i = 0; i < t.Height; i++) using (SolidBrush b = new SolidBrush(Color.FromArgb((int)FromHsv(Math.Min(5.999f, i * 6f / t.Height), 1, 1)))) g.FillRectangle(b, t.X, t.Y + i, t.Width, 1);
            float mx = q.X + s * q.Width, my = q.Y + (1 - v) * q.Height, r = Ui.S(5), hy = t.Y + h / 6 * t.Height;
            using (Pen a = new Pen(Color.Black, Ui.S(3))) using (Pen w = new Pen(Color.White, Ui.S(1.5))) { g.DrawEllipse(a, mx - r, my - r, r * 2, r * 2); g.DrawEllipse(w, mx - r, my - r, r * 2, r * 2); g.DrawRectangle(a, t.X - 1, hy - Ui.S(2), t.Width + 2, Ui.S(4)); g.DrawRectangle(w, t.X - 1, hy - Ui.S(2), t.Width + 2, Ui.S(4)); }
            using (Pen w = new Pen(Color.FromArgb(0x90, 0x90, 0x90)))
            {
                using (SolidBrush b = new SolidBrush(Ui.Of(Back))) g.FillRectangle(b, BackAt); g.DrawRectangle(w, BackAt);
                using (SolidBrush b = new SolidBrush(Ui.Of(Front))) g.FillRectangle(b, FrontAt); g.DrawRectangle(w, FrontAt);
            }
            Ui.Icon(g, "swap", SwapAt, Ui.Dim);
            Ui.Box(g, HexAt, Ui.Field);
            Ui.Write(g, "#" + (Front & 0xFFFFFF).ToString("X6"), Ui.Font, Ui.Text, HexAt, Ui.Center);
        }

        void Drag(Point p)
        {
            Rectangle q = Sq;
            if (drag == 1) { s = Math.Max(0, Math.Min(1, (p.X - q.X) / (float)q.Width)); v = Math.Max(0, Math.Min(1, 1 - (p.Y - q.Y) / (float)q.Height)); }
            else h = Math.Max(0, Math.Min(5.999f, (p.Y - q.Y) * 6f / q.Height));
            Front = FromHsv(h, s, v);
            Invalidate();
            if (Changed != null) Changed();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            drag = Sq.Contains(e.Location) ? 1 : Strip.Contains(e.Location) ? 2 : 0;
            if (drag != 0) { Drag(e.Location); return; }
            uint c;
            if (SwapAt.Contains(e.Location)) Swap();
            else if (FrontAt.Contains(e.Location) || HexAt.Contains(e.Location)) { if (ParamRow.PickColor(FindForm(), Front, out c)) Set(c); }
            else if (BackAt.Contains(e.Location) && ParamRow.PickColor(FindForm(), Back, out c)) { Back = c; Invalidate(); if (Changed != null) Changed(); }
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag != 0 && e.Button == MouseButtons.Left) Drag(e.Location); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = 0; }
        protected override void Dispose(bool d) { if (d && square != null) square.Dispose(); base.Dispose(d); }
    }
}
