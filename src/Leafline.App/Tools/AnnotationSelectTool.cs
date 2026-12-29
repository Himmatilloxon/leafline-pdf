using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Tools
{
    /// <summary>Annotations per page, kept until the document reports a change.</summary>
    internal static class AnnotationCache
    {
        private sealed class Entry
        {
            public readonly Dictionary<int, IReadOnlyList<PdfAnnotation>> Pages = new Dictionary<int, IReadOnlyList<PdfAnnotation>>(); public int Version;
            public void Changed(object sender, DocumentChangedEventArgs e)
            {
                if (e.Kind == ChangeKind.Saved || e.Kind == ChangeKind.Metadata || e.Kind == ChangeKind.Outline || e.Kind == ChangeKind.Attachments) return;
                lock (Pages) { Version++; if (e.Pages == null || e.Kind == ChangeKind.Structure || e.Kind == ChangeKind.Reloaded) Pages.Clear(); else foreach (var p in e.Pages) Pages.Remove(p); }
            }
        }
        private static readonly ConditionalWeakTable<IPdfDocument, Entry> Table = new ConditionalWeakTable<IPdfDocument, Entry>();
        public static IReadOnlyList<PdfAnnotation> Get(IPdfDocument doc, int page)
        {
            var e = Table.GetValue(doc, d => { var n = new Entry(); d.Changed += n.Changed; return n; });
            int version;
            lock (e.Pages) { if (e.Pages.TryGetValue(page, out var l)) return l; version = e.Version; }
            var list = doc.Annotations.GetPage(page);
            lock (e.Pages) if (version == e.Version) e.Pages[page] = list;
            return list;
        }
    }

    /// <summary>Selected annotations of one view. All of them are on the same page.</summary>
    internal sealed class AnnotationSelection
    {
        private static readonly ConditionalWeakTable<IDocumentView, AnnotationSelection> Table = new ConditionalWeakTable<IDocumentView, AnnotationSelection>();
        public static AnnotationSelection For(IDocumentView view) => Table.GetValue(view, v => new AnnotationSelection(v));
        public static event EventHandler AnyChanged;

        private readonly IDocumentView _view; private readonly List<string> _ids = new List<string>();
        private AnnotationSelection(IDocumentView view) { _view = view; }
        public int Page { get; private set; } = -1;
        public bool IsEmpty => _ids.Count == 0;
        public bool Contains(string id) => _ids.Contains(id);
        public List<PdfAnnotation> Items
        {
            get
            {
                if (_ids.Count == 0 || Page < 0 || Page >= _view.Document.PageCount) return new List<PdfAnnotation>();
                return AnnotationCache.Get(_view.Document, Page).Where(a => _ids.Contains(a.Id)).ToList();
            }
        }
        public void Set(PdfAnnotation a) { int old = Page; _ids.Clear(); Page = a.Page; _ids.Add(a.Id); Raise(old); }
        public void Toggle(PdfAnnotation a) { if (a.Page != Page) { Set(a); return; } if (!_ids.Remove(a.Id)) _ids.Add(a.Id); Raise(Page); }
        public void Clear() { if (_ids.Count == 0) return; _ids.Clear(); Raise(Page); }
        private void Raise(int old)
        {
            if (old >= 0 && old != Page) _view.InvalidatePage(old);
            if (Page >= 0) _view.InvalidatePage(Page);
            AnyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Default tool: select, move, resize, nudge, delete and open existing comments. Everything else is left to the viewer.</summary>
    public sealed class AnnotationSelectTool : IDefaultTool
    {
        private IAppHost _host; private IDocumentView _view; private AnnotationSelection _sel;
        private PdfAnnotation _pressed; private int _page = -1, _handle = -1; private PointF _start; private bool _moved, _capturing; private Point _startClient;
        private List<PdfAnnotation> _before = new List<PdfAnnotation>(), _after = new List<PdfAnnotation>();
        private Cursor _cursor;

        public string Name => "Select";
        public Cursor Cursor => _cursor;
        private IPdfDocument Doc => _view.Document;
        private bool CanEdit => (Doc.Permissions & PdfPermissions.Annotate) != 0;

        public void Activate(IAppHost host, IDocumentView view) { _host = host; _view = view; _sel = AnnotationSelection.For(view); }
        public void Deactivate() { _capturing = false; _before.Clear(); _after.Clear(); _cursor = null; }

        private float Tol(int page, float px) => px / Math.Max(0.01f, _view.PageToClient(page, new RectangleF(0, 0, 100, 100)).Width / 100f);

        internal static PdfAnnotation HitTest(IPdfDocument doc, int page, PointF p, float tol, bool links)
        {
            var list = AnnotationCache.Get(doc, page);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var a = list[i];
                if (a.ReplyToId != null || (a.Kind == AnnotationKind.Link && !links)) continue;
                if (Geo.Hit(a, p, tol)) return a;
            }
            return null;
        }

        private static bool Movable(PdfAnnotation a) => !a.Locked && !Geo.IsMarkup(a.Kind) && !(a.Kind == AnnotationKind.Redaction && a.Quads != null && a.Quads.Length > 1);
        private static bool Resizable(PdfAnnotation a) => Movable(a) && a.Kind != AnnotationKind.Note && a.Kind != AnnotationKind.FileAttachment;

        /// <summary>Handle positions in page space: corners and edges, or the vertices of lines and polygons.</summary>
        private static PointF[] Handles(PdfAnnotation a)
        {
            if (!Resizable(a)) return new PointF[0];
            if (Geo.IsVertexKind(a.Kind)) return a.Strokes != null && a.Strokes.Count > 0 ? a.Strokes[0] : new PointF[0];
            var b = CommentGeometry.TextBoxOf(a); float cx = b.Left + b.Width / 2, cy = b.Top + b.Height / 2;
            var h = new List<PointF> { new PointF(b.Left, b.Top), new PointF(cx, b.Top), new PointF(b.Right, b.Top), new PointF(b.Right, cy), new PointF(b.Right, b.Bottom), new PointF(cx, b.Bottom), new PointF(b.Left, b.Bottom), new PointF(b.Left, cy) };
            if (a.Kind == AnnotationKind.Callout && a.Strokes != null && a.Strokes.Count > 0 && a.Strokes[0].Length > 0) h.Add(a.Strokes[0][0]);
            return h.ToArray();
        }
        private int HandleAt(PageHit hit)
        {
            if (_sel.IsEmpty || hit.Page != _sel.Page || !CanEdit) return -1;
            var items = _sel.Items; if (items.Count != 1) return -1;
            var h = Handles(items[0]); float tol = Tol(hit.Page, 7);
            for (int i = h.Length - 1; i >= 0; i--) if (Math.Abs(h[i].X - hit.Point.X) <= tol && Math.Abs(h[i].Y - hit.Point.Y) <= tol) return i;
            return -1;
        }

        public bool MouseDown(PageHit hit, MouseEventArgs e)
        {
            if (InPlaceEditor.IsOpen) InPlaceEditor.CommitActive();
            _pressed = null; _capturing = false; _moved = false; _startClient = e.Location;
            if (!hit.IsValid) { if (e.Button == MouseButtons.Left) _sel.Clear(); return false; }
            int handle = e.Button == MouseButtons.Left ? HandleAt(hit) : -1;
            var a = handle >= 0 ? _sel.Items[0] : HitTest(Doc, hit.Page, hit.Point, Tol(hit.Page, 4), e.Button == MouseButtons.Right);
            if (a == null) { if (e.Button == MouseButtons.Left) _sel.Clear(); return false; }
            if (e.Button == MouseButtons.Right) { if (!_sel.Contains(a.Id)) _sel.Set(a); return false; }
            if (e.Button != MouseButtons.Left) return false;
            if (Doc.Forms.HasForm && Doc.Forms.HitTest(hit.Page, hit.Point) != null) return false;
            _pressed = a; _page = hit.Page; _start = hit.Point; _handle = handle;
            if (Geo.IsMarkup(a.Kind)) return false; // the viewer may start a text selection; a plain click selects the mark on release
            bool multi = (Control.ModifierKeys & (Keys.Shift | Keys.Control)) != 0;
            if (handle < 0) { if (multi) _sel.Toggle(a); else if (!_sel.Contains(a.Id)) _sel.Set(a); }
            _capturing = true; _before = CanEdit ? _sel.Items.Where(x => handle >= 0 || Movable(x)).ToList() : new List<PdfAnnotation>(); _after = new List<PdfAnnotation>();
            return true;
        }

        public bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (!_capturing)
            {
                if (_pressed != null && e.Button == MouseButtons.Left) return false;
                Cursor c = null;
                if (hit.IsValid && e.Button == MouseButtons.None)
                {
                    int h = HandleAt(hit);
                    if (h >= 0) c = HandleCursor(_sel.Items[0], h);
                    else { var a = HitTest(Doc, hit.Page, hit.Point, Tol(hit.Page, 4), false); if (a != null && !Geo.IsMarkup(a.Kind)) c = _sel.Contains(a.Id) && Movable(a) && CanEdit ? Cursors.SizeAll : Cursors.Hand; }
                }
                _cursor = c; return c != null;
            }
            if (!_moved && Math.Abs(e.X - _startClient.X) < 4 && Math.Abs(e.Y - _startClient.Y) < 4) return true;
            _moved = true; var size = Doc.GetPageSize(_page); float dx = hit.Point.X - _start.X, dy = hit.Point.Y - _start.Y;
            if (_handle >= 0 && _before.Count == 1) _after = new List<PdfAnnotation> { Resize(_before[0], _handle, Geo.Clamp(hit.Point, size), size, (Control.ModifierKeys & Keys.Shift) != 0) };
            else if (_before.Count > 0)
            {
                var all = _before.Select(a => a.Bounds).Aggregate(RectangleF.Union);
                dx = Math.Max(-all.Left, Math.Min(size.Width - all.Right, dx)); dy = Math.Max(-all.Top, Math.Min(size.Height - all.Bottom, dy));
                _after = _before.Select(a => CommentGeometry.Move(a, dx, dy)).ToList();
            }
            _view.InvalidatePage(_page); return true;
        }

        private Cursor HandleCursor(PdfAnnotation a, int h)
        {
            if (Geo.IsVertexKind(a.Kind) || h == 8) return Cursors.Cross;
            int k = (h + (_view.ViewRotation / 45)) % 8;
            switch (k) { case 0: case 4: return Cursors.SizeNWSE; case 2: case 6: return Cursors.SizeNESW; case 1: case 5: return Cursors.SizeNS; default: return Cursors.SizeWE; }
        }

        private static PdfAnnotation Resize(PdfAnnotation a, int h, PointF p, SizeF page, bool keep)
        {
            if (Geo.IsVertexKind(a.Kind))
            {
                var c = Geo.Copy(a); var s = c.Strokes[0];
                if (keep && s.Length > 1) p = Geo.Snap(s[h == 0 ? 1 : h - 1], p, true);
                s[h] = p; c.Bounds = Geo.BoundsOf(s, a.BorderWidth); return c;
            }
            if (h == 8) { var c = Geo.Copy(a); var b0 = CommentGeometry.TextBoxOf(a); c.Strokes[0] = TextTool.Leader(p, b0); c.Bounds = CommentGeometry.CalloutBounds(c, b0); return c; }
            var b = CommentGeometry.TextBoxOf(a); float l = b.Left, t = b.Top, r = b.Right, m = b.Bottom; const float min = 4;
            if (h == 0 || h == 6 || h == 7) l = Math.Min(p.X, r - min); if (h == 2 || h == 3 || h == 4) r = Math.Max(p.X, l + min);
            if (h <= 2) t = Math.Min(p.Y, m - min); if (h >= 4 && h <= 6) m = Math.Max(p.Y, t + min);
            if ((keep || a.Kind == AnnotationKind.Stamp) && h % 2 == 0 && b.Width > 0 && b.Height > 0)
            {
                float s = Math.Max((r - l) / b.Width, (m - t) / b.Height);
                s = Math.Min(s, Math.Min((h == 0 || h == 6 ? r : page.Width - l) / b.Width, (h <= 2 ? m : page.Height - t) / b.Height)); // the whole object stays on the page
                float w = b.Width * s, hh = b.Height * s;
                if (h == 0 || h == 6) l = r - w; else r = l + w;
                if (h <= 2) t = m - hh; else m = t + hh;
            }
            var to = RectangleF.FromLTRB(l, t, r, m);
            if (a.Kind == AnnotationKind.Callout) { var c = Geo.Copy(a); c.Strokes = new List<PointF[]> { TextTool.Leader(a.Strokes[0][0], to) }; c.Bounds = CommentGeometry.CalloutBounds(c, to); return c; }
            return Geo.Remap(a, b, to);
        }

        public bool MouseUp(PageHit hit, MouseEventArgs e)
        {
            var pressed = _pressed; _pressed = null;
            if (!_capturing)
            {
                if (pressed != null && e.Button == MouseButtons.Left && Math.Abs(e.X - _startClient.X) < 4 && Math.Abs(e.Y - _startClient.Y) < 4) _sel.Set(pressed);
                return false;
            }
            _capturing = false; var changes = _after; _after = new List<PdfAnnotation>(); _before = new List<PdfAnnotation>();
            if (_moved && changes.Count > 0) Kit.Try(_host, () => Apply(changes, _handle >= 0 ? "Resize comment" : "Move comment"));
            _view.InvalidatePage(_page); return true;
        }

        private void Apply(List<PdfAnnotation> changes, string label)
        {
            if (!Kit.ConfirmSigned(_host)) return;
            using (Doc.BeginEdit(label)) foreach (var c in changes) { c.Modified = DateTime.Now; Doc.Annotations.Update(c); }
        }

        public bool DoubleClick(PageHit hit, MouseEventArgs e)
        {
            if (!hit.IsValid || e.Button != MouseButtons.Left) return false;
            var a = HitTest(Doc, hit.Page, hit.Point, Tol(hit.Page, 4), false); if (a == null) return false;
            _capturing = false; _pressed = null; _sel.Set(a); CommentActions.Open(_host, _view, a); return true;
        }

        public bool KeyDown(KeyEventArgs e)
        {
            if (_sel.IsEmpty) return false;
            var items = _sel.Items; if (items.Count == 0) { _sel.Clear(); return false; }
            float dx = 0, dy = 0, step = e.Shift ? 10 : 1;
            switch (e.KeyCode)
            {
                case Keys.Escape: _sel.Clear(); return true;
                case Keys.Delete: case Keys.Back: CommentActions.DeleteSelected(_host, _view); return true;
                case Keys.Enter: if (items.Count == 1) CommentActions.Open(_host, _view, items[0]); return true;
                case Keys.Tab:
                    var list = AnnotationCache.Get(Doc, _sel.Page).Where(a => a.ReplyToId == null && a.Kind != AnnotationKind.Link).ToList(); if (list.Count == 0) return false;
                    int i = list.FindIndex(a => a.Id == items[0].Id); _sel.Set(list[(i + (e.Shift ? list.Count - 1 : 1)) % list.Count]); return true;
                case Keys.Left: dx = -step; break; case Keys.Right: dx = step; break; case Keys.Up: dy = -step; break; case Keys.Down: dy = step; break;
                default: return false;
            }
            if (e.Control || e.Alt || !CanEdit) return false;
            var movable = items.Where(Movable).ToList(); if (movable.Count == 0) return false;
            // Arrows follow the screen even when the view is rotated.
            var d = new PointF(dx, dy); switch (_view.ViewRotation) { case 90: d = new PointF(dy, -dx); break; case 180: d = new PointF(-dx, -dy); break; case 270: d = new PointF(-dy, dx); break; }
            Kit.Try(_host, () => Apply(movable.Select(a => CommentGeometry.Move(a, d.X, d.Y)).ToList(), "Move comment")); return true;
        }

        public void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            ReadAloud.PaintWord(g, _view, page, toClient);
            if (page != _sel.Page || _sel.IsEmpty) return;
            if (_moved && _after.Count > 0) { foreach (var a in _after) { Ghost.Draw(g, a, toClient); Ghost.Dashed(g, toClient(a.Bounds)); } return; }
            foreach (var a in _sel.Items)
            {
                if (!Geo.IsVertexKind(a.Kind)) { var r = toClient(CommentGeometry.TextBoxOf(a)); r.Inflate(2, 2); Ghost.Dashed(g, r); }
                if (_sel.Items.Count == 1 && CanEdit) foreach (var h in Handles(a)) Ghost.Handle(g, Ghost.Pt(toClient, h));
            }
        }
    }

    internal static class CommentGeometry
    {
        /// <summary>The part of the annotation that the handles act on; for a callout the text box without the leader.</summary>
        public static RectangleF TextBoxOf(PdfAnnotation a) => a.Bounds;
        public static RectangleF CalloutBounds(PdfAnnotation a, RectangleF box) => box;

        public static PdfAnnotation Move(PdfAnnotation a, float dx, float dy)
        {
            if (a.Kind == AnnotationKind.Callout && a.Strokes != null && a.Strokes.Count > 0 && a.Strokes[0].Length > 0)
            {
                var c = Geo.Copy(a); var box = TextBoxOf(a); box.Offset(dx, dy); // the tip stays where it points
                c.Strokes = new List<PointF[]> { TextTool.Leader(a.Strokes[0][0], box) }; c.Bounds = CalloutBounds(c, box); return c;
            }
            var to = a.Bounds; to.Offset(dx, dy); return Geo.Remap(a, a.Bounds, to);
        }
    }
}
