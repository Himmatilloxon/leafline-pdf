using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Tools
{
    public sealed class CommentsPane : ISidePane
    {
        public string Title => "Comments";
        public string Icon => "comments";
        public Control CreateControl(IAppHost host) => new CommentsPaneControl(host);
        internal static string OneLine(string s, int max)
        {
            s = string.Join(" ", (s ?? "").Split(new[] { '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries)); return s.Length > max ? s.Substring(0, max - 1) + "…" : s;
        }
    }

    internal sealed class CommentsPaneControl : UserControl
    {
        private sealed class Row
        {
            public PdfAnnotation A; public int Depth; public string Header;
            public override string ToString() => Header ?? (Depth > 0 ? "Reply, " : "") + Kit.Describe(A.Kind) + ", page " + (A.Page + 1) + ", " + (A.Author ?? "no author") + ": " + CommentsPane.OneLine(A.Contents, 300) + (A.ReviewStatus == null ? "" : ", " + A.ReviewStatus);
        }
        private readonly IAppHost _host; private IPdfDocument _doc; private IDocumentView _view; private CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly Dictionary<int, List<PdfAnnotation>> _pages = new Dictionary<int, List<PdfAnnotation>>(); private bool _filling, _loading; private int _total;
        private readonly TextBox _search = new TextBox(); private readonly ComboBox _sort = Combo("Sort by", "Page", "Author", "Newest first", "Type"), _type = Combo("Show type", "All types"), _status = Combo("Show status", "Any status", "No status", "Accepted", "Rejected", "Completed", "Cancelled"), _author = Combo("Show author", "All authors");
        private readonly ListBox _list = new ListBox(); private readonly Label _count = new Label(); private readonly System.Windows.Forms.Timer _delay = new System.Windows.Forms.Timer { Interval = 150 };

        private static ComboBox Combo(string name, params string[] items) { var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, AccessibleName = name, Name = name.Replace(" ", ""), Margin = new Padding(3) }; c.Items.AddRange(items); c.SelectedIndex = 0; return c; }

        public CommentsPaneControl(IAppHost host)
        {
            _host = host; Name = "CommentsPane"; AccessibleName = "Comments"; Font = SystemFonts.MessageBoxFont;
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(3) }; top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            _search.Dock = DockStyle.Fill; _search.Name = "CommentSearch"; _search.AccessibleName = "Search comments"; Cue(_search, "Search comments"); top.Controls.Add(_search, 0, 0); top.SetColumnSpan(_search, 2);
            top.Controls.Add(_sort, 0, 1); top.Controls.Add(_type, 1, 1); top.Controls.Add(_status, 0, 2); top.Controls.Add(_author, 1, 2);
            _count.Dock = DockStyle.Bottom; _count.AutoSize = false; _count.Height = LogicalToDeviceUnits(24); _count.TextAlign = ContentAlignment.MiddleLeft; _count.Padding = new Padding(4, 0, 0, 0);
            _list.Dock = DockStyle.Fill; _list.DrawMode = DrawMode.OwnerDrawVariable; _list.IntegralHeight = false; _list.BorderStyle = BorderStyle.None; _list.Name = "CommentList"; _list.AccessibleName = "Comments"; _list.HorizontalScrollbar = false;
            _list.MeasureItem += (s, e) => { if (e.Index >= 0 && e.Index < _list.Items.Count) e.ItemHeight = Math.Min(255, ((Row)_list.Items[e.Index]).Header != null ? _list.Font.Height + 8 : _list.Font.Height * 3 + 10); };
            _list.DrawItem += DrawRow; _list.Resize += (s, e) => _list.Invalidate();
            Controls.Add(_list); Controls.Add(top); Controls.Add(_count);
            _delay.Tick += (s, e) => { _delay.Stop(); Fill(); };
            _search.TextChanged += (s, e) => { _delay.Stop(); _delay.Start(); }; foreach (var c in new[] { _sort, _type, _status, _author }) c.SelectedIndexChanged += (s, e) => { if (!_filling) Fill(); };
            _list.SelectedIndexChanged += (s, e) => { if (!_filling) GoToSelected(); };
            _list.DoubleClick += (s, e) => { if (Selected != null) Kit.Try(_host, () => CommentActions.Open(_host, _view, Selected)); };
            _list.KeyDown += ListKey; _list.MouseDown += (s, e) => { if (e.Button == MouseButtons.Right) { int i = _list.IndexFromPoint(e.Location); if (i >= 0) _list.SelectedIndex = i; } };
            var menu = new ContextMenuStrip(); menu.Opening += (s, e) =>
            {
                menu.Items.Clear(); var a = Selected; if (a == null) { e.Cancel = true; return; } foreach (var i in Items(a)) menu.Items.Add(i);
            }; menu.Items.Add("-"); _list.ContextMenuStrip = menu;
            _host.ActiveDocumentChanged += Attach; AnnotationSelection.AnyChanged += SelectionChanged; Attach(null, null);
        }

        private IEnumerable<ToolStripItem> Items(PdfAnnotation a)
        {
            bool can = (_doc.Permissions & PdfPermissions.Annotate) != 0; var doc = _doc;
            ToolStripMenuItem I(string t, Action act, bool on) => new ToolStripMenuItem(t, null, (s, e) => Kit.Try(_host, act)) { Enabled = on };
            yield return I("Open", () => CommentActions.Open(_host, _view, a), true); yield return I("Reply…   R", () => CommentActions.Reply(_host, doc, a), can);
            var st = new ToolStripMenuItem("Set Status") { Enabled = can && a.ReplyToId == null };
            foreach (var x in new[] { null, "Accepted", "Rejected", "Completed", "Cancelled" }) st.DropDownItems.Add(new ToolStripMenuItem(x ?? "None", null, (s, e) => Kit.Try(_host, () => CommentActions.SetStatus(doc, a, x, _host.Settings.UserName))) { Checked = x == a.ReviewStatus }); yield return st;
            yield return I("Copy Text", () => { if (!string.IsNullOrEmpty(a.Contents)) Clipboard.SetText(a.Contents); }, !string.IsNullOrEmpty(a.Contents)); yield return I("Delete", () => { if (Kit.ConfirmSigned(_host)) doc.Annotations.Delete(a.Id); }, can && !a.Locked);
        }
        private void ListKey(object sender, KeyEventArgs e)
        {
            var a = Selected; if (a == null || e.Control || e.Alt) return; bool can = (_doc.Permissions & PdfPermissions.Annotate) != 0;
            if (e.KeyCode == Keys.R && can) { e.SuppressKeyPress = true; Kit.Try(_host, () => CommentActions.Reply(_host, _doc, a)); }
            else if (e.KeyCode == Keys.Delete && can && !a.Locked) { e.Handled = true; Kit.Try(_host, () => { if (Kit.ConfirmSigned(_host)) _doc.Annotations.Delete(a.Id); }); }
            else if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Kit.Try(_host, () => CommentActions.Open(_host, _view, a)); }
        }
        private PdfAnnotation Selected => (_list.SelectedItem as Row)?.A;

        private void Attach(object sender, EventArgs e)
        {
            var view = _host.View; if (ReferenceEquals(view, _view) && view != null && ReferenceEquals(view.Document, _doc)) return;
            if (_doc != null) _doc.Changed -= DocChanged; _view = view; _doc = view?.Document; if (_doc != null) _doc.Changed += DocChanged; Reload(null);
        }
        private void DocChanged(object sender, DocumentChangedEventArgs e)
        {
            if (e.Kind != ChangeKind.Annotations && e.Kind != ChangeKind.Structure && e.Kind != ChangeKind.Reloaded) return;
            Kit.Post(this, () => { if (ReferenceEquals(sender, _doc)) Reload(e.Kind == ChangeKind.Annotations ? e.Pages : null); });
        }

        /// <summary>Pages still to be read. Kept when a change interrupts the reading, so that quick changes on several pages all arrive.</summary>
        private readonly SortedSet<int> _todo = new SortedSet<int>();
        private void Reload(int[] only)
        {
            _cts.Cancel(); _cts = new CancellationTokenSource(); var ct = _cts.Token; var doc = _doc;
            if (only == null) { _pages.Clear(); _todo.Clear(); _loading = doc != null; } if (doc == null) { Fill(); return; }
            _todo.UnionWith(only ?? Enumerable.Range(0, doc.PageCount)); var pages = _todo.ToArray();
            Task.Run(() =>
            {
                var part = new Dictionary<int, List<PdfAnnotation>>(); var next = DateTime.UtcNow.AddMilliseconds(120);
                void Flush(bool last) { var p = part; part = new Dictionary<int, List<PdfAnnotation>>(); Kit.Post(this, () => { if (ct.IsCancellationRequested) return; _todo.ExceptWith(p.Keys); foreach (var kv in p) if (kv.Value.Count > 0) _pages[kv.Key] = kv.Value; else _pages.Remove(kv.Key); if (last) { _loading = false; _todo.Clear(); } Fill(); }); }
                try
                {
                    foreach (int p in pages) { ct.ThrowIfCancellationRequested(); part[p] = AnnotationCache.Get(doc, p).Where(a => a.Kind != AnnotationKind.Link && a.Kind != AnnotationKind.Popup && a.Kind != AnnotationKind.Widget).ToList(); if (DateTime.UtcNow > next) { Flush(false); next = DateTime.UtcNow.AddMilliseconds(500); } }
                    Flush(true);
                }
                catch (OperationCanceledException) { }
                catch (Exception) { Flush(true); } // closed while loading, or an unreadable page
            }, ct);
        }

        private void Fill()
        {
            if (IsDisposed) return; _filling = true;
            try
            {
                var all = _pages.OrderBy(k => k.Key).SelectMany(k => k.Value).ToList(); var ids = new HashSet<string>(all.Select(a => a.Id));
                var roots = all.Where(a => a.ReplyToId == null || !ids.Contains(a.ReplyToId)).ToList(); var replies = all.Where(a => a.ReplyToId != null && ids.Contains(a.ReplyToId)).ToLookup(a => a.ReplyToId); _total = roots.Count;
                Options(_type, "All types", roots.Select(a => Kit.Describe(a.Kind))); Options(_author, "All authors", all.Select(a => a.Author).Where(a => !string.IsNullOrEmpty(a)));
                var q = _search.Text.Trim(); bool Has(PdfAnnotation a) => ((a.Contents ?? "") + "\n" + a.Author).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0 || replies[a.Id].Any(Has); bool By(PdfAnnotation a) => a.Author == (string)_author.SelectedItem || replies[a.Id].Any(By);
                var show = roots.Where(a => (q.Length == 0 || Has(a)) && (_type.SelectedIndex <= 0 || Kit.Describe(a.Kind) == (string)_type.SelectedItem) && (_author.SelectedIndex <= 0 || By(a)) && (_status.SelectedIndex <= 0 || (_status.SelectedIndex == 1 ? a.ReviewStatus == null : a.ReviewStatus == (string)_status.SelectedItem)));
                Func<PdfAnnotation, string> group;
                switch (_sort.SelectedIndex)
                {
                    case 1: show = show.OrderBy(a => a.Author, StringComparer.CurrentCultureIgnoreCase); group = a => string.IsNullOrEmpty(a.Author) ? "No author" : a.Author; break;
                    case 2: show = show.OrderByDescending(a => a.Modified ?? DateTime.MinValue); group = a => a.Modified?.ToString("D") ?? "No date"; break;
                    case 3: show = show.OrderBy(a => Kit.Describe(a.Kind)); group = a => Kit.Describe(a.Kind); break;
                    default: show = show.OrderBy(a => a.Page).ThenBy(a => a.Bounds.Top); group = a => "Page " + (a.Page + 1); break;
                }
                var rows = new List<object>(); string last = null; int n = 0;
                void Thread(PdfAnnotation a, int depth) { rows.Add(new Row { A = a, Depth = depth }); if (depth < 20) foreach (var r in replies[a.Id].OrderBy(x => x.Modified)) Thread(r, depth + 1); }
                foreach (var a in show) { var g = group(a); if (g != last) { rows.Add(new Row { Header = g }); last = g; } Thread(a, 0); n++; }
                var keep = Selected?.Id; int top = _list.TopIndex; _list.BeginUpdate(); _list.Items.Clear(); _list.Items.AddRange(rows.ToArray());
                if (keep != null) _list.SelectedIndex = rows.FindIndex(r => ((Row)r).A?.Id == keep); if (rows.Count > 0) _list.TopIndex = Math.Min(top, rows.Count - 1); _list.EndUpdate();
                _count.Text = _doc == null ? "" : _loading ? "Reading comments…" : _total == 0 ? "This document has no comments." : n == _total ? _total + (_total == 1 ? " comment" : " comments") : n + " of " + _total + " comments";
            }
            finally { _filling = false; }
        }
        private static void Options(ComboBox c, string first, IEnumerable<string> items)
        {
            var want = new[] { first }.Concat(items.Distinct().OrderBy(x => x)).ToArray(); if (want.SequenceEqual(c.Items.Cast<string>())) return;
            var old = c.SelectedItem; c.Items.Clear(); c.Items.AddRange(want); int i = Array.IndexOf(want, (string)old); c.SelectedIndex = Math.Max(0, i);
        }

        private void GoToSelected()
        {
            var a = Selected; if (a == null || _view == null) return; var root = a;
            for (int i = 0; i < 20 && root.ReplyToId != null; i++) { var p = _pages.TryGetValue(a.Page, out var l) ? l.FirstOrDefault(x => x.Id == root.ReplyToId) : null; if (p == null) break; root = p; }
            Kit.Try(_host, () => { _view.GoTo(root.Page, root.Bounds); if (_view.Tool != null) _view.Tool = null; AnnotationSelection.For(_view).Set(root); });
        }
        private void SelectionChanged(object sender, EventArgs e)
        {
            if (_view == null || !ReferenceEquals(sender, AnnotationSelection.For(_view)) || _list.Focused) return;
            var id = ((AnnotationSelection)sender).Items.FirstOrDefault()?.Id; int i = id == null ? -1 : _list.Items.Cast<Row>().ToList().FindIndex(r => r.A?.Id == id);
            _filling = true; try { _list.SelectedIndex = i; } finally { _filling = false; }
        }

        private void DrawRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _list.Items.Count) return; var row = (Row)_list.Items[e.Index]; var g = e.Graphics; var r = e.Bounds; int lh = _list.Font.Height;
            bool sel = (e.State & DrawItemState.Selected) != 0 && row.A != null; var back = sel ? SystemColors.Highlight : _list.BackColor; var fore = sel ? SystemColors.HighlightText : _list.ForeColor;
            using (var b = new SolidBrush(back)) g.FillRectangle(b, r); const TextFormatFlags F = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            var dim = sel ? fore : Color.FromArgb((fore.R * 2 + back.R) / 3, (fore.G * 2 + back.G) / 3, (fore.B * 2 + back.B) / 3);
            using (var bold = new Font(_list.Font, FontStyle.Bold))
            {
                if (row.Header != null) { TextRenderer.DrawText(g, row.Header, bold, new Rectangle(r.X + 6, r.Y + 4, r.Width - 8, lh), dim, F); return; }
                int x = r.X + 8 + row.Depth * LogicalToDeviceUnits(14); using (var b = new SolidBrush(row.A.Color)) g.FillRectangle(b, x, r.Y + 6, LogicalToDeviceUnits(4), r.Height - 12); x += LogicalToDeviceUnits(10); int w = r.Right - x - 6;
                var when = row.A.Modified?.ToString("g") ?? ""; int tw = TextRenderer.MeasureText(when, _list.Font).Width; var name = string.IsNullOrEmpty(row.A.Author) ? "No author" : row.A.Author;
                TextRenderer.DrawText(g, name, bold, new Rectangle(x, r.Y + 4, Math.Max(20, w - tw), lh), fore, F); TextRenderer.DrawText(g, when, _list.Font, new Rectangle(r.Right - tw - 4, r.Y + 4, tw, lh), dim, F);
                var body = (row.Depth > 0 ? "Reply" : Kit.Describe(row.A.Kind)) + (row.A.ReviewStatus == null ? "" : "  ·  " + row.A.ReviewStatus) + (row.A.Locked ? "  ·  Locked" : "");
                TextRenderer.DrawText(g, body, _list.Font, new Rectangle(x, r.Y + 5 + lh, w, lh), dim, F); TextRenderer.DrawText(g, CommentsPane.OneLine(row.A.Contents, 300), _list.Font, new Rectangle(x, r.Y + 5 + 2 * lh, w, lh), fore, F);
            }
            e.DrawFocusRectangle();
        }
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, string l);
        internal static void Cue(TextBox t, string text) { if (t.IsHandleCreated) SendMessage(t.Handle, 0x1501, (IntPtr)1, text); t.HandleCreated += (s, e) => SendMessage(t.Handle, 0x1501, (IntPtr)1, text); }
        protected override void Dispose(bool disposing) { if (disposing) { _cts.Cancel(); _delay.Dispose(); _host.ActiveDocumentChanged -= Attach; AnnotationSelection.AnyChanged -= SelectionChanged; if (_doc != null) _doc.Changed -= DocChanged; } base.Dispose(disposing); }
    }
}
