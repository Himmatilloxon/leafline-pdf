using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>Pages on their way to another place or another open document.</summary>
    internal sealed class PageDrag { public IPdfDocument Document; public int[] Pages; }

    /// <summary>Virtual thumbnail grid: only visible cells exist, as cached bitmaps.</summary>
    internal sealed class ThumbnailPane : Control, INavPane
    {
        readonly MainForm shell; readonly DocumentTab tab; readonly IPdfDocument doc; readonly ThinScrollBar bar = new ThinScrollBar(true);
        readonly BitmapCache cache = new BitmapCache { Limit = 8L << 20 }; readonly SortedSet<int> selected = new SortedSet<int>(); readonly Timer pause = new Timer { Interval = 150 };
        int anchor, focus, size, scroll, version, lastPage = -1, dropAt = -1, downPage = -1; bool dragging, boxDrag, pendingSingle, pendingToggle, pendingAlone; Point down; RectangleF lastPart;

        public ThumbnailPane(MainForm owner, DocumentTab t)
        {
            shell = owner; tab = t; doc = t.Document; size = Math.Max(60, Math.Min(360, shell.Preferences.Int("thumb.size", 120)));
            Name = "Thumbnails"; AccessibleName = "Page thumbnails"; AccessibleRole = AccessibleRole.List; TabStop = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Selectable | ControlStyles.Opaque, true);
            AllowDrop = true; Controls.Add(bar); bar.Scrolled += v => { scroll = (int)v; Moved(); }; pause.Tick += (s, e) => { pause.Stop(); Request(); };
            tab.View.ViewChanged += Follow; lastPage = focus = anchor = tab.View.CurrentPage;
            ContextMenuStrip = new ContextMenuStrip(); ContextMenuStrip.Items.Add("-"); ContextMenuStrip.Opening += (s, e) => { BuildMenu(); e.Cancel = false; };
        }
        /// <summary>The pane was used last. Unlike Focused this survives switching to another window, so the selection is not lost.</summary>
        bool leading;
        int Count => tab.View.PageCount;
        int CellW => this.Px(size) + this.Px(16);
        int CellH => this.Px(size) * 5 / 4 + this.Px(30);
        int InnerW => Math.Max(1, Width - bar.Width);
        int Columns => Math.Max(1, InnerW / CellW);
        int Total => (Count + Columns - 1) / Columns * CellH + this.Px(8);
        Rectangle Cell(int p) { int c = Columns, w = InnerW / c; return new Rectangle(p % c * w, p / c * CellH - scroll + this.Px(4), w, CellH); }
        Rectangle Picture(int p)
        {
            var cell = Cell(p); var s = tab.View.PageSize(p);
            float bw = this.Px(size), bh = this.Px(size) * 1.25f, k = Math.Min(bw / s.Width, bh / s.Height); int w = Math.Max(4, (int)(s.Width * k)), h = Math.Max(4, (int)(s.Height * k));
            return new Rectangle(cell.X + (cell.Width - w) / 2, cell.Y + this.Px(6) + (int)(bh - h) / 2, w, h);
        }
        void Range(out int a, out int b) { a = Math.Max(0, (scroll - this.Px(4)) / CellH * Columns); b = Math.Min(Count - 1, ((scroll + Height) / CellH + 1) * Columns - 1); }

        int laidOut;
        protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); if (bar == null) return; bar.SetBounds(Width - this.Px(12), 0, this.Px(12), Height); Moved(); if (laidOut != Height) { laidOut = Height; ScrollIntoView(lastPage); } }
        void Moved()
        {
            scroll = Math.Max(0, Math.Min(Math.Max(0, Total - Height), scroll)); bar.Set(Total, Height, scroll); Invalidate();
            if (IsHandleCreated) { pause.Stop(); pause.Start(); }
        }
        void ScrollIntoView(int p) { if (Height < CellH / 2 || p < 0 || p >= Count) return; var c = Cell(p); if (c.Top < 0) scroll += c.Top - this.Px(4); else if (c.Bottom > Height) scroll += c.Bottom - Height + this.Px(4); else return; Moved(); }
        void Follow()
        {
            if (!Visible || Count == 0) return; int p = tab.View.CurrentPage; var part = tab.View.VisiblePart(p); if (p == lastPage && part == lastPart) return;
            if (p != lastPage) { lastPage = p; if (!leading) { focus = anchor = p; if (selected.Contains(p)) moved = false; else if (!moved && selected.Count <= 1) selected.Clear(); } if (!dragging) ScrollIntoView(p); }
            lastPart = part; Invalidate();
        }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) { lastPage = -1; Follow(); Moved(); } else RenderWorker.Submit(this, null); }
        void Request()
        {
            if (!Visible || !IsHandleCreated || Count == 0) return; Range(out int a, out int b); var jobs = new List<RenderJob>();
            for (int p = a; p <= b; p++)
            {
                var pic = Picture(p); var key = new TileKey { Page = p, Scale = pic.Width, X = -1 }; var have = cache.Peek(this, key); if (have != null && have.Version == version) continue;
                int v = version, page = p; float k = pic.Width / tab.View.PageSize(p).Width;
                jobs.Add(new RenderJob { Key = (key, v), Priority = 30, Run = ct =>
                {
                    Bitmap bmp; try { bmp = doc.Render(page, k, new Rectangle(0, 0, pic.Width, pic.Height), 0, RenderFlags.Default, ct); } catch (PdfException) { return; }
                    if (bmp != null) this.Post(() => { if (v != version) { bmp.Dispose(); return; } cache.Put(this, key, bmp, v); Invalidate(Cell(page)); });
                } });
            }
            RenderWorker.Submit(this, jobs);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var t = Theme.Current; g.Clear(t.Window); if (Count == 0) return; Range(out int a, out int b);
            for (int p = a; p <= b; p++)
            {
                var c = Cell(p); if (!c.IntersectsWith(e.ClipRectangle)) continue; var r = Picture(p); bool sel = selected.Contains(p), cur = p == lastPage;
                if (sel || cur) using (var br = new SolidBrush(sel ? t.Pressed : t.Hover)) g.FillRectangle(br, Rectangle.Inflate(c, -this.Px(3), -this.Px(1)));
                var hit = cache.Get(this, new TileKey { Page = p, Scale = r.Width, X = -1 });
                if (hit != null) g.DrawImage(hit.Image, r); else g.FillRectangle(Brushes.White, r);
                using (var pen = new Pen(cur ? t.Accent : t.Shadow, cur ? this.Px(2) : 1)) g.DrawRectangle(pen, r.X - 1, r.Y - 1, r.Width + 1, r.Height + 1);
                TextRenderer.DrawText(g, tab.View.PageLabel(p), Font, new Rectangle(c.X, c.Bottom - this.Px(24), c.Width, this.Px(20)), cur || sel ? t.Text : t.SubtleText, TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if (cur) { var v = ViewBox(); if (v.Width > 0 && (v.Width < r.Width - 2 || v.Height < r.Height - 2)) using (var pen = new Pen(Color.FromArgb(220, 64, 48), this.Px(1) + 1)) g.DrawRectangle(pen, v); }
                if (Focused && p == focus) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(c, -this.Px(4), -this.Px(2)));
            }
            if (dropAt < 0) return;
            var d = Cell(Math.Min(dropAt, Count - 1)); bool end = dropAt >= Count;
            using (var pen = new Pen(t.Accent, this.Px(3)))
                if (Columns == 1) { int y = end ? d.Bottom : d.Y; g.DrawLine(pen, d.X + 8, y, d.Right - 8, y); } else { int x = end ? d.Right : d.X; g.DrawLine(pen, x, d.Y + 6, x, d.Bottom - 6); }
        }
        /// <summary>The part shown in the page view, on the thumbnail of the current page.</summary>
        Rectangle ViewBox()
        {
            if (lastPage < 0 || lastPage >= Count || lastPart.Width <= 0) return Rectangle.Empty; var r = Picture(lastPage); var s = tab.View.PageSize(lastPage); float kx = r.Width / s.Width, ky = r.Height / s.Height;
            return Rectangle.Round(new RectangleF(r.X + lastPart.X * kx, r.Y + lastPart.Y * ky, lastPart.Width * kx, lastPart.Height * ky));
        }
        int PageAt(Point p) { if (Count == 0) return -1; Range(out int a, out int b); for (int i = a; i <= b; i++) if (Cell(i).Contains(p)) return i; return -1; }
        int InsertAt(Point p)
        {
            Range(out int a, out int b);
            for (int i = a; i <= b; i++) { var c = Cell(i); if (c.Contains(p)) return (Columns == 1 ? p.Y > c.Y + c.Height / 2 : p.X > c.X + c.Width / 2) ? i + 1 : i; }
            return p.Y > Cell(Count - 1).Bottom ? Count : p.Y < 0 ? a : -1;
        }

        // ---------- mouse ----------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            leading = true; Focus(); down = e.Location; downPage = PageAt(e.Location); dragging = boxDrag = pendingSingle = pendingToggle = pendingAlone = false;
            if (downPage < 0) { selected.Clear(); Invalidate(); return; }
            if (e.Button == MouseButtons.Right) { if (!selected.Contains(downPage)) Single(downPage); return; }
            if (e.Button != MouseButtons.Left) return;
            if ((ModifierKeys & Keys.Shift) != 0) { if ((ModifierKeys & Keys.Control) == 0) selected.Clear(); for (int i = Math.Min(anchor, downPage); i <= Math.Max(anchor, downPage); i++) selected.Add(i); focus = downPage; }
            else if ((ModifierKeys & Keys.Control) != 0) { if (selected.Contains(downPage)) pendingToggle = true; else { selected.Add(downPage); pendingAlone = true; } anchor = focus = downPage; } // a selected page may be the start of a copy: it is only taken out on release
            else
            {
                var box = ViewBox(); var pic = Picture(downPage);
                if (downPage == lastPage && box.Contains(e.Location) && (box.Height < pic.Height * 0.85 || box.Width < pic.Width * 0.85)) { boxDrag = true; return; }
                if (selected.Contains(downPage) && selected.Count > 1) pendingSingle = true; else Single(downPage);
            }
            Invalidate();
        }
        int[] arriving; // selection to apply when the change notice for a move comes, which may be before or after MovePages' own update
        bool moved; // the selection follows pages that were just moved until the user selects or scrolls to something else
        void Single(int p) { moved = false; selected.Clear(); selected.Add(p); anchor = focus = p; Invalidate(); }
        bool CanArrange => (doc.Permissions & (PdfPermissions.Assemble | PdfPermissions.Modify)) != 0;
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || downPage < 0) return;
            if (boxDrag)
            {
                var r = Picture(lastPage); var s = tab.View.PageSize(lastPage); var v = lastPart;
                tab.View.CenterOn(lastPage, new PointF(v.X + v.Width / 2 + (e.X - down.X) * s.Width / r.Width, v.Y + v.Height / 2 + (e.Y - down.Y) * s.Height / r.Height)); down = e.Location; return;
            }
            var ds = SystemInformation.DragSize;
            if (!dragging && (Math.Abs(e.X - down.X) > ds.Width || Math.Abs(e.Y - down.Y) > ds.Height) && selected.Count > 0) { dragging = true; if (pendingAlone) Single(downPage); } // Ctrl+dragging a page that was not selected copies just that page
            if (!dragging) return; if (!ClientRectangle.Contains(e.Location)) { DragOut(); return; } DragCursor();
            int at = CanArrange ? InsertAt(e.Location) : -1; if (at != dropAt) { dropAt = at; Invalidate(); }
            if (e.Y < this.Px(20)) { scroll -= this.Px(16); Moved(); } else if (e.Y > Height - this.Px(20)) { scroll += this.Px(16); Moved(); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (boxDrag && e.Location == down) Single(downPage); // a plain click on the view box selects the page
            if (e.Button != MouseButtons.Left) return; int at = dropAt; bool was = dragging, box = boxDrag; dragging = boxDrag = false; dropAt = -1; Cursor = Cursors.Default; Invalidate();
            if (box || downPage < 0) return;
            if (was) { if (at >= 0 && CanArrange) if ((ModifierKeys & Keys.Control) != 0) CopyPages(at); else MovePages(at); return; }
            if (pendingToggle) { selected.Remove(downPage); Invalidate(); return; }
            if (pendingSingle) Single(downPage); if (ModifierKeys == Keys.None) tab.View.GoTo(downPage);
        }
        void DragCursor() => Cursor = !CanArrange ? Cursors.No : (ModifierKeys & Keys.Control) != 0 ? Ui.CopyCursor : Cursors.SizeAll;
        protected override void OnKeyUp(KeyEventArgs e) { if (dragging) DragCursor(); base.OnKeyUp(e); }

        /// <summary>Outside the pane the drag goes on as a system drag, which can end in the thumbnails of another document.</summary>
        void DragOut()
        {
            var data = new PageDrag { Document = doc, Pages = selected.ToArray() }; dragging = false; dropAt = -1; downPage = -1; Capture = false; Cursor = Cursors.Default; Invalidate();
            DoDragDrop(data, DragDropEffects.Copy | DragDropEffects.Move);
        }
        internal static PageDrag DraggedPages(DragEventArgs e) => e.Data.GetDataPresent(typeof(PageDrag)) ? e.Data.GetData(typeof(PageDrag)) as PageDrag : null;
        protected override void OnDragEnter(DragEventArgs e) => OnDragOver(e);
        protected override void OnDragOver(DragEventArgs e)
        {
            var d = DraggedPages(e); if (d == null) { e.Effect = MainForm.Dropped(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; return; }
            var p = PointToClient(new Point(e.X, e.Y)); if (p.Y < this.Px(20)) { scroll -= this.Px(16); Moved(); } else if (p.Y > Height - this.Px(20)) { scroll += this.Px(16); Moved(); }
            int at = CanArrange ? InsertAt(p) : -1; if (at != dropAt) { dropAt = at; Invalidate(); }
            e.Effect = at < 0 ? DragDropEffects.None : d.Document != doc || (e.KeyState & 8) != 0 ? DragDropEffects.Copy : DragDropEffects.Move;
        }
        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); dropAt = -1; Invalidate(); }
        protected override void OnDragDrop(DragEventArgs e)
        {
            var d = DraggedPages(e); if (d == null) { shell.OpenDropped(e); return; } int at = dropAt; dropAt = -1; Invalidate(); if (at < 0) return; bool copy = (e.KeyState & 8) != 0;
            this.Post(() => { if (d.Document != doc) InsertPages(d, at); else if (copy) CopyPages(at); else MovePages(at); }); // questions must not appear inside the drag
        }
        internal void CopyPages(int insertBefore)
        {
            var pages = selected.Where(p => p < Count).ToArray(); if (pages.Length > 0) Arrive(insertBefore, pages.Length, () => doc.Pages.Copy(pages, insertBefore));
        }
        internal void InsertPages(PageDrag d, int insertBefore) => Arrive(insertBefore, d.Pages.Length, () => doc.Pages.InsertFrom(d.Document, d.Pages, insertBefore));
        void Arrive(int first, int count, Action act)
        {
            if (!shell.ConfirmSignatureChange()) return;
            arriving = Enumerable.Range(first, count).ToArray(); try { act(); } catch (Exception ex) { arriving = null; shell.ShowError(ex.Message); return; }
            this.Post(() => { moved = true; selected.Clear(); for (int i = 0; i < count; i++) selected.Add(first + i); anchor = focus = first; ScrollIntoView(first); Invalidate(); });
        }
        internal void MovePages(int insertBefore)
        {
            var pages = selected.ToArray(); if (pages.Length == 0) return; int lo = pages[0], hi = pages[pages.Length - 1];
            if (pages.Length == hi - lo + 1 && insertBefore >= lo && insertBefore <= hi + 1) return; // stays where it is
            if (!shell.ConfirmSignatureChange()) return; int first = insertBefore - pages.Count(p => p < insertBefore); int shown = Array.IndexOf(pages, tab.View.CurrentPage);
            arriving = Enumerable.Range(first, pages.Length).ToArray(); try { doc.Pages.Move(pages, insertBefore); } catch (Exception ex) { arriving = null; shell.ShowError(ex.Message); return; }
            this.Post(() => { moved = true; selected.Clear(); for (int i = 0; i < pages.Length; i++) selected.Add(first + i); anchor = focus = first; if (shown >= 0) tab.View.GoTo(first + shown); /* the view stays with the page that moved */ Invalidate(); });
        }
        protected override void OnMouseWheel(MouseEventArgs e) { if ((ModifierKeys & Keys.Control) != 0) Enlarge(e.Delta > 0); else { scroll -= e.Delta * this.Px(90) / 120; Moved(); } }
        void Enlarge(bool more)
        {
            size = Math.Max(60, Math.Min(360, (int)(size * (more ? 1.25 : 0.8)))); shell.Preferences.SetInt("thumb.size", size); cache.RemoveWhere(this, x => true); Moved(); if (lastPage >= 0 && lastPage < Count) ScrollIntoView(lastPage);
        }

        // ---------- keyboard, menu ----------
        protected override bool IsInputKey(Keys k) { switch (k & Keys.KeyCode) { case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: case Keys.Return: return true; } return base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (dragging) { DragCursor(); if (e.KeyCode == Keys.ControlKey) return; if (e.KeyCode == Keys.Escape) { dragging = false; downPage = -1; dropAt = -1; Cursor = Cursors.Default; Invalidate(); e.Handled = true; return; } }
            int to, screen = Math.Max(1, Height / CellH) * Columns;
            switch (e.KeyCode)
            {
                case Keys.Left: to = focus - 1; break;
                case Keys.Right: to = focus + 1; break;
                case Keys.Up: to = focus - Columns; break;
                case Keys.Down: to = focus + Columns; break;
                case Keys.PageUp: to = Math.Max(0, focus - screen); break;
                case Keys.PageDown: to = Math.Min(Count - 1, focus + screen); break;
                case Keys.Home: to = 0; break;
                case Keys.End: to = Count - 1; break;
                case Keys.A: if (e.Control) { SelectAll(); e.Handled = true; } return;
                case Keys.Delete: if (!shell.Run("pages.delete")) DeletePages(); e.Handled = true; return;
                case Keys.Return: tab.View.GoTo(focus); e.Handled = true; return;
                default: return;
            }
            e.Handled = true; if (to < 0 || to >= Count) return; focus = to;
            if (e.Shift) { selected.Clear(); for (int i = Math.Min(anchor, to); i <= Math.Max(anchor, to); i++) selected.Add(i); } else { Single(to); tab.View.GoTo(to); }
            ScrollIntoView(to); Invalidate();
        }
        void DeletePages()
        {
            var p = SelectionForCommands(); if (p.Length == 0 || !CanArrange || !shell.ConfirmSignatureChange()) return;
            if (MessageBox.Show(shell, "Delete " + (p.Length == 1 ? "page " + (p[0] + 1) : p.Length + " pages") + "?", "Delete pages", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) Edit(() => doc.Pages.Delete(p));
        }
        void Edit(Action a) { try { a(); } catch (Exception ex) { shell.ShowError(ex.Message); } }
        public void SelectAll() { for (int i = 0; i < Count; i++) selected.Add(i); Invalidate(); }
        public int[] SelectionForCommands() => Visible && selected.Count > 0 ? selected.Where(p => p < Count).ToArray() : new int[0];
        void BuildMenu()
        {
            var m = ContextMenuStrip; m.Items.Clear(); m.Renderer = Theme.Renderer; shell.AddPageCommands(m.Items);
            if (m.Items.Count == 0)
            {
                m.Items.Add("Rotate clockwise", null, (s, a) => { if (shell.ConfirmSignatureChange()) Edit(() => doc.Pages.Rotate(SelectionForCommands(), 90)); }); m.Items.Add("Delete pages", null, (s, a) => DeletePages());
                foreach (ToolStripItem i in m.Items) i.Enabled = CanArrange;
            }
            m.Items.Add(new ToolStripSeparator()); m.Items.Add("Select all", null, (s, a) => SelectAll()); m.Items.Add("Larger thumbnails", null, (s, a) => Enlarge(true)); m.Items.Add("Smaller thumbnails", null, (s, a) => Enlarge(false));
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); leading = true; Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); this.Post(() => { if (!Focused && Form.ActiveForm == FindForm()) leading = false; }); }

        public void DocumentChanged(DocumentChangedEventArgs e)
        {
            switch (e.Kind)
            {
                case ChangeKind.Page: case ChangeKind.Annotations: case ChangeKind.FormFields:
                    if (e.Pages != null) cache.RemoveWhere(this, x => e.Pages.Contains(x.Key.Page)); else version++; break;
                case ChangeKind.Structure: case ChangeKind.Reloaded: version++; moved = false; selected.Clear(); if (arriving != null) { selected.UnionWith(arriving); arriving = null; } cache.RemoveWhere(this, x => true); lastPage = tab.View.CurrentPage; break;
                default: return;
            }
            Moved();
        }
        public void ThemeChanged() => Invalidate();
        protected override void Dispose(bool d) { if (d) { tab.View.ViewChanged -= Follow; pause.Dispose(); RenderWorker.Stop(this); cache.RemoveWhere(this, x => true); ContextMenuStrip?.Dispose(); } base.Dispose(d); }
        protected override AccessibleObject CreateAccessibilityInstance() => new Acc(this);
        sealed class Acc : ControlAccessibleObject
        {
            readonly ThumbnailPane o; public Acc(ThumbnailPane t) : base(t) { o = t; }
            public override string Value { get => "Page " + (o.focus + 1) + " of " + o.Count + (o.selected.Count > 1 ? ", " + o.selected.Count + " selected" : ""); set { } }
        }
    }
}
