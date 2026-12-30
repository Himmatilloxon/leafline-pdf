using System;
using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.App.Dialogs;
using Leafline.Core;

namespace Leafline.App.Tools
{
    public sealed class EditModule : IFeatureModule
    {
        private const string M = "Tools/Edit"; private const PdfPermissions P = PdfPermissions.Modify;
        public IEnumerable<AppCommand> GetCommands()
        {
            yield return CommentModule.Tool("edit.addtext", "Add &Text", M, 100, "addtext", h => new AddTextTool(), P, "edit");
            yield return CommentModule.Tool("edit.addimage", "Add &Image…", M, 101, "addimage", h => { var f = Kit.AskOpen(h, "Add image", Kit.ImageFilter); return f == null ? null : new AddImageTool(ImageUtil.Load(f[0])); }, P, "edit");
            yield return CommentModule.Tool("edit.object", "&Edit Text and Objects", M, 200, "edit", h => new EditObjectTool(), P, "edit");
            yield return Kit.Cmd("edit.header", "&Header and Footer…", M, 400, "headerfooter", h => PageMarkDialogs.HeaderFooter(h, false), P, toolbar: "edit");
            yield return Kit.Cmd("edit.bates", "&Bates Numbering…", M, 401, "bates", h => PageMarkDialogs.HeaderFooter(h, true), P);
            yield return Kit.Cmd("edit.watermark", "&Watermark…", M, 402, "watermark", PageMarkDialogs.Watermark, P, toolbar: "edit");
            yield return Kit.Cmd("edit.background", "Back&ground Colour…", M, 403, "background", PageMarkDialogs.Background, P);
            yield return CommentModule.Tool("edit.crop", "&Crop Pages", M, 500, "crop", h => new CropTool(), P, "edit");
            yield return Kit.Cmd("edit.cropmargins", "Crop by &Margins…", M, 501, "crop", h => PageMarkDialogs.Crop(h, h.View.CurrentPage, null), P);
        }
    }

    internal sealed class AddTextTool : ToolBase
    {
        public AddTextTool() { Hint = "Click or drag where the new text should go, then type. Ctrl+Enter or a click outside finishes."; }
        public override string Name => "Add text to page"; public override Cursor Cursor => Cursors.IBeam;
        protected override void Released()
        {
            var style = ToolStyle.Load(Host.Settings, "style.addtext"); int page = Page; var size = Doc.GetPageSize(page); bool drag = Geo.Dist(Start, Now) >= Tol(6);
            var box = drag ? Geo.Rect(Start, Now) : Geo.Clamp(new RectangleF(Start.X, Start.Y - style.FontSize * 0.7f, 20, style.FontSize * 1.4f), size); if (drag) box.Width = Math.Max(20, box.Width);
            InPlaceEditor.Open(View, page, box, "", style, !drag, true, (text, r, s) => { if (text.Trim().Length == 0) return; Kit.Try(Host, () => { s.Save(Host.Settings, "style.addtext"); r.Width += drag ? 0 : s.FontSize; Doc.Content.AddText(page, r, text, s.FontName, s.FontSize, s.TextColor); }); }, Finished);
        }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { if (Dragging && page == Page) Ghost.Dashed(g, toClient(Geo.Rect(Start, Now))); }
    }

    internal sealed class AddImageTool : ToolBase
    {
        private readonly Bitmap _image; public AddImageTool(Bitmap b) { _image = b; Hint = "Drag to set the size, or click to place the image. Its proportions are kept."; }
        public override string Name => "Add image";
        private RectangleF Box()
        {
            var page = Doc.GetPageSize(Page); float ratio = _image.Width / (float)_image.Height;
            if (Geo.Dist(Start, Now) < Tol(6)) { float w = Math.Min(page.Width * 0.5f, _image.Width * 0.75f), h = w / ratio; if (h > page.Height * 0.5f) { h = page.Height * 0.5f; w = h * ratio; } return Geo.Clamp(new RectangleF(Start.X - w / 2, Start.Y - h / 2, w, h), page); }
            return Geo.Proportional(Start, Now, ratio, page);
        }
        protected override void Released() { Doc.Content.AddImage(Page, Box(), _image); Finished(); }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { if (Dragging && page == Page) { var r = toClient(Box()); g.DrawImage(_image, r); Ghost.Dashed(g, r); } }
    }

