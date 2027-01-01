using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SwiftPhoto.Editing
{
    /// <summary>One menu command. Menus, shortcuts, right-click menus and the tests all come from the same list.</summary>
    internal sealed class Cmd
    {
        public string Id, Menu;             // "Image/Adjustments/Levels…"; "-" at the end draws a line
        public Keys Keys;
        public string KeyText;
        public Func<bool> Can, On;
        public Action Run;
        public bool Dialog;                 // opens a Windows dialog, closes the window or leaves the program
    }

    internal sealed partial class EditorForm
    {
        public readonly List<Cmd> Commands = new List<Cmd>();
        readonly Dictionary<Keys, Cmd> byKey = new Dictionary<Keys, Cmd>();
        string lastFilter; Values lastFilterValues;
        readonly Dictionary<string, Values> remembered = new Dictionary<string, Values>();
        MaskMap lastSel;
        static Layer clipLayer; static uint clipStamp;
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern uint GetClipboardSequenceNumber();

        bool Has { get { return Doc != null; } }
        bool HasLayer { get { return Doc != null && Doc.Current != null; } }
        bool Pixels { get { return HasLayer && ((Doc.OnMask && Doc.Current.Mask != null) || Doc.Current.Adjust == null); } }
        bool Solid { get { return HasLayer && Doc.Current.Adjust == null; } }
        bool Sel { get { return Has && Doc.Sel != null; } }
        bool HasMask { get { return HasLayer && Doc.Current.Mask != null; } }

        void C(string id, string menu, Keys k, Func<bool> can, Action run) { Commands.Add(new Cmd { Id = id, Menu = menu, Keys = k, Can = can, Run = run }); }
        void Line(string menu) { Commands.Add(new Cmd { Id = "-", Menu = menu + "/-" }); }
        void Last(Action<Cmd> change) { change(Commands[Commands.Count - 1]); }
        void Dlg() { Commands[Commands.Count - 1].Dialog = true; }

        public void Do(string id) { foreach (Cmd c in Commands) if (c.Id == id) { Do(c); return; } }

        public void Do(Cmd c)
        {
            if (c.Run == null) return;
            bool view = c.Id.StartsWith("view.", StringComparison.Ordinal);
            if (Busy && !view) return;
            if (pending != null && !view) { if (pending.Mode == PendingMode.Crop) PickTool(lastTool); else if (pending.Mode == PendingMode.Text && c.Id != "edit.undo") { Say("Finish the text first: OK keeps it, Cancel drops it"); return; } else { Say("Choose OK or Cancel first"); return; } }
            canvas.Abandon();
            if (c.Can != null && !c.Can()) return;
            c.Run();
        }

        void MakeCommands()
        {
            const Keys Ctrl = Keys.Control, Shift = Keys.Shift, Alt = Keys.Alt;
            Func<bool> has = delegate { return Has; }, layer = delegate { return HasLayer; }, pixels = delegate { return Pixels; }, solid = delegate { return Solid; }, sel = delegate { return Sel; }, mask = delegate { return HasMask; };

            C("file.new", "&File/New…", Ctrl | Keys.N, null, NewPicture);
            C("file.open", "&File/Open…", Ctrl | Keys.O, null, delegate { AskOpen(); }); Dlg();
            C("file.place", "&File/Place picture as layer…", Keys.None, has, PlaceFile); Dlg();
            Line("&File");
            C("file.save", "&File/Save", Ctrl | Keys.S, has, delegate { Save(null); }); Dlg();
            C("file.saveas", "&File/Save as…", Ctrl | Shift | Keys.S, has, delegate { SaveAs(null); }); Dlg();
            C("file.quality", "&File/JPEG quality…", Keys.None, has, JpegQuality);
            Line("&File");
            C("file.close", "&File/Close", Ctrl | Keys.W, null, Close); Dlg();

            C("edit.undo", "&Edit/Undo", Ctrl | Keys.Z, delegate { return History.At > 0; }, delegate { GoTo(History.At - 1); });
            C("edit.redo", "&Edit/Redo", Ctrl | Shift | Keys.Z, delegate { return History.At < History.Steps.Count - 1; }, delegate { GoTo(History.At + 1); });
            Line("&Edit");
            C("edit.cut", "&Edit/Cut", Ctrl | Keys.X, solid, delegate { if (CopyNow(false)) Run("Cut", delegate(Cancel c) { return Ops.Clear(OffMask(Doc)); }); });
            C("edit.copy", "&Edit/Copy", Ctrl | Keys.C, solid, delegate { CopyNow(false); });
            C("edit.copyall", "&Edit/Copy all layers together", Ctrl | Shift | Keys.C, has, delegate { CopyNow(true); });
            C("edit.paste", "&Edit/Paste", Ctrl | Keys.V, null, Paste);
            C("edit.clear", "&Edit/Clear", Keys.Delete, pixels, delegate { Run("Clear", delegate(Cancel c) { return Ops.Clear(Doc); }); });
            Line("&Edit");
            C("edit.fill", "&Edit/Fill…", Shift | Keys.F5, pixels, delegate
            {
                Settings2("Fill", new Param[] { Param.Color("color", "Color", Front), Param.Num("op", "Opacity", 1, 100, 100, 0, "%"), Param.Pick("mode", "Mode", 0, Compositor.BlendNames) }, false, delegate(DocState s, Values v, Cancel c) { return Ops.Fill(s, v.Color("color"), v.Int("op"), (Blend)v.Int("mode"), c); });
            });
            C("edit.fillfront", "&Edit/Fill with front color", Alt | Keys.Back, pixels, delegate { uint q = Front; Run("Fill", delegate(Cancel c) { return Ops.Fill(Doc, q, 100, Blend.Normal, c); }); });
            C("edit.fillback", "&Edit/Fill with back color", Ctrl | Keys.Back, pixels, delegate { uint q = colors.Back; Run("Fill", delegate(Cancel c) { return Ops.Fill(Doc, q, 100, Blend.Normal, c); }); });
            C("edit.remove", "&Edit/Remove what is selected (content-aware fill)", Shift | Keys.Delete, delegate { return Sel && Solid; }, delegate { DocState s = OffMask(Doc); Run("Content-aware fill", delegate(Cancel c) { return Ops.ContentFill(s, c); }); });
            C("edit.stroke", "&Edit/Draw along the selection…", Keys.None, delegate { return Sel && Pixels; }, delegate { Settings2("Stroke", new Param[] { Param.Size("w", "Width", 1, 200, 6), Param.Color("color", "Color", Front), Param.Num("op", "Opacity", 1, 100, 100, 0, "%") }, false, delegate(DocState s, Values v, Cancel c) { return Ops.StrokeSelection(s, v["w"], v.Color("color"), v.Int("op"), c); }); });
            Line("&Edit");
            C("edit.transform", "&Edit/Free transform", Ctrl | Keys.T, solid, StartTransform);
            C("edit.turnr", "&Edit/Turn layer/Right 90°", Keys.None, solid, delegate { Run("Turn layer", delegate(Cancel c) { return Geometry.TurnCurrent(Doc, 1); }); });
            C("edit.turnl", "&Edit/Turn layer/Left 90°", Keys.None, solid, delegate { Run("Turn layer", delegate(Cancel c) { return Geometry.TurnCurrent(Doc, 3); }); });
            C("edit.turnh", "&Edit/Turn layer/Half turn", Keys.None, solid, delegate { Run("Turn layer", delegate(Cancel c) { return Geometry.TurnCurrent(Doc, 2); }); });
            C("edit.fliph", "&Edit/Turn layer/Mirror left to right", Keys.None, solid, delegate { Run("Mirror layer", delegate(Cancel c) { return Geometry.TurnCurrent(Doc, 4); }); });
            C("edit.flipv", "&Edit/Turn layer/Mirror top to bottom", Keys.None, solid, delegate { Run("Mirror layer", delegate(Cancel c) { return Geometry.TurnCurrent(Doc, 5); }); });

            foreach (AdjustDef d in Adjusts.All)
            {
                AdjustDef a = d;
                Keys k = a.Id == "levels" ? Ctrl | Keys.L : a.Id == "curves" ? Ctrl | Keys.M : a.Id == "huesat" ? Ctrl | Keys.U : a.Id == "balance" ? Ctrl | Keys.B : a.Id == "invert" ? Ctrl | Keys.I : a.Id == "bw" ? Ctrl | Shift | Alt | Keys.B : a.Id == "desaturate" ? Ctrl | Shift | Keys.U : Keys.None;
                C("adj." + a.Id, "&Image/Adjustments/" + a.Name + (a.Params.Length > 0 ? "…" : ""), k, pixels, delegate { Recolor(a); });
            }
            C("auto.contrast", "&Image/Auto contrast", Ctrl | Shift | Alt | Keys.L, pixels, delegate { Auto("Auto contrast", 0); });
            C("auto.tone", "&Image/Auto tone", Ctrl | Shift | Keys.L, pixels, delegate { Auto("Auto tone", 1); });
            C("auto.color", "&Image/Auto color", Ctrl | Shift | Keys.B, pixels, delegate { Auto("Auto color", 2); });
            C("auto.equalize", "&Image/Equalize", Keys.None, pixels, delegate { Auto("Equalize", 3); });
            C("auto.film", "&Image/Convert film negative/Auto (balanced)", Keys.None, pixels, delegate { FilmNeg("Convert film negative", 0); });
            C("auto.film.kodak", "&Image/Convert film negative/Kodak 400 (warm)", Keys.None, pixels, delegate { FilmNeg("Convert film negative, Kodak 400", 1); });
            C("auto.film.fuji", "&Image/Convert film negative/Fujifilm 400 (cool)", Keys.None, pixels, delegate { FilmNeg("Convert film negative, Fujifilm 400", 2); });
            C("auto.film.cool", "&Image/Convert film negative/Cool blue", Keys.None, pixels, delegate { FilmNeg("Convert film negative, cool blue", 3); });
            Line("&Image");
            C("image.size", "&Image/Image size…", Ctrl | Alt | Keys.I, has, ImageSize);
            C("image.canvas", "&Image/Canvas size…", Ctrl | Alt | Keys.C, has, CanvasSize);
            C("image.right", "&Image/Turn picture/Right 90°", Ctrl | Keys.OemCloseBrackets, has, delegate { Run("Turn picture", delegate(Cancel c) { return Geometry.TurnImage(Doc, 1); }); }); Last(delegate(Cmd q) { q.Keys = Keys.None; });
            C("image.left", "&Image/Turn picture/Left 90°", Keys.None, has, delegate { Run("Turn picture", delegate(Cancel c) { return Geometry.TurnImage(Doc, 3); }); });
            C("image.half", "&Image/Turn picture/Half turn", Keys.None, has, delegate { Run("Turn picture", delegate(Cancel c) { return Geometry.TurnImage(Doc, 2); }); });
            C("image.any", "&Image/Turn picture/By any angle…", Keys.None, has, delegate { Settings2("Turn picture", new Param[] { Param.Num("a", "Angle", -180, 180, 0, 1, "°") }, false, delegate(DocState s, Values v, Cancel c) { return v["a"] == 0 ? s : Geometry.RevealTurn(s, v["a"], c); }); });
            C("image.fliph", "&Image/Turn picture/Mirror left to right", Keys.None, has, delegate { Run("Mirror picture", delegate(Cancel c) { return Geometry.TurnImage(Doc, 4); }); });
            C("image.flipv", "&Image/Turn picture/Mirror top to bottom", Keys.None, has, delegate { Run("Mirror picture", delegate(Cancel c) { return Geometry.TurnImage(Doc, 5); }); });
            Line("&Image");
            C("image.crop", "&Image/Crop to selection", Keys.None, sel, delegate { Run("Crop", delegate(Cancel c) { DocState s = Geometry.Crop(Doc, Doc.SelArea, true); s = s.Clone(); s.Sel = null; return s; }); });
            C("image.trim", "&Image/Trim empty edges", Keys.None, has, delegate { Run("Trim", delegate(Cancel c) { return Ops.Trim(Doc); }); });
            C("image.reveal", "&Image/Show everything outside the edges", Keys.None, has, delegate { Run("Reveal all", delegate(Cancel c) { DocState s = Ops.RevealAll(Doc); Files.CheckSize(s.W, s.H); return s; }); });

            C("layer.new", "&Layer/New layer", Ctrl | Shift | Keys.N, has, delegate { Commit("New layer", Doc.InsertAbove(new Layer { Name = Ops.FreeName(Doc, "Layer") }), null); });
            C("layer.copy", "&Layer/Duplicate, or copy selection to a new layer", Ctrl | Keys.J, layer, Duplicate);
            C("layer.cut", "&Layer/Cut selection to a new layer", Ctrl | Shift | Keys.J, delegate { return Sel && Solid; }, delegate { Layer f = Ops.CopyOut(Doc, false); if (f == null) { Say("Nothing on this layer is selected"); return; } f.Name = Ops.FreeName(Doc, "Layer"); DocState s = Ops.Clear(OffMask(Doc)).InsertAbove(f).Clone(); s.Sel = null; Commit("Layer from selection", s, null); });
            C("layer.delete", "&Layer/Delete layer", Keys.None, delegate { return HasLayer && Doc.Layers.Length > 1; }, delegate { Commit("Delete layer", Doc.Remove(Doc.Active), null); });
            C("layer.rename", "&Layer/Rename…", Keys.F2, layer, delegate { layers.StartRename(); });
            Line("&Layer");
            foreach (AdjustDef d in Adjusts.All) { AdjustDef a = d; C("new." + a.Id, "&Layer/New adjustment layer/" + a.Name + (a.Params.Length > 0 ? "…" : ""), Keys.None, has, delegate { NewAdjustment(a); }); }
            Param col = Param.Color("color", "Color", 0xFF000000), ang = Param.Num("angle", "Light from", 0, 360, 120, 0, "°"), op = Param.Num("opacity", "Opacity", 1, 100, 75, 0, "%");
            FxCmd("shadow", "Drop shadow", 0, Param.Size("size", "Softness", 0, 300, 20), Param.Size("dist", "Distance", 0, 500, 14), ang, col, op);
            FxCmd("glow", "Outer glow", 1, Param.Size("size", "Size", 1, 300, 30), Param.Color("color", "Color", 0xFFFFF0B0), Param.Num("opacity", "Opacity", 1, 100, 85, 0, "%"));
            FxCmd("stroke", "Stroke", 2, Param.Size("size", "Width", 1, 200, 6), Param.Pick("where", "Where", 0, "Outside", "Middle", "Inside"), Param.Color("color", "Color", 0xFFFFFFFF), Param.Num("opacity", "Opacity", 1, 100, 100, 0, "%"));
            FxCmd("inner", "Inner shadow", 3, Param.Size("size", "Softness", 0, 300, 20), Param.Size("dist", "Distance", 0, 500, 10), ang, col, op);
            FxCmd("bevel", "Bevel", 4, Param.Size("size", "Size", 1, 100, 8), ang, op);
            C("mask.add", "&Layer/Mask/Add (shows the selection)", Keys.None, delegate { return HasLayer && !HasMask; }, delegate { Commit("Add mask", Ops.MaskFromSelection(Doc, false), null); });
            C("mask.hide", "&Layer/Mask/Add (hides the selection)", Keys.None, delegate { return HasLayer && !HasMask; }, delegate { Commit("Add mask", Ops.MaskFromSelection(Doc, true), null); });
            C("mask.invert", "&Layer/Mask/Invert", Keys.None, mask, delegate { Rectangle a = Doc.Area; a.Offset(-Doc.Current.X, -Doc.Current.Y); LayerEdit(Doc.Active, "Invert mask", false, delegate(Layer l) { byte[] m = l.Mask.Read(a); for (int i = 0; i < m.Length; i++) m[i] = (byte)(255 - m[i]); l.Mask = (l.Mask.Outside == 0 ? MaskMap.All : MaskMap.None).With(a, m); }); });
            C("mask.off", "&Layer/Mask/Turn on or off", Keys.None, mask, delegate { LayerEdit(Doc.Active, "Mask on or off", false, delegate(Layer l) { l.MaskOn = !l.MaskOn; }); });
            C("mask.apply", "&Layer/Mask/Apply", Keys.None, delegate { return HasMask && Solid; }, delegate { Run("Apply mask", delegate(Cancel c) { return Ops.ApplyMask(Doc); }); });
            C("mask.delete", "&Layer/Mask/Delete", Keys.None, mask, delegate { DocState s = OffMask(Doc); Layer l = s.Current.Clone(); l.Mask = null; Commit("Delete mask", s.WithCurrent(l), null); });
            C("layer.clip", "&Layer/Clip to the layer below", Ctrl | Alt | Keys.G, delegate { return HasLayer && Doc.Active > 0; }, delegate { LayerEdit(Doc.Active, "Clip layer", false, delegate(Layer l) { l.Clip = !l.Clip; }); }); Last(delegate(Cmd q) { q.On = delegate { return HasLayer && Doc.Current.Clip; }; });
            C("layer.text", "&Layer/Edit text…", Keys.None, delegate { return HasLayer && Doc.Current.Text != null; }, delegate { EditText(Doc.Active); });
            C("layer.raster", "&Layer/Turn text into pixels", Keys.None, delegate { return HasLayer && Doc.Current.Text != null; }, delegate { LayerEdit(Doc.Active, "Text to pixels", false, delegate(Layer l) { l.Text = null; }); });
            C("layer.adjust", "&Layer/Edit adjustment…", Keys.None, delegate { return HasLayer && Doc.Current.Adjust != null && Doc.Current.Adjust.Def.Params.Length > 0; }, delegate { EditAdjustment(Doc.Active); });
            Line("&Layer");
            C("layer.top", "&Layer/Order/To the top", Ctrl | Shift | Keys.OemCloseBrackets, layer, delegate { MoveLayer(Doc.Active, Doc.Layers.Length - 1); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+Shift+]"; });
            C("layer.up", "&Layer/Order/Up", Ctrl | Keys.OemCloseBrackets, layer, delegate { MoveLayer(Doc.Active, Doc.Active + 1); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+]"; });
            C("layer.down", "&Layer/Order/Down", Ctrl | Keys.OemOpenBrackets, layer, delegate { MoveLayer(Doc.Active, Doc.Active - 1); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+["; });
            C("layer.bottom", "&Layer/Order/To the bottom", Ctrl | Shift | Keys.OemOpenBrackets, layer, delegate { MoveLayer(Doc.Active, 0); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+Shift+["; });
            string[] al = { "Left", "Center", "Right", "Top", "Middle", "Bottom" };
            for (int i = 0; i < al.Length; i++) { int k = i; C("align." + i, "&Layer/Align/" + al[i], Keys.None, solid, delegate { Commit("Align", Ops.Align(Doc, k), null); }); }
            Line("&Layer");
            C("layer.mergedown", "&Layer/Merge down", Ctrl | Keys.E, delegate { return HasLayer && Doc.Active > 0 && Doc.Layers[Doc.Active - 1].Adjust == null; }, delegate { Run("Merge down", delegate(Cancel c) { return Ops.MergeDown(Doc); }); });
            C("layer.stamp", "&Layer/New layer from everything visible", Ctrl | Shift | Alt | Keys.E, has, delegate { Run("Merged copy", delegate(Cancel c) { return Doc.Insert(Doc.Layers.Length, Layer.FromRaster("Merged", Doc.Area, Compositor.Flatten(Doc, Doc.Area, c))); }); });
            C("layer.flatten", "&Layer/Flatten picture", Ctrl | Shift | Keys.E, has, delegate { Run("Flatten", delegate(Cancel c) { return Ops.FlattenAll(Doc); }); });

            C("sel.all", "&Select/All", Ctrl | Keys.A, has, delegate { Commit("Select all", Doc.WithSel(MaskMap.Rect(Doc.Area)), null); });
            C("sel.none", "&Select/Deselect", Ctrl | Keys.D, sel, delegate { Commit("Deselect", Doc.WithSel(null), null); });
            C("sel.again", "&Select/Reselect", Ctrl | Shift | Keys.D, delegate { return Has && Doc.Sel == null && lastSel != null; }, delegate { Commit("Reselect", Doc.WithSel(Selection.Combine(MaskMap.Rect(Doc.Area), lastSel, 3, Doc.Area)), null); });
            C("sel.invert", "&Select/Invert", Ctrl | Shift | Keys.I, sel, delegate { Commit("Invert selection", Doc.WithSel(Selection.Invert(Doc.Sel, Doc.Area)), null); });
            Line("&Select");
            C("sel.subject", "&Select/Subject", Keys.None, has, SelectSubject);
            C("sel.color", "&Select/Color range…", Keys.None, has, delegate { Settings2("Color range", new Param[] { Param.Color("color", "Color", Front), Param.Num("fuzz", "Range", 1, 200, 40) }, true, delegate(DocState s, Values v, Cancel c) { byte[] m = Selection.ColorRange(Compositor.Flatten(s, s.Area, c), v.Color("color"), v["fuzz"], c); return m == null || c.Stop ? null : s.WithSel(MaskMap.From(s.Area, m)); }); });
            string[] tones = { "Shadows", "Midtones", "Highlights" };
            for (int i = 0; i < 3; i++) { int k = i; C("sel.tone" + i, "&Select/" + tones[i], Keys.None, has, delegate { Run("Select " + tones[k].ToLowerInvariant(), delegate(Cancel c) { return Doc.WithSel(MaskMap.From(Doc.Area, Selection.Tones(Compositor.Flatten(Doc, Doc.Area, c), k))); }); }); }
            C("sel.layer", "&Select/What is on this layer", Keys.None, solid, delegate { Run("Select layer contents", delegate(Cancel c) { return Doc.WithSel(Selection.OfLayer(Doc.Current, Doc.Area)); }); });
            Line("&Select");
            SelCmd("grow", "Expand", 1, 500, 10, delegate(DocState s, double n, Cancel c) { return Selection.Grow(s, n, c); });
            SelCmd("shrink", "Contract", 1, 500, 10, delegate(DocState s, double n, Cancel c) { return Selection.Grow(s, -n, c); });
            SelCmd("feather", "Feather", 1, 250, 10, delegate(DocState s, double n, Cancel c) { return Selection.Feather(s, n, c); }); Last(delegate(Cmd q) { q.Keys = Shift | Keys.F6; });
            SelCmd("smooth", "Smooth", 1, 200, 10, delegate(DocState s, double n, Cancel c) { return Selection.Smooth(s, n, c); });
            SelCmd("border", "Border", 1, 300, 10, delegate(DocState s, double n, Cancel c) { return Selection.Border(s, n, c); });

            C("filter.again", "Fil&ter/Last filter again", Ctrl | Alt | Keys.F, delegate { return Pixels && lastFilter != null; }, delegate { FilterDef f = Filters.Find(lastFilter); Values v = lastFilterValues.Clone(); Run(f.Name, delegate(Cancel c) { return Ops.Filter(Doc, f, v, c); }); });
            Line("Fil&ter");
            foreach (FilterDef d in Filters.All) { FilterDef f = d; C("filter." + f.Id, "Fil&ter/" + f.Category + "/" + f.Name + (f.Params.Length > 0 ? "…" : ""), Keys.None, pixels, delegate { StartFilter(f); }); }

            C("view.in", "&View/Zoom in", Ctrl | Keys.Oemplus, has, delegate { canvas.ZoomTo(canvas.Zoom * 1.5, canvas.Middle); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl++"; });
            C("view.out", "&View/Zoom out", Ctrl | Keys.OemMinus, has, delegate { canvas.ZoomTo(canvas.Zoom / 1.5, canvas.Middle); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+-"; });
            C("view.fit", "&View/Fit in window", Ctrl | Keys.D0, has, delegate { canvas.Fit(); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+0"; });
            C("view.full", "&View/Actual size", Ctrl | Keys.D1, has, delegate { canvas.ZoomTo(1, canvas.Middle); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+1"; });
            Line("&View");
            C("view.grid", "&View/Grid", Ctrl | Keys.Oem7, has, delegate { canvas.ShowGrid = !canvas.ShowGrid; canvas.Invalidate(); }); Last(delegate(Cmd q) { q.KeyText = "Ctrl+'"; q.On = delegate { return canvas.ShowGrid; }; });
            C("view.ants", "&View/Hide selection outline", Ctrl | Keys.H, has, delegate { HideAnts = !HideAnts; canvas.Invalidate(); }); Last(delegate(Cmd q) { q.On = delegate { return HideAnts; }; });
            C("view.panels", "&View/Hide panels", Keys.Tab, null, delegate { hidePanels = !hidePanels; PerformLayout(); }); Last(delegate(Cmd q) { q.On = delegate { return hidePanels; }; });
            C("view.screen", "&View/Full screen", Keys.F11, null, ToggleFullScreen); Last(delegate(Cmd q) { q.On = delegate { return fullScreen; }; });

            C("help.keys", "&Help/Shortcuts and tips", Keys.F1, null, delegate { Dialogs.Show(this, "Shortcuts and tips", HelpText); }); Dlg();

            foreach (Cmd c in Commands) if (c.Keys != Keys.None) byKey[c.Keys] = c;
            byKey[Ctrl | Keys.Y] = byKey[Ctrl | Shift | Keys.Z]; byKey[Ctrl | Keys.Add] = byKey[Ctrl | Keys.Oemplus]; byKey[Ctrl | Keys.Subtract] = byKey[Ctrl | Keys.OemMinus]; byKey[Keys.Back] = byKey[Keys.Delete]; byKey[Ctrl | Keys.NumPad0] = byKey[Ctrl | Keys.D0];
        }

        void FxCmd(string id, string name, int kind, params Param[] ps)
        { C("fx." + id, "&Layer/Effects/" + name + "…", Keys.None, delegate { return Solid; }, delegate { Settings2(name, ps, true, delegate(DocState s, Values v, Cancel c) { return Ops.Effect(OffMask(s), kind, v, c); }); }); }

        void SelCmd(string id, string name, double min, double max, double def, Func<DocState, double, Cancel, MaskMap> fn)
        { C("sel." + id, "&Select/Change/" + name + "…", Keys.None, delegate { return Sel; }, delegate { Settings2(name + " selection", new Param[] { Param.Size("n", "Pixels", min, max, def) }, true, delegate(DocState s, Values v, Cancel c) { MaskMap m = fn(s, v["n"], c); return m == null || c.Stop ? null : s.WithSel(m); }); }); }

        internal const string HelpText =
            "TOOLS\n" +
            "V  Move        M  Rectangle / ellipse select      L  Lasso\n" +
            "W  Magic wand / selection brush      C  Crop and straighten\n" +
            "I  Eyedropper      J  Spot healing, healing, red eye\n" +
            "S  Clone stamp      B  Brush / pencil      Y  History brush\n" +
            "E  Eraser      G  Gradient / paint bucket      R  Blur, sharpen, smudge, liquify\n" +
            "O  Dodge, burn, sponge      T  Text      U  Shapes      H  Hand      Z  Zoom\n" +
            "Press a letter again for the next tool in its group.\n\n" +
            "PAINTING\n" +
            "[ and ]  smaller or larger      Shift+[ and ]  softer or harder\n" +
            "1 to 9, 0  opacity      Shift+click  straight line\n" +
            "X  swap colors      D  black and white      Alt+click  pick a color, or where to copy from\n\n" +
            "MOVING AROUND\n" +
            "Mouse wheel  zoom      Hold Space and drag  move the view      Ctrl+0  fit      Ctrl+1  actual size\n" +
            "Tab  hide the panels      F11  full screen\n\n" +
            "EDITING\n" +
            "Ctrl+Z / Ctrl+Shift+Z  undo / redo      Ctrl+T  free transform\n" +
            "While transforming: drag a corner to resize, outside to turn, Ctrl+corner to distort\n" +
            "Shift+Delete  remove what is selected and fill in the background\n" +
            "Double-click a layer's name to rename it, or an adjustment layer to change it\n" +
            "Ctrl+click a layer's picture to select what is on it\n" +
            "Drag a slider, or double-click it to type a number. Right-click resets it.\n\n" +
            "SAVING\n" +
            "Save as a Swift Photo project to keep layers, text and adjustments editable.\n" +
            "Photoshop (PSD) files keep layers and masks. JPEG and PNG save the finished picture.\n" +
            "File > JPEG quality sets how good and how big JPEG files are.";

        // ---- commands that need more than a line -----------------------------------------------------------------

        static DocState OffMask(DocState s) { if (!s.OnMask) return s; s = s.Clone(); s.OnMask = false; return s; }

        /// <summary>Opens the side panel for an operation that has settings. They are remembered until the program closes.</summary>
        void Settings2(string name, Param[] ps, bool remember, Func<DocState, Values, Cancel, DocState> fn)
        {
            DocState s = Doc; Values v;
            Begin(new Pending { Title = name, Name = name, Ps = ps, V = remember && remembered.TryGetValue(name, out v) ? v.Checked(ps) : new Values(ps), Make = delegate(Values q, Cancel c) { if (remember) lock (remembered) remembered[name] = q; return fn(s, q, c); } });
        }

        void StartFilter(FilterDef f)
        {
            DocState s = Doc;
            if (f.Params.Length == 0) { lastFilter = f.Id; lastFilterValues = new Values(); Run(f.Name, delegate(Cancel c) { return Ops.Filter(s, f, new Values(), c); }); return; }
            Values v; lock (remembered) if (!remembered.TryGetValue("filter." + f.Id, out v)) v = new Values(f.Params);
            Begin(new Pending { Title = f.Name, Name = f.Name, Ps = f.Params, V = v.Checked(f.Params), Make = delegate(Values q, Cancel c) { return Ops.Filter(s, f, q, c); }, Edited = null });
            pending.Use = delegate(Values q) { lastFilter = f.Id; lastFilterValues = q; lock (remembered) remembered["filter." + f.Id] = q; };
        }

        int[][] HistogramOf(DocState s)
        {
            Rectangle a = s.SelArea;
            return a.IsEmpty || s.Current == null || s.Current.Adjust != null ? Adjusts.Histogram(Compositor.Flatten(s, s.Area)) : Adjusts.Histogram(s.Current.ToRaster(a));
        }

        void Recolor(AdjustDef a)
        {
            DocState s = Doc;
            if (a.Params.Length == 0) { Run(a.Name, delegate(Cancel c) { return Ops.Recolor(s, a.Build(new Values()), c); }); return; }
            Begin(new Pending { Title = a.Name, Name = a.Name, Ps = a.Params, V = new Values(a.Params), Histogram = a.Id == "levels" || a.Id == "curves" ? HistogramOf(s) : null, Make = delegate(Values v, Cancel c) { return Ops.Recolor(s, a.Build(v.Checked(a.Params)), c); } });
        }

        void NewAdjustment(AdjustDef a)
        {
            DocState s = Doc;
            Layer l = new Layer { Name = a.Name, Adjust = new Adjust(a, new Values(a.Params)) };
            DocState t = s.InsertAbove(l);
            if (s.Sel != null) { t = Ops.MaskFromSelection(t, false); t = OffMask(t); }
            l = t.Current;
            if (a.Params.Length == 0) { Commit("New " + a.Name + " layer", t, null); return; }
            Begin(new Pending { Title = a.Name + " layer", Name = "New " + a.Name + " layer", Ps = a.Params, V = new Values(a.Params), Histogram = a.Id == "levels" || a.Id == "curves" ? Adjusts.Histogram(Compositor.Flatten(s, s.Area)) : null, Make = delegate(Values v, Cancel c) { Layer n = l.Clone(); n.Adjust = new Adjust(a, v); return t.WithCurrent(n); } });
        }

        public void EditAdjustment(int i)
        {
            DocState s = Doc; Layer l = s.Layers[i]; Adjust a = l.Adjust;
            if (a == null || a.Def.Params.Length == 0 || pending != null || Busy) return;
            Begin(new Pending { Title = l.Name, Name = "Change " + a.Def.Name, Ps = a.Def.Params, V = a.V.Clone(), Histogram = a.Def.Id == "levels" || a.Def.Id == "curves" ? Adjusts.Histogram(Compositor.Flatten(s, s.Area)) : null, Make = delegate(Values v, Cancel c) { Layer n = l.Clone(); n.Adjust = new Adjust(a.Def, v); return s.WithLayer(i, n); } });
        }

        void Auto(string name, int kind)
        {
            DocState s = Doc;
            Run(name, delegate(Cancel c) { Raster r = s.Current.Adjust != null ? Compositor.Flatten(s, s.SelArea, c) : s.Current.ToRaster(s.SelArea); return Ops.Recolor(s, kind == 3 ? Adjusts.Equalize(r) : Adjusts.Auto(r, kind), c); });
        }

        void FilmNeg(string name, int stock)
        {
            DocState s = Doc;
            Run(name, delegate(Cancel c) { Raster r = s.Current.Adjust != null ? Compositor.Flatten(s, s.SelArea, c) : s.Current.ToRaster(s.SelArea); return Ops.Recolor(s, Adjusts.FilmNegative(r, stock), c); });
        }

        void Duplicate()
        {
            if (Doc.Sel != null && Solid)
            {
                Layer f = Ops.CopyOut(Doc, false);
                if (f == null) { Say("Nothing on this layer is selected"); return; }
                f.Name = Ops.FreeName(Doc, "Layer");
                DocState s = Doc.InsertAbove(f).Clone(); s.Sel = null;
                Commit("Copy to new layer", s, null);
                return;
            }
            Layer l = Doc.Current.Copy(); l.Name = Ops.FreeName(Doc, l.Name + " copy");
            Commit("Duplicate layer", Doc.InsertAbove(l), null);
        }

        void NewPicture()
        {
            Param[] ps = { Param.Num("w", "Width", 1, Files.MaxSide, 1920, 0, " px"), Param.Num("h", "Height", 1, Files.MaxSide, 1080, 0, " px"), Param.Pick("size", "Size", 0, "Full HD 1920 × 1080", "4K 3840 × 2160", "Square 1080 × 1080", "Phone 1080 × 1920", "A4 print 2480 × 3508", "Letter print 2550 × 3300", "Own size"), Param.Pick("bg", "Background", 0, "White", "Transparent", "Back color") };
            Pending p = null;
            int[,] sizes = { { 1920, 1080 }, { 3840, 2160 }, { 1080, 1080 }, { 1080, 1920 }, { 2480, 3508 }, { 2550, 3300 } };
            p = new Pending { Title = "New picture", Name = "New", Ps = ps, V = new Values(ps), OkText = "Create", NoPreview = true };
            p.Edited = delegate(Param q) { int k = p.V.Int("size"); if (q.Key == "size" && k < 6) { p.V["w"] = sizes[k, 0]; p.V["h"] = sizes[k, 1]; } else if (q.Key == "w" || q.Key == "h") p.V["size"] = 6; };
            uint back = colors.Back;
            p.Use = delegate(Values v)
            {
                IfSaved(delegate
                {
                    Work("Making the picture", delegate(Cancel c)
                    {
                        Files.CheckSize(v.Int("w"), v.Int("h"));
                        DocState s = new DocState { W = v.Int("w"), H = v.Int("h") };
                        Layer l = new Layer { Name = "Background" };
                        if (v.Int("bg") != 1) l.Px = Vector.Paint(MaskMap.Rect(s.Area), v.Int("bg") == 0 ? 0xFFFFFFFF : back);
                        s.Layers = new Layer[] { l };
                        return s;
                    }, delegate(object s) { ResetDoc((DocState)s, null, "New"); });
                });
            };
            Begin(p);
        }

        void ImageSize()
        {
            DocState s = Doc;
            Param[] ps = { Param.Num("w", "Width", 1, Files.MaxSide, s.W, 0, " px"), Param.Num("h", "Height", 1, Files.MaxSide, s.H, 0, " px"), Param.Num("pct", "Percent", 1, 800, 100, 1, "%"), Param.Bool("keep", "Keep the shape", true), Param.Pick("how", "", 0, Geometry.Methods) };
            ps[0].Curved = ps[1].Curved = ps[2].Curved = true;
            Pending p = new Pending { Title = "Image size", Name = "Image size", Ps = ps, V = new Values(ps), NoPreview = true, OkText = "Resize" };
            p.Edited = delegate(Param q)
            {
                Values v = p.V;
                if (q.Key == "pct") { v["w"] = Math.Max(1, Math.Round(s.W * v["pct"] / 100)); v["h"] = Math.Max(1, Math.Round(s.H * v["pct"] / 100)); }
                else if (q.Key == "w" || (q.Key == "keep" && v.On("keep"))) { if (v.On("keep")) v["h"] = Math.Max(1, Math.Round(v["w"] * s.H / s.W)); v["pct"] = Math.Round(v["w"] * 100 / s.W, 1); }
                else if (q.Key == "h") { if (v.On("keep")) v["w"] = Math.Max(1, Math.Round(v["h"] * s.W / s.H)); v["pct"] = Math.Round(v["h"] * 100 / s.H, 1); }
            };
            p.Use = delegate(Values v) { Files.CheckSize(v.Int("w"), v.Int("h")); Run("Image size", delegate(Cancel c) { return Geometry.ResizeImage(s, v.Int("w"), v.Int("h"), v.Int("how"), c); }); };
            Begin(p);
        }

        void CanvasSize()
        {
            DocState s = Doc; uint back = colors.Back;
            Param[] ps = { Param.Num("w", "Width", 1, Files.MaxSide, s.W, 0, " px"), Param.Num("h", "Height", 1, Files.MaxSide, s.H, 0, " px"), Param.Pick("ax", "Picture goes", 1, "Left", "Center", "Right"), Param.Pick("ay", "Picture goes", 1, "Top", "Middle", "Bottom"), Param.Bool("fill", "Fill new space with the back color", false) };
            ps[0].Curved = ps[1].Curved = true;
            Pending p = new Pending { Title = "Canvas size", Name = "Canvas size", Ps = ps, V = new Values(ps), NoPreview = true };
            p.Use = delegate(Values v)
            {
                int w = v.Int("w"), h = v.Int("h"); Files.CheckSize(w, h);
                Run("Canvas size", delegate(Cancel c)
                {
                    int x = (w - s.W) * v.Int("ax") / 2, y = (h - s.H) * v.Int("ay") / 2;
                    DocState r = Geometry.Crop(s, new Rectangle(-x, -y, w, h), false);
                    if (v.On("fill") && (w > s.W || h > s.H)) { int on = r.Active; Layer l = new Layer { Name = "Canvas color", Px = Vector.Paint(MaskMap.Rect(r.Area), back) }; r = r.Insert(0, l); r.Active = on + 1; }
                    return r;
                });
            };
            Begin(p);
        }

        // ---- clipboard ------------------------------------------------------------------------------------------------

        bool CopyNow(bool all)
        {
            Layer l = Ops.CopyOut(Doc, all);
            if (l == null) { Say("There is nothing here to copy"); return false; }
            clipLayer = l;
            try
            {
                Raster r = l.ToRaster(l.Bounds);
                using (Bitmap plain = Files.ToBitmap(r, true)) using (Bitmap full = Files.ToBitmap(r, false)) using (System.IO.MemoryStream png = new System.IO.MemoryStream())
                {
                    full.Save(png, System.Drawing.Imaging.ImageFormat.Png);
                    DataObject d = new DataObject();
                    d.SetData(DataFormats.Bitmap, true, plain); d.SetData("PNG", false, png);
                    if (!Dialogs.Testing) Clipboard.SetDataObject(d, true);
                }
                clipStamp = GetClipboardSequenceNumber();
                Say("Copied");
            }
            catch (Exception e) { Log.Write("Copy: " + e.Message); clipStamp = GetClipboardSequenceNumber(); Say("Copied. Other programs may not be able to paste it."); }
            return true;
        }

        void Paste()
        {
            Layer l = null;
            try
            {
                if (clipLayer != null && clipStamp == GetClipboardSequenceNumber()) l = clipLayer.Copy();
                else if (!Dialogs.Testing)
                {
                    IDataObject d = Clipboard.GetDataObject();
                    if (d == null) { Say("There is no picture on the clipboard"); return; }
                    string[] f = d.GetData(DataFormats.FileDrop) as string[];
                    if (f != null && f.Length > 0) { if (Has) Place(f[0]); else Open(f[0]); return; }
                    System.IO.Stream png = d.GetData("PNG") as System.IO.Stream;
                    Image img = png != null ? Image.FromStream(png) : Clipboard.GetImage();
                    if (img != null) using (img) { Raster r = Files.FromBitmap(img); l = Layer.FromRaster("Pasted", new Rectangle(0, 0, r.W, r.H), r); if (Has) { l.X = (Doc.W - r.W) / 2; l.Y = (Doc.H - r.H) / 2; } }
                }
            }
            catch (FriendlyException e) { Say(e.Message); return; }
            catch (Exception e) { Log.Write("Paste: " + e.Message); Say("The clipboard couldn't be read. Try copying again."); return; }
            if (l == null) { Say("There is no picture on the clipboard"); return; }
            if (!Has)
            {
                Rectangle b = l.Bounds; l.X -= b.X; l.Y -= b.Y; l.Name = "Background";
                ResetDoc(new DocState { W = b.Width, H = b.Height, Layers = new Layer[] { l } }, null, "Paste");
                return;
            }
            if (!l.Bounds.IntersectsWith(Doc.Area)) { Rectangle b = l.Bounds; l.X += (Doc.W - b.Width) / 2 - b.X; l.Y += (Doc.H - b.Height) / 2 - b.Y; }
            l.Name = Ops.FreeName(Doc, "Layer");
            DocState s = Doc.InsertAbove(l).Clone(); s.Sel = null;
            Commit("Paste", s, null);
        }

        void PlaceFile() { string f = Dialogs.Open(this); if (f != null) Place(f); }

        void Place(string path)
        {
            DocState s = Doc;
            Work("Opening the picture", delegate(Cancel c)
            {
                string note;
                Raster r;
                if (Files.IsProject(path) || Files.IsPsd(path)) { DocState o = Files.Open(path, out note); r = Compositor.Flatten(o, o.Area, c); } else r = Files.OpenPhoto(path, out note);
                double k = Math.Min(1, Math.Min(s.W / (double)r.W, s.H / (double)r.H));
                if (k < 1) r = Geometry.Resize(r, Math.Max(1, (int)(r.W * k)), Math.Max(1, (int)(r.H * k)), 0, c);
                if (r == null || c.Stop) return null;
                string name = System.IO.Path.GetFileNameWithoutExtension(path);
                DocState n = s.InsertAbove(Layer.FromRaster(name.Length > 60 ? name.Substring(0, 60) : name, new Rectangle((s.W - r.W) / 2, (s.H - r.H) / 2, r.W, r.H), r)).Clone(); n.Sel = null;
                return n;
            }, delegate(object n) { if (n == null) return; Commit("Place picture", (DocState)n, null); PickTool(Tool.Move); StartTransform(); });
        }

        void SelectSubject()
        {
            DocState s = Doc;
            Run("Select subject", delegate(Cancel c)
            {
                byte[] rough;
                if (s.Sel != null) rough = s.Sel.Read(s.Area);
                else using (GraphicsPath p = new GraphicsPath()) { p.AddEllipse(s.W * 0.08f, s.H * 0.06f, s.W * 0.84f, s.H * 0.9f); rough = Vector.ToMask(p, s.Area, true).Read(s.Area); }
                byte[] m = Selection.Subject(Compositor.Flatten(s, s.Area, c), rough, c);
                return m == null || c.Stop ? null : s.WithSel(MaskMap.From(s.Area, m));
            });
            Say(s.Sel == null ? "Tip: draw roughly around the subject first for a better result" : "Found the subject inside your selection");
        }
    }
}
