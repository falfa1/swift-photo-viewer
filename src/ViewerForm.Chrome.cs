using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SwiftPhoto
{
    // Toolbar, filmstrip, overlays and input.
    internal sealed unsafe partial class ViewerForm
    {
        // ---- appearance ----
        static readonly Color BarColor = Color.FromArgb(0x20, 0x20, 0x20);
        static readonly Color StripColor = Color.FromArgb(0x1B, 0x1B, 0x1B);
        static readonly Color TextColor = Color.FromArgb(0xE8, 0xE8, 0xE8);
        static readonly Color DimColor = Color.FromArgb(0x9A, 0x9A, 0x9A);
        static readonly Color Accent = Color.FromArgb(0x4C, 0xB8, 0xFF);

        float scale = 1;
        Font textFont, boldFont, titleFont, iconFont, bigIconFont;
        readonly StringFormat center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        readonly StringFormat left = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        readonly StringFormat wrap = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter };
        readonly ToolTip tip = new ToolTip();

        sealed class Button
        {
            public string Glyph, Tip;
            public Action Do;
            public Func<bool> Enabled, On;
            public Rectangle Area;
            public bool Mirror, Optional, Label;
            public int Group;       // 0 left, 1 centre, 2 right
        }
        List<Button> buttons;
        Button hover, pressed;
        Rectangle linkArea;         // the button in the middle of the empty and error screens
        Action linkAction;
        bool linkHover;

        // ---- state ----
        bool stripVisible, infoVisible, helpVisible;
        bool fullscreen, barsHot, cursorHidden;
        long mouseMovedAt;
        int menuOpen;
        int slideSeconds;
        Native.WINDOWPLACEMENT savedPlacement;
        double stripPos, stripTarget;
        bool stripMoving;
        long stripFrame;
        bool panning;
        Point panStart;
        double panOffX, panOffY;
        ContextMenuStrip menu;

        int S(double v) { return (int)Math.Round(v * scale); }

        void UpdateDpi(int dpi)
        {
            float s = Math.Max(0.5f, dpi / 96f);
            if (s == scale && textFont != null) return;
            bool cellsChanged = textFont != null;
            scale = s;
            DisposeFonts();
            textFont = new Font("Segoe UI", S(12.5), GraphicsUnit.Pixel);
            boldFont = new Font("Segoe UI", S(12.5), FontStyle.Bold, GraphicsUnit.Pixel);
            titleFont = new Font("Segoe UI", S(20), GraphicsUnit.Pixel);
            iconFont = new Font("Segoe MDL2 Assets", S(16), GraphicsUnit.Pixel);
            bigIconFont = new Font("Segoe MDL2 Assets", S(52), GraphicsUnit.Pixel);
            MinimumSize = new Size(S(480), S(320));
            if (cellsChanged)
            {
                foreach (Bitmap b in thumbs.Values) b.Dispose();
                thumbs.Clear(); thumbOrder.Clear();
            }
            LayoutChanged();
        }

        void DisposeFonts()
        {
            foreach (Font f in new Font[] { textFont, boldFont, titleFont, iconFont, bigIconFont }) if (f != null) f.Dispose();
            textFont = boldFont = titleFont = iconFont = bigIconFont = null;
        }

        void DisposeChrome()
        {
            DisposeFonts();
            center.Dispose(); left.Dispose(); wrap.Dispose(); tip.Dispose();
            if (menu != null) menu.Dispose();
        }

        // ---- layout ----------------------------------------------------------------------------

        int BarHeight { get { return S(48); } }
        int StripHeight { get { return stripVisible && current != null ? S(72) : 0; } }
        int CellSize { get { return S(56); } }
        int Pitch { get { return S(62); } }
        bool BarsShown { get { return !fullscreen || barsHot; } }
        bool StripShown { get { return StripHeight > 0 && BarsShown; } }

        Rectangle Canvas
        {
            get
            {
                Size s = ClientSize;
                return new Rectangle(0, 0, s.Width, fullscreen ? s.Height : Math.Max(0, s.Height - BarHeight - StripHeight));
            }
        }
        Rectangle BarArea { get { Size s = ClientSize; return new Rectangle(0, s.Height - BarHeight, s.Width, BarHeight); } }
        Rectangle StripArea { get { Size s = ClientSize; return new Rectangle(0, s.Height - BarHeight - StripHeight, s.Width, StripHeight); } }

        double ClampStrip(double p)
        {
            double content = (double)files.Count * Pitch, w = ClientSize.Width;
            return content <= w ? (content - w) / 2 : Math.Max(0, Math.Min(content - w, p));
        }

        void CenterStrip(bool animate)
        {
            stripTarget = ClampStrip((double)index * Pitch + Pitch / 2.0 - ClientSize.Width / 2.0);
            if (!animate) { stripPos = stripTarget; stripMoving = false; return; }
            StartStrip();
        }

        void StartStrip()
        {
            double far = ClientSize.Width * 1.5;
            if (Math.Abs(stripTarget - stripPos) > far) stripPos = stripTarget + (stripPos < stripTarget ? -far : far);
            if (!stripMoving) { stripFrame = System.Diagnostics.Stopwatch.GetTimestamp(); stripMoving = true; }
            Invalidate();
        }

        void AdvanceStrip()
        {
            if (!stripMoving) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double dt = Math.Min(0.05, (now - stripFrame) / (double)System.Diagnostics.Stopwatch.Frequency);
            stripFrame = now;
            stripPos += (stripTarget - stripPos) * (1 - Math.Exp(-dt / 0.06));
            if (Math.Abs(stripTarget - stripPos) < 0.6) { stripPos = stripTarget; stripMoving = false; }
        }

        void VisibleThumbs(out int first, out int last)
        {
            first = Math.Max(0, (int)Math.Floor(stripTarget / Pitch) - 1);
            last = Math.Min(files.Count - 1, (int)Math.Floor((stripTarget + ClientSize.Width) / Pitch) + 1);
        }

        void MakeButtons()
        {
            Func<bool> has = delegate { return preview != null; };
            Func<bool> many = delegate { return files.Count > 1; };
            buttons = new List<Button>();
            Add(0, "\uE8E5", "Open (Ctrl+O)", OpenDialog, null);
            Add(0, "\uE946", "Photo details (I)", ToggleInfo, delegate { return current != null; }).On = delegate { return infoVisible; };
            Add(0, "\uE70F", "Edit (E)", EditPhoto, null);
            Add(1, "\uE76B", "Previous (Left arrow)", delegate { Step(-1, false); }, delegate { return index > 0; });
            Add(1, "\uE76C", "Next (Right arrow)", delegate { Step(1, false); }, delegate { return index >= 0 && index < files.Count - 1; });
            Add(1, "\uE71F", "Zoom out (-)", delegate { ZoomStep(1 / 1.25, CanvasCenter); }, has).Optional = true;
            Button label = Add(1, "", "Switch between whole photo and 100%", ToggleActualSize, has);
            label.Label = true;
            Add(1, "\uE8A3", "Zoom in (+)", delegate { ZoomStep(1.25, CanvasCenter); }, has).Optional = true;
            Button rl = Add(1, "\uE7AD", "Turn left (Shift+R)", delegate { Rotate(-1); }, has);
            rl.Mirror = true; rl.Optional = true;
            Add(1, "\uE7AD", "Turn right (R)", delegate { Rotate(1); }, has);
            Button play = Add(1, "\uE768", "Slideshow (S)", delegate { SetSlideshow(!slideshow); }, many);
            play.On = delegate { return slideshow; };
            play.Optional = true;
            Add(1, "\uE74D", "Move to Recycle Bin (Delete)", DeletePhoto, delegate { return current != null; });
            Add(2, "\uE8B9", "Filmstrip (T)", ToggleStrip, null).On = delegate { return stripVisible; };
            Add(2, "\uE740", "Full screen (F11)", delegate { SetFullscreen(!fullscreen); }, null).On = delegate { return fullscreen; };
            Add(2, "\uE712", "More", delegate { ShowMenu(new Point(ClientSize.Width - S(8), ClientSize.Height - BarHeight), true); }, null);
        }

        Button Add(int group, string glyph, string tipText, Action action, Func<bool> enabled)
        {
            Button b = new Button();
            b.Group = group; b.Glyph = glyph; b.Tip = tipText; b.Do = action; b.Enabled = enabled;
            buttons.Add(b);
            return b;
        }

        void LayoutButtons()
        {
            if (buttons == null) MakeButtons();
            Rectangle bar = BarArea;
            int size = S(38), gap = S(3), pad = S(8), labelW = S(58), y = bar.Y + (bar.Height - size) / 2;
            bool compact = bar.Width < S(640);
            int centreW = 0;
            foreach (Button b in buttons)
                if (b.Group == 1 && !(compact && b.Optional)) centreW += (b.Label ? labelW : size) + gap;
            int lx = pad, rx = bar.Right - pad, leftW = 0, rightW = 0;
            foreach (Button b in buttons) { if (b.Group == 0) leftW += size + gap; else if (b.Group == 2) rightW += size + gap; }
            // Centred when there is room, otherwise pushed along so that groups never overlap.
            int cx = Math.Max(pad + leftW, Math.Min(bar.X + (bar.Width - centreW + gap) / 2, bar.Right - pad - rightW - centreW));
            foreach (Button b in buttons)
            {
                if (compact && b.Optional) { b.Area = Rectangle.Empty; continue; }
                int w = b.Label ? labelW : size;
                if (b.Group == 0) { b.Area = new Rectangle(lx, y, w, size); lx += w + gap; }
                else if (b.Group == 1) { b.Area = new Rectangle(cx, y, w, size); cx += w + gap; }
            }
            for (int i = buttons.Count - 1; i >= 0; i--)
                if (buttons[i].Group == 2) { rx -= size; buttons[i].Area = new Rectangle(rx, y, size, size); rx -= gap; }
        }

        // ---- drawing -------------------------------------------------------------------------------

        void DrawChrome(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            LayoutButtons();
            linkAction = null;
            linkArea = Rectangle.Empty;

            bool loading = current != null && !string.Equals(current, shownPath, StringComparison.OrdinalIgnoreCase);
            if (current == null) DrawMessage(g, "\uE8B9", "Swift Photo Viewer", "Open a photo, or drop a photo or folder here.", "Open a photo", OpenDialog);
            else if (loading) { if (Clock.Ms - loadingSince > 400) DrawMessage(g, null, null, "Opening " + Path.GetFileName(current) + "…", null, null); }
            else if (error != null)
            {
                string codec = errorCodec;
                DrawMessage(g, "\uE783", Path.GetFileName(current), error, codec == null ? null : "Find add-on in Microsoft Store",
                    codec == null ? (Action)null : delegate { ShellRun("ms-windows-store://search/?query=" + Uri.EscapeDataString(codec), "", null); });
            }

            if (infoVisible && current != null && !loading) DrawInfo(g);
            if (StripShown) DrawStrip(g);
            if (BarsShown) DrawBar(g);
            if (helpVisible) DrawHelp(g);
            if (toast != null) DrawToast(g);
        }

        void DrawMessage(Graphics g, string glyph, string title, string text, string link, Action action)
        {
            Rectangle c = Canvas;
            int y = c.Y + c.Height / 2 - S(glyph == null ? 12 : 100);
            using (SolidBrush bright = new SolidBrush(TextColor)) using (SolidBrush dim = new SolidBrush(DimColor))
            {
                if (glyph != null) { g.DrawString(glyph, bigIconFont, dim, new RectangleF(c.X, y, c.Width, S(70)), center); y += S(80); }
                if (title != null) { g.DrawString(title, titleFont, bright, new RectangleF(c.X + S(20), y, c.Width - S(40), S(32)), center); y += S(36); }
                g.DrawString(text, textFont, dim, new RectangleF(c.X + S(20), y, c.Width - S(40), S(24)), center);
                y += S(40);
                if (link != null)
                {
                    int w = (int)g.MeasureString(link, boldFont).Width + S(36);
                    linkArea = new Rectangle(c.X + (c.Width - w) / 2, y, w, S(36));
                    linkAction = action;
                    using (GraphicsPath p = Round(linkArea, S(6))) using (SolidBrush b = new SolidBrush(linkHover ? ControlPaint.Light(Accent, 0.3f) : Accent)) g.FillPath(b, p);
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(0x10, 0x20, 0x2C))) g.DrawString(link, boldFont, b, linkArea, center);
                }
            }
        }

        void DrawBar(Graphics g)
        {
            Rectangle bar = BarArea;
            using (SolidBrush b = new SolidBrush(BarColor)) g.FillRectangle(b, bar);
            int leftEnd = 0, centreStart = bar.Right;
            foreach (Button b in buttons)
            {
                if (b.Area.IsEmpty) continue;
                if (b.Group == 0) leftEnd = Math.Max(leftEnd, b.Area.Right);
                if (b.Group == 1) centreStart = Math.Min(centreStart, b.Area.Left);
                bool enabled = b.Enabled == null || b.Enabled(), on = b.On != null && b.On();
                if (enabled && b == hover)
                    using (GraphicsPath p = Round(b.Area, S(5))) using (SolidBrush f = new SolidBrush(Color.FromArgb(b == pressed ? 0x2A : 0x38, 255, 255, 255))) g.FillPath(f, p);
                Color color = !enabled ? Color.FromArgb(0x58, 0x58, 0x58) : on ? Accent : TextColor;
                using (SolidBrush f = new SolidBrush(color))
                {
                    if (b.Label)
                    {
                        string t = preview == null ? "–" : Math.Round(zoomTarget * 100) + "%";
                        g.DrawString(t, textFont, f, b.Area, center);
                        continue;
                    }
                    string glyph = b.Glyph;
                    if (on && glyph == "\uE768") glyph = "\uE769";
                    if (on && glyph == "\uE740") glyph = "\uE73F";
                    if (b.Mirror)
                    {
                        GraphicsState st = g.Save();
                        g.TranslateTransform(b.Area.X * 2 + b.Area.Width, 0);
                        g.ScaleTransform(-1, 1);
                        g.TextRenderingHint = TextRenderingHint.AntiAlias;
                        g.DrawString(glyph, iconFont, f, b.Area, center);
                        g.Restore(st);
                    }
                    else
                    {
                        g.TextRenderingHint = TextRenderingHint.AntiAlias;
                        g.DrawString(glyph, iconFont, f, b.Area, center);
                        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    }
                }
            }
            if (current != null && centreStart - leftEnd > S(90))
            {
                string t = (index + 1) + " / " + files.Count;
                if (preview != null && centreStart - leftEnd > S(190)) t += "     " + DispW + " × " + DispH;
                using (SolidBrush f = new SolidBrush(DimColor)) g.DrawString(t, textFont, f, new RectangleF(leftEnd + S(10), bar.Y, centreStart - leftEnd - S(16), bar.Height), left);
            }
        }

        void DrawStrip(Graphics g)
        {
            Rectangle a = StripArea;
            using (SolidBrush b = new SolidBrush(StripColor)) g.FillRectangle(b, a);
            int cell = CellSize, y = a.Y + (a.Height - cell) / 2;
            int first = Math.Max(0, (int)Math.Floor(stripPos / Pitch)), last = Math.Min(files.Count - 1, (int)Math.Floor((stripPos + a.Width) / Pitch));
            using (SolidBrush empty = new SolidBrush(Color.FromArgb(0x2A, 0x2A, 0x2A))) using (SolidBrush dim = new SolidBrush(DimColor))
            using (Pen ring = new Pen(Accent, Math.Max(2, S(2.5))))
                for (int i = first; i <= last; i++)
                {
                    int x = (int)Math.Round(i * (double)Pitch - stripPos) + (Pitch - cell) / 2;
                    Rectangle r = new Rectangle(x, y, cell, cell);
                    Bitmap bmp;
                    if (thumbs.TryGetValue(files[i], out bmp))
                    {
                        if (bmp.Width < cell || bmp.Height < cell) g.FillRectangle(empty, r);
                        g.DrawImage(bmp, new Rectangle(x + (cell - bmp.Width) / 2, y + (cell - bmp.Height) / 2, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel);
                    }
                    else
                    {
                        g.FillRectangle(empty, r);
                        if (thumbFailed.Contains(files[i])) g.DrawString("\uE783", iconFont, dim, r, center);
                    }
                    if (i == index) g.DrawRectangle(ring, Rectangle.Inflate(r, S(1), S(1)));
                }
        }

        void DrawInfo(Graphics g)
        {
            string[] lines = info ?? new string[] { "Details\tReading…" };
            if (error != null) lines = new string[] { "Name\t" + Path.GetFileName(current), "Folder\t" + Path.GetDirectoryName(current) };
            int w = Math.Min(S(340), Canvas.Width - S(24)), labelW = S(72), pad = S(14);
            int[] heights = new int[lines.Length];
            int total = pad * 2;
            for (int i = 0; i < lines.Length; i++)
            {
                string v = lines[i].Substring(lines[i].IndexOf('\t') + 1);
                heights[i] = Math.Min(S(56), (int)Math.Ceiling(g.MeasureString(v, textFont, w - pad * 2 - labelW, wrap).Height)) + S(6);
                total += heights[i];
            }
            Rectangle box = new Rectangle(Canvas.Right - w - S(12), S(12), w, total);
            Panel(g, box);
            int y = box.Y + pad;
            using (SolidBrush bright = new SolidBrush(TextColor)) using (SolidBrush dim = new SolidBrush(DimColor))
                for (int i = 0; i < lines.Length; i++)
                {
                    int tab = lines[i].IndexOf('\t');
                    g.DrawString(lines[i].Substring(0, tab), textFont, dim, new RectangleF(box.X + pad, y, labelW, heights[i]), wrap);
                    g.DrawString(lines[i].Substring(tab + 1), textFont, bright, new RectangleF(box.X + pad + labelW, y, w - pad * 2 - labelW, heights[i]), wrap);
                    y += heights[i];
                }
        }

        static readonly string[] HelpText = {
            "Left / Right\tPrevious / next photo", "Home / End\tFirst / last photo", "Mouse wheel\tZoom at the pointer", "Drag\tMove around a zoomed photo",
            "Double-click\tWhole photo / 100%", "0  or  1\tWhole photo  or  100%", "+  /  -\tZoom in / out", "R  /  Shift+R\tTurn right / left", "H\tMirror",
            "F11  or  F\tFull screen", "S\tSlideshow", "T\tFilmstrip", "I\tPhoto details", "E\tEdit: layers, text, filters and more", "Delete\tMove to Recycle Bin", "Ctrl+C\tCopy photo", "Ctrl+O\tOpen", "F5\tReload", "Esc\tLeave full screen" };

        void DrawHelp(Graphics g)
        {
            int row = S(23), pad = S(18), w = S(390), h = HelpText.Length * row + pad * 2 + S(30);
            Rectangle c = Canvas;
            Rectangle box = new Rectangle(c.X + (c.Width - w) / 2, Math.Max(0, c.Y + (c.Height - h) / 2), w, h);
            Panel(g, box);
            using (SolidBrush bright = new SolidBrush(TextColor)) using (SolidBrush dim = new SolidBrush(DimColor))
            {
                g.DrawString("Keyboard and mouse", boldFont, bright, new RectangleF(box.X + pad, box.Y + pad, w, row), left);
                int y = box.Y + pad + S(30);
                foreach (string line in HelpText)
                {
                    string[] p = line.Split('\t');
                    g.DrawString(p[0], textFont, bright, new RectangleF(box.X + pad, y, S(130), row), left);
                    g.DrawString(p[1], textFont, dim, new RectangleF(box.X + pad + S(135), y, w - pad * 2 - S(135), row), left);
                    y += row;
                }
            }
        }

        void DrawToast(Graphics g)
        {
            Rectangle c = Canvas;
            int w = Math.Min(c.Width - S(20), (int)g.MeasureString(toast, textFont).Width + S(34));
            int bottom = c.Bottom - (fullscreen && barsHot ? BarHeight + StripHeight : 0);
            Rectangle box = new Rectangle(c.X + (c.Width - w) / 2, bottom - S(56), w, S(36));
            Panel(g, box);
            using (SolidBrush b = new SolidBrush(TextColor)) g.DrawString(toast, textFont, b, box, center);
        }

        void Panel(Graphics g, Rectangle r)
        {
            using (GraphicsPath p = Round(r, S(8))) using (SolidBrush b = new SolidBrush(Color.FromArgb(228, 0x24, 0x24, 0x24))) using (Pen e = new Pen(Color.FromArgb(60, 255, 255, 255)))
            {
                g.FillPath(b, p);
                g.DrawPath(e, p);
            }
        }

        static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---- view toggles -----------------------------------------------------------------------------

        void ToggleInfo() { infoVisible = !infoVisible; UpdateWanted(); Invalidate(); }
        void ToggleStrip() { stripVisible = !stripVisible; LayoutChanged(); }
        void ToggleActualSize() { ToggleActualSize(CanvasCenter); }

        void ToggleActualSize(Point at)
        {
            double f = FitZoom();
            if (Math.Abs(zoomTarget / f - 1) > 0.001) ZoomTo(f, at);
            else ZoomTo(f > 0.999 ? 2 : 1, at);
        }

        void SetFullscreen(bool on)
        {
            if (on == fullscreen || hwnd == IntPtr.Zero) return;
            const int GWL_STYLE = -16, WS_OVERLAPPEDWINDOW = 0x00CF0000;
            int style = Native.GetWindowLongW(hwnd, GWL_STYLE);
            if (on)
            {
                savedPlacement.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
                Native.MONITORINFO mi = new Native.MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO));
                if (!Native.GetWindowPlacement(hwnd, ref savedPlacement) || !Native.GetMonitorInfoW(Native.MonitorFromWindow(hwnd, 2), ref mi)) return;
                fullscreen = true;
                barsHot = false;
                mouseMovedAt = Clock.Ms;
                Native.SetWindowLongW(hwnd, GWL_STYLE, style & ~WS_OVERLAPPEDWINDOW);
                Native.SetWindowPos(hwnd, IntPtr.Zero, mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right - mi.rcMonitor.Left, mi.rcMonitor.Bottom - mi.rcMonitor.Top, 0x0220);
                housekeeping.Start();
            }
            else
            {
                fullscreen = false;
                slideshow = false;
                slideTimer.Stop();
                ShowCursor();
                Native.SetWindowLongW(hwnd, GWL_STYLE, style | WS_OVERLAPPEDWINDOW);
                Native.SetWindowPlacement(hwnd, ref savedPlacement);
                Native.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0227);
            }
            LayoutChanged();
        }

        void ShowCursor()
        {
            if (cursorHidden) { Cursor.Show(); cursorHidden = false; }
        }

        // ---- menu ------------------------------------------------------------------------------------------

        void ShowMenu(Point at, bool above)
        {
            if (menu != null) menu.Dispose();
            menu = new ContextMenuStrip();
            menu.Renderer = new DarkRenderer();
            menu.ForeColor = TextColor;
            menu.Font = new Font("Segoe UI", S(12.5), GraphicsUnit.Pixel);
            bool has = preview != null, cur = current != null;
            Item("Open…", "Ctrl+O", OpenDialog, true);
            menu.Items.Add(new ToolStripSeparator());
            Item("Edit…", "E", EditPhoto, true);
            Item("Copy photo", "Ctrl+C", CopyPhoto, has);
            Item("Copy file path", "", CopyPath, cur);
            Item("Show in File Explorer", "Ctrl+E", ShowInFolder, cur);
            Item("Print…", "Ctrl+P", Print, has);
            menu.Items.Add(new ToolStripSeparator());
            Item("Mirror", "H", delegate { flip = !flip; Invalidate(); }, has);
            Item("Sort by name", "", delegate { SetSort(false); }, true).Checked = !sortByDate;
            Item("Sort by date, newest first", "", delegate { SetSort(true); }, true).Checked = sortByDate;
            ToolStripMenuItem speed = Item("Slideshow speed", "", null, true);
            speed.DropDown.Renderer = menu.Renderer;
            foreach (int sec in new int[] { 2, 4, 7, 15 })
            {
                int value = sec;
                ToolStripMenuItem i = new ToolStripMenuItem(sec + " seconds", null, delegate { slideSeconds = value; });
                i.Checked = slideSeconds == sec;
                i.ForeColor = TextColor;
                speed.DropDownItems.Add(i);
            }
            menu.Items.Add(new ToolStripSeparator());
            Item("Use as my default photo app…", "", OpenDefaultApps, true);
            Item("Keyboard shortcuts", "F1", delegate { helpVisible = true; Invalidate(); }, true);
            menuOpen = 1;
            menu.Closed += delegate { menuOpen = 0; mouseMovedAt = Clock.Ms; if (fullscreen) housekeeping.Start(); };
            menu.Show(this, at, above ? ToolStripDropDownDirection.AboveLeft : ToolStripDropDownDirection.Default);
        }

        ToolStripMenuItem Item(string text, string keys, Action action, bool enabled)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text);
            if (action != null) i.Click += delegate { action(); };
            i.ShortcutKeyDisplayString = keys;
            i.Enabled = enabled;
            i.ForeColor = TextColor;
            menu.Items.Add(i);
            return i;
        }

        void OpenDefaultApps()
        {
            // Windows only lets the user make this choice, so take them to the right page.
            bool win11 = Environment.OSVersion.Version.Build >= 22000;
            ShellRun(win11 ? "ms-settings:defaultapps?registeredAppUser=Swift%20Photo%20Viewer" : "ms-settings:defaultapps", "", null);
        }

        internal sealed class DarkColors : ProfessionalColorTable
        {
            static readonly Color Back = Color.FromArgb(0x2A, 0x2A, 0x2A), Hot = Color.FromArgb(0x40, 0x40, 0x40), Line = Color.FromArgb(0x45, 0x45, 0x45);
            public override Color ToolStripDropDownBackground { get { return Back; } }
            public override Color ImageMarginGradientBegin { get { return Back; } }
            public override Color ImageMarginGradientMiddle { get { return Back; } }
            public override Color ImageMarginGradientEnd { get { return Back; } }
            public override Color MenuStripGradientBegin { get { return Color.FromArgb(0x20, 0x20, 0x20); } }
            public override Color MenuStripGradientEnd { get { return Color.FromArgb(0x20, 0x20, 0x20); } }
            public override Color MenuItemSelectedGradientBegin { get { return Hot; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hot; } }
            public override Color MenuItemPressedGradientBegin { get { return Back; } }
            public override Color MenuItemPressedGradientMiddle { get { return Back; } }
            public override Color MenuItemPressedGradientEnd { get { return Back; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color MenuItemBorder { get { return Hot; } }
            public override Color MenuItemSelected { get { return Hot; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Back; } }
            public override Color CheckBackground { get { return Back; } }
            public override Color CheckSelectedBackground { get { return Hot; } }
            public override Color CheckPressedBackground { get { return Hot; } }
            public override Color ButtonSelectedBorder { get { return Hot; } }
        }

        internal sealed class DarkRenderer : ToolStripProfessionalRenderer
        {
            public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = TextColor; base.OnRenderArrow(e); }
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                Rectangle r = e.ImageRectangle;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen p = new Pen(Accent, Math.Max(1.6f, r.Width / 9f)))
                    e.Graphics.DrawLines(p, new PointF[] { new PointF(r.X + r.Width * .2f, r.Y + r.Height * .52f), new PointF(r.X + r.Width * .42f, r.Y + r.Height * .74f), new PointF(r.X + r.Width * .82f, r.Y + r.Height * .28f) });
            }
        }

        // ---- mouse -------------------------------------------------------------------------------------------

        Button ButtonAt(Point p)
        {
            if (!BarsShown || buttons == null) return null;
            foreach (Button b in buttons) if (b.Area.Contains(p)) return b.Enabled == null || b.Enabled() ? b : null;
            return null;
        }

        bool OverBars(Point p) { return BarsShown && p.Y >= ClientSize.Height - BarHeight - StripHeight; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.XButton1) { Step(-1, false); return; }
            if (e.Button == MouseButtons.XButton2) { Step(1, false); return; }
            if (e.Button != MouseButtons.Left) return;
            if (helpVisible) { helpVisible = false; Invalidate(); return; }
            pressed = ButtonAt(e.Location);
            if (pressed != null) { Invalidate(); return; }
            if (linkAction != null && linkArea.Contains(e.Location)) return;
            if (OverBars(e.Location))
            {
                if (StripShown && StripArea.Contains(e.Location))
                {
                    int i = (int)Math.Floor((stripPos + e.X) / Pitch);
                    if (i >= 0 && i < files.Count && i != index) { direction = i > index ? 1 : -1; GoTo(i); }
                }
                return;
            }
            if (preview != null && e.Clicks == 1)
            {
                panning = true;
                zooming = false;
                zoomTarget = zoom;
                panStart = e.Location;
                panOffX = offX; panOffY = offY;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Location != lastMouse)
            {
                lastMouse = e.Location;
                mouseMovedAt = Clock.Ms;
                ShowCursor();
                if (fullscreen) housekeeping.Start();
            }
            if (panning)
            {
                if (e.Location == panStart && !interacting) return;
                offX = panOffX + e.X - panStart.X;
                offY = panOffY + e.Y - panStart.Y;
                ClampOffset();
                Interacting();
                Invalidate();
                return;
            }
            UpdateHover(e.Location);
        }

        Point lastMouse = new Point(-1, -1);

        void UpdateHover(Point p)
        {
            bool hot = fullscreen && p.Y >= ClientSize.Height - (barsHot ? BarHeight + StripHeight + S(12) : S(70)) && p.Y < ClientSize.Height;
            if (hot != barsHot) { barsHot = hot; if (hot) UpdateWanted(); Invalidate(); }
            Button b = ButtonAt(p);
            if (b != hover)
            {
                hover = b;
                tip.SetToolTip(this, b == null ? null : b.Tip);
                Invalidate();
            }
            bool l = linkAction != null && linkArea.Contains(p);
            if (l != linkHover) { linkHover = l; Invalidate(); }
            bool canPan = preview != null && !OverBars(p) && (DispW * zoom > Canvas.Width + 1 || DispH * zoom > Canvas.Height + 1);
            Cursor want = l ? Cursors.Hand : canPan ? Cursors.SizeAll : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Right)
            {
                ShowMenu(e.Location, false);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            bool wasPanning = panning;
            panning = false;
            Button b = pressed;
            pressed = null;
            if (b != null && ButtonAt(e.Location) == b) b.Do();
            else if (!wasPanning && linkAction != null && linkArea.Contains(e.Location)) linkAction();
            if (interacting) { interacting = false; UpdateWanted(); }
            Invalidate();
        }

        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); panning = false; }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover != null || barsHot || linkHover) { hover = null; barsHot = false; linkHover = false; Invalidate(); }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button == MouseButtons.Left && preview != null && !OverBars(e.Location)) ToggleActualSize(e.Location);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta == 0) return;
            if (StripShown && StripArea.Contains(e.Location))
            {
                stripTarget = ClampStrip(stripTarget - e.Delta / 120.0 * Pitch * 3);
                StartStrip();
                UpdateWanted();
                return;
            }
            if (OverBars(e.Location) || preview == null) return;
            panning = false;
            ZoomStep(Math.Pow(1.25, Math.Max(-8, Math.Min(8, e.Delta / 120.0))), e.Location);
        }

        // ---- keyboard ---------------------------------------------------------------------------------------------

        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            bool repeat = ((long)msg.LParam & 0x40000000) != 0;
            bool loading = current != null && !string.Equals(current, shownPath, StringComparison.OrdinalIgnoreCase);
            switch (k)
            {
                // Holding an arrow key waits for each photo, so photos flow past instead of being skipped.
                case Keys.Right: case Keys.PageDown: case Keys.Space: case Keys.Down: if (!(repeat && loading)) Step(1, false); return true;
                case Keys.Left: case Keys.PageUp: case Keys.Back: case Keys.Up: if (!(repeat && loading)) Step(-1, false); return true;
                case Keys.Home: direction = 1; GoTo(0); return true;
                case Keys.End: direction = -1; GoTo(files.Count - 1); return true;
                case Keys.Oemplus: case Keys.Add: case Keys.Shift | Keys.Oemplus: case Keys.Control | Keys.Oemplus: case Keys.Control | Keys.Add: ZoomStep(1.25, CanvasCenter); return true;
                case Keys.OemMinus: case Keys.Subtract: case Keys.Control | Keys.OemMinus: case Keys.Control | Keys.Subtract: ZoomStep(1 / 1.25, CanvasCenter); return true;
                case Keys.D0: case Keys.NumPad0: case Keys.Control | Keys.D0: case Keys.Control | Keys.NumPad0: ZoomTo(FitZoom(), CanvasCenter); return true;
                case Keys.D1: case Keys.NumPad1: case Keys.Control | Keys.D1: ZoomTo(1, CanvasCenter); return true;
            }
            if (repeat) return base.ProcessCmdKey(ref msg, k);
            switch (k)
            {
                case Keys.R: Rotate(1); return true;
                case Keys.Shift | Keys.R: case Keys.L: Rotate(-1); return true;
                case Keys.H: if (preview != null) { flip = !flip; Invalidate(); } return true;
                case Keys.F: case Keys.F11: case Keys.Enter: case Keys.Alt | Keys.Enter: SetFullscreen(!fullscreen); return true;
                case Keys.S: SetSlideshow(!slideshow); return true;
                case Keys.T: ToggleStrip(); return true;
                case Keys.I: ToggleInfo(); return true;
                case Keys.E: EditPhoto(); return true;
                case Keys.F1: helpVisible = !helpVisible; Invalidate(); return true;
                case Keys.F5: Reload(); return true;
                case Keys.Delete: DeletePhoto(); return true;
                case Keys.Control | Keys.C: CopyPhoto(); return true;
                case Keys.Control | Keys.O: OpenDialog(); return true;
                case Keys.Control | Keys.E: ShowInFolder(); return true;
                case Keys.Control | Keys.P: if (preview != null) Print(); return true;
                case Keys.Control | Keys.W: Close(); return true;
                case Keys.Apps: case Keys.Shift | Keys.F10: ShowMenu(CanvasCenter, false); return true;
                case Keys.Escape:
                    if (helpVisible) { helpVisible = false; Invalidate(); }
                    else if (fullscreen) SetFullscreen(false);
                    return true;
            }
            return base.ProcessCmdKey(ref msg, k);
        }

        // ---- drag and drop ---------------------------------------------------------------------------------------------

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            string[] paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;
            string first = paths[0];
            BeginInvoke((Action)delegate { Activate(); Open(first); });
        }
    }
}