    /// <summary>Select an existing text run or image; move, resize, delete, or double-click to change the text.</summary>
    internal sealed class EditObjectTool : ToolBase
    {
        private PageObjectInfo _obj; private int _handle = -1; private RectangleF _new; private bool _moved; private Point _down;
        public EditObjectTool() { Hint = "Click a piece of text or an image. Drag to move, Delete to remove, double-click text to change it. In a scan, click a line to edit its words."; }
        public override string Name => "Edit text and objects"; public override Cursor Cursor => _obj != null ? Cursors.SizeAll : Cursors.Default;
        private static PointF[] Corners(RectangleF b) => new[] { new PointF(b.Left, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, b.Bottom), new PointF(b.Left, b.Bottom) };
        public override bool MouseDown(PageHit hit, MouseEventArgs e)
        {
            if (InPlaceEditor.IsOpen && e.Button == MouseButtons.Left && hit.IsValid && _scan.ContainsKey(hit.Page)) // from line to line with one click
            {
                InPlaceEditor.CommitActive(); if (_scan.TryGetValue(hit.Page, out var next) && next.Any(l => RectangleF.Inflate(l.Box, 2, 2).Contains(hit.Point))) ClickScan(hit.Page, hit.Point); return true;
            }
            if (!base.MouseDown(hit, e)) return false; if (!Dragging) return true; _handle = -1; _moved = false; _down = e.Location;
            if (_obj != null && _obj.Page == Page) { var c = Corners(_obj.Bounds); float t = Tol(7); for (int i = 0; i < 4; i++) if (Math.Abs(c[i].X - Start.X) < t && Math.Abs(c[i].Y - Start.Y) < t) _handle = i; }
            if (_handle < 0) { int old = _obj?.Page ?? -1; _obj = Doc.Content.HitTestObject(Page, Start, Tol(3)); if (old >= 0) View.InvalidatePage(old); }
            if (_obj == null) Dragging = false; else { _new = _obj.Bounds; Host.SetStatus(_obj.IsImage ? "Image selected" : "Text: " + CommentsPane.OneLine(_obj.Text, 80) + (string.IsNullOrEmpty(_obj.FontName) ? "" : "   (" + _obj.FontName + ", " + _obj.FontSize.ToString("0.#") + " pt)")); }
            Repaint(); return true;
        }
        public override bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (!Dragging) return false; int slip = _obj.IsImage && _handle < 0 ? View.Canvas.LogicalToDeviceUnits(10) : 4; if (!_moved && Math.Abs(e.X - _down.X) < slip && Math.Abs(e.Y - _down.Y) < slip) return true; /* a click on a line of a scan must not move the page */ base.MouseMove(hit, e); _moved = true; var b = _obj.Bounds;
            if (_handle < 0) { _new = b; _new.Offset(Now.X - Start.X, Now.Y - Start.Y); }
            else
            {
                var fix = Corners(b)[(_handle + 2) % 4]; _new = Geo.Rect(fix, Now); float s = Math.Max(0.02f, Math.Max(_new.Width / Math.Max(1, b.Width), _new.Height / Math.Max(1, b.Height)));
                if (!Shift || !_obj.IsImage) _new = new RectangleF(_handle == 0 || _handle == 3 ? fix.X - b.Width * s : fix.X, _handle < 2 ? fix.Y - b.Height * s : fix.Y, b.Width * s, b.Height * s);
            }
            Repaint(); return true;
        }
        protected override void Released() { if (_obj == null) return; if (!_moved) { if (_obj.IsImage && _handle < 0) ClickScan(Page, Start); return; } _moved = false; Move(_new); }

