using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Leafline.App.Tools;
using Leafline.Core;

namespace Leafline.App.Dialogs
{
    /// <summary>Side-by-side view of two documents with a list of differences.</summary>
    internal sealed class CompareWindow : Form
    {
        private readonly List<PageDifference> _d; private readonly ListBox _list = new ListBox(); private readonly Side _l, _r;
        public static void Start(IAppHost h)
        {
            var a = h.Document; var f = Kit.AskOpen(h, "Compare \"" + Kit.BaseName(a) + "\" with the newer or changed file", Kit.PdfFilter); if (f == null) return;
            var x = PageOps.Probe(h, f[0], h.Window); if (x == null) return;
            using (var b = PdfEngine.Open(x.Path, x.Password))
            {
                IReadOnlyList<PageDifference> d = null; if (!h.RunWithProgress("Comparing documents", (p, ct) => d = PdfEngine.Compare(a, b, p, ct))) return;
                if (d.Count == 0) { Kit.Info(h, "Compare documents", "No differences were found."); return; }
                using (var w = new CompareWindow(h, a, b, Kit.BaseName(a), Path.GetFileNameWithoutExtension(f[0]), d)) w.ShowDialog(h.Window);
            }
        }
        internal CompareWindow(IAppHost h, IPdfDocument a, IPdfDocument b, string na, string nb, IReadOnlyList<PageDifference> d)
        {
            _d = d.ToList(); AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Font = SystemFonts.MessageBoxFont; Name = "CompareWindow"; ShowIcon = false; ShowInTaskbar = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            Text = "Compare documents – " + _d.Count + (_d.Count == 1 ? " page differs" : " pages differ");
            var wa = Screen.FromControl(h.Window).WorkingArea; ClientSize = new Size(wa.Width * 8 / 10, wa.Height * 8 / 10); MinimumSize = new Size(600, 400);
            var t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2 }; t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 230)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize)); t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label L(string s) => new Label { Text = s, AutoSize = true, Padding = new Padding(4, 6, 4, 6), UseMnemonic = false }; t.Controls.Add(L("Differences"), 0, 0); t.Controls.Add(L("Old: " + na), 1, 0); t.Controls.Add(L("New: " + nb), 2, 0);
            _list.Dock = DockStyle.Fill; _list.IntegralHeight = false; _list.Name = "DifferenceList"; _list.AccessibleName = "Differences"; _list.DrawMode = DrawMode.OwnerDrawVariable;
            _list.MeasureItem += (s, e) => e.ItemHeight = _list.Font.Height * 3 + 10;
            _list.DrawItem += (s, e) =>
            {
                if (e.Index < 0) return; e.DrawBackground();
                TextRenderer.DrawText(e.Graphics, _list.Items[e.Index].ToString(), _list.Font, Rectangle.Inflate(e.Bounds, -4, -4), e.ForeColor, TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix); e.DrawFocusRectangle();
            };
            foreach (var x in _d) _list.Items.Add((x.PageA < 0 ? "New page " + (x.PageB + 1) : x.PageB < 0 ? "Page " + (x.PageA + 1) + " removed" : x.PageA == x.PageB ? "Page " + (x.PageA + 1) : "Page " + (x.PageA + 1) + " → " + (x.PageB + 1)) + "\n" + x.Summary);
            _l = new Side(Color.FromArgb(90, 230, 60, 60)) { Dock = DockStyle.Fill, AccessibleName = "Old page", Name = "OldPage" }; _r = new Side(Color.FromArgb(90, 40, 170, 80)) { Dock = DockStyle.Fill, AccessibleName = "New page", Name = "NewPage" };
            _l.Moved += () => _r.Follow(_l); _r.Moved += () => _l.Follow(_r); t.Controls.Add(_list, 0, 1); t.Controls.Add(_l, 1, 1); t.Controls.Add(_r, 2, 1); Controls.Add(t);
            _list.SelectedIndexChanged += (s, e) => { if (_list.SelectedIndex < 0) return; var x = _d[_list.SelectedIndex]; _l.Show(a, x.PageA, x.RectsA); _r.Show(b, x.PageB, x.RectsB); };
            Shown += (s, e) => _list.SelectedIndex = 0; Theme.Apply(this); _l.BackColor = _r.BackColor = Theme.Current.Canvas; KeyPreview = true; KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        }

        private sealed class Side : ScrollableControl
        {
            private IPdfDocument _doc; private int _page = -1, _gen, _w; private RectangleF[] _marks; private Bitmap _bmp; private readonly Color _c; private bool _follow; public event Action Moved;
            public Side(Color c) { _c = c; DoubleBuffered = true; ResizeRedraw = true; AutoScroll = true; BackColor = SystemColors.ControlDark; TabStop = true; SetStyle(ControlStyles.Selectable, true); }
            public void Show(IPdfDocument d, int page, RectangleF[] m) { _doc = d; _page = page; _marks = m; AutoScrollPosition = Point.Empty; Render(); }
            public void Follow(Side o) { if (_follow) return; _follow = true; AutoScrollPosition = new Point(0, -o.AutoScrollPosition.Y); Invalidate(); _follow = false; }
            protected override void OnScroll(ScrollEventArgs e) { base.OnScroll(e); Invalidate(); if (!_follow) Moved?.Invoke(); }
            protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Invalidate(); if (!_follow) Moved?.Invoke(); }
            protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
            protected override void OnClientSizeChanged(EventArgs e) { base.OnClientSizeChanged(e); if (_doc != null && _page >= 0 && Math.Abs(ClientSize.Width - 12 - _w) > SystemInformation.VerticalScrollBarWidth + 2) Render(); }
            private void Render()
            {
                int gen = ++_gen; _bmp?.Dispose(); _bmp = null; if (_page < 0) { AutoScrollMinSize = Size.Empty; Invalidate(); return; }
                var s = _doc.GetPageSize(_page); _w = Math.Max(50, Width - SystemInformation.VerticalScrollBarWidth - 12); float k = _w / s.Width; int h = Math.Max(1, (int)(s.Height * k)), page = _page, w = _w; var doc = _doc; AutoScrollMinSize = new Size(0, h + 12); Invalidate();
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Bitmap b = null; try { b = doc.Render(page, k, new Rectangle(0, 0, w, h), 0, RenderFlags.Default, default); } catch (Exception) { /* window closed, or the page cannot be drawn */ }
                    Kit.Post(this, () => { if (gen == _gen) { _bmp = b; Invalidate(); } else b?.Dispose(); });
                });
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; if (_page < 0) { TextRenderer.DrawText(g, "No matching page", Font, ClientRectangle, Theme.Current.Text); return; }
                var s = _doc.GetPageSize(_page); float k = _w / s.Width; g.TranslateTransform(6, 6 + AutoScrollPosition.Y); g.FillRectangle(Brushes.White, 0, 0, _w, s.Height * k); if (_bmp != null) g.DrawImage(_bmp, 0, 0, _bmp.Width, _bmp.Height);
                using (var b = new SolidBrush(_c)) foreach (var r in _marks ?? new RectangleF[0]) g.FillRectangle(b, r.X * k - 1, r.Y * k - 1, r.Width * k + 2, r.Height * k + 2);
            }
            protected override void Dispose(bool disposing) { if (disposing) { _gen++; _bmp?.Dispose(); } base.Dispose(disposing); }
        }
    }
}
