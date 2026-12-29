using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    partial class PdfViewerControl
    {
        IViewerTool tool; IDefaultTool defaultTool;
        enum Drag { None, Tool, Pan, Text, Link }
        Drag drag; IViewerTool dragTool; int dragPage = -1; Point dragStart, lastMouse; double panX, panY; PdfLink pressedLink;
        bool spaceDown; int clicks, lastClickTick; Point lastClickAt;
        readonly Timer edge = new Timer { Interval = 40 };
        internal Dictionary<int, List<SearchHit>> searchHits; internal SearchHit activeHit;
        ContextMenuStrip menu;

        public event EventHandler ToolChanged;
        public IViewerTool Tool
        {
            get => tool;
            set
            {
                if (tool == value) return;
                CloseEditor(true); EndDrag();
                try { tool?.Deactivate(); } catch (Exception e) { shell.ShowError(e.Message); }
                tool = value;
                try { tool?.Activate(shell, this); } catch (Exception e) { tool = null; shell.ShowError(e.Message); }
                canvas.Cursor = tool?.Cursor ?? Cursors.Default; canvas.Invalidate(); ToolChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        void WireInput()
        {
            animation.Tick += AnimationTick; settle.Tick += Settled; auto.Tick += AutoTick;
            edge.Tick += (s, e) => EdgeScroll();
            canvas.MouseDown += OnDown; canvas.MouseMove += OnMove; canvas.MouseUp += OnUp; canvas.MouseDoubleClick += OnDouble;
            canvas.MouseWheel += OnWheel; canvas.KeyDown += OnKey;
            canvas.KeyUp += (s, e) => { if (e.KeyCode == Keys.Space && spaceDown) { spaceDown = false; UpdateCursor(canvas.PointToClient(MousePosition)); } };
            canvas.LostFocus += (s, e) => { spaceDown = false; if (focusField != null) canvas.Invalidate(); };
            canvas.MouseCaptureChanged += (s, e) => { if (!canvas.Capture && drag != Drag.None && MouseButtons == MouseButtons.None) EndDrag(); };
        }
        void EndDrag() { drag = Drag.None; dragTool = null; dragPage = -1; edge.Stop(); }
        bool Offer(Func<IViewerTool, bool> action)
        {
            var t = tool ?? defaultTool; if (t == null) return false;
            try { return action(t); } catch (Exception e) { EndDrag(); shell.ShowError(e.Message); return true; }
        }

        void OnDown(object s, MouseEventArgs e)
        {
            if (editor != null) CloseEditor(true);
            canvas.Focus(); StopAnimation(); if (sizes.Length == 0) return;
            var hit = HitTest(e.Location); dragStart = lastMouse = e.Location;
            if (presentation) { if (e.Button == MouseButtons.Left) { pressedLink = LinkAt(hit); drag = pressedLink != null ? Drag.Link : Drag.None; if (pressedLink == null) StepRow(1); } else if (e.Button == MouseButtons.Right) StepRow(-1); return; }
            if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && spaceDown)) { StartPan(); return; }
            if (Offer(t => t.MouseDown(hit, e))) { drag = Drag.Tool; dragTool = tool ?? defaultTool; dragPage = hit.Page; canvas.Capture = true; return; }
            if (e.Button != MouseButtons.Left) return;
            bool near = Math.Abs(e.X - lastClickAt.X) <= SystemInformation.DoubleClickSize.Width && Math.Abs(e.Y - lastClickAt.Y) <= SystemInformation.DoubleClickSize.Height;
            clicks = near && unchecked(Environment.TickCount - lastClickTick) <= SystemInformation.DoubleClickTime ? clicks + 1 : 1; lastClickTick = Environment.TickCount; lastClickAt = e.Location;
            if (hit.IsValid && ModifierKeys == Keys.None)
            {
                var field = FieldAt(hit); if (field != null) { ClickField(field); return; }
                pressedLink = LinkAt(hit); if (pressedLink != null) { drag = Drag.Link; return; }
            }
            SetFocusField(null);
            var near2 = NearestHit(e.Location); if (near2.Page < 0) return;
            if (clicks >= 4) selection.SelectPage(near2.Page);
            else if (clicks >= 2) selection.SelectUnit(near2.Page, near2.Point, clicks == 3);
            else
            {
                if ((ModifierKeys & Keys.Shift) != 0 && !selection.IsEmpty) selection.ExtendTo(near2); else selection.Begin(near2);
                drag = Drag.Text; canvas.Capture = true;
            }
        }
        internal void StartPan() { drag = Drag.Pan; panX = scrollX; panY = scrollY; dragStart = canvas.PointToClient(MousePosition); canvas.Capture = true; canvas.Cursor = PanCursor; }
        static Cursor pan;
        internal static Cursor PanCursor { get { if (pan == null) try { using (var b = new Bitmap(Icons.Get("handcursor", SystemInformation.CursorSize.Width, Theme.Light))) pan = new Cursor(b.GetHicon()); } catch { pan = Cursors.SizeAll; } return pan; } }

        void OnMove(object s, MouseEventArgs e)
        {
            if (sizes.Length == 0) return;
            if (e.Location == lastMouse && drag == Drag.None) return; lastMouse = e.Location;
            switch (drag)
            {
                case Drag.Pan: scrollX = panX - (e.X - dragStart.X); scrollY = panY - (e.Y - dragStart.Y); Scrolled(true); return;
                case Drag.Tool: { var t = dragTool; var h = DragHit(e.Location); Offer(x => x == t && t.MouseMove(h, e)); EdgeCheck(e.Location); return; }
                case Drag.Text: { var h = NearestHit(e.Location); if (h.IsValid) selection.ExtendTo(h); EdgeCheck(e.Location); return; }
            }
            if (Offer(t => t.MouseMove(HitTest(e.Location), e))) { var c = (tool ?? defaultTool)?.Cursor; if (c != null && canvas.Cursor != c) canvas.Cursor = c; return; }
            UpdateCursor(e.Location);
        }
        PageHit DragHit(Point p) => dragPage >= 0 ? new PageHit { Page = dragPage, Point = ClientToPage(dragPage, p) } : HitTest(p);
        void OnUp(object s, MouseEventArgs e)
        {
            var was = drag; var t = dragTool; var h = was == Drag.Tool ? DragHit(e.Location) : HitTest(e.Location); var link = pressedLink; pressedLink = null;
            EndDrag();
            if (was == Drag.Tool) { if ((tool ?? defaultTool) == t) Offer(x => x.MouseUp(h, e)); if (e.Button == MouseButtons.Left || IsDisposed) return; }
            if (IsDisposed) return;
            if (was == Drag.Pan) { UpdateCursor(e.Location); return; }
            if (was == Drag.Link) { if (link != null && LinkAt(h) == link) Follow(link); return; }
            if (was == Drag.Text) { selection.Finish(); return; }
            if (presentation) return;
            if (was != Drag.Tool && Offer(x => x.MouseUp(h, e))) return;
            if (e.Button == MouseButtons.Right) ShowMenu(e.Location);
        }
        void OnDouble(object s, MouseEventArgs e) { if (sizes.Length > 0 && !presentation) Offer(t => t.DoubleClick(HitTest(e.Location), e)); }

        void EdgeCheck(Point p) { bool outside = p.X < 0 || p.Y < 0 || p.X >= ViewW || p.Y >= ViewH; if (outside && !edge.Enabled) edge.Start(); else if (!outside) edge.Stop(); }
        void EdgeScroll()
        {
            if (drag != Drag.Text && drag != Drag.Tool) { edge.Stop(); return; }
            var p = lastMouse; double dx = p.X < 0 ? p.X : p.X >= ViewW ? p.X - ViewW : 0, dy = p.Y < 0 ? p.Y : p.Y >= ViewH ? p.Y - ViewH : 0, m = this.Px(60);
            scrollX += Math.Max(-m, Math.Min(m, dx / 2)); scrollY += Math.Max(-m, Math.Min(m, dy / 2)); Scrolled(true);
            var args = new MouseEventArgs(MouseButtons.Left, 0, p.X, p.Y, 0); OnMove(null, args);
        }
        void UpdateCursor(Point p)
        {
            if (spaceDown || drag == Drag.Pan) { canvas.Cursor = PanCursor; return; }
            if (presentation) { canvas.Cursor = Cursors.Default; return; }
            var hit = HitTest(p); var c = (tool ?? defaultTool)?.Cursor; string tip = null;
            if (tool == null || tool is HandTool)
            {
                var f = FieldAt(hit); var l = f == null ? LinkAt(hit) : null;
                if (f != null) { c = f.Kind == FormFieldKind.Text ? Cursors.IBeam : Cursors.Hand; tip = f.Tooltip; }
                else if (l != null) { c = Cursors.Hand; tip = l.Uri ?? (l.TargetPage >= 0 ? "Go to page " + (l.TargetPage + 1) : null); }
                else if (c == null) c = OverText(hit) ? Cursors.IBeam : Cursors.Default;
            }
            c = c ?? Cursors.Default; if (canvas.Cursor != c) canvas.Cursor = c;
            if (tip != lastTip) { lastTip = tip; shell.SetStatus(tip ?? ""); }
        }
        string lastTip;
        bool OverText(PageHit h) { var ch = h.IsValid ? Info(h.Page)?.Chars : null; if (ch == null) return false; foreach (var r in ch) if (r.Width > 0 && h.Point.X >= r.X - 2 && h.Point.X <= r.Right + 2 && h.Point.Y >= r.Y - 2 && h.Point.Y <= r.Bottom + 2) return true; return false; }
        PdfLink LinkAt(PageHit h) => h.IsValid ? Info(h.Page)?.Links.LastOrDefault(l => l.Bounds.Contains(h.Point)) : null;
        internal void Follow(PdfLink l)
        {
            if (l.TargetPage >= 0) { if (l.TargetPoint.HasValue) GoToPoint(l.TargetPage, l.TargetPoint.Value); else GoTo(l.TargetPage); }
            else if (!string.IsNullOrEmpty(l.Uri)) shell.OpenLink(l.Uri);
        }

        void OnWheel(object s, MouseEventArgs e)
        {
            if (sizes.Length == 0 || e.Delta == 0) return;
            if ((ModifierKeys & Keys.Control) != 0) { SetZoom((float)(zoom * Math.Pow(1.18, e.Delta / 120.0)), e.Location); return; }
            if (presentation) { StepRow(-Math.Sign(e.Delta)); return; }
            int lines = SystemInformation.MouseWheelScrollLines; bool fine = e.Delta % 120 != 0; // precision touchpads send small steps
            double step = lines < 0 ? ViewH * 0.9 : Math.Max(1, lines) * this.Px(32);
            double d = -e.Delta / 120.0 * step;
            if ((ModifierKeys & Keys.Shift) != 0) ScrollBy(d, 0, !fine); else ScrollBy(0, d, !fine);
        }

        void OnKey(object s, KeyEventArgs e)
        {
            if (sizes.Length == 0) return;
            if (Offer(t => t.KeyDown(e))) { e.Handled = e.SuppressKeyPress = true; return; }
            if (HandleKey(e)) e.Handled = e.SuppressKeyPress = true;
        }
        bool HandleKey(KeyEventArgs e)
        {
            var k = e.KeyCode; bool ctrl = e.Control, shift = e.Shift; if (e.Alt) return false; int line = this.Px(48);
            if (auto.Enabled)
            {
                if (k == Keys.Escape) { auto.Stop(); shell.SetStatus(""); return true; }
                if (k == Keys.Up) { autoSpeed *= 0.7; return true; } if (k == Keys.Down) { autoSpeed *= 1.4; return true; }
                if (k == Keys.OemMinus || k == Keys.Subtract) { autoSpeed = -autoSpeed; return true; }
                if (k >= Keys.D0 && k <= Keys.D9) { autoSpeed = Math.Sign(autoSpeed) * (k - Keys.D0) * 0.8; if (autoSpeed == 0) autoSpeed = 0.0001; return true; }
            }
            if (presentation)
                switch (k)
                {
                    case Keys.Escape: shell.ToggleFullScreen(); return true;
                    case Keys.Return: StepRow(shift ? -1 : 1); return true;
                    case Keys.Space: case Keys.Right: case Keys.Down: case Keys.PageDown: StepRow(1); return true;
                    case Keys.Back: case Keys.Left: case Keys.Up: case Keys.PageUp: StepRow(-1); return true;
                }
            if (focusField != null && !ctrl && (k == Keys.Space || k == Keys.Return)) { ClickField(focusField); return true; }
            switch (k)
            {
                case Keys.Escape:
                    if (tool != null) { Tool = null; return true; }
                    if (focusField != null) { SetFocusField(null); return true; }
                    if (!selection.IsEmpty) { selection.Clear(); return true; }
                    return shell.LeaveModes();
                case Keys.Tab: return !ctrl && NextField(shift ? -1 : 1);
                case Keys.Space: if (!spaceDown) { spaceDown = true; UpdateCursor(lastMouse); } return true;
                case Keys.Left: case Keys.Right:
                {
                    int d = k == Keys.Left ? -1 : 1; if (shift) { selection.MoveFocus(d, 0, ctrl); return true; }
                    if (ContentWidth > ViewW + 1) ScrollBy(d * line, 0, true); else StepRow(d); return true;
                }
                case Keys.Up: case Keys.Down:
                {
                    int d = k == Keys.Up ? -1 : 1; if (shift) { selection.MoveFocus(0, d, false); return true; }
                    ScrollBy(0, d * line, true); return true;
                }
                case Keys.PageUp: if (ctrl) StepRow(-1); else ScrollBy(0, -ViewH * 0.92, true); return true;
                case Keys.PageDown: if (ctrl) StepRow(1); else ScrollBy(0, ViewH * 0.92, true); return true;
                case Keys.Home: GoTo(0); return true;
                case Keys.End: GoTo(sizes.Length - 1); return true;
                case Keys.F10: if (shift) { ShowMenu(new Point(ViewW / 2, ViewH / 3)); return true; } return false;
                case Keys.Apps: ShowMenu(new Point(ViewW / 2, ViewH / 3)); return true;
            }
            return false;
        }

        // ---------- context menu ----------
        void ShowMenu(Point at)
        {
            var hit = HitTest(at); menu?.Dispose(); menu = new ContextMenuStrip { Renderer = Theme.Renderer, ShowImageMargin = true, Name = "PageMenu", AccessibleName = "Page menu" };
            var link = LinkAt(hit);
            if (link != null)
            {
                menu.Items.Add("Open link", null, (s, e) => Follow(link));
                if (link.Uri != null) menu.Items.Add("Copy link address", null, (s, e) => shell.Copy(link.Uri.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? link.Uri.Substring(7) : link.Uri));
                menu.Items.Add(new ToolStripSeparator());
            }
            if (!selection.IsEmpty) shell.AddCommands(menu.Items, "edit.copy", "bookmarks.add", "edit.findselection");
            foreach (var p in Features.ContextMenus)
                try
                {
                    var items = p.GetItems(shell, hit)?.ToArray(); if (items == null || items.Length == 0) continue;
                    if (menu.Items.Count > 0 && !(menu.Items[menu.Items.Count - 1] is ToolStripSeparator)) menu.Items.Add(new ToolStripSeparator());
                    menu.Items.AddRange(items);
                }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
            if (selection.IsEmpty)
            {
                if (menu.Items.Count > 0) menu.Items.Add(new ToolStripSeparator());
                shell.AddCommands(menu.Items, "view.select", "view.hand", "view.marquee", "-", "view.back", "view.rotateright", "view.rotateleft", "-", "file.print", "edit.find", "file.properties");
            }
            menu.Show(canvas, at);
        }

        // ---------- overlays of the viewer itself ----------
        void PaintInteraction(Graphics g) => (tool as ICanvasOverlay)?.PaintCanvas(g);
    }

    internal interface ICanvasOverlay { void PaintCanvas(Graphics g); }

    /// <summary>Drag to move the page; links and form fields keep working.</summary>
    internal sealed class HandTool : IViewerTool
    {
        PdfViewerControl view;
        public string Name => "Hand"; public Cursor Cursor => PdfViewerControl.PanCursor;
        public void Activate(IAppHost host, IDocumentView v) { view = (PdfViewerControl)v; }
        public void Deactivate() { }
        public bool MouseDown(PageHit hit, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || view.IsInteractive(hit)) return false;
            start = e.Location; origin = view.ScrollPosition; return panning = true;
        }
        Point start; PointF origin; bool panning;
        public bool MouseMove(PageHit hit, MouseEventArgs e) { if (!panning) return false; view.ScrollPosition = new PointF(origin.X - (e.X - start.X), origin.Y - (e.Y - start.Y)); return true; }
        public bool MouseUp(PageHit hit, MouseEventArgs e) { bool was = panning; panning = false; return was; }
        public bool DoubleClick(PageHit hit, MouseEventArgs e) => false;
        public bool KeyDown(KeyEventArgs e) => false;
        public void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { }
    }

    /// <summary>Base for tools that drag a rectangle over the canvas.</summary>
    internal abstract class CanvasBoxTool : IViewerTool, ICanvasOverlay
    {
        protected PdfViewerControl View; protected MainForm Shell; Point start; Rectangle box; bool active;
        public abstract string Name { get; }
        public virtual Cursor Cursor => Cursors.Cross;
        protected abstract void Done(Rectangle box, bool isClick, Point at);
        public void Activate(IAppHost host, IDocumentView v) { View = (PdfViewerControl)v; Shell = (MainForm)host; }
        public void Deactivate() { }
        public bool MouseDown(PageHit hit, MouseEventArgs e) { if (e.Button != MouseButtons.Left) return false; start = e.Location; box = Rectangle.Empty; return active = true; }
        public bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (!active) return false;
            box = Rectangle.FromLTRB(Math.Min(start.X, e.X), Math.Min(start.Y, e.Y), Math.Max(start.X, e.X), Math.Max(start.Y, e.Y)); View.Canvas.Invalidate(); return true;
        }
        public bool MouseUp(PageHit hit, MouseEventArgs e) { if (!active) return false; active = false; var b = box; box = Rectangle.Empty; View.Canvas.Invalidate(); Done(b, b.Width < 5 && b.Height < 5, e.Location); return true; }
        public bool DoubleClick(PageHit hit, MouseEventArgs e) => true;
        public bool KeyDown(KeyEventArgs e) { if (e.KeyCode != Keys.Escape || !active) return false; active = false; box = Rectangle.Empty; View.Canvas.Invalidate(); return true; }
        public void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { }
        public void PaintCanvas(Graphics g)
        {
            if (box.Width == 0 && box.Height == 0) return;
            using (var b = new SolidBrush(Color.FromArgb(40, Theme.Current.Accent))) g.FillRectangle(b, box);
            using (var p = new Pen(Theme.Current.Accent, View.Px(1))) g.DrawRectangle(p, box);
        }
    }
    internal sealed class MarqueeZoomTool : CanvasBoxTool
    {
        public override string Name => "Marquee zoom";
        protected override void Done(Rectangle box, bool isClick, Point at)
        {
            bool reverse = (Control.ModifierKeys & Keys.Control) != 0;
            if (isClick) { if (reverse) View.ZoomStep(-1); else View.ZoomToRect(new Rectangle(at, Size.Empty)); } else View.ZoomToRect(box);
        }
    }
    internal sealed class SnapshotTool : CanvasBoxTool
    {
        public override string Name => "Snapshot";
        protected override void Done(Rectangle box, bool isClick, Point at) => View.CopySnapshot(isClick ? (Rectangle?)null : box, at);
    }

    partial class PdfViewerControl
    {
        internal PointF ScrollPosition { get => new PointF((float)scrollX, (float)scrollY); set { scrollX = value.X; scrollY = value.Y; Scrolled(true); } }
        internal void CenterOn(int page, PointF point) { var c = PageToClient(page, new RectangleF(point, SizeF.Empty)); scrollX += c.X - ViewW / 2; scrollY += c.Y - ViewH / 2; Scrolled(true); }
        internal bool IsInteractive(PageHit h) => FieldAt(h) != null || LinkAt(h) != null;

        /// <summary>Copies a region (or the page clicked) to the clipboard, at the screen resolution or better, up to 25 megapixels.</summary>
        internal void CopySnapshot(Rectangle? area, Point at)
        {
            var hit = NearestHit(area.HasValue ? new Point(area.Value.X + area.Value.Width / 2, area.Value.Y + area.Value.Height / 2) : at); if (hit.Page < 0) return;
            if ((Document.Permissions & PdfPermissions.Copy) == 0) { shell.ShowError("This document does not allow copying."); return; }
            var pageRect = PageClient(hit.Page); var r = area.HasValue ? Rectangle.Intersect(area.Value, pageRect) : pageRect; if (r.Width < 2 || r.Height < 2) return;
            double k = Math.Max(1, 150 / 72.0 / Px1); k = Math.Min(k, Math.Sqrt(25e6 / ((double)r.Width * r.Height)));
            var clip = new Rectangle((int)((r.X - pageRect.X) * k), (int)((r.Y - pageRect.Y) * k), Math.Max(1, (int)(r.Width * k)), Math.Max(1, (int)(r.Height * k)));
            Bitmap image = null; int rot = rotation; float scale = (float)(Px1 * k);
            if (!shell.RunWithProgress("Copying the area", (p, ct) => image = Document.Render(hit.Page, scale, clip, rot, RenderFlags.Default, ct)) || image == null) return;
            using (image) shell.Copy(image);
            shell.SetStatus("Copied " + image.Width + " x " + image.Height + " pixels to the clipboard.");
        }
    }
}
