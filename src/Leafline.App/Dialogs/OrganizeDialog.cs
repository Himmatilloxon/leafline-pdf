using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Leafline.App.Tools;
using Leafline.Core;

namespace Leafline.App.Dialogs
{
    /// <summary>All pages as a grid: select, drag to reorder, rotate, delete, insert, extract.</summary>
    internal sealed class OrganizeDialog : Form
    {
        private readonly IAppHost _host; private readonly IPdfDocument _doc; private readonly PageGrid _grid; private readonly ToolStrip _bar = new ToolStrip(); private readonly Label _status = new Label(); private ToolStripItem _undo, _redo;
        public OrganizeDialog(IAppHost host)
        {
            _host = host; _doc = host.Document; AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = SystemFonts.MessageBoxFont; Text = "Organize pages"; Name = "OrganizeDialog"; AccessibleName = Text; ShowIcon = false; ShowInTaskbar = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; KeyPreview = true;
            var wa = Screen.FromControl(host.Window).WorkingArea; ClientSize = new Size(Math.Min(1000, wa.Width * 8 / 10), Math.Min(680, wa.Height * 8 / 10)); MinimumSize = new Size(480, 360);
            _grid = new PageGrid(_doc) { Dock = DockStyle.Fill }; _grid.Select(host.View.SelectedPages); _bar.GripStyle = ToolStripGripStyle.Hidden; _bar.AccessibleName = "Page commands"; _bar.TabStop = true; _bar.Padding = new Padding(6, 4, 6, 4); _bar.LayoutStyle = ToolStripLayoutStyle.Flow;
            B("Rotate left", s => _doc.Pages.Rotate(s, 270)); B("Rotate right", s => _doc.Pages.Rotate(s, 90)); B("Delete", Delete); B("Duplicate", s => _doc.Pages.Duplicate(s)); _bar.Items.Add(new ToolStripSeparator());
            B("Insert blank…", s => PageOps.InsertBlank(host, s, this), false); B("Insert from file…", s => PageOps.InsertFile(host, s, this), false); B("Replace…", s => PageOps.Replace(host, s, this)); B("Extract…", s => PageOps.Extract(host, s, this)).Enabled = (_doc.Permissions & PdfPermissions.Copy) != 0; B("Split…", s => PageOps.Split(host, s, this), false).Enabled = (_doc.Permissions & PdfPermissions.Copy) != 0; B("Numbering…", s => PageOps.Labels(host, s, this), false);
            _bar.Items.Add(new ToolStripSeparator()); _undo = B("Undo", s => { if (_doc.CanUndo) _doc.Undo(); }, false); _redo = B("Redo", s => { if (_doc.CanRedo) _doc.Redo(); }, false); B("Select all", s => _grid.SelectAll(), false);
            var foot = new TableLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, ColumnCount = 2, Padding = new Padding(8, 4, 8, 6) }; foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); _status.AutoSize = true; _status.Anchor = AnchorStyles.Left; var close = new Button { Text = "Close", AutoSize = true, MinimumSize = new Size(86, 27), DialogResult = DialogResult.OK, Name = "CloseButton" }; foot.Controls.Add(_status, 0, 0); foot.Controls.Add(close, 1, 0); CancelButton = close;
            Controls.Add(_grid); Controls.Add(foot); Controls.Add(_bar); _grid.SelectionChanged += (s, e) => Update2(); _grid.Moved += (pages, to) => Do(p => _doc.Pages.Move(pages, to), () => { int before = pages.Count(x => x < to); _grid.Select(Enumerable.Range(to - before, pages.Length).ToArray()); }); _grid.Copied += (pages, to) => Do(p => _doc.Pages.Copy(pages, to), () => _grid.Select(Enumerable.Range(to, pages.Length).ToArray())); _grid.DoubleClick += (s, e) => { if (_grid.Selected.Length == 1) { host.View.GoTo(_grid.Selected[0]); Close(); } };
            _doc.Changed += DocChanged; ActiveControl = _grid; Theme.Apply(this); _grid.BackColor = Theme.Current.Canvas; _grid.ForeColor = Theme.Current.Text; Update2();
        }
        private ToolStripItem B(string text, Action<int[]> act, bool needsSelection = true)
        {
            var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, Name = "Page_" + new string(text.Where(char.IsLetter).ToArray()), AccessibleName = text.TrimEnd('…'), Tag = needsSelection, Margin = new Padding(1) }; b.Click += (s, e) => Do(act); _bar.Items.Add(b); return b;
        }
        private void Do(Action<int[]> act, Action after = null) => Kit.Try(_host, () => { act(_grid.Selected); after?.Invoke(); Update2(); });
        private void Delete(int[] s)
        {
            if (s.Length >= _doc.PageCount) { Kit.Info(_host, "Delete pages", "At least one page must stay in the document.", this); return; } if (s.Length > 0) { _doc.Pages.Delete(s); _grid.Select(new[] { Math.Min(s[0], _doc.PageCount - 1) }); }
        }
        private void DocChanged(object sender, DocumentChangedEventArgs e) => Kit.Post(this, () => { _grid.DocumentChanged(e); Update2(); });
        private void Update2()
        {
            int n = _grid.Selected.Length; _status.Text = _doc.PageCount + (_doc.PageCount == 1 ? " page" : " pages") + (n > 0 ? ", " + n + " selected (" + CommentsPane.OneLine(Kit.FormatPages(_grid.Selected), 40) + ")" : "") + ".  Drag to reorder, Ctrl+drag to copy. Ctrl+wheel changes the size."; foreach (ToolStripItem i in _bar.Items) if (i.Tag is bool b && b && i.Name != "Page_Extract") i.Enabled = n > 0; _undo.Enabled = _doc.CanUndo; _redo.Enabled = _doc.CanRedo; _undo.ToolTipText = _doc.UndoLabel ?? "Undo"; _redo.ToolTipText = _doc.RedoLabel ?? "Redo";
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys k)
        {
            switch (k)
            {
                case Keys.Delete: Do(Delete); return true; case Keys.Control | Keys.Z: Do(s => { if (_doc.CanUndo) _doc.Undo(); }); return true; case Keys.Control | Keys.Shift | Keys.Z: Do(s => { if (_doc.CanRedo) _doc.Redo(); }); return true; case Keys.Control | Keys.A: _grid.SelectAll(); return true;
            }
            return base.ProcessCmdKey(ref msg, k);
        }
        protected override void OnFormClosed(FormClosedEventArgs e) { _doc.Changed -= DocChanged; base.OnFormClosed(e); }
    }

    /// <summary>Virtual thumbnail grid. Only visible pages are rendered, on one background thread.</summary>
    internal sealed class PageGrid : ScrollableControl
    {
        private readonly IPdfDocument _doc; private readonly SortedSet<int> _sel = new SortedSet<int>(); private readonly Dictionary<int, Bitmap> _thumbs = new Dictionary<int, Bitmap>(); private readonly HashSet<int> _failed = new HashSet<int>(); private int _anchor, _focus, _size, _gen; private bool _busy, _drag; private Point _down; private int _insert = -1, _pressed = -1; private int[] _wanted = new int[0]; private readonly System.Windows.Forms.Timer _scroll = new System.Windows.Forms.Timer { Interval = 40 };
        public event EventHandler SelectionChanged; public event Action<int[], int> Moved, Copied; private bool _toggle; public int[] Selected => _sel.Where(p => p < _doc.PageCount).ToArray();
        public PageGrid(IPdfDocument doc)
        {
            _doc = doc; _size = LogicalToDeviceUnits(140); SetStyle(ControlStyles.Selectable | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); TabStop = true; AutoScroll = true; BackColor = SystemColors.ControlDark; Name = "PageGrid"; AccessibleName = "Pages"; AccessibleRole = AccessibleRole.List;
            _scroll.Tick += (s, e) => { var p = PointToClient(MousePosition); int d = p.Y < 24 ? -1 : p.Y > Height - 24 ? 1 : 0; if (d != 0) { ScrollBy(d * LogicalToDeviceUnits(24)); _insert = InsertAt(p); Invalidate(); } };
        }
        private Size Cell => new Size(_size + LogicalToDeviceUnits(20), _size + LogicalToDeviceUnits(36)); private int Columns => Math.Max(1, (ClientSize.Width - 8) / Cell.Width); private int Left0 => Math.Max(4, (ClientSize.Width - Columns * Cell.Width) / 2);
        private Rectangle CellAt(int i) => new Rectangle(Left0 + i % Columns * Cell.Width, 4 + i / Columns * Cell.Height + AutoScrollPosition.Y, Cell.Width, Cell.Height);
        private void Measure() { var s = new Size(0, (_doc.PageCount + Columns - 1) / Columns * Cell.Height + 8); if (AutoScrollMinSize != s) AutoScrollMinSize = s; }
        private int Hit(Point p) { int c = (p.X - Left0) / Cell.Width, r = (p.Y - 4 - AutoScrollPosition.Y) / Cell.Height; if (p.X < Left0 || c >= Columns || r < 0) return -1; int i = r * Columns + c; return i < _doc.PageCount ? i : -1; }
        private int InsertAt(Point p) { int c = Math.Max(0, Math.Min(Columns, (int)Math.Round((p.X - Left0) / (double)Cell.Width))), r = Math.Max(0, (p.Y - 4 - AutoScrollPosition.Y) / Cell.Height); return Math.Max(0, Math.Min(_doc.PageCount, r * Columns + c)); }
        private void ScrollBy(int dy) => AutoScrollPosition = new Point(0, -AutoScrollPosition.Y + dy);
        public void Select(int[] pages) { _sel.Clear(); foreach (var p in pages) if (p >= 0 && p < _doc.PageCount) _sel.Add(p); _anchor = _focus = _sel.Count > 0 ? _sel.Min : 0; Raise(); if (IsHandleCreated) Reveal(_focus); }
        public void SelectAll() { for (int i = 0; i < _doc.PageCount; i++) _sel.Add(i); Raise(); }
        private void Raise() { AccessibleDescription = _sel.Count == 0 ? "Nothing selected" : "Selected: " + Kit.FormatPages(_sel); Invalidate(); SelectionChanged?.Invoke(this, EventArgs.Empty); if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.DescriptionChange, -1); }
        private void Reveal(int i) { var r = CellAt(i); if (r.Top < 0) ScrollBy(r.Top - 4); else if (r.Bottom > ClientSize.Height) ScrollBy(r.Bottom - ClientSize.Height + 4); }
        public void DocumentChanged(DocumentChangedEventArgs e) { if (e.Kind == ChangeKind.Saved || e.Kind == ChangeKind.Metadata) return; _gen++; Clear(e.Kind == ChangeKind.Page || e.Kind == ChangeKind.Annotations ? e.Pages : null); _sel.RemoveWhere(p => p >= _doc.PageCount); _focus = Math.Min(_focus, _doc.PageCount - 1); Measure(); Raise(); }
        private void Clear(int[] pages) { foreach (var p in (pages ?? _thumbs.Keys.ToArray())) if (_thumbs.TryGetValue(p, out var b)) { b?.Dispose(); _thumbs.Remove(p); } _failed.Clear(); }

        protected override void OnLayout(LayoutEventArgs e) { Measure(); base.OnLayout(e); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Measure(); BeginInvoke((Action)(() => Reveal(_focus))); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; int first = Math.Max(0, (-AutoScrollPosition.Y - 4) / Cell.Height) * Columns, last = Math.Min(_doc.PageCount - 1, first + (ClientSize.Height / Cell.Height + 2) * Columns - 1); var need = new List<int>(); int pad = LogicalToDeviceUnits(8);
            for (int i = first; i <= last; i++)
            {
                var c = CellAt(i); bool sel = _sel.Contains(i); if (sel) using (var b = new SolidBrush(SystemColors.Highlight)) g.FillRectangle(b, Rectangle.Inflate(c, -2, -2)); var s = _doc.GetPageSize(i); float k = _size / Math.Max(s.Width, s.Height); var r = new Rectangle(c.X + (c.Width - (int)(s.Width * k)) / 2, c.Y + pad + (_size - (int)(s.Height * k)) / 2, Math.Max(1, (int)(s.Width * k)), Math.Max(1, (int)(s.Height * k)));
                g.FillRectangle(Brushes.White, r); if (_thumbs.TryGetValue(i, out var bmp)) g.DrawImage(bmp, r); else if (!_failed.Contains(i)) need.Add(i); g.DrawRectangle(Pens.DimGray, r); var label = _doc.GetPageLabel(i); var num = (i + 1).ToString(); if (!string.IsNullOrEmpty(label) && label != num) num = label + " (" + num + ")";
                TextRenderer.DrawText(g, num, Font, new Rectangle(c.X, c.Bottom - LogicalToDeviceUnits(24), c.Width, LogicalToDeviceUnits(20)), sel ? SystemColors.HighlightText : ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis); if (i == _focus && Focused) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(c, -4, -4));
            }
            if (_drag && _insert >= 0) { bool end = _insert > 0 && _insert % Columns == 0 && _insert / Columns > (_pointer.Y - 4 - AutoScrollPosition.Y) / Cell.Height; var c = end ? CellAt(_insert - 1) : CellAt(_insert); int x = end ? c.Right : c.Left; using (var p = new Pen(Color.Orange, LogicalToDeviceUnits(3))) g.DrawLine(p, x, c.Top + 4, x, c.Bottom - 4); }
            _wanted = need.ToArray(); if (need.Count > 0) Work();
            if (_thumbs.Count > 300) foreach (var k in _thumbs.Keys.Where(k => k < first - 60 || k > last + 60).ToArray()) { _thumbs[k]?.Dispose(); _thumbs.Remove(k); }
        }
        private void Work()
        {
            if (_busy || _wanted.Length == 0) return; _busy = true; int page = _wanted[0], gen = _gen, size = _size; var s = _doc.GetPageSize(page); float k = size / Math.Max(s.Width, s.Height); var px = new Rectangle(0, 0, Math.Max(1, (int)(s.Width * k)), Math.Max(1, (int)(s.Height * k)));
            ThreadPool.QueueUserWorkItem(_ => { Bitmap b = null; try { b = _doc.Render(page, k, px, 0, RenderFlags.Default, CancellationToken.None); } catch (Exception) { /* shown as an empty page */ } if (!IsHandleCreated || IsDisposed) { b?.Dispose(); return; } Kit.Post(this, () => { _busy = false; if (gen != _gen || size != _size) b?.Dispose(); else if (b == null) _failed.Add(page); else { if (_thumbs.TryGetValue(page, out var o)) o?.Dispose(); _thumbs[page] = b; } Invalidate(); }); });
        }
        private Point _pointer; private int _added = -1; // the page this Ctrl+press added: dragging it copies just that page
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); Focus(); int i = Hit(e.Location); _down = e.Location; _pressed = _added = -1; _toggle = false; if (i < 0) { if (ModifierKeys == Keys.None) { _sel.Clear(); Raise(); } return; }
            if ((ModifierKeys & Keys.Shift) != 0) { if ((ModifierKeys & Keys.Control) == 0) _sel.Clear(); for (int p = Math.Min(i, _anchor); p <= Math.Max(i, _anchor); p++) _sel.Add(p); } else if ((ModifierKeys & Keys.Control) != 0) { if (_sel.Contains(i)) { _pressed = i; _toggle = true; } else { _sel.Add(i); _added = i; } _anchor = i; } else { if (_sel.Contains(i)) _pressed = i; else { _sel.Clear(); _sel.Add(i); } _anchor = i; }
            _focus = i; Raise();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e); if (e.Button != MouseButtons.Left || _sel.Count == 0) return; _pointer = e.Location; if (!_drag && Math.Abs(e.X - _down.X) + Math.Abs(e.Y - _down.Y) > 8 && Hit(_down) >= 0) { _drag = true; _scroll.Start(); if (_added >= 0) { _sel.Clear(); _sel.Add(_added); Raise(); } } if (_drag) { DragCursor(); _insert = InsertAt(e.Location); Invalidate(); }
        }
        private void DragCursor() => Cursor = (ModifierKeys & Keys.Control) != 0 ? Ui.CopyCursor : Cursors.SizeAll;
        protected override void OnKeyUp(KeyEventArgs e) { if (_drag) DragCursor(); base.OnKeyUp(e); }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e); _scroll.Stop(); Cursor = Cursors.Default; if (_drag) { _drag = false; int to = _insert; _insert = -1; var s = Selected; Invalidate(); bool same = s.Length > 0 && s[s.Length - 1] - s[0] == s.Length - 1 && to >= s[0] && to <= s[s.Length - 1] + 1; if (to >= 0 && s.Length > 0) if ((ModifierKeys & Keys.Control) != 0) Copied?.Invoke(s, to); else if (!same) Moved?.Invoke(s, to); } else if (_pressed >= 0 && _toggle) { _sel.Remove(_pressed); Raise(); } else if (_pressed >= 0) { _sel.Clear(); _sel.Add(_pressed); Raise(); } _pressed = -1;
        }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (_drag && !Capture) { _drag = false; _scroll.Stop(); Cursor = Cursors.Default; Invalidate(); } }
        protected override void OnMouseWheel(MouseEventArgs e) { if ((ModifierKeys & Keys.Control) != 0) { _size = Math.Max(LogicalToDeviceUnits(70), Math.Min(LogicalToDeviceUnits(420), _size + Math.Sign(e.Delta) * LogicalToDeviceUnits(30))); _gen++; Clear(null); Measure(); Reveal(_focus); Invalidate(); return; } base.OnMouseWheel(e); }
        protected override bool IsInputKey(Keys k) { switch (k & Keys.KeyCode) { case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down: case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown: return true; } return base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (_drag) { DragCursor(); return; } int n = _focus, rows = Math.Max(1, ClientSize.Height / Cell.Height); switch (e.KeyCode) { case Keys.Left: n--; break; case Keys.Right: n++; break; case Keys.Up: n -= Columns; break; case Keys.Down: n += Columns; break; case Keys.Home: n = 0; break; case Keys.End: n = _doc.PageCount - 1; break; case Keys.PageUp: n -= rows * Columns; break; case Keys.PageDown: n += rows * Columns; break; case Keys.Space: if (!_sel.Remove(_focus)) _sel.Add(_focus); Raise(); return; default: return; }
            n = Math.Max(0, Math.Min(_doc.PageCount - 1, n));
            if (e.Alt && Selected.Length > 0 && (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)) { var s = Selected; int to = e.KeyCode == Keys.Left ? s[0] - 1 : s[s.Length - 1] + 2; if (to >= 0 && to <= _doc.PageCount) Moved?.Invoke(s, to); return; } // move with the keyboard
            _focus = n; if (e.Shift) { _sel.Clear(); for (int p = Math.Min(n, _anchor); p <= Math.Max(n, _anchor); p++) _sel.Add(p); } else if (!e.Control) { _sel.Clear(); _sel.Add(n); _anchor = n; } Reveal(n); Raise(); e.Handled = true;
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) { _scroll.Dispose(); Clear(null); } base.Dispose(disposing); }
    }
}