        // ---------- words in pictures ----------
        private readonly Dictionary<int, List<ScanLine>> _scan = new Dictionary<int, List<ScanLine>>(); private CancellationTokenSource _reading; private int _readingPage = -1; private PointF _wanted; private bool _own;
        /// <summary>A click on a picture: reads the words of the page once, then opens the line under the click.</summary>
        private async void ClickScan(int page, PointF at)
        {
            if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext)) SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext()); // the work below must come back to this thread
            _wanted = at; if (_reading != null && _readingPage == page) return; StopReading(); var doc = Doc; var view = View; var cts = _reading = new CancellationTokenSource(); _readingPage = page;
            try
            {
                if (!_scan.TryGetValue(page, out var lines))
                {
                    var langs = Ocr.Languages().Select(x => x.Key).ToList(); var last = Host.Settings.Get("ocr.lang"); if (langs.Remove(last)) langs.Insert(0, last);
                    if (langs.Count == 0) { Host.SetStatus("Image selected. Windows has no text recognition language installed, so words in pictures cannot be edited."); return; }
                    Host.SetStatus("Reading the words in this picture…"); lines = await Task.Run(() => ScanText.Read(doc, page, langs, cts.Token).Where(l => ScanText.InPicture(doc, page, l.Box)).ToList(), cts.Token);
                    if (cts.IsCancellationRequested) return; _scan[page] = lines; view.InvalidatePage(page);
                    Host.SetStatus(lines.Count == 0 ? "Image selected. No readable words were found in it." : "Click an outlined line to edit its words.");
                }
                var line = lines.FirstOrDefault(l => RectangleF.Inflate(l.Box, 2, 2).Contains(_wanted)); if (line == null) return;
                var look = await Task.Run(() => ScanText.Look(doc, page, line, cts.Token), cts.Token); if (cts.IsCancellationRequested || Dragging || InPlaceEditor.IsOpen || !view.Canvas.ClientRectangle.IntersectsWith(Rectangle.Round(view.PageToClient(page, line.Box)))) return;
                if (look == null) { Host.SetStatus("The writing on this line is too faint to edit."); return; }
                if (line.Unsure) Host.SetStatus("Compare the numbers on this line with the picture before you finish: they are hard to read."); if (line.Partial) Host.SetStatus("Some letters of this line could not be read. Compare it with the picture before you finish.");
                EditScan(page, line, look);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!cts.IsCancellationRequested) Host.ShowError(ex.Message); }
            finally { if (_reading == cts) { _reading = null; _readingPage = -1; } cts.Dispose(); }
        }
        private void EditScan(int page, ScanLine line, TextLook look)
        {
            _obj = null; Repaint(); var style = new ToolStyle { FontName = look.Family, FontSize = look.Size, TextColor = look.Ink, Fill = look.Paper }; var view = View; var host = Host;
            InPlaceEditor.Open(view, page, line.Box, line.Text, style, true, true, (text, r, s) =>
            {
                text = text.Replace("\n", " "); if (text == line.Text && s.FontName == look.Family && Math.Abs(s.FontSize - look.Size) < .06f && s.TextColor.ToArgb() == look.Ink.ToArgb()) return;
                _own = true; try { Kit.Try(host, () => { var doc = view.Document; var made = new[] { ScanText.Make(line, look, text, s) }; bool fits = !_scan.TryGetValue(page, out var all) || ScanText.Fit(made[0], line, all); void Work() => doc.Content.ReplaceScannedText(page, made); if (host is MainForm shell) shell.RunToEnd("Changing the picture", Work); else Work(); if (_scan.TryGetValue(page, out var l)) l.Remove(line); if (!fits) host.SetStatus("The new text is longer than the space before the next text on this line."); }); } finally { _own = false; }
                view.InvalidatePage(page);
            });
        }
        private void StopReading() { var c = _reading; _reading = null; _readingPage = -1; if (c != null) try { c.Cancel(); } catch (ObjectDisposedException) { } }
        private void Move(RectangleF to)
        {
            var o = _obj; _obj = null; Doc.Content.MoveObject(o, to); _obj = Doc.Content.HitTestObject(o.Page, new PointF(to.X + to.Width / 2, to.Y + to.Height / 2), Tol(3)); if (_obj != null && _obj.IsImage != o.IsImage) _obj = null; Repaint();
        }
        public override bool DoubleClick(PageHit hit, MouseEventArgs e)
        {
            Dragging = false; if (_obj == null || _obj.IsImage) return true; var o = _obj; var style = new ToolStyle { FontName = InPlaceEditor.FamilyFor(o.FontName), FontSize = o.FontSize > 0 ? o.FontSize : o.Bounds.Height * 0.8f, TextColor = o.Color, Fill = Color.White };
            InPlaceEditor.Open(View, o.Page, o.Bounds, o.Text, style, true, false, (text, r, s) => { text = text.Replace("\n", " "); if (text == o.Text) return; _obj = null; Kit.Try(Host, () => { if (text.Trim().Length == 0) Doc.Content.DeleteObject(o); else Doc.Content.SetObjectText(o, text); }); Repaint(); }); return true;
        }
        public override bool KeyDown(KeyEventArgs e)
        {
            if (_obj != null && !Dragging && _reading != null && e.KeyCode != Keys.Escape) return false; // the user is waiting for the words, not moving the picture
            if (_obj != null && !Dragging)
            {
                float d = e.Shift ? 10 : 1, x = e.KeyCode == Keys.Left ? -d : e.KeyCode == Keys.Right ? d : 0, y = e.KeyCode == Keys.Up ? -d : e.KeyCode == Keys.Down ? d : 0;
                if (e.KeyCode == Keys.Delete || e.KeyCode == Keys.Back) { var o = _obj; _obj = null; Kit.Try(Host, () => Doc.Content.DeleteObject(o)); Repaint(); return true; }
                if (e.KeyCode == Keys.Enter) { DoubleClick(default, null); return true; } if (e.KeyCode == Keys.Escape) { _obj = null; Repaint(); return true; }
                if ((x != 0 || y != 0) && !e.Control && !e.Alt) { var r = _obj.Bounds; r.Offset(x, y); Kit.Try(Host, () => Move(r)); return true; }
            }
            return base.KeyDown(e);
        }
        public override void Activate(IAppHost host, IDocumentView view) { base.Activate(host, view); Doc.Changed += DocChanged; }
        public override void Deactivate() { Doc.Changed -= DocChanged; _obj = null; StopReading(); foreach (var p in _scan.Keys.ToList()) View.InvalidatePage(p); base.Deactivate(); _scan.Clear(); }
        private void DocChanged(object s, DocumentChangedEventArgs e) { if (e.Kind == ChangeKind.Page || e.Kind == ChangeKind.Structure || e.Kind == ChangeKind.Reloaded) { _obj = null; if (!_own) { StopReading(); foreach (var p in _scan.Keys.ToList()) View.InvalidatePage(p); _scan.Clear(); } } } // object numbers are no longer valid
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            if (_scan.TryGetValue(page, out var lines) && !(Dragging && _moved)) using (var pen = new Pen(Color.FromArgb(150, 0, 110, 200)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot }) foreach (var l in lines) { var q = toClient(l.Box); g.DrawRectangle(pen, q.X - 2, q.Y - 2, q.Width + 4, q.Height + 4); }
            if (_obj == null || page != _obj.Page) return; var b = Dragging && _moved ? _new : _obj.Bounds; var r = toClient(b); Ghost.Dashed(g, r); foreach (var c in Corners(b)) Ghost.Handle(g, Ghost.Pt(toClient, c));
        }
    }

    /// <summary>Drag the area to keep, adjust it, then press Enter or double-click.</summary>
    internal sealed class CropTool : ToolBase
    {
        private RectangleF _box; private int _handle = -1; private RectangleF _from;
        public CropTool() { Hint = "Drag over the area to keep. Adjust it, then press Enter or double-click inside to crop."; }
        public override string Name => "Crop";
        private static PointF[] Hs(RectangleF b) => new[] { new PointF(b.Left, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, b.Bottom), new PointF(b.Left, b.Bottom) };
        public override bool MouseDown(PageHit hit, MouseEventArgs e)
        {
            int old = Page; if (!base.MouseDown(hit, e)) return false; _handle = -1; _from = _box; bool same = old == Page && !_box.IsEmpty;
            if (same) { var h = Hs(_box); float t = Tol(8); for (int i = 0; i < 4; i++) if (Math.Abs(h[i].X - Start.X) < t && Math.Abs(h[i].Y - Start.Y) < t) _handle = i; if (_handle < 0 && _box.Contains(Start)) _handle = 9; }
            else if (old >= 0) { _box = RectangleF.Empty; View.InvalidatePage(old); }
            return true;
        }
        public override bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (!base.MouseMove(hit, e)) return false;
            if (_handle == 9) { var r = _from; r.Offset(Now.X - Start.X, Now.Y - Start.Y); _box = Geo.Clamp(r, Doc.GetPageSize(Page)); } else if (_handle >= 0) _box = Geo.Rect(Hs(_from)[(_handle + 2) % 4], Now); else if (Geo.Dist(Start, Now) > Tol(4)) _box = Geo.Rect(Start, Now);
            Repaint(); return true;
        }
        public override bool DoubleClick(PageHit hit, MouseEventArgs e) { Dragging = false; Apply(); return true; }
        private void Apply() { if (_box.Width < 10 || _box.Height < 10) return; Kit.Try(Host, () => { if (PageMarkDialogs.Crop(Host, Page, _box)) { _box = RectangleF.Empty; View.Tool = null; } }); }
        public override bool KeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { Apply(); return true; } if (e.KeyCode == Keys.Escape && !_box.IsEmpty) { _box = RectangleF.Empty; Repaint(); return true; } return base.KeyDown(e); }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            if (page != Page || _box.IsEmpty) return; var all = toClient(new RectangleF(PointF.Empty, Doc.GetPageSize(page))); var r = toClient(_box);
            using (var reg = new Region(all)) using (var b = new SolidBrush(Color.FromArgb(120, 40, 40, 40))) { reg.Exclude(r); g.FillRegion(b, reg); } Ghost.Dashed(g, r); foreach (var h in Hs(_box)) Ghost.Handle(g, Ghost.Pt(toClient, h));
        }
    }

    internal static class PageMarkDialogs
    {
        public static void Watermark(IAppHost h)
        {
            var doc = h.Document; using (var d = new FormDialog(h, "Watermark", "Add watermark"))
            {
                var kind = d.Choice("Use", new[] { "Text", "Picture" }); var text = d.Field("Text", "DRAFT"); var file = d.Custom("Picture", new PathBox(Kit.ImageFilter, "", PathKind.Open)); var size = d.Number("Font size", 72, 4, 600); var color = d.Colour("Colour", Color.Gray);
                var scale = d.Number("Picture size (%)", 100, 1, 1000, 0, 10); var opacity = d.Number("Opacity (%)", 30, 1, 100, 0, 5); var rot = d.Number("Rotation (°)", 45, -180, 180, 0, 15);
                var ha = d.Choice("Horizontal position", new[] { "Left", "Centre", "Right" }, 1); var va = d.Choice("Vertical position", new[] { "Top", "Middle", "Bottom" }, 1); var behind = d.Tick("Place behind the page content", false); var pages = d.Pages(doc, h.View);
                d.Check(() => kind.SelectedIndex == 0 ? (text.Text.Trim().Length == 0 ? "Type the watermark text." : null) : File.Exists(file.Path) ? null : "Choose a picture file."); Bitmap pic = null; string picPath = null;
                PagePreview prev = null; void Draw(Graphics g, SizeF s)
                {
                    SizeF m; bool isText = kind.SelectedIndex == 0; using (var f = new Font("Arial", (float)size.Value, GraphicsUnit.Pixel))
                    {
                        if (!isText && pic == null) return; float k = (float)scale.Value / 100; m = isText ? g.MeasureString(text.Text, f, 100000, StringFormat.GenericTypographic) : new SizeF(pic.Width * 0.75f * k, pic.Height * 0.75f * k); double a = (double)rot.Value * Math.PI / 180;
                        float bw = (float)(Math.Abs(m.Width * Math.Cos(a)) + Math.Abs(m.Height * Math.Sin(a))), bh = (float)(Math.Abs(m.Width * Math.Sin(a)) + Math.Abs(m.Height * Math.Cos(a))); const float mar = 36;
                        float cx = ha.SelectedIndex == 0 ? mar + bw / 2 : ha.SelectedIndex == 1 ? s.Width / 2 : s.Width - mar - bw / 2, cy = va.SelectedIndex == 0 ? mar + bh / 2 : va.SelectedIndex == 1 ? s.Height / 2 : s.Height - mar - bh / 2; var st = g.Save(); g.TranslateTransform(cx, cy); g.RotateTransform(-(float)rot.Value);
                        if (isText) using (var b = new SolidBrush(Color.FromArgb((int)(opacity.Value * 255 / 100), color.Color))) g.DrawString(text.Text, f, b, -m.Width / 2, -m.Height / 2, StringFormat.GenericTypographic);
                        else using (var ia = new System.Drawing.Imaging.ImageAttributes()) { ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = (float)opacity.Value / 100 }); g.DrawImage(pic, new[] { new PointF(-m.Width / 2, -m.Height / 2), new PointF(m.Width / 2, -m.Height / 2), new PointF(-m.Width / 2, m.Height / 2) }, new RectangleF(0, 0, pic.Width, pic.Height), GraphicsUnit.Pixel, ia); }
                        g.Restore(st);
                    }
                }
                prev = d.Side(new PagePreview(doc, h.View.CurrentPage, Draw)); d.Edited += () =>
                {
                    bool t = kind.SelectedIndex == 0; text.Enabled = size.Enabled = color.Enabled = t; file.Enabled = scale.Enabled = !t; if (!t && file.Path != picPath && File.Exists(file.Path)) { picPath = file.Path; try { pic = ImageUtil.Load(file.Path, 1500); } catch (PdfException) { pic = null; } } prev.Invalidate();
                };
                if (!d.Run()) return; var p = pages.GetSet(); var o = new WatermarkOptions { FontSize = (float)size.Value, Color = color.Color, Opacity = (float)opacity.Value / 100, Rotation = (float)rot.Value, Scale = (float)scale.Value / 100, HAlign = (HAlign)ha.SelectedIndex, VAlign = (VAlign)va.SelectedIndex, Behind = behind.Checked };
                if (kind.SelectedIndex == 0) o.Text = text.Text; else o.ImagePath = file.Path; h.RunWithProgress("Adding watermark", (pr, ct) => doc.Content.AddWatermark(p, o));
            }
        }

        /// <summary>{page} is the place of the page in the document, or its place among the chosen pages; both counted from <paramref name="first"/>.</summary>
        internal static void AddNumbered(IPdfDocument doc, string label, int[] pages, HeaderFooterOptions op, bool byPlace, int first, IProgress<double> pr = null)
        {
            op.PageNumbers = pages.Select((p, i) => first + (byPlace ? p : i)).ToArray(); op.PageTotal = first - 1 + (byPlace ? doc.PageCount : pages.Length);
            using (doc.BeginEdit(label)) doc.Content.AddHeaderFooter(pages, op);
            pr?.Report(1);
        }
        public static void HeaderFooter(IAppHost h, bool bates)
        {
            var doc = h.Document; var s = h.Settings; string title = doc.GetMetadata()?.Title ?? ""; string Get(string k, string f) => bates ? f : s.Get("hf." + k, f); using (var d = new FormDialog(h, bates ? "Bates numbering" : "Header and footer", "Add"))
            {
                TextBox prefix = null, suffix = null; NumericUpDown digits = null, bstart = null; if (bates) { prefix = d.Field("Prefix", ""); suffix = d.Field("Suffix", ""); digits = d.Number("Digits", 6, 1, 15); bstart = d.Number("First number", 1, 0, 999999999); }
                var names = new[] { "Header left", "Header centre", "Header right", "Footer left", "Footer centre", "Footer right" }; var keys = new[] { "hl", "hc", "hr", "fl", "fc", "fr" }; var t = new TextBox[6]; TextBox lastBox = null;
                for (int i = 0; i < 6; i++) { t[i] = d.Field(names[i], bates ? (i == 5 ? "{bates}" : "") : Get(keys[i], i == 4 ? "{page} / {pages}" : "")); var box = t[i]; box.Enter += (o, e) => lastBox = box; }
                var tokens = new FlowLayoutPanel { AutoSize = true }; foreach (var tk in new[] { "{page}", "{pages}", "{date}", "{title}", "{file}" }.Concat(bates ? new[] { "{bates}" } : new string[0])) { var b = new Button { Text = tk, AutoSize = true, Margin = new Padding(0, 0, 4, 0), Name = "Token" + tk.Trim('{', '}'), AccessibleName = "Insert " + tk, AutoSizeMode = AutoSizeMode.GrowAndShrink }; b.Click += (o, e) => { var x = lastBox ?? t[4]; x.SelectedText = tk; x.Focus(); }; tokens.Controls.Add(b); }
                d.Custom("Insert", tokens); var size = d.Number("Font size", 10, 4, 72, 1); var color = d.Colour("Colour", Color.Black); var margin = d.Number("Distance from edge (pt)", 28, 5, 200); var pages = d.Pages(doc, h.View); var count = d.Choice("Number pages", new[] { "By their place in the document", "Only the chosen pages, one after the other" }); var start = d.Number("First page number", 1, 0, 99999);
                d.Check(() => t.All(x => x.Text.Trim().Length == 0) ? "Type at least one header or footer text." : bates && !t.Any(x => x.Text.Contains("{bates}")) ? "Put {bates} into one of the fields." : null);
                // number of a page, and the last number, for the chosen way of counting
                int[] Chosen() { try { return pages.GetSet(); } catch (FormatException) { return new int[0]; } }
                int Number(int page, int[] all) => (int)start.Value + (count.SelectedIndex == 0 ? page : Math.Max(0, Array.IndexOf(all, page))); int Last(int[] all) => (int)start.Value - 1 + (count.SelectedIndex == 0 ? doc.PageCount : all.Length);
                string Sub(string x) => x.Replace("{page}", Number(h.View.CurrentPage, Chosen()).ToString()).Replace("{pages}", Last(Chosen()).ToString()).Replace("{date}", DateTime.Now.ToString("d")).Replace("{title}", title).Replace("{file}", Kit.BaseName(doc)).Replace("{bates}", bates ? prefix.Text + ((long)bstart.Value).ToString("D" + (int)digits.Value) + suffix.Text : "");
                var prev = d.Side(new PagePreview(doc, h.View.CurrentPage, (g, sz) =>
                {
                    using (var f = new Font("Arial", (float)size.Value, GraphicsUnit.Pixel)) using (var b = new SolidBrush(color.Color)) for (int i = 0; i < 6; i++) { if (t[i].Text.Length == 0) continue; var x = Sub(t[i].Text); var m = g.MeasureString(x, f); float mr = (float)margin.Value; g.DrawString(x, f, b, i % 3 == 0 ? mr : i % 3 == 1 ? (sz.Width - m.Width) / 2 : sz.Width - mr - m.Width, i < 3 ? mr : sz.Height - mr - m.Height); }
                })); d.Edited += () => prev.Invalidate(); if (!d.Run()) return;
                if (!bates) for (int i = 0; i < 6; i++) s.Set("hf." + keys[i], t[i].Text); var p = pages.GetSet();                 var op = new HeaderFooterOptions { HeaderLeft = t[0].Text, HeaderCenter = t[1].Text, HeaderRight = t[2].Text, FooterLeft = t[3].Text, FooterCenter = t[4].Text, FooterRight = t[5].Text, FontSize = (float)size.Value, Color = color.Color, Margin = (float)margin.Value };
                if (bates) { op.BatesPrefix = prefix.Text; op.BatesSuffix = suffix.Text; op.BatesDigits = (int)digits.Value; op.BatesStart = (int)bstart.Value; } bool byPlace = count.SelectedIndex == 0; int first = (int)start.Value;
                h.RunWithProgress(bates ? "Adding numbers" : "Adding header and footer", (pr, ct) => AddNumbered(doc, bates ? "Add Bates numbers" : "Add header and footer", p, op, byPlace, first, pr));
            }
        }

        public static void Background(IAppHost h)
        {
            var doc = h.Document; using (var d = new FormDialog(h, "Background colour", "Apply"))
            {
                var c = d.Colour("Colour", Color.FromArgb(255, 250, 230)); var pages = d.Pages(doc, h.View); d.Note("The colour goes behind the page content. Pages that paint their own white background or are scans will hide it."); if (!d.Run()) return; var p = pages.GetSet(); h.RunWithProgress("Setting background", (pr, ct) => doc.Content.SetBackground(p, c.Color));
            }
        }

        public static bool Crop(IAppHost h, int page, RectangleF? box)
        {
            var doc = h.Document; var size = doc.GetPageSize(page); var r = box ?? new RectangleF(PointF.Empty, size); using (var d = new FormDialog(h, "Crop pages", "Crop"))
            {
                const double mm = 25.4 / 72; var l = d.Number("Cut from left (mm)", r.Left * mm, 0, 5000, 1); var t = d.Number("Cut from top (mm)", r.Top * mm, 0, 5000, 1); var ri = d.Number("Cut from right (mm)", (size.Width - r.Right) * mm, 0, 5000, 1); var b = d.Number("Cut from bottom (mm)", (size.Height - r.Bottom) * mm, 0, 5000, 1);
                var pages = d.Pages(doc, h.View, "Selected pages"); d.Note("Cropping hides the outside area. It does not remove it: the hidden content stays in the file. Use redaction to remove content for good.");
                RectangleF Box(SizeF s) => RectangleF.FromLTRB((float)((double)l.Value / mm), (float)((double)t.Value / mm), s.Width - (float)((double)ri.Value / mm), s.Height - (float)((double)b.Value / mm));
                d.Check(() => { foreach (var s in pages.GetSet().Select(doc.GetPageSize).Distinct()) { var x = Box(s); if (x.Width < 10 || x.Height < 10) return "Nothing would be left of at least one page. Use smaller margins."; } return null; });
                d.Extra("Fit to content", () => { var x = ContentBox(doc, page); l.Value = (decimal)(x.Left * mm); t.Value = (decimal)(x.Top * mm); ri.Value = (decimal)Math.Max(0, (size.Width - x.Right) * mm); b.Value = (decimal)Math.Max(0, (size.Height - x.Bottom) * mm); });
                var prev = d.Side(new PagePreview(doc, page, (g, s) => { using (var reg = new Region(new RectangleF(PointF.Empty, s))) using (var br = new SolidBrush(Color.FromArgb(130, 40, 40, 40))) { reg.Exclude(Box(s)); g.FillRegion(br, reg); } }, null, 240)); d.Edited += () => prev.Invalidate();
                if (!d.Run()) return false; var list = pages.GetSet(); using (doc.BeginEdit("Crop pages")) foreach (var grp in list.GroupBy(doc.GetPageSize)) doc.Pages.Crop(grp.ToArray(), Box(grp.Key)); return true;
            }
        }
        /// <summary>Printed area plus a small border, found by rendering the page.</summary>
        internal static unsafe RectangleF ContentBox(IPdfDocument doc, int page)
        {
            var s = doc.GetPageSize(page); float k = Math.Min(1.5f, 1500f / Math.Max(s.Width, s.Height)); int w = Math.Max(1, (int)(s.Width * k)), h = Math.Max(1, (int)(s.Height * k)), l = w, t = h, r = -1, m = -1;
            using (var b = doc.Render(page, k, new Rectangle(0, 0, w, h), 0, RenderFlags.Default, default))
            {
                var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                for (int y = 0; y < b.Height; y++) { byte* p = (byte*)d.Scan0 + y * d.Stride; for (int x = 0; x < b.Width; x++, p += 4) if (p[0] < 245 || p[1] < 245 || p[2] < 245) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); m = Math.Max(m, y); } } b.UnlockBits(d);
            }
            if (r < 0) throw new PdfException("This page is empty."); const float pad = 6; return RectangleF.FromLTRB(Math.Max(0, l / k - pad), Math.Max(0, t / k - pad), Math.Min(s.Width, (r + 1) / k + pad), Math.Min(s.Height, (m + 1) / k + pad));
        }
    }
}
