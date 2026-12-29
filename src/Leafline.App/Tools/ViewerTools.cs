using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Tools
{
    internal abstract class ToolBase : IViewerTool
    {
        protected IAppHost Host; protected IDocumentView View; protected int Page = -1; protected bool Dragging; protected PointF Start, Now;
        public abstract string Name { get; }
        public virtual Cursor Cursor => Cursors.Cross;
        public string Hint;
        protected IPdfDocument Doc => View.Document;
        public static bool Keep(IAppHost h) => h.Settings.Get("tool.keep", "0") == "1";

        public virtual void Activate(IAppHost host, IDocumentView view) { Host = host; View = view; if (Hint != null) host.SetStatus(Hint); }
        public virtual void Deactivate() { Dragging = false; InPlaceEditor.CommitActive(); if (Hint != null) Host.SetStatus(""); InvalidateAll(); }
        protected void Repaint() { if (Page >= 0) View.InvalidatePage(Page); }
        protected void InvalidateAll() { if (Page >= 0 && !View.Canvas.IsDisposed) View.InvalidatePage(Page); }
        /// <summary>Tolerance in points for a number of screen pixels.</summary>
        protected float Tol(float px = 5) => px / Math.Max(0.01f, View.PageToClient(Math.Max(0, Page), new RectangleF(0, 0, 100, 100)).Width / 100f);
        protected static bool Shift => (Control.ModifierKeys & Keys.Shift) != 0;
        /// <summary>One use finished: back to Select unless "keep tool selected" is on.</summary>
        protected void Finished() { if (!Keep(Host) && ReferenceEquals(View.Tool, this)) View.Tool = null; }
        protected PdfAnnotation Create(PdfAnnotation a, bool select = true)
        {
            a.Page = Page; if (a.Author == null) a.Author = Host.Settings.UserName; a.Modified = DateTime.Now;
            var stored = Doc.Annotations.Add(a);
            if (select && !Keep(Host)) AnnotationSelection.For(View).Set(stored);
            return stored;
        }

        public virtual bool MouseDown(PageHit hit, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || !hit.IsValid) return false;
            if (InPlaceEditor.IsOpen) { InPlaceEditor.CommitActive(); return true; }
            Page = hit.Page; Start = Now = Geo.Clamp(hit.Point, Doc.GetPageSize(Page)); Dragging = true; Repaint(); return true;
        }
        public virtual bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (!Dragging) return false;
            Now = Geo.Clamp(hit.Point, Doc.GetPageSize(Page)); Repaint(); return true;
        }
        public virtual bool MouseUp(PageHit hit, MouseEventArgs e)
        {
            if (!Dragging) return false;
            Dragging = false; Repaint(); Kit.Try(Host, Released); return true;
        }
        protected virtual void Released() { }
        public virtual bool DoubleClick(PageHit hit, MouseEventArgs e) => true;
        public virtual bool KeyDown(KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Escape) return false;
            if (Dragging) { Dragging = false; Repaint(); } else View.Tool = null;
            return true;
        }
        public virtual void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { }
    }

    /// <summary>Drag over text to mark it. On pages without text it marks the dragged rectangle.</summary>
    internal sealed class MarkupTool : ToolBase
    {
        private readonly AnnotationKind _kind; private RectangleF[] _quads = new RectangleF[0]; private int _anchor = -1;
        public MarkupTool(AnnotationKind kind) { _kind = kind; Hint = kind == AnnotationKind.Redaction ? "Drag over text to mark it for redaction. Nothing is removed until you apply redactions." : "Drag over text. Esc ends the tool."; }
        public override string Name => Kit.Describe(_kind);
        public override Cursor Cursor => Cursors.IBeam;
        public override bool MouseDown(PageHit hit, MouseEventArgs e)
        {
            if (!base.MouseDown(hit, e)) return false;
            _quads = new RectangleF[0]; _anchor = Dragging ? Doc.Text.GetCharIndexAt(Page, Start, Tol(6)) : -1; return true;
        }
        public override bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (!base.MouseMove(hit, e)) return false;
            if (_anchor < 0) _quads = Doc.Text.GetCharCount(Page) == 0 ? new[] { Geo.Rect(Start, Now) } : new RectangleF[0];
            if (_anchor < 0 && Doc.Text.GetCharCount(Page) > 0) { _anchor = Doc.Text.GetCharIndexAt(Page, Now, Tol(6)); if (_anchor < 0) return true; }
            if (_anchor >= 0)
            {
                int end = Doc.Text.GetCharIndexAt(Page, Now, Tol(40)); if (end < 0) return true;
                _quads = Doc.Text.GetRects(Page, Math.Min(_anchor, end), Math.Abs(end - _anchor) + 1);
            }
            Repaint(); return true;
        }
        protected override void Released()
        {
            var q = _quads.Where(r => r.Width > 0.5f && r.Height > 0.5f).ToArray(); _quads = new RectangleF[0];
            if (q.Length == 0) return;
            Create(MarkupActions.Build(Host, _kind, Page, q, _anchor >= 0 ? null : ""), false); Finished();
        }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            if (Dragging && page == Page && _quads.Length > 0) Ghost.Draw(g, MarkupActions.Build(Host, _kind, page, _quads, ""), toClient);
        }
    }

    internal static class MarkupActions
    {
        public static PdfAnnotation Build(IAppHost host, AnnotationKind kind, int page, RectangleF[] quads, string contents)
        {
            var a = new PdfAnnotation { Kind = kind, Page = page, Quads = quads, Bounds = quads.Aggregate(RectangleF.Union), Author = host.Settings.UserName, Contents = contents, Modified = DateTime.Now };
            ToolStyle.Load(host.Settings, ToolStyle.KeyFor(kind)).ApplyTo(a); return a;
        }
        /// <summary>Marks the selected text, or starts the drag tool when nothing is selected.</summary>
        public static void Run(IAppHost host, AnnotationKind kind)
        {
            var view = host.View; var sel = view.TextSelection;
            if (sel == null || sel.IsEmpty) { view.Tool = new MarkupTool(kind); return; }
            using (view.Document.BeginEdit(Kit.Describe(kind)))
                foreach (var span in sel.Spans) if (span.Rects != null && span.Rects.Length > 0) view.Document.Annotations.Add(Build(host, kind, span.Page, span.Rects, null));
            sel.Clear();
        }
    }

    /// <summary>Rectangle, ellipse, line, arrow and redaction area.</summary>
    internal sealed class ShapeTool : ToolBase
    {
        private readonly AnnotationKind _kind;
        public ShapeTool(AnnotationKind kind) { _kind = kind; Hint = IsLine ? "Drag to draw. Shift keeps the line at 45 degree steps." : "Drag to draw. Shift keeps the sides equal."; }
        private bool IsLine => _kind == AnnotationKind.Line || _kind == AnnotationKind.Arrow;
        public override string Name => Kit.Describe(_kind);
        private PdfAnnotation Current()
        {
            var end = Shift && _kind != AnnotationKind.Redaction ? Geo.Snap(Start, Now, IsLine) : Now;
            var a = new PdfAnnotation { Kind = _kind, Page = Page }; ToolStyle.Load(Host.Settings, ToolStyle.KeyFor(_kind)).ApplyTo(a);
            if (IsLine) { a.Strokes = new List<PointF[]> { new[] { Start, end } }; a.Bounds = Geo.BoundsOf(a.Strokes[0], a.BorderWidth); }
            else a.Bounds = Geo.Rect(Start, end);
            if (_kind == AnnotationKind.Redaction) a.Quads = new[] { a.Bounds };
            return a;
        }
        protected override void Released() { if (Geo.Dist(Start, Now) < Tol(4)) return; Create(Current()); Finished(); }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { if (Dragging && page == Page) Ghost.Draw(g, Current(), toClient); }
    }

    /// <summary>Polygon and connected lines: click the corners, double-click or Enter to finish.</summary>
    internal sealed class PolyTool : ToolBase
    {
        private readonly AnnotationKind _kind; private readonly List<PointF> _pts = new List<PointF>();
        public PolyTool(AnnotationKind kind) { _kind = kind; Hint = "Click each corner. Double-click or press Enter to finish; Backspace removes the last corner."; }
        public override string Name => Kit.Describe(_kind);
        public override bool MouseDown(PageHit hit, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return false;
            if (!hit.IsValid || (_pts.Count > 0 && hit.Page != Page)) return true;
            Page = hit.Page; Now = Geo.Clamp(hit.Point, Doc.GetPageSize(Page)); if (Shift && _pts.Count > 0) Now = Geo.Snap(_pts[_pts.Count - 1], Now, true);
            if (_kind == AnnotationKind.Polygon && _pts.Count > 2 && Geo.Dist(_pts[0], Now) < Tol(8)) { Complete(); return true; }
            if (_pts.Count == 0 || Geo.Dist(_pts[_pts.Count - 1], Now) > Tol(3)) _pts.Add(Now);
            Repaint(); return true;
        }
        public override bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (_pts.Count == 0) return false;
            if (hit.Page == Page) { Now = hit.Point; if (Shift) Now = Geo.Snap(_pts[_pts.Count - 1], Now, true); Repaint(); }
            return true;
        }
        public override bool MouseUp(PageHit hit, MouseEventArgs e) => e.Button == MouseButtons.Left;
        public override bool DoubleClick(PageHit hit, MouseEventArgs e) { Complete(); return true; }
        private void Complete()
        {
            int min = _kind == AnnotationKind.Polygon ? 3 : 2; if (_pts.Count < min) return;
            var pts = _pts.ToArray(); _pts.Clear(); Repaint();
            Kit.Try(Host, () => { Create(Make(pts)); Finished(); });
        }
        private PdfAnnotation Make(PointF[] pts)
        {
            var a = new PdfAnnotation { Kind = _kind, Page = Page, Strokes = new List<PointF[]> { pts } }; ToolStyle.Load(Host.Settings, ToolStyle.KeyFor(_kind)).ApplyTo(a);
            a.Bounds = Geo.BoundsOf(pts, a.BorderWidth); return a;
        }
        public override bool KeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter) { Complete(); return true; }
            if (e.KeyCode == Keys.Back && _pts.Count > 0) { _pts.RemoveAt(_pts.Count - 1); Repaint(); return true; }
            if (e.KeyCode == Keys.Escape && _pts.Count > 0) { _pts.Clear(); Repaint(); return true; }
            return base.KeyDown(e);
        }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            if (page != Page || _pts.Count == 0) return;
            var a = Make(_pts.Concat(new[] { Now }).ToArray()); a.Kind = AnnotationKind.PolyLine; Ghost.Draw(g, a, toClient);
            Ghost.Handle(g, Ghost.Pt(toClient, _pts[0]));
        }
    }

    /// <summary>Freehand drawing. Strokes drawn within two seconds of each other join one drawing.</summary>
    internal sealed class InkTool : ToolBase
    {
        private readonly List<PointF> _pts = new List<PointF>(); private PdfAnnotation _last; private DateTime _lastTime;
        public InkTool() { Hint = "Draw freehand. Strokes drawn in quick succession become one drawing. Esc ends the tool."; }
        public override string Name => "Drawing";
        public override bool MouseDown(PageHit hit, MouseEventArgs e) { if (!base.MouseDown(hit, e)) return false; _pts.Clear(); if (Dragging) _pts.Add(Start); return true; }
        public override bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (!base.MouseMove(hit, e)) return false;
            if (_pts.Count == 0 || Geo.Dist(_pts[_pts.Count - 1], Now) >= Tol(1.5f)) _pts.Add(Now); return true;
        }
        private PdfAnnotation Make(PointF[] pts)
        {
            var a = new PdfAnnotation { Kind = AnnotationKind.Ink, Page = Page, Strokes = new List<PointF[]> { pts } }; ToolStyle.Load(Host.Settings, ToolStyle.KeyFor(AnnotationKind.Ink)).ApplyTo(a);
            a.FillColor = null; a.Bounds = Geo.BoundsOf(pts, a.BorderWidth); return a;
        }
        protected override void Released()
        {
            if (_pts.Count == 0) return;
            var pts = Smooth(_pts); _pts.Clear();
            if (_last != null && _last.Page == Page && (DateTime.UtcNow - _lastTime).TotalSeconds < 2)
            {
                var cur = Doc.Annotations.GetPage(Page).FirstOrDefault(a => a.Id == _last.Id);
                if (cur?.Strokes != null) { cur = Geo.Copy(cur); cur.Strokes.Add(pts); cur.Bounds = RectangleF.Union(cur.Bounds, Geo.BoundsOf(pts, cur.BorderWidth)); Doc.Annotations.Update(cur); _lastTime = DateTime.UtcNow; return; }
            }
            _last = Create(Make(pts), false); _lastTime = DateTime.UtcNow; // stays active: a drawing usually needs several strokes
        }
        public static PointF[] Smooth(List<PointF> p)
        {
            if (p.Count < 4) return p.ToArray();
            var r = p.ToArray();
            for (int i = 1; i < p.Count - 1; i++) r[i] = new PointF((p[i - 1].X + 2 * p[i].X + p[i + 1].X) / 4, (p[i - 1].Y + 2 * p[i].Y + p[i + 1].Y) / 4);
            return r;
        }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { if (Dragging && page == Page && _pts.Count > 0) Ghost.Draw(g, Make(_pts.ToArray()), toClient); }
    }

    /// <summary>Rubs out parts of freehand drawings only.</summary>
    internal sealed class EraserTool : ToolBase
    {
        private readonly List<PointF> _trail = new List<PointF>(); private const float RadiusPx = 9; private float _radius;
        public EraserTool() { Hint = "Drag over a freehand drawing to erase parts of it."; }
        public override string Name => "Eraser";
        public override bool MouseDown(PageHit hit, MouseEventArgs e) { if (!base.MouseDown(hit, e)) return false; _trail.Clear(); _radius = Tol(RadiusPx); if (Dragging) _trail.Add(Start); return true; }
        public override bool MouseMove(PageHit hit, MouseEventArgs e) { if (!base.MouseMove(hit, e)) return false; _trail.Add(Now); return true; }
        protected override void Released()
        {
            var ink = Doc.Annotations.GetPage(Page).Where(a => a.Kind == AnnotationKind.Ink && !a.Locked && a.Strokes != null).ToList();
            var changes = new List<PdfAnnotation>();
            foreach (var a in ink)
            {
                var strokes = Erase(a.Strokes, _trail, _radius, out bool changed); if (!changed) continue;
                var c = Geo.Copy(a); c.Strokes = strokes; if (strokes.Count > 0) c.Bounds = Geo.BoundsOf(strokes.SelectMany(s => s), a.BorderWidth); changes.Add(c);
            }
            _trail.Clear(); if (changes.Count == 0) return;
            using (Doc.BeginEdit("Erase")) foreach (var c in changes) if (c.Strokes.Count == 0) Doc.Annotations.Delete(c.Id); else Doc.Annotations.Update(c);
        }
        public static List<PointF[]> Erase(List<PointF[]> strokes, List<PointF> trail, float radius, out bool changed)
        {
            changed = false; var result = new List<PointF[]>();
            bool Rubbed(PointF p)
            {
                if (trail.Count == 1) return Geo.Dist(trail[0], p) <= radius;
                for (int i = 1; i < trail.Count; i++) if (Geo.SegDist(p, trail[i - 1], trail[i]) <= radius) return true;
                return false;
            }
            foreach (var s in strokes)
            {
                // Long segments are divided so the gap has the size of the eraser.
                var dense = new List<PointF>(); if (s.Length > 0) dense.Add(s[0]);
                for (int i = 1; i < s.Length; i++)
                {
                    int n = Math.Max(1, (int)Math.Ceiling(Geo.Dist(s[i - 1], s[i]) / Math.Max(0.5f, radius / 3)));
                    for (int k = 1; k <= n; k++) dense.Add(new PointF(s[i - 1].X + (s[i].X - s[i - 1].X) * k / n, s[i - 1].Y + (s[i].Y - s[i - 1].Y) * k / n));
                }
                var cur = new List<PointF>(); bool cut = false; var parts = new List<PointF[]>();
                foreach (var p in dense) if (Rubbed(p)) { cut = true; if (cur.Count > 1) parts.Add(cur.ToArray()); cur.Clear(); } else cur.Add(p);
                if (cur.Count > 1) parts.Add(cur.ToArray());
                if (cut) { changed = true; result.AddRange(parts); } else result.Add(s);
            }
            return result;
        }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            if (!Dragging || page != Page) return;
            float r = _radius * Ghost.Scale(toClient);
            using (var b = new SolidBrush(Color.FromArgb(200, 255, 255, 255))) foreach (var p in _trail) { var c = Ghost.Pt(toClient, p); g.FillEllipse(b, c.X - r, c.Y - r, 2 * r, 2 * r); }
            var n = Ghost.Pt(toClient, Now); g.DrawEllipse(Pens.Gray, n.X - r, n.Y - r, 2 * r, 2 * r);
        }
    }

    internal sealed class NoteTool : ToolBase
    {
        public NoteTool() { Hint = "Click where the note should go."; }
        public override string Name => "Note";
        protected override void Released()
        {
            var a = new PdfAnnotation { Kind = AnnotationKind.Note, Contents = "" }; ToolStyle.Load(Host.Settings, ToolStyle.KeyFor(a.Kind)).ApplyTo(a);
            a.Bounds = Geo.Clamp(new RectangleF(Now.X, Now.Y - 20, 20, 20), Doc.GetPageSize(Page)); var s = Create(a); Finished(); NotePopup.Open(Host, View, s);
        }
    }

    /// <summary>Text box, callout and plain typed text (Fill and Sign).</summary>
    internal sealed class TextTool : ToolBase
    {
        public enum Mode { Box, Callout, Typed }
        private readonly Mode _mode; private readonly string _preset;
        public TextTool(Mode mode, string preset = null)
        {
            _mode = mode; _preset = preset;
            Hint = mode == Mode.Box ? "Drag a box, then type. Ctrl+Enter or a click outside finishes." : mode == Mode.Callout ? "Press on the thing you want to point at, drag to where the text goes, then type." : "Click where the text should go, then type.";
        }
        public override string Name => _mode == Mode.Box ? "Text box" : _mode == Mode.Callout ? "Callout" : "Add text";
        public override Cursor Cursor => _mode == Mode.Callout ? Cursors.Cross : Cursors.IBeam;
        private string StyleKey => _mode == Mode.Box ? "style.freetext" : _mode == Mode.Callout ? "style.callout" : "style.fill";
        protected override void Released()
        {
            var style = ToolStyle.Load(Host.Settings, StyleKey); var page = Page; var size = Doc.GetPageSize(page); RectangleF box; var tip = Start;
            if (_mode == Mode.Callout)
            {
                var at = Geo.Dist(Start, Now) < Tol(8) ? new PointF(Start.X + 50, Start.Y - 50) : Now;
                box = Geo.Clamp(new RectangleF(at.X, at.Y - 15, 150, 36), size);
            }
            else if (_mode == Mode.Box && Geo.Dist(Start, Now) >= Tol(6)) { box = Geo.Rect(Start, Now); box.Width = Math.Max(20, box.Width); box.Height = Math.Max(style.FontSize * 1.4f, box.Height); }
            else box = Geo.Clamp(new RectangleF(Start.X, Start.Y - style.FontSize * 0.7f, _mode == Mode.Box ? 150 : 20, style.FontSize * 1.4f), size);
            InPlaceEditor.Open(View, page, box, _preset, style, _mode == Mode.Typed, true, (text, r, st) =>
            {
                if (text.Trim().Length == 0) return;
                Kit.Try(Host, () =>
                {
                    st.Save(Host.Settings, StyleKey); Page = page;
                    var a = new PdfAnnotation { Kind = _mode == Mode.Callout ? AnnotationKind.Callout : AnnotationKind.FreeText, Contents = text, Bounds = Geo.Clamp(r, size) }; st.ApplyTo(a);
                    if (_mode == Mode.Typed) { a.BorderWidth = 0; a.FillColor = null; }
                    if (_mode == Mode.Callout) a.Strokes = new List<PointF[]> { Leader(tip, a.Bounds) };
                    Create(a);
                });
            }, Finished);
        }
        public static PointF[] Leader(PointF tip, RectangleF box)
        {
            bool right = tip.X > box.Right, left = tip.X < box.Left; float my = box.Top + box.Height / 2;
            if (!left && !right) { bool up = tip.Y < box.Top; var e = new PointF(box.Left + box.Width / 2, up ? box.Top : box.Bottom); return new[] { tip, new PointF(e.X, e.Y + (up ? -12 : 12)), e }; }
            var edge = new PointF(left ? box.Left : box.Right, my); return new[] { tip, new PointF(edge.X + (left ? -12 : 12), my), edge };
        }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            if (!Dragging || page != Page) return;
            if (_mode == Mode.Box) Ghost.Dashed(g, toClient(Geo.Rect(Start, Now)));
            if (_mode == Mode.Callout) using (var p = new Pen(Color.Gray, 1.5f)) { var tip = Ghost.Pt(toClient, Start); var n = Ghost.Pt(toClient, Now); g.DrawLine(p, n, tip); if (n != tip) Ghost.Head(g, p, n, tip); }
        }
    }

    /// <summary>Places a prepared annotation with one click (centred), or into a dragged box.</summary>
    internal sealed class PlaceTool : ToolBase
    {
        private readonly PdfAnnotation _template; private readonly SizeF _size; private readonly string _name; private bool _over;
        public PlaceTool(string name, PdfAnnotation template, SizeF size) { _name = name; _template = template; _size = size; Hint = "Click to place. Drag to choose the size. Esc ends the tool."; }
        public override string Name => _name;
        private RectangleF Box(PointF at)
        {
            var page = Doc.GetPageSize(Page); float k = Math.Min(1, Math.Min(page.Width * 0.9f / _size.Width, page.Height * 0.9f / _size.Height));
            if (!Dragging && !_placing || Geo.Dist(Start, Now) < Tol(6)) return Geo.Clamp(new RectangleF(at.X - _size.Width * k / 2, at.Y - _size.Height * k / 2, _size.Width * k, _size.Height * k), page);
            float s = Math.Max(Math.Abs(Now.X - Start.X) / _size.Width, Math.Abs(Now.Y - Start.Y) / _size.Height); // keep the shape's proportions
            return new RectangleF(Now.X < Start.X ? Start.X - _size.Width * s : Start.X, Now.Y < Start.Y ? Start.Y - _size.Height * s : Start.Y, _size.Width * s, _size.Height * s);
        }
        private bool _placing;
        private PdfAnnotation At(PointF p) => Geo.Remap(_template, new RectangleF(PointF.Empty, _size), Box(p));
        public override bool MouseMove(PageHit hit, MouseEventArgs e)
        {
            if (base.MouseMove(hit, e)) return true;
            if (_over && hit.Page != Page) { Repaint(); _over = false; }
            if (hit.IsValid) { Page = hit.Page; Now = hit.Point; _over = true; Repaint(); }
            return false;
        }
        protected override void Released() { _placing = true; try { Create(At(Now)); } finally { _placing = false; } Finished(); }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient) { if (page == Page && (_over || Dragging)) { var a = At(Now); a.Opacity *= 0.7f; Ghost.Draw(g, a, toClient); } }
    }

    internal sealed class LinkTool : ToolBase
    {
        public LinkTool() { Hint = "Drag a rectangle for the new link, or click an existing link to edit it."; }
        public override string Name => "Link";
        protected override void Released()
        {
            if (Geo.Dist(Start, Now) < Tol(5))
            {
                var old = Doc.Annotations.GetPage(Page).LastOrDefault(x => x.Kind == AnnotationKind.Link && x.Bounds.Contains(Now));
                if (old != null) CommentActions.EditLink(Host, View, old); return;
            }
            var a = new PdfAnnotation { Kind = AnnotationKind.Link, Bounds = Geo.Rect(Start, Now), BorderWidth = 0, Color = Color.FromArgb(0, 90, 200) };
            if (Dialogs.CommentDialogs.Link(Host, View, a)) { Create(a, false); Finished(); }
        }
        public override void PaintOverlay(Graphics g, int page, Func<RectangleF, RectangleF> toClient)
        {
            foreach (var a in AnnotationCache.Get(Doc, page)) if (a.Kind == AnnotationKind.Link) Ghost.Dashed(g, toClient(a.Bounds));
            if (Dragging && page == Page) Ghost.Dashed(g, toClient(Geo.Rect(Start, Now)));
        }
    }
}
