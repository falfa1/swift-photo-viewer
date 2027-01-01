using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SwiftPhoto.Editing
{
    /// <summary>Windows dialogs, kept in one place so the tests can run without any appearing.</summary>
    internal static class Dialogs
    {
        internal static bool Testing;
        internal static string NextFile; internal static DialogResult NextAnswer = DialogResult.No;

        public static DialogResult Ask(IWin32Window w, string text, MessageBoxButtons b) { return Testing ? NextAnswer : MessageBox.Show(w, text, "Swift Photo Editor", b, MessageBoxIcon.Warning); }
        public static string Open(IWin32Window w)
        {
            if (Testing) return NextFile;
            List<string> ext = new List<string>();
            foreach (string e in Formats.Extensions) ext.Add("*" + e);
            string all = string.Join(";", ext.ToArray()) + ";*.psd;*.psb;*" + Files.ProjectExt;
            using (OpenFileDialog d = new OpenFileDialog { Title = "Open", Filter = "Pictures and projects|" + all + "|All files|*.*" }) return d.ShowDialog(w) == DialogResult.OK ? d.FileName : null;
        }
        public static readonly string[] SaveTypes = { ".jpg", ".png", Files.ProjectExt, ".psd", ".tif", ".bmp" };
        public static string Save(IWin32Window w, string folder, string name, int type)
        {
            if (Testing) return NextFile;
            using (SaveFileDialog d = new SaveFileDialog { Title = "Save as", FileName = name, InitialDirectory = folder, FilterIndex = type + 1, AddExtension = true, OverwritePrompt = true,
                Filter = "JPEG picture (small file)|*.jpg;*.jpeg|PNG picture (exact, keeps transparency)|*.png|Swift Photo project (keeps layers)|*" + Files.ProjectExt + "|Photoshop file (keeps layers)|*.psd|TIFF picture|*.tif;*.tiff|BMP picture|*.bmp" })
            {
                if (d.ShowDialog(w) != DialogResult.OK) return null;
                string e = Path.GetExtension(d.FileName).ToLowerInvariant();
                if (Array.IndexOf(SaveTypes, e) >= 0 || e == ".jpeg" || e == ".tiff" || e == ".jpe" || e == ".jfif") return d.FileName;
                string f = d.FileName + SaveTypes[Math.Max(0, Math.Min(SaveTypes.Length - 1, d.FilterIndex - 1))];
                return !File.Exists(f) || Ask(w, Path.GetFileName(f) + " already exists. Replace it?", MessageBoxButtons.YesNo) == DialogResult.Yes ? f : null;
            }
        }
        public static void Show(Form owner, string title, string text)
        {
            if (Testing) return;
            using (Form f = new Form { Text = title, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, StartPosition = FormStartPosition.CenterParent, BackColor = Ui.Panel, KeyPreview = true, AutoScaleMode = AutoScaleMode.None })
            {
                Label l = new Label { Text = text, ForeColor = Ui.Text, Font = Ui.Font, AutoSize = true, Location = new Point(Ui.S(18), Ui.S(16)), UseMnemonic = false };
                f.Controls.Add(l);
                f.ClientSize = new Size(l.PreferredWidth + Ui.S(36), l.PreferredHeight + Ui.S(34));
                f.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape || e.KeyCode == Keys.Enter || e.KeyCode == Keys.F1) f.Close(); };
                f.HandleCreated += delegate { Native.UseDarkTitleBar(f.Handle); };
                f.ShowDialog(owner);
            }
        }
    }

    internal sealed partial class EditorForm : Form
    {
        readonly CanvasView canvas;
        readonly MenuStrip menu = new MenuStrip();
        readonly HintBar options = new HintBar();
        readonly Bare toolbox = new Bare(), side = new Bare();
        readonly ColorBox colors = new ColorBox();
        readonly LayerList layers; readonly HistoryList steps; readonly PanelBox panel; readonly StatusStrip2 status;
        readonly ToolTip tips = new ToolTip { InitialDelay = 400 };
        readonly Timer clock = new Timer { Interval = 120 };
        readonly List<IconButton> toolButtons = new List<IconButton>(), layerButtons = new List<IconButton>();
        readonly List<ParamRow> optionRows = new List<ParamRow>();
        readonly ParamRow blendRow, opacityRow; readonly Values layerV = new Values();
        readonly Recovery recovery = new Recovery();

        public readonly History History = new History();
        public readonly ToolDef[] Tools = ToolDef.Make();
        public ToolDef ToolNow { get; private set; }
        public Pending PendingNow { get { return pending; } }
        public List<ParamRow> PanelRows { get { return panel.Rows; } }
        public DocState Doc { get { return History.At < 0 ? null : History.Steps[History.At].State; } }
        public DocState FirstState { get; private set; }
        public uint Front { get { return colors.Front; } }
        public bool HideAnts;
        public CanvasView Canvas { get { return canvas; } }
        public PanelBox Box { get { return panel; } }

        Pending pending; Tool lastTool = Tool.Brush;
        bool hidePanels, fullScreen, altUsed, closing;
        FormWindowState before;
        string original, target;            // where it was opened from; where Save writes without asking
        int quality = 92;
        DocState savedState, recovered;     // what is on disk; what the safety copy holds
        long recoverAt;
        string toast; long toastUntil;
        PointF pointer;

        public EditorForm(string path)
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Swift Photo Editor";
            BackColor = Ui.Canvas; ForeColor = Ui.Text;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            try { using (Stream s = typeof(EditorForm).Assembly.GetManifestResourceStream("app.ico")) if (s != null) Icon = new Icon(s); } catch (Exception) { }
            Rectangle work = Screen.PrimaryScreen.WorkingArea;
            Bounds = new Rectangle(work.X + work.Width / 16, work.Y + work.Height / 16, work.Width * 7 / 8, work.Height * 7 / 8);

            ToolNow = Tools[(int)Tool.Brush];
            canvas = new CanvasView(this);
            layers = new LayerList(this); steps = new HistoryList(this); panel = new PanelBox(this) { Visible = false }; status = new StatusStrip2(this);
            blendRow = new ParamRow(Param.Pick("mode", "", 0, Compositor.BlendNames), layerV); opacityRow = new ParamRow(Param.Num("op", "Opacity", 0, 100, 100, 0, "%"), layerV);
            layerV["op"] = 100;
            blendRow.Changed = delegate { if (Editable()) LayerEdit(Doc.Active, "Blend mode", true, delegate(Layer l) { l.Mode = (Blend)layerV.Int("mode"); }); };
            opacityRow.Changed = delegate { if (Editable()) LayerEdit(Doc.Active, "Layer opacity", true, delegate(Layer l) { l.Opacity = layerV.Int("op"); }); };
            MakeCommands();
            MakeMenu();
            foreach (ToolDef t in Tools)
            {
                ToolDef d = t;
                IconButton b = new IconButton(t.Icon, t.Name + "  (" + t.Key + ")\n" + t.Hint, tips, delegate { PickTool(d.T); canvas.Focus(); }) { On = delegate { return ToolNow == d; }, BackColor = Ui.Bar };
                toolButtons.Add(b); toolbox.Controls.Add(b);
            }
            LayerButton("plus", "New layer", "layer.new"); LayerButton("copy", "Duplicate layer", "layer.copy");
            layerButtons.Add(new IconButton("adjust", "New adjustment layer", tips, delegate { ContextMenuStrip m = Ui.Menu(); foreach (AdjustDef a in Adjusts.All) { string id = "new." + a.Id; Ui.Add(m.Items, a.Name, false, true, delegate { Do(id); }); } m.Show(Cursor.Position); }) { CanUse = Editable });
            LayerButton("mask", "Add a mask (shows the selection)", "mask.add"); LayerButton("clip", "Clip to the layer below", "layer.clip"); LayerButton("trash", "Delete layer", "layer.delete");
            side.Controls.AddRange(new Control[] { colors, blendRow, opacityRow, layers, steps });
            foreach (IconButton b in layerButtons) side.Controls.Add(b);
            options.BackColor = toolbox.BackColor = Ui.Bar;
            Controls.AddRange(new Control[] { canvas, options, toolbox, side, panel, status, menu });
            MainMenuStrip = menu;
            RebuildOptions();
            colors.Changed = delegate { if (pending != null && pending.Mode == PendingMode.Text) { pending.V["color"] = Front; panel.RefreshValues(); PreviewChanged(); } };
            clock.Tick += delegate { Tick(); };
            clock.Start();
            if (path != null) Shown += delegate { Open(path); }; else Shown += delegate { OfferRecovery(); };
        }

        void LayerButton(string icon, string tip, string id) { Cmd k = Commands.Find(delegate(Cmd c) { return c.Id == id; }); layerButtons.Add(new IconButton(icon, tip, tips, delegate { Do(k); }) { CanUse = delegate { return Editable() && (k.Can == null || k.Can()); } }); }
        bool Editable() { return Doc != null && pending == null && !Busy; }

        // ---- window ---------------------------------------------------------------------------------------------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.UseDarkTitleBar(Handle);
            Rescale(Native.GetDpi(Handle) / 96f);
        }

        internal void Rescale(float s) { Ui.SetScale(s); menu.Font = Ui.Font; MinimumSize = new Size(Ui.S(640), Ui.S(480)); PerformLayout(); Invalidate(true); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02E0)
            {
                Native.RECT r = (Native.RECT)Marshal.PtrToStructure(m.LParam, typeof(Native.RECT));
                Rescale((int)((long)m.WParam & 0xFFFF) / 96f);
                if (!fullScreen) Native.SetWindowPos(Handle, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x14);
                return;
            }
            // Alt is also a tool key, so letting go of it after using it must not open the menu.
            if (m.Msg == 0x0112 && ((long)m.WParam & 0xFFF0) == 0xF100 && m.LParam == IntPtr.Zero && altUsed) { altUsed = false; return; }
            base.WndProc(ref m);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (canvas == null || status == null || WindowState == FormWindowState.Minimized) return;
            int w = ClientSize.Width, h = ClientSize.Height, mh = menu.PreferredSize.Height, oh = Ui.S(40), sh = Ui.S(24), tb = Ui.S(34), rw = Math.Min(Ui.S(272), w / 2);
            menu.SetBounds(0, 0, w, mh);
            bool right = !hidePanels || pending != null;
            options.Visible = toolbox.Visible = !hidePanels; side.Visible = right && pending == null; panel.Visible = right && pending != null;
            int top = mh + (hidePanels ? 0 : oh), bottom = h - sh, area = Math.Max(1, bottom - top);
            int per = Math.Max(1, (area - Ui.S(8)) / tb), cols = (Tools.Length + per - 1) / per, tw = hidePanels ? 0 : cols * tb + Ui.S(8);
            options.SetBounds(0, mh, w, oh);
            toolbox.SetBounds(0, top, tw, area);
            for (int i = 0; i < toolButtons.Count; i++) toolButtons[i].SetBounds(Ui.S(4) + i / per * tb, Ui.S(4) + i % per * tb, tb - 2, tb - 2);
            side.SetBounds(w - rw, top, rw, area); panel.SetBounds(w - rw, top, rw, area);
            status.SetBounds(0, bottom, w, sh);
            canvas.SetBounds(tw, top, Math.Max(1, w - tw - (right ? rw : 0)), area);
            LayoutSide(rw, area); LayoutOptions(w);
        }

        void LayoutSide(int w, int h)
        {
            int m = Ui.S(10), row = Ui.S(27), y = Math.Min(Ui.S(190), h / 3), bs = Ui.S(30), hist = Math.Max(0, Math.Min(Ui.S(150), (h - y) / 3));
            colors.SetBounds(0, 0, w, y);
            blendRow.SetBounds(m, y + Ui.S(4), (w - m * 2 - Ui.S(6)) / 2, row); opacityRow.SetBounds(blendRow.Right + Ui.S(6), y + Ui.S(4), w - m - blendRow.Right - Ui.S(6), row);
            y += row + Ui.S(10);
            int end = h - hist - bs - Ui.S(8);
            layers.SetBounds(0, y, w, Math.Max(0, end - y));
            for (int i = 0; i < layerButtons.Count; i++) layerButtons[i].SetBounds(m + i * (bs + Ui.S(8)), end + Ui.S(3), bs, bs);
            steps.SetBounds(0, h - hist, w, hist);
        }

        void LayoutOptions(int w)
        {
            if (optionRows.Count == 0) return;
            int x = Ui.S(12), gap = Ui.S(6), y = Ui.S(6), h = Ui.S(27), room = (w - x * 2) / optionRows.Count - gap;
            foreach (ParamRow r in optionRows)
            {
                int want = r.P.Type == PType.Bool ? TextRenderer.MeasureText(r.P.Label, Ui.Font).Width + Ui.S(28) : Ui.S(154);
                want = Math.Max(Ui.S(40), Math.Min(want, Math.Max(room, Ui.S(60)))); r.SetBounds(x, y, want, h); x += want + gap;
            }
        }

        void RebuildOptions()
        {
            foreach (ParamRow r in optionRows) r.Dispose();
            optionRows.Clear();
            foreach (Param p in ToolNow.Ps) { ParamRow r = new ParamRow(p, ToolNow.V) { BackColor = Ui.Bar }; r.Changed = delegate { canvas.Invalidate(); }; optionRows.Add(r); options.Controls.Add(r); }
            options.Hint = ToolNow.Ps.Length == 0 ? ToolNow.Name + ":  " + ToolNow.Hint : null; options.Invalidate();
            LayoutOptions(ClientSize.Width);
        }

        void ToggleFullScreen()
        {
            if (!fullScreen) { before = WindowState; WindowState = FormWindowState.Normal; FormBorderStyle = FormBorderStyle.None; WindowState = FormWindowState.Maximized; fullScreen = true; }
            else { fullScreen = false; WindowState = FormWindowState.Normal; FormBorderStyle = FormBorderStyle.Sizable; WindowState = before; }
        }

        void MakeMenu()
        {
            menu.Renderer = new ViewerForm.DarkRenderer(); menu.ForeColor = Ui.Text; menu.Font = Ui.Font; menu.AutoSize = false; menu.Dock = DockStyle.None; menu.GripStyle = ToolStripGripStyle.Hidden;
            Dictionary<string, ToolStripMenuItem> made = new Dictionary<string, ToolStripMenuItem>();
            foreach (Cmd c in Commands)
            {
                string[] part = c.Menu.Split('/'); string at = ""; ToolStripItemCollection into = menu.Items;
                if (c.Id.StartsWith("auto.", StringComparison.Ordinal) || part.Length < 2) { }
                // "Shadows/Highlights" and the like contain a slash themselves.
                int depth = c.Id.StartsWith("filter.", StringComparison.Ordinal) && c.Id != "filter.again" || c.Id.StartsWith("adj.", StringComparison.Ordinal) || c.Id.StartsWith("new.", StringComparison.Ordinal) ? 2 : part.Length - 1;
                for (int i = 0; i < depth; i++)
                {
                    at += "/" + part[i]; ToolStripMenuItem m;
                    if (!made.TryGetValue(at, out m))
                    {
                        m = new ToolStripMenuItem(part[i]) { ForeColor = Ui.Text }; made[at] = m; into.Add(m);
                        if (i == 0) m.DropDownOpening += delegate { Refresh(m.DropDownItems); };
                    }
                    into = m.DropDownItems;
                }
                if (c.Id == "-") { into.Add(new ToolStripSeparator()); continue; }
                Cmd cmd = c;
                ToolStripMenuItem item = new ToolStripMenuItem(string.Join("/", part, depth, part.Length - depth).Replace("&", "&&")) { ForeColor = Ui.Text, Tag = c };
                if (c.Keys != Keys.None) item.ShortcutKeyDisplayString = c.KeyText ?? KeyName(c.Keys);
                item.Click += delegate { Do(cmd); };
                into.Add(item);
            }
        }

        static string KeyName(Keys k)
        {
            Keys b = k & Keys.KeyCode;
            return ((k & Keys.Control) != 0 ? "Ctrl+" : "") + ((k & Keys.Shift) != 0 ? "Shift+" : "") + ((k & Keys.Alt) != 0 ? "Alt+" : "") + (b == Keys.Delete ? "Del" : b == Keys.Back ? "Backspace" : b.ToString());
        }

        void Refresh(ToolStripItemCollection items)
        {
            foreach (ToolStripItem i in items)
            {
                ToolStripMenuItem m = i as ToolStripMenuItem;
                if (m == null) continue;
                Cmd c = m.Tag as Cmd;
                if (c == null) { Refresh(m.DropDownItems); continue; }
                m.Enabled = (c.Can == null || c.Can()) && !Busy; m.Checked = c.On != null && c.On();
                if (c.Id == "edit.undo") m.Text = History.At > 0 ? "Undo " + History.Steps[History.At].Name : "Undo";
            }
        }

        public void ShowContext(Control where, Point at)
        {
            ContextMenuStrip m = Ui.Menu();
            string[] ids = where == canvas
                ? new string[] { "edit.cut", "edit.copy", "edit.paste", "edit.remove", "edit.fill", "edit.transform", "-", "sel.none", "sel.invert", "sel.subject", "sel.grow", "sel.feather", "-", "layer.copy", "layer.cut", "mask.add" }
                : new string[] { "layer.rename", "layer.copy", "layer.delete", "layer.text", "layer.raster", "layer.adjust", "-", "layer.clip", "mask.add", "mask.hide", "mask.invert", "mask.off", "mask.apply", "mask.delete", "-", "layer.mergedown", "layer.flatten" };
            foreach (string id in ids)
            {
                if (id == "-") { if (m.Items.Count > 0 && !(m.Items[m.Items.Count - 1] is ToolStripSeparator)) m.Items.Add(new ToolStripSeparator()); continue; }
                Cmd c = Commands.Find(delegate(Cmd q) { return q.Id == id; });
                if (c.Can != null && !c.Can()) continue;
                Ui.Add(m.Items, c.Menu.Substring(c.Menu.LastIndexOf('/') + 1), c.On != null && c.On(), true, delegate { Do(c); });
            }
            if (m.Items.Count > 0 && !Dialogs.Testing) m.Show(where, at);
        }

        // ---- keys --------------------------------------------------------------------------------------------------

        bool Typing { get { Control c = ActiveControl; return c is TextBoxBase; } }
        public void FocusCanvas() { canvas.Focus(); }

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            try { if (HandleKey(k)) return true; } catch (Exception e) { Log.Write("Key: " + e); }
            return base.ProcessCmdKey(ref msg, k);
        }

        public bool HandleKey(Keys k)
        {
            if (k == Keys.Escape)
            {
                if (job != null) { StopWork(); return true; }
                if (Typing && !(pending != null && pending.Mode == PendingMode.Text)) return false;
                if (canvas.Interacting) { canvas.Abandon(); if (Doc != null) canvas.Show(Shown2()); return true; }
                if (pending != null) { if (pending.Mode == PendingMode.Crop) PickTool(lastTool); else CancelPending(); return true; }
                if (fullScreen) { ToggleFullScreen(); return true; }
                return true;
            }
            if (k == (Keys.Control | Keys.Enter) && pending != null) { Apply(); return true; }
            if (Typing) return false;
            if (k == Keys.Enter) { if (canvas.PolyOpen) canvas.FinishPoly(); else if (pending != null) Apply(); return true; }
            if (k == Keys.Back && canvas.PolyOpen) { canvas.PolyBack(); return true; }
            Cmd c;
            if (byKey.TryGetValue(k, out c)) { if (canvas.Interacting && !canvas.PolyOpen) return true; Do(c); return true; }
            Keys b = k & Keys.KeyCode; bool shift = (k & Keys.Shift) != 0;
            if ((k & (Keys.Control | Keys.Alt)) != 0) return false;
            if (b == Keys.Left || b == Keys.Right || b == Keys.Up || b == Keys.Down) { Nudge((b == Keys.Left ? -1 : b == Keys.Right ? 1 : 0) * (shift ? 10 : 1), (b == Keys.Up ? -1 : b == Keys.Down ? 1 : 0) * (shift ? 10 : 1)); return true; }
            if (canvas.Interacting) return false;
            if (b == Keys.OemOpenBrackets || b == Keys.OemCloseBrackets) { if (shift) Bump("hard", b == Keys.OemCloseBrackets ? 10 : -10); else ResizeBrush(b == Keys.OemCloseBrackets); return true; }
            if (shift) { if (b < Keys.A || b > Keys.Z) return false; }
            if (b == Keys.X) { colors.Swap(); return true; }
            if (b == Keys.D) { colors.Default(); return true; }
            if (b >= Keys.D0 && b <= Keys.D9 && ToolDef.Paints(ToolNow.T)) { foreach (Param p in ToolNow.Ps) if (p.Key == "op") { ToolNow.V["op"] = b == Keys.D0 ? 100 : (b - Keys.D0) * 10; RefreshOptions(); } return true; }
            if (b >= Keys.A && b <= Keys.Z)
            {
                char ch = (char)b; int from = ToolNow.Key == ch ? (int)ToolNow.T : -1;
                for (int i = 1; i <= Tools.Length; i++) { int t = (Math.Max(from, 0) + (from < 0 ? i - 1 : i)) % Tools.Length; if (Tools[t].Key == ch) { PickTool((Tool)t); return true; } }
            }
            return false;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space && !Typing) { canvas.SetSpace(true); e.Handled = true; }
            if (e.KeyCode == Keys.Menu && canvas.Interacting) altUsed = true;
        }
        protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Space) canvas.SetSpace(false); }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); canvas.SetSpace(false); }
        internal void AltWasUsed() { altUsed = true; }

        void RefreshOptions() { foreach (ParamRow r in optionRows) r.Invalidate(); canvas.Invalidate(); }
        void Bump(string key, double by) { foreach (Param p in ToolNow.Ps) if (p.Key == key) { ToolNow.V[key] = p.Limit(ToolNow.V[key] + by); RefreshOptions(); } }
        public void ResizeBrush(bool up) { double s = ToolNow.V["size"]; Bump("size", up ? Math.Max(1, s * 0.15) : -Math.Max(1, s * 0.13)); }

        void Nudge(int dx, int dy)
        {
            if (pending != null && pending.Mode == PendingMode.Transform) { for (int i = 0; i < 4; i++) canvas.Quad[i] = new PointF(canvas.Quad[i].X + dx, canvas.Quad[i].Y + dy); QuadDragged(); canvas.Invalidate(); return; }
            if (!Editable() || ToolNow.T != Tool.Move || !Solid) return;
            if (Doc.Sel != null) { DocState s = OffMask(Doc); Layer f = Ops.CopyOut(s, false); if (f == null) return; f.X += dx; f.Y += dy; Commit("Move selection", DropFloat(Ops.Clear(s), f, new Point(dx, dy)), null); return; }
            LayerEdit(Doc.Active, "Move", true, delegate(Layer l) { l.X += dx; l.Y += dy; });
        }

        public void PickTool(Tool t)
        {
            if (Busy) return;
            if (ToolNow.T == t && !(t == Tool.Crop && pending == null)) return;
            if (pending != null)
            {
                if (pending.Mode == PendingMode.Crop) DropPending();
                else if (pending.Mode == PendingMode.Text) { Apply(); if (pending != null) return; }
                else { Say("Choose OK or Cancel first"); return; }
            }
            canvas.Abandon();
            if (ToolNow.T != Tool.Crop) lastTool = ToolNow.T;
            ToolNow = Tools[(int)t];
            RebuildOptions();
            toolbox.Invalidate(true);
            if (t == Tool.Crop) StartCrop();
            StatusChanged(); canvas.Invalidate();
        }

        // ---- status and messages -------------------------------------------------------------------------------------

        public string StatusLeft { get { return Doc == null ? "" : (canvas.Zoom * 100).ToString(canvas.Zoom < 0.1 ? "0.0" : "0") + "%    " + Doc.W + " × " + Doc.H + " px    " + (int)Math.Floor(pointer.X) + ", " + (int)Math.Floor(pointer.Y) + (Doc.Sel == null ? "" : "    Selected " + Doc.SelArea.Width + " × " + Doc.SelArea.Height); } }
        public string StatusRight { get { return pending != null ? pending.Mode == PendingMode.Transform ? "Drag corners to resize, outside to turn. Ctrl+corner distorts. Enter keeps it, Esc drops it." : pending.Mode == PendingMode.Crop ? "Drag the frame or its handles. Enter crops, Esc leaves." : pending.Mode == PendingMode.Text ? "Type in the panel. Drag the text to move it. Ctrl+Enter keeps it." : "Enter keeps it, Esc drops it." : Doc == null ? "" : ToolNow.Name + ":  " + ToolNow.Hint; } }
        public void StatusChanged() { status.Invalidate(); }
        public void PointerAt(PointF p) { pointer = p; status.Invalidate(); }

        public string Message
        {
            get
            {
                if (job != null && Clock.Ms - jobSince > 300) return jobName + "…   Esc stops it";
                if (pending != null && pending.Running != null && Clock.Ms - pending.Since > 400) return "Working on the preview…";
                return Clock.Ms < toastUntil ? toast : null;
            }
        }
        string shownMessage;
        public void Say(string s) { toast = s; toastUntil = Clock.Ms + 2600 + s.Length * 35; canvas.Invalidate(); }

        void Tick()
        {
            string m = Message;
            if (m != shownMessage) { shownMessage = m; canvas.Invalidate(); }
            if (Doc != null && Clock.Ms > recoverAt && !canvas.Interacting && job == null && !saving) KeepSafe();
        }

        public void DrawStart(Graphics g, Rectangle r)
        {
            if (job == null) using (Font big = new Font(Ui.Font.FontFamily, Ui.S(22), GraphicsUnit.Pixel)) Ui.Write(g, "Open a picture to edit", big, Ui.Text, new RectangleF(r.X, r.Y, r.Width, r.Height - Ui.S(30)), Ui.Center);
            if (job == null) Ui.Write(g, "Click here, drop a file, or press Ctrl+N for an empty picture", Ui.Font, Ui.Dim, new RectangleF(r.X, r.Y + Ui.S(34), r.Width, r.Height - Ui.S(30)), Ui.Center);
            string say = Message;
            if (say != null) Ui.Write(g, say, Ui.Font, Ui.Text, new RectangleF(r.X, r.Bottom - Ui.S(60), r.Width, Ui.S(36)), Ui.Center);
        }
        public void StartClick(Point p) { if (pending == null && !Busy) AskOpen(); }

        // ---- changing the picture ----------------------------------------------------------------------------------------

        DocState Shown2() { return pending != null && pending.Result != null && !pending.Hidden ? pending.Result : Doc; }

        /// <summary>Makes s the current state, as one step that can be undone.</summary>
        public void Commit(string name, DocState s, string note)
        {
            if (s == null || s == Doc) { if (Doc != null) canvas.Show(Shown2()); return; }
            if (Doc != null && Doc.Sel != null && s.Sel != Doc.Sel) lastSel = Doc.Sel;
            mergeAt = 0;
            History.Push(name, s);
            Refreshed();
            if (note != null) Say(note);
        }

        void Refreshed()
        {
            canvas.Show(Shown2());
            DocState d = Doc;
            if (d != null && d.Current != null) { layerV["mode"] = (int)d.Current.Mode; layerV["op"] = d.Current.Opacity; }
            blendRow.Invalidate(); opacityRow.Invalidate(); layers.Tidy(); steps.Reveal(History.At);
            foreach (IconButton b in layerButtons) b.Invalidate();
            UpdateTitle(); StatusChanged();
        }

        public void GoTo(int step)
        {
            if (!Editable() || step < 0 || step >= History.Steps.Count) return;
            mergeAt = 0;
            History.At = step;
            Refreshed();
        }

        /// <summary>Changes that aren't worth an undo step, like which layer is active.</summary>
        void Quietly(DocState s)
        {
            if (savedState == Doc) savedState = s;
            if (recovered == Doc) recovered = s;
            History.Steps[History.At].State = s;
            Refreshed();
        }

        public void Activate(int i) { Activate(i, false); }
        public void Activate(int i, bool mask)
        {
            if (!Editable() || i < 0 || i >= Doc.Layers.Length || (Doc.Active == i && Doc.OnMask == mask)) return;
            DocState s = Doc.Clone(); s.Active = i; s.OnMask = mask && s.Layers[i].Mask != null;
            Quietly(s);
            layers.Reveal(s.Layers.Length - 1 - i);
        }

        long mergeAt; int mergeLayer; string mergeName;
        /// <param name="merge">a run of these within a second becomes a single undo step</param>
        public void LayerEdit(int i, string name, bool merge, Action<Layer> change)
        {
            if (!Editable() || i < 0 || i >= Doc.Layers.Length) return;
            Layer l = Doc.Layers[i].Clone();
            change(l);
            DocState s = Doc.WithLayer(i, l);
            bool again = merge && Clock.Ms < mergeAt && mergeLayer == l.Id && mergeName == name && History.At == History.Steps.Count - 1 && History.At > 0 && Doc != savedState;
            if (again) { History.Steps[History.At].State = s; Refreshed(); } else Commit(name, s, null);
            if (merge) { mergeAt = Clock.Ms + 1000; mergeLayer = l.Id; mergeName = name; }
        }

        public void MoveLayer(int from, int to)
        {
            if (!Editable()) return;
            to = Math.Max(0, Math.Min(Doc.Layers.Length - 1, to));
            if (from == to || from < 0 || from >= Doc.Layers.Length) return;
            Layer l = Doc.Layers[from]; bool on = Doc.OnMask;
            DocState s = Doc.Remove(from).Insert(to, l); s.OnMask = on && from == Doc.Active;
            if (s.Layers[0].Clip) { Layer b = s.Layers[0].Clone(); b.Clip = false; s = s.WithLayer(0, b); }
            Commit("Move layer", s, null);
        }

        // ---- work on other threads -------------------------------------------------------------------------------------------

        Cancel job; string jobName; long jobSince; bool saving;
        public bool Busy { get { return job != null || (pending != null && pending.Closing); } }
        public bool Idle { get { return job == null && (pending == null || pending.Running == null) && !saving; } }

        static string Friendly(Exception e)
        {
            AggregateException a = e as AggregateException;
            if (a != null) { a = a.Flatten(); if (a.InnerExceptions.Count > 0) e = a.InnerExceptions[0]; }
            if (e is FriendlyException) return e.Message;
            Log.Write("Editor: " + e);
            if (e is OutOfMemoryException || e is OverflowException) return "There isn't enough memory for that. Try a smaller picture or fewer layers.";
            if (e is UnauthorizedAccessException) return "Windows doesn't allow saving or reading there. Try another folder.";
            if (e is FileNotFoundException || e is DirectoryNotFoundException) return "That file or folder can't be found.";
            if (e is IOException) return "The file couldn't be read or written. It may be open in another program, or the disk may be full.";
            return "That didn't work. Your picture is unchanged.";
        }

        void OnUi(Action a) { if (IsDisposed || !IsHandleCreated) return; try { BeginInvoke(a); } catch (InvalidOperationException) { } }

        /// <summary>Runs fn on another thread, then done on this one. The window stays alive meanwhile.</summary>
        void Work(string name, Func<Cancel, object> fn, Action<object> done)
        {
            if (job != null) return;
            Cancel c = new Cancel(); job = c; jobName = name; jobSince = Clock.Ms;
            object r = null; Exception bad = null; bool finished = false;
            Action end = delegate
            {
                if (finished) return;
                finished = true;
                if (job == c) job = null;
                if (closing) return;
                if (bad != null) { Say(Friendly(bad)); if (Doc != null) canvas.Show(Shown2()); }
                else if (c.Stop) { Say("Stopped"); if (Doc != null) canvas.Show(Shown2()); }
                else done(r);
                canvas.Invalidate();
            };
            Task t = Task.Factory.StartNew(delegate { try { r = fn(c); } catch (Exception e) { bad = e; } });
            // Most things are done in a moment: waiting briefly avoids a flicker.
            if (t.Wait(70)) end(); else { canvas.Invalidate(); t.ContinueWith(delegate { OnUi(end); }); }
        }

        void Run(string name, Func<Cancel, DocState> fn) { Work(name, delegate(Cancel c) { return fn(c); }, delegate(object s) { Commit(name, (DocState)s, null); }); }
        void StopWork() { if (job != null) job.Stop = true; }

        // ---- the side panel -----------------------------------------------------------------------------------------------------

        void Begin(Pending p)
        {
            if (pending != null || Busy) return;
            canvas.Abandon();
            pending = p;
            PerformLayout();
            panel.Load(p);
            if (!Typing) canvas.Focus();
            StatusChanged();
            PreviewChanged();
        }

        public void PreviewChanged()
        {
            Pending p = pending;
            if (p == null || p.Make == null || p.NoPreview) return;
            p.Want++;
            // A run that has only just started will be done in a moment and is worth showing.
            if (p.Running != null) { if (Clock.Ms - p.Since > 80) p.Running.Stop = true; return; }
            StartPreview(p);
        }

        void StartPreview(Pending p)
        {
            int want = p.Want; Values v = p.V.Clone(); Cancel c = new Cancel();
            p.Running = c; p.Since = Clock.Ms;
            DocState r = null; Exception bad = null; bool finished = false;
            Action end = delegate
            {
                if (finished) return;
                finished = true;
                p.Running = null;
                if (pending != p || closing) return;
                if (bad == null && r != null && !c.Stop) { p.Result = r; p.Have = want; ShowPending(); }
                else if (bad != null && want == p.Want) { p.Closing = false; Say(Friendly(bad)); return; }
                if (p.Have != p.Want) { if (r == null && bad == null && !c.Stop && want == p.Want) { p.Result = Doc; p.Have = want; ShowPending(); } else { StartPreview(p); return; } }
                if (p.Closing) { p.Closing = false; Apply(); }
                canvas.Invalidate();
            };
            Task t = Task.Factory.StartNew(delegate { try { r = p.Make(v, c); } catch (Exception e) { bad = e; } });
            if (t.Wait(12)) end(); else t.ContinueWith(delegate { OnUi(end); });
        }

        public void ShowPending() { if (pending != null && Doc != null) canvas.Show(Shown2()); }

        public void Apply()
        {
            Pending p = pending;
            if (p == null || p.Closing) return;
            if (p.Mode == PendingMode.Crop) { ApplyCrop(); return; }
            if (p.Make != null && !p.NoPreview && p.Have != p.Want) { p.Closing = true; if (p.Running == null) StartPreview(p); return; }
            DropPending();
            Values v = p.V.Clone();
            if (p.Use != null) try { p.Use(v); } catch (FriendlyException e) { Say(e.Message); return; }
            if (p.Make != null && !p.NoPreview) Commit(p.Name, p.Result, null);
        }

        void DropPending()
        {
            Pending p = pending;
            if (p == null) return;
            if (p.Running != null) p.Running.Stop = true;
            pending = null;
            panel.Load(null);
            canvas.Quad = null;
            PerformLayout();
            if (Doc != null) canvas.Show(Doc);
            canvas.Focus(); StatusChanged(); canvas.Invalidate();
        }

        public void CancelPending()
        {
            if (pending == null) return;
            if (pending.Mode == PendingMode.Crop) { PickTool(lastTool); return; }
            DropPending();
        }

        // ---- crop --------------------------------------------------------------------------------------------------------------------

        void StartCrop()
        {
            DocState s = Doc;
            if (s == null) return;
            Param[] ps = { Param.Pick("ratio", "Shape", 0, "Free", "As it is", "Square", "3 : 2", "4 : 3", "5 : 4", "16 : 9"), Param.Bool("tall", "Upright", s.H > s.W), Param.Num("angle", "Straighten", -45, 45, 0, 1, "°"), Param.Bool("cut", "Delete what is cropped off", true) };
            canvas.CropFrame = s.Sel != null ? s.SelArea : s.Area;
            Pending p = new Pending { Title = "Crop and straighten", Name = "Crop", Mode = PendingMode.Crop, Ps = ps, V = new Values(ps), OkText = "Crop" };
            p.Make = delegate(Values v, Cancel c) { return v["angle"] == 0 ? s : Geometry.RotateAll(s, v["angle"], c); };
            p.Edited = delegate(Param q)
            {
                if (q.Key == "angle") canvas.CropFrame = Inner(s, p.V["angle"], CropRatio());
                else if (q.Key == "ratio" || q.Key == "tall")
                {
                    double k = CropRatio();
                    if (k > 0) { RectangleF f = canvas.CropFrame; double w = f.Width, h = f.Height; if (w / h > k) w = h * k; else h = w / k; canvas.CropFrame = new RectangleF((float)(f.X + (f.Width - w) / 2), (float)(f.Y + (f.Height - h) / 2), (float)Math.Max(1, w), (float)Math.Max(1, h)); }
                }
                canvas.Invalidate();
            };
            Begin(p);
        }

        /// <summary>The largest frame without empty corners once the picture is turned.</summary>
        static RectangleF Inner(DocState s, double degrees, double ratio)
        {
            double a = Math.Abs(degrees) * Math.PI / 180, co = Math.Cos(a), si = Math.Sin(a), k = ratio > 0 ? ratio : s.W / (double)s.H;
            double h = Math.Min(s.W / (k * co + si), s.H / (k * si + co)), w = h * k;
            w = Math.Max(1, Math.Min(s.W, w)); h = Math.Max(1, Math.Min(s.H, h));
            return new RectangleF((float)((s.W - w) / 2), (float)((s.H - h) / 2), (float)w, (float)h);
        }

        public double CropRatio()
        {
            if (pending == null || Doc == null) return 0;
            int i = pending.V.Int("ratio");
            double k = new double[] { 0, Doc.W / (double)Doc.H, 1, 1.5, 4 / 3.0, 1.25, 16 / 9.0 }[Math.Max(0, Math.Min(6, i))];
            if (i > 2 || i == 1) { if ((k < 1) != pending.V.On("tall") && k != 1) k = 1 / k; }
            return k;
        }

        void ApplyCrop()
        {
            Pending p = pending; DocState s = Doc; double a = p.V["angle"]; bool cut = p.V.On("cut"); RectangleF f = canvas.CropFrame;
            Rectangle r = Rectangle.Intersect(s.Area, Rectangle.FromLTRB((int)Math.Round(f.Left), (int)Math.Round(f.Top), (int)Math.Round(f.Right), (int)Math.Round(f.Bottom)));
            if (r.Width < 1 || r.Height < 1) { Say("The frame is too small"); return; }
            PickTool(lastTool);
            if (r == s.Area && a == 0) return;
            Run("Crop", delegate(Cancel c) { DocState t = a == 0 ? s : Geometry.RotateAll(s, a, c); return c.Stop ? null : Geometry.Crop(t, r, cut); });
        }

        // ---- free transform ---------------------------------------------------------------------------------------------------------------

        public static PointF[] Turned(PointF[] q, PointF mid, double a)
        {
            double co = Math.Cos(a), si = Math.Sin(a); PointF[] r = new PointF[q.Length];
            for (int i = 0; i < q.Length; i++) { double x = q[i].X - mid.X, y = q[i].Y - mid.Y; r[i] = new PointF((float)(mid.X + x * co - y * si), (float)(mid.Y + x * si + y * co)); }
            return r;
        }

        void QuadToValues(Values v) { for (int i = 0; i < 4; i++) { v["q" + i + "x"] = canvas.Quad[i].X; v["q" + i + "y"] = canvas.Quad[i].Y; } }

        void StartTransform()
        {
            if (!Editable() || !Solid) return;
            DocState s = OffMask(Doc); Layer moving; DocState rest; Rectangle b; int at = s.Active;
            if (s.Sel != null)
            {
                moving = Ops.CopyOut(s, false);
                if (moving == null) { Say("Nothing on this layer is selected"); return; }
                rest = Ops.Clear(s); b = moving.Bounds;
            }
            else { moving = s.Current; rest = null; b = moving.Bounds; if (b.IsEmpty) { Say("This layer is empty"); return; } }
            Param[] ps = { Param.Num("cx", "Center X", -20000, 50000, 0, 0, " px"), Param.Num("cy", "Center Y", -20000, 50000, 0, 0, " px"), Param.Num("w", "Width", -30000, 30000, 0, 0, " px"), Param.Num("h", "Height", -30000, 30000, 0, 0, " px"), Param.Num("angle", "Angle", -180, 180, 0, 1, "°"), Param.Bool("keep", "Keep the shape", true) };
            ps[2].Min = ps[3].Min = 1;
            for (int i = 0; i < 4; i++) ps[i].Curved = false;
            canvas.Quad = new PointF[] { new PointF(b.Left, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, b.Bottom), new PointF(b.Left, b.Bottom) };
            canvas.QuadBase = b;
            Pending p = new Pending { Title = "Free transform", Name = "Free transform", Mode = PendingMode.Transform, Ps = ps, V = new Values(ps) };
            p.V["keep"] = 1; ps[0].Def = b.X + b.Width / 2; ps[1].Def = b.Y + b.Height / 2; ps[2].Def = b.Width; ps[3].Def = b.Height;
            Rectangle limit = Rectangle.Inflate(s.Area, s.W, s.H);
            p.Make = delegate(Values v, Cancel c)
            {
                PointF[] q = new PointF[4]; for (int i = 0; i < 4; i++) q[i] = new PointF((float)v["q" + i + "x"], (float)v["q" + i + "y"]);
                if (q[0] == new PointF(b.Left, b.Top) && q[2] == new PointF(b.Right, b.Bottom) && q[1] == new PointF(b.Right, b.Top) && q[3] == new PointF(b.Left, b.Bottom)) return Doc;
                Layer t = Geometry.TransformLayer(moving, b, q, limit, c);
                if (t == null) return null;
                if (rest == null) return s.WithLayer(at, t);
                DocState o = DropFloat(rest, t, Point.Empty).Clone(); o.Sel = Selection.OfLayer(t, s.Area); if (o.Sel != null && o.Sel.Bounds().IsEmpty) o.Sel = null;
                return o;
            };
            double lastW = b.Width, lastH = b.Height;
            p.Edited = delegate(Param k)
            {
                Values v = p.V;
                if (k.Key == "keep") return;
                if (v.On("keep") && k.Key == "w") v["h"] = Math.Max(1, Math.Round(v["w"] * lastH / lastW)); else if (v.On("keep") && k.Key == "h") v["w"] = Math.Max(1, Math.Round(v["h"] * lastW / lastH)); else if (k.Key == "w" || k.Key == "h") { lastW = Math.Max(1, v["w"]); lastH = Math.Max(1, v["h"]); }
                float x = (float)v["cx"], y = (float)v["cy"], w = (float)v["w"] / 2, h = (float)v["h"] / 2;
                canvas.Quad = Turned(new PointF[] { new PointF(x - w, y - h), new PointF(x + w, y - h), new PointF(x + w, y + h), new PointF(x - w, y + h) }, new PointF(x, y), v["angle"] * Math.PI / 180);
                QuadToValues(v); canvas.Invalidate();
            };
            QuadToValues(p.V); ReadQuad(p.V);
            Begin(p);
        }

        void ReadQuad(Values v)
        {
            PointF[] q = canvas.Quad;
            v["cx"] = Math.Round((q[0].X + q[1].X + q[2].X + q[3].X) / 4.0); v["cy"] = Math.Round((q[0].Y + q[1].Y + q[2].Y + q[3].Y) / 4.0);
            v["w"] = Math.Max(1, Math.Round(Math.Sqrt(Math.Pow(q[1].X - q[0].X, 2) + Math.Pow(q[1].Y - q[0].Y, 2)))); v["h"] = Math.Max(1, Math.Round(Math.Sqrt(Math.Pow(q[3].X - q[0].X, 2) + Math.Pow(q[3].Y - q[0].Y, 2))));
            v["angle"] = Math.Round(Math.Atan2(q[1].Y - q[0].Y, q[1].X - q[0].X) * 180 / Math.PI, 1);
        }

        public void QuadDragged() { if (pending == null || pending.Mode != PendingMode.Transform) return; QuadToValues(pending.V); ReadQuad(pending.V); panel.RefreshValues(); PreviewChanged(); }

        /// <summary>Puts a cut-out piece back onto the active layer, and moves the selection along with it.</summary>
        public DocState DropFloat(DocState s, Layer f, Point by)
        {
            Rectangle b = Rectangle.Intersect(f.Bounds, Rectangle.Inflate(s.Area, s.W, s.H));
            DocState r = s;
            if (!b.IsEmpty)
            {
                Raster top = f.ToRaster(b), under = s.Current.ToRaster(b);
                r = s.WithCurrent(s.Current.WithRaster(b, Ops.Over(under, top)));
            }
            if (s.Sel != null && by != Point.Empty) { Rectangle a = s.Sel.Bounds(), to = a; to.Offset(by); r = r.WithSel(Selection.Combine(MaskMap.Rect(s.Area), MaskMap.From(to, s.Sel.Read(a)), 3, s.Area)); }
            return r;
        }

        // ---- text ---------------------------------------------------------------------------------------------------------------------------------

        public void StartText(PointF at)
        {
            if (!Editable()) return;
            for (int i = Doc.Layers.Length - 1; i >= 0; i--) { Layer l = Doc.Layers[i]; if (l.Text != null && l.Visible && Rectangle.Inflate(l.Bounds, 4, 4).Contains((int)at.X, (int)at.Y)) { EditText(i); return; } }
            double size = Math.Max(8, Math.Round(Math.Max(Doc.W, Doc.H) / 16.0));
            TextSpec t = new TextSpec { Text = "Text", Size = size, Color = Front, X = (int)at.X, Y = (int)(at.Y - size * 0.7) };
            Values v; lock (remembered) if (remembered.TryGetValue("text", out v)) { t.Font = v.Text("font"); t.Bold = v.On("b"); t.Italic = v.On("i"); t.Underline = v.On("u"); t.Align = v.Int("align"); t.Spacing = v["spacing"]; }
            TextPanel("Add text", t, Doc, -1);
        }

        public void EditText(int i) { if (Editable() && Doc.Layers[i].Text != null) { Activate(i); TextSpec t = Doc.Layers[i].Text; TextPanel("Change text", t, Doc, i); } }

        void TextPanel(string name, TextSpec t, DocState s, int at)
        {
            Param[] ps = { Param.Str("text", "Text", t.Text), new Param { Key = "font", Label = "Font", Type = PType.Font, TextDef = "Segoe UI" }, Param.Size("size", "Size", 4, 3000, t.Size), Param.Color("color", "Color", t.Color), Param.Bool("b", "Bold", t.Bold), Param.Bool("i", "Italic", t.Italic), Param.Bool("u", "Underline", t.Underline), Param.Pick("align", "Align", t.Align, "Left", "Center", "Right"), Param.Num("spacing", "Line spacing", 50, 300, t.Spacing, 0, "%") };
            Values v = new Values(ps);
            v.Set("font", t.Font);
            Layer old = at < 0 ? null : s.Layers[at];
            v["x"] = old == null ? t.X : old.X; v["y"] = old == null ? t.Y : old.Y;
            Begin(new Pending
            {
                Title = name, Name = name, Mode = PendingMode.Text, Ps = ps, V = v,
                Make = delegate(Values q, Cancel c)
                {
                    TextSpec n = new TextSpec { Text = q.Text("text"), Font = q.Text("font"), Size = q["size"], Spacing = q["spacing"], Bold = q.On("b"), Italic = q.On("i"), Underline = q.On("u"), Align = q.Int("align"), Color = q.Color("color"), X = q.Int("x"), Y = q.Int("y") };
                    lock (remembered) remembered["text"] = q;
                    if (n.Text.Trim().Length == 0) return s;
                    Layer l = Vector.TextLayer(n, old);
                    l.X = n.X; l.Y = n.Y;
                    return at < 0 ? s.InsertAbove(l) : s.WithLayer(at, l);
                }
            });
        }

        // ---- what the tools ask for ------------------------------------------------------------------------------------------------------------------

        public void SetColor(uint c, bool toBack) { if (toBack) { colors.Back = c | 0xFF000000; colors.Invalidate(); } else colors.Set(c); }

        public void SelectPath(GraphicsPath p, int mode, double feather, bool smooth)
        {
            DocState s = Doc; GraphicsPath own = (GraphicsPath)p.Clone();
            Run("Select", delegate(Cancel c)
            {
                MaskMap m;
                using (own) m = Vector.ToMask(own, s.Area, smooth);
                if (feather > 0 && !m.Bounds().IsEmpty) m = Selection.Feather(s.WithSel(m), feather, c);
                return m == null || c.Stop ? null : s.WithSel(Selection.Combine(s.Sel, m, mode, s.Area));
            });
        }

        public void DoWand(int x, int y, Values v, int mode)
        {
            DocState s = Doc;
            if (!v.On("all") && !Solid) { Say("This layer has no pixels. Turn on \"All layers\"."); return; }
            Run("Magic wand", delegate(Cancel c)
            {
                byte[] m = Selection.Wand(v.On("all") ? Compositor.Flatten(s, s.Area, c) : s.Current.ToRaster(s.Area), x, y, v.Int("tol"), v.On("near"));
                if (v.On("soft")) m = Selection.Soften(m, s.W, s.H);
                return s.WithSel(Selection.Combine(s.Sel, MaskMap.From(s.Area, m), mode, s.Area));
            });
        }

        public void DoBucket(int x, int y, Values v)
        {
            DocState s = Doc; uint color = Front;
            if (!Pixels) { Say("Adjustment layers can't be filled. Pick another layer."); return; }
            Run("Paint bucket", delegate(Cancel c)
            {
                byte[] m = Selection.Wand(v.On("all") || s.Current.Adjust != null ? Compositor.Flatten(s, s.Area, c) : s.Current.ToRaster(s.Area), x, y, v.Int("tol"), v.On("near"));
                DocState t = s.WithSel(Selection.Combine(s.Sel, MaskMap.From(s.Area, Selection.Soften(m, s.W, s.H)), 3, s.Area));
                if (t.Sel == null) return null;
                t = Ops.Fill(t, color, v.Int("op"), (Blend)v.Int("mode"), c);
                if (t == null) return null;
                t = t.Clone(); t.Sel = s.Sel; return t;
            });
        }

        public void DoGradient(PointF a, PointF b, Values v)
        {
            DocState s = Doc; uint c0 = Front, c1 = colors.Back;
            if (!Pixels) { Say("Adjustment layers can't be filled. Pick another layer."); return; }
            Run("Gradient", delegate(Cancel c) { return Ops.Gradient(s, a, b, v.Int("kind"), c0, c1, v.Int("colors") == 1, v.On("rev"), v.Int("op"), (Blend)v.Int("mode"), c); });
        }

        public void AddShape(GraphicsPath p, Values v)
        {
            DocState s = Doc; uint front = Front, back = colors.Back; int how = v.Int("fill"), kind = v.Int("kind"); float width = (float)v["width"];
            GraphicsPath own = (GraphicsPath)p.Clone();
            if (kind == 3 || kind == 4) how = 0;        // lines and arrows are their own outline
            Run(Vector.Shapes[kind], delegate(Cancel c)
            {
                Rectangle clip = Rectangle.Inflate(s.Area, s.W / 2 + 200, s.H / 2 + 200);
                Layer l = new Layer { Name = Ops.FreeName(s, Vector.Shapes[kind]) };
                using (own)
                {
                    if (how != 1) l.Px = Vector.Paint(Vector.ToMask(own, clip, true), front);
                    if (how != 0)
                        using (Pen pen = new Pen(Color.Black, Math.Max(1, width)) { LineJoin = LineJoin.Miter, MiterLimit = 4 })
                        {
                            own.Widen(pen);
                            own.FillMode = FillMode.Winding;
                            Layer o = new Layer { Px = Vector.Paint(Vector.ToMask(own, clip, true), how == 1 ? front : back) };
                            if (how == 1) l.Px = o.Px; else { Rectangle b = Rectangle.Union(l.Bounds, o.Bounds); if (!b.IsEmpty) l.Px = PixelMap.From(b, Ops.Over(l.ToRaster(b), o.ToRaster(b))); }
                        }
                }
                return s.InsertAbove(l);
            });
        }

        public void FinishStroke(Stroke k, ToolDef t)
        {
            if (!k.Changed) { canvas.Show(Doc); return; }
            if (t.T == Tool.Spot || t.T == Tool.Heal) { Run(t.Name, delegate(Cancel c) { return k.Finish(c); }); return; }
            try { DocState r = k.Finish(Cancel.Never); Commit(t.Name, r, null); }
            catch (Exception e) { Say(Friendly(e)); canvas.Show(Doc); }
        }

        // ---- files ------------------------------------------------------------------------------------------------------------------------------------------

        bool Dirty { get { return Doc != null && Doc != savedState; } }

        void UpdateTitle()
        {
            string n = target != null ? Path.GetFileName(target) : original != null ? Path.GetFileName(original) : "New picture";
            string t = (Doc == null ? "" : (Dirty ? "• " : "") + n + " – ") + "Swift Photo Editor";
            if (Text != t) Text = t;
        }

        void ResetDoc(DocState s, string path, string step)
        {
            original = path; target = path != null && Files.IsProject(path) ? path : null;
            History.Reset(step, s); savedState = path == null ? null : s; recovered = s; FirstState = s; lastSel = null;
            recovery.Clear();
            canvas.ForgetSource(); layers.ForgetAll();
            canvas.Show(null);
            Refreshed();
        }

        /// <summary>Asks about unsaved changes first, then goes on.</summary>
        void IfSaved(Action go)
        {
            if (!Dirty || History.Steps.Count == 1 && original == null) { go(); return; }
            DialogResult r = Dialogs.Ask(this, "Save your changes first?", MessageBoxButtons.YesNoCancel);
            if (r == DialogResult.Yes) Save(go); else if (r == DialogResult.No) go();
        }

        public void AskOpen() { string f = Dialogs.Open(this); if (f != null) IfSaved(delegate { Open(f); }); }
        public void Dropped(string f)
        {
            if (Busy || pending != null) { Say("Finish what is open first"); return; }
            if (Doc == null) Open(f); else Place(f);
        }

        public void Open(string path)
        {
            string note = null;
            Work("Opening " + Path.GetFileName(path), delegate(Cancel c) { return Files.Open(path, out note); }, delegate(object s) { ResetDoc((DocState)s, path, "Open"); if (ToolNow.T == Tool.Crop) PickTool(Tool.Brush); if (note != null) Say(note); });
        }

        void Save(Action after) { if (Doc == null) return; if (target != null) SaveTo(target, after); else SaveAs(after); }

        void SaveAs(Action after)
        {
            if (Doc == null) return;
            bool simple = Doc.Layers.Length == 1 && Doc.Layers[0].Mask == null, clear = false;
            string folder = null, name = "New picture", ext = original == null ? "" : Path.GetExtension(original).ToLowerInvariant();
            try { if (original != null) { folder = Path.GetDirectoryName(original); name = Path.GetFileNameWithoutExtension(original) + (Files.IsProject(original) ? "" : "-edited"); } } catch (ArgumentException) { }
            if (simple && ext != ".jpg" && ext != ".jpeg") foreach (KeyValuePair<long, uint[]> t in Doc.Layers[0].Px.Tiles) { Rectangle r = new Rectangle(Tile.X(t.Key) * Tile.Size, Tile.Y(t.Key) * Tile.Size, Tile.Size, Tile.Size); if (r.Right <= Doc.W && r.Bottom <= Doc.H && t.Value[Tile.Count / 2] >> 24 != 255) clear = true; }
            string path = Dialogs.Save(this, folder, name, !simple ? (Files.IsPsd(original ?? "") ? 3 : 2) : ext == ".png" || clear ? 1 : 0);
            if (path != null) SaveTo(path, after);
        }

        /// <summary>Saving never stops to ask about this, so it has its own place in the File menu.</summary>
        void JpegQuality()
        {
            Param[] ps = { Param.Num("q", "Quality", 1, 100, quality, 0, "%"), Param.Note("92% looks the same as the original"), Param.Note("Higher is better, with bigger files"), Param.Note("Kept until you close the editor") };
            Begin(new Pending { Title = "JPEG quality", Name = "JPEG quality", Ps = ps, V = new Values(ps), NoPreview = true, Use = delegate(Values v) { quality = v.Int("q"); } });
        }

        void SaveTo(string path, Action after)
        {
            DocState s = Doc; string details = original; int q = quality;
            saving = true;
            bool flat = !Files.IsProject(path) && !Files.IsPsd(path) && s.Layers.Length > 1, baked = Files.IsPsd(path) && Array.Exists(s.Layers, delegate(Layer l) { return l.Adjust != null; });
            Work("Saving", delegate(Cancel c) { try { Files.Save(s, path, q, details); return true; } finally { saving = false; } }, delegate(object ok)
            {
                target = path; if (original == null) original = path;
                savedState = s; recovered = s; recovery.Clear();
                UpdateTitle();
                Say("Saved " + Path.GetFileName(path) + (flat ? ". To keep the layers too, also save a project." : baked ? ". Adjustment layers were merged for Photoshop." : ""));
                if (after != null) after();
            });
            if (job == null) saving = false;
        }

        // ---- safety copy ------------------------------------------------------------------------------------------------------------------------------------------

        void KeepSafe()
        {
            DocState s = Doc;
            recoverAt = Clock.Ms + 5000;
            if (!Dirty || s == recovered || History.Steps.Count < 2 || (pending != null && pending.Running != null)) return;
            saving = true; recoverAt = Clock.Ms + 60000;
            string about = original ?? "";
            Task.Factory.StartNew(delegate
            {
                long t = Clock.Ms; bool ok = false;
                try { recovery.Save(s, about); ok = true; } catch (Exception e) { Log.Write("Safety copy: " + e.Message); }
                long took = Clock.Ms - t;
                OnUi(delegate { saving = false; if (ok) recovered = s; recoverAt = Clock.Ms + Math.Max(45000, took * 15); });
            });
        }
        internal void KeepSafeNow() { recoverAt = 0; KeepSafe(); }

        void OfferRecovery()
        {
            List<string> left = Recovery.Left();
            if (left.Count == 0) return;
            string stem = left[0], about = Recovery.About(stem), name = about.Length == 0 ? "a new picture" : Path.GetFileName(about);
            DialogResult r = Dialogs.Ask(this, "The editor closed unexpectedly while you were working on " + name + ".\n\nOpen the safety copy from " + File.GetLastWriteTime(stem + Files.ProjectExt).ToString("g") + "?\n\nNo deletes the copy.", MessageBoxButtons.YesNoCancel);
            if (r == DialogResult.No) { Recovery.Remove(stem); return; }
            if (r != DialogResult.Yes) return;
            Work("Opening the safety copy", delegate(Cancel c) { string n; return Files.Open(stem + Files.ProjectExt, out n); }, delegate(object o)
            {
                DocState s = (DocState)o;
                ResetDoc(s, about.Length == 0 ? null : about, "Recovered");
                target = null; savedState = null;
                // The old copy is only removed once this window has written its own.
                saving = true;
                Task.Factory.StartNew(delegate { try { recovery.Save(s, about); Recovery.Remove(stem); } catch (Exception e) { Log.Write("Safety copy: " + e.Message); } OnUi(delegate { saving = false; }); });
                UpdateTitle();
                Say("Recovered. Save it to keep it.");
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (closing || e.Cancel) return;
            if (e.CloseReason == CloseReason.WindowsShutDown) { if (Dirty) try { recovery.Save(Doc, original); } catch (Exception x) { Log.Write("Safety copy: " + x.Message); } recovery.Dispose(); closing = true; return; }
            if (saving && job != null) { e.Cancel = true; Say("Still saving"); return; }
            if (Dirty && !(History.Steps.Count == 1 && original == null))
            {
                KeepSafeNow();      // in case the PC or the installer ends this program while the question is up
                DialogResult r = Dialogs.Ask(this, "Save your changes to " + (original == null ? "the new picture" : Path.GetFileName(original)) + "?", MessageBoxButtons.YesNoCancel);
                if (r == DialogResult.Cancel) { e.Cancel = true; return; }
                if (r == DialogResult.Yes) { e.Cancel = true; if (pending != null) DropPending(); if (job != null) StopWork(); BeginInvoke((Action)delegate { Save(delegate { closing = true; recovery.Clear(); Close(); }); }); return; }
            }
            closing = true;
            StopWork(); if (pending != null && pending.Running != null) pending.Running.Stop = true;
            recovery.Clear();
        }

        protected override void Dispose(bool d) { if (d) { clock.Dispose(); tips.Dispose(); recovery.Dispose(); } base.Dispose(d); }
    }
}
