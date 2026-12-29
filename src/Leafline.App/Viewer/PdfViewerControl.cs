using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    public enum ZoomMode { Custom, FitPage, FitWidth, FitVisible, FitHeight }
    public enum PageArrangement { Single, Continuous, TwoUp, TwoUpContinuous }

    /// <summary>Page view: arrangement, zoom, scrolling and history. Other parts: Rendering, Input, Selection, Forms.</summary>
    public sealed partial class PdfViewerControl : Control, IDocumentView
    {
        public const float MinZoom = 0.01f, MaxZoom = 64f;
        internal static readonly float[] Presets = { 0.01f, 0.05f, 0.1f, 0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f, 4f, 8f, 16f, 24f, 32f, 64f };
        static readonly float[] steps = { 0.01f, 0.02f, 0.05f, 0.1f, 0.125f, 0.25f, 0.333f, 0.5f, 0.667f, 0.75f, 1f, 1.25f, 1.5f, 2f, 3f, 4f, 6f, 8f, 12f, 16f, 24f, 32f, 48f, 64f };

        sealed class CanvasControl : Control
        {
            readonly PdfViewerControl o;
            public CanvasControl(PdfViewerControl owner)
            {
                o = owner; TabStop = true; Name = "PageCanvas"; AccessibleName = "Document page"; AccessibleRole = AccessibleRole.Document;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.Selectable, true);
            }
            protected override bool IsInputKey(Keys k) => (k & Keys.KeyCode) != Keys.Tab || o.HasFormFields;
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_MOUSEHWHEEL) { o.ScrollBy((short)((long)m.WParam >> 16) * o.Px(60) / 120.0, 0, false); m.Result = (IntPtr)1; return; }
                base.WndProc(ref m);
            }
            protected override AccessibleObject CreateAccessibilityInstance() => new Acc(this);
            sealed class Acc : ControlAccessibleObject
            {
                readonly CanvasControl c; public Acc(CanvasControl o) : base(o) { c = o; }
                public override string Value { get => "Page " + (c.o.CurrentPage + 1) + " of " + c.o.sizes.Length; set { } }
            }
        }

        readonly CanvasControl canvas;
        readonly ThinScrollBar vbar = new ThinScrollBar(true), hbar = new ThinScrollBar(false);
        readonly MainForm shell;
        public IPdfDocument Document { get; }
        public Control Canvas => canvas;

        // arrangement
        SizeF[] sizes = new SizeF[0]; int[] rowFirst, rowOf; double[] rowTop; float[] rowHeight; double contentWidthPts; float maxPageWidth;
        PageArrangement arrangement = PageArrangement.Continuous; bool cover; int rotation; bool presentation;
        ZoomMode zoomMode = ZoomMode.FitWidth; float zoom = 1; int current; double scrollX, scrollY;
        PageColorMode colors;

        internal event Action ViewChanged;   // page, zoom, arrangement or scroll position
        internal event Action SelectionChanged;

        internal PdfViewerControl(IPdfDocument doc, MainForm owner)
        {
            Document = doc; shell = owner; canvas = new CanvasControl(this); Name = "Viewer"; AccessibleName = "Page view"; TabStop = false;
            SetStyle(ControlStyles.Selectable, false); SetStyle(ControlStyles.ContainerControl, true);
            Controls.Add(canvas); Controls.Add(vbar); Controls.Add(hbar);
            vbar.Scrolled += v => { StopAnimation(); scrollY = v; Scrolled(true); };
            hbar.Scrolled += v => { StopAnimation(); scrollX = v; Scrolled(true); };
            vbar.Describe = () => "Page " + (current + 1) + " of " + sizes.Length;
            selection = new Selection(this);
            canvas.Paint += (s, e) => PaintCanvas(e);
            canvas.Resize += (s, e) => CanvasResized();
            WireInput();
            doc.Changed += DocumentChanged;
            defaultTool = Features.CreateDefaultTool();
            ReadSizes();
        }
        internal void ActivateDefaultTool() { try { defaultTool?.Activate(shell, this); } catch (Exception e) { defaultTool = null; shell.ShowError(e.Message); } }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ReadLabels(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Document.Changed -= DocumentChanged;
                CloseEditor(false);
                try { tool?.Deactivate(); } catch { }
                try { defaultTool?.Deactivate(); } catch { }
                RenderWorker.Stop(this);
                BitmapCache.Shared.RemoveWhere(this, e => true);
                animation.Dispose(); settle.Dispose(); auto.Dispose(); edge.Dispose(); menu?.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------- layout ----------
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int b = presentation ? 0 : this.Px(14);
            vbar.Visible = hbar.Visible = !presentation;
            canvas.SetBounds(0, 0, Math.Max(1, Width - b), Math.Max(1, Height - b));
            vbar.SetBounds(Width - b, 0, b, Math.Max(0, Height - b)); hbar.SetBounds(0, Height - b, Math.Max(0, Width - b), b);
        }
        SizeF SizeOf(int page)
        {
            SizeF s; try { s = Document.GetPageSize(page); } catch (PdfException) { s = SizeF.Empty; }
            return s.Width > 0.5f && s.Height > 0.5f ? s : new SizeF(612, 792);
        }
        const int EagerSizes = 3000;
        void ReadSizes()
        {
            int n = Document.PageCount; var all = new SizeF[n]; int eager = Math.Min(n, EagerSizes);
            for (int i = 0; i < eager; i++) all[i] = SizeOf(i);
            for (int i = eager; i < n; i++) all[i] = all[0];
            if (current >= n) current = Math.Max(0, n - 1);
            sizes = all; Arrange();
            if (n > eager)
            {
                // The page count is untrusted input: do not let a huge one hold up opening.
                System.Threading.Tasks.Task.Run(() =>
                {
                    var full = (SizeF[])all.Clone();
                    try { for (int i = eager; i < n; i++) { if (IsDisposed) return; full[i] = SizeOf(i); } } catch { return; }
                    this.Post(() => { if (sizes == all) { var at = Snapshot(); sizes = full; Arrange(); Restore(at); } });
                });
            }
        }
        bool TwoUp => arrangement == PageArrangement.TwoUp || arrangement == PageArrangement.TwoUpContinuous;
        bool Continuous => arrangement == PageArrangement.Continuous || arrangement == PageArrangement.TwoUpContinuous;
        SizeF Shown(int page) { var s = sizes[page]; return rotation % 180 == 0 ? s : new SizeF(s.Height, s.Width); }
        void Arrange()
        {
            int n = sizes.Length; var firsts = new List<int>(); rowOf = new int[n];
            for (int i = 0; i < n;)
            {
                int count = !TwoUp || (cover && i == 0) || i == n - 1 ? 1 : 2;
                for (int k = 0; k < count; k++) rowOf[i + k] = firsts.Count;
                firsts.Add(i); i += count;
            }
            rowFirst = firsts.ToArray(); rowTop = new double[firsts.Count + 1]; rowHeight = new float[firsts.Count]; maxPageWidth = 1;
            for (int r = 0; r < firsts.Count; r++)
            {
                for (int p = rowFirst[r]; p < RowEnd(r); p++) { var s = Shown(p); rowHeight[r] = Math.Max(rowHeight[r], s.Height); maxPageWidth = Math.Max(maxPageWidth, s.Width); }
                rowTop[r + 1] = rowTop[r] + rowHeight[r];
            }
            contentWidthPts = TwoUp ? 2.0 * maxPageWidth : maxPageWidth;
        }
        int RowEnd(int r) => r + 1 < rowFirst.Length ? rowFirst[r + 1] : sizes.Length;
        int EdgeGap => presentation ? 0 : this.Px(10);
        int PageGap => presentation ? 0 : this.Px(10);
        /// <summary>Pixels per point.</summary>
        double Px1 => zoom * DeviceDpi / 72.0;
        int ViewW => canvas.ClientSize.Width;
        int ViewH => canvas.ClientSize.Height;
        double RowWidthPts => Continuous ? contentWidthPts : TwoUp ? 2.0 * RowPages(rowOf[current]).Max(p => Shown(p).Width) : Shown(current).Width;
        IEnumerable<int> RowPages(int r) => Enumerable.Range(rowFirst[r], RowEnd(r) - rowFirst[r]);
        double ContentWidth => Math.Max(ViewW, RowWidthPts * Px1 + 2 * EdgeGap + (TwoUp ? PageGap : 0));
        double RowsHeight => Continuous ? rowTop[rowFirst.Length] * Px1 + (rowFirst.Length - 1) * (double)PageGap : rowHeight[rowOf[current]] * Px1;
        double ContentHeight => Math.Max(ViewH, RowsHeight + 2 * EdgeGap);

        struct Box { public double X, Y; public int W, H; }
        /// <summary>Page rectangle in content pixels.</summary>
        Box PageBox(int page)
        {
            double k = Px1; var s = Shown(page); int r = rowOf[page];
            var b = new Box { W = Math.Max(1, (int)Math.Round(s.Width * k)), H = Math.Max(1, (int)Math.Round(s.Height * k)) };
            double slack = Math.Max(0, (ViewH - RowsHeight - 2 * EdgeGap) / 2);
            b.Y = Math.Floor(EdgeGap + slack + (Continuous ? rowTop[r] * k + r * (double)PageGap : 0) + (rowHeight[r] - s.Height) * k / 2);
            double mid = ContentWidth / 2;
            if (!TwoUp) b.X = Math.Floor(mid - b.W / 2.0);
            else
            {
                bool right = page > rowFirst[r] || (cover && page == 0);
                b.X = Math.Floor(right ? mid + PageGap / 2.0 : mid - PageGap / 2.0 - b.W);
            }
            return b;
        }
        Rectangle PageClient(int page)
        {
            var b = PageBox(page);
            return new Rectangle((int)Math.Max(-1e9, Math.Min(1e9, b.X - Math.Floor(scrollX))), (int)Math.Max(-1e9, Math.Min(1e9, b.Y - Math.Floor(scrollY))), b.W, b.H);
        }
        void VisibleRange(out int first, out int last)
        {
            if (sizes.Length == 0) { first = 0; last = -1; return; }
            int r0, r1;
            if (!Continuous) r0 = r1 = rowOf[current];
            else
            {
                r0 = RowAt(scrollY); r1 = r0;
                while (r1 + 1 < rowFirst.Length && RowY(r1 + 1) < scrollY + ViewH) r1++;
            }
            first = rowFirst[r0]; last = RowEnd(r1) - 1;
        }
        double RowY(int r) => EdgeGap + rowTop[r] * Px1 + r * (double)PageGap;
        int RowAt(double y)
        {
            int lo = 0, hi = rowFirst.Length - 1;
            while (lo < hi) { int m = (lo + hi + 1) / 2; if (RowY(m) <= y) lo = m; else hi = m - 1; }
            return lo;
        }

        // ---------- coordinates ----------
        PointF Rotate(int page, PointF p)
        {
            var s = sizes[page];
            switch (rotation) { case 90: return new PointF(s.Height - p.Y, p.X); case 180: return new PointF(s.Width - p.X, s.Height - p.Y); case 270: return new PointF(p.Y, s.Width - p.X); default: return p; }
        }
        PointF Unrotate(int page, PointF p)
        {
            var s = sizes[page];
            switch (rotation) { case 90: return new PointF(p.Y, s.Height - p.X); case 180: return new PointF(s.Width - p.X, s.Height - p.Y); case 270: return new PointF(s.Width - p.Y, p.X); default: return p; }
        }
        public RectangleF PageToClient(int page, RectangleF r)
        {
            if (page < 0 || page >= sizes.Length) return RectangleF.Empty;
            var o = PageClient(page); float k = (float)Px1;
            PointF a = Rotate(page, r.Location), b = Rotate(page, new PointF(r.Right, r.Bottom));
            float x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y), x1 = Math.Max(a.X, b.X), y1 = Math.Max(a.Y, b.Y);
            return new RectangleF(o.X + x0 * k, o.Y + y0 * k, (x1 - x0) * k, (y1 - y0) * k);
        }
        public PointF ClientToPage(int page, Point client)
        {
            if (page < 0 || page >= sizes.Length) return PointF.Empty;
            var o = PageClient(page); float k = (float)Px1;
            return Unrotate(page, new PointF((client.X - o.X) / k, (client.Y - o.Y) / k));
        }
        public PageHit HitTest(Point client)
        {
            VisibleRange(out int a, out int b);
            for (int p = a; p <= b; p++) if (PageClient(p).Contains(client)) return new PageHit { Page = p, Point = ClientToPage(p, client) };
            return new PageHit { Page = -1 };
        }
        /// <summary>The page under the point or the closest visible one.</summary>
        PageHit NearestHit(Point client)
        {
            var h = HitTest(client); if (h.IsValid) return h;
            VisibleRange(out int a, out int b); double best = double.MaxValue; int page = -1;
            for (int p = a; p <= b; p++)
            {
                var r = PageClient(p);
                double dx = Math.Max(0, Math.Max(r.Left - client.X, client.X - r.Right)), dy = Math.Max(0, Math.Max(r.Top - client.Y, client.Y - r.Bottom)), d = dx * dx + dy * dy;
                if (d < best) { best = d; page = p; }
            }
            return page < 0 ? h : new PageHit { Page = page, Point = ClientToPage(page, client) };
        }

        // ---------- zoom ----------
        public float Zoom => zoom;
        public ZoomMode ZoomMode => zoomMode;
        public PageArrangement Arrangement { get => arrangement; set => Rearrange(() => arrangement = value); }
        public bool Cover { get => cover; set => Rearrange(() => cover = value); }
        public int ViewRotation { get => rotation; set => Rearrange(() => rotation = ((value % 360) + 360) % 360); }
        void Rearrange(Action change)
        {
            if (sizes.Length == 0) { change(); return; }
            CloseEditor(true); StopAnimation();
            int page = current; float y = ClientToPage(page, new Point(ViewW / 2, 0)).Y; int oldRotation = rotation;
            change(); Arrange(); ApplyFit();
            ScrollTo(page, new PointF(0, rotation == 0 && oldRotation == 0 ? Math.Max(0, Math.Min(sizes[page].Height, y)) : 0));
            Scrolled(false);
        }
        float FitZoom(ZoomMode mode)
        {
            if (sizes.Length == 0) return 1;
            // Continuous modes fit the widest page so that nothing jumps while scrolling.
            double dpi = DeviceDpi / 72.0, w = Math.Max(20, ViewW - 2 * EdgeGap - (TwoUp ? PageGap : 0)), h = Math.Max(20, ViewH - 2 * EdgeGap);
            double pw = RowWidthPts, ph = rowHeight[rowOf[current]];
            switch (mode)
            {
                case ZoomMode.FitPage: return Clamp((float)Math.Min(w / (pw * dpi), h / (ph * dpi)));
                case ZoomMode.FitHeight: return Clamp((float)(h / (ph * dpi)));
                case ZoomMode.FitVisible: { var r = VisibleContent(current); return Clamp((float)(w / (Math.Max(20, (rotation % 180 == 0 ? r.Width : r.Height) + 8) * dpi))); }
                default: return Clamp((float)(w / (pw * dpi)));
            }
        }
        static float Clamp(float z) => Math.Max(MinZoom, Math.Min(MaxZoom, z));
        void ApplyFit() { if (zoomMode != ZoomMode.Custom) zoom = FitZoom(zoomMode); }
        public void SetZoom(ZoomMode mode)
        {
            if (sizes.Length == 0) { zoomMode = mode; return; }
            CloseEditor(true);
            if (mode == ZoomMode.FitPage)
            {
                StopAnimation(); zoomMode = mode; zoom = FitZoom(mode); ScrollTo(current, PointF.Empty);
                if (Continuous) { var b = PageBox(current); scrollY = b.Y - (ViewH - b.H) / 2.0; }
            }
            else
            {
                ZoomTo(FitZoom(mode), new Point(ViewW / 2, 0), mode);
                if (mode == ZoomMode.FitVisible) { var r = PageToClient(current, VisibleContent(current)); scrollX += r.X - (ViewW - r.Width) / 2; }
            }
            ZoomMoved(); Scrolled(false);
        }
        public void SetZoom(float value, Point? anchor = null) => ZoomTo(Clamp(value), anchor ?? new Point(ViewW / 2, ViewH / 2), ZoomMode.Custom);
        void ZoomTo(float value, Point anchor, ZoomMode mode)
        {
            if (sizes.Length == 0) return;
            CloseEditor(true); StopAnimation();
            var hit = NearestHit(anchor); zoomMode = mode; zoom = value;
            var now = PageToClient(hit.Page, new RectangleF(hit.Point, SizeF.Empty));
            scrollX += now.X - anchor.X; scrollY += now.Y - anchor.Y;
            ZoomMoved(); Scrolled(false);
        }
        bool shownOnce;
        /// <summary>Sharp rendering waits until the zoom rests, except for the first picture: there is nothing to show meanwhile.</summary>
        void ZoomMoved() { if (!shownOnce) return; zoomChanging = true; settle.Stop(); settle.Start(); }
        public void ZoomStep(int direction)
        {
            float z = direction > 0 ? NextUp() : steps.LastOrDefault(p => p < zoom * 0.999f);
            if (z > 0) SetZoom(z);
        }
        float NextUp() { var z = steps.FirstOrDefault(p => p > zoom * 1.001f); return z > 0 ? z : MaxZoom; }
        /// <summary>Fills the view with a client rectangle.</summary>
        internal void ZoomToRect(Rectangle r)
        {
            Record();
            if (r.Width < 4 || r.Height < 4) { SetZoom(NextUp(), r.Location); return; }
            var mid = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
            ZoomTo(Clamp(zoom * Math.Min((float)ViewW / r.Width, (float)ViewH / r.Height)), mid, ZoomMode.Custom);
            scrollX += mid.X - ViewW / 2; scrollY += mid.Y - ViewH / 2; Scrolled(false);
        }

        void CanvasResized()
        {
            if (sizes.Length == 0 || ViewW < 4 || ViewH < 4) return;
            if (zoomMode != ZoomMode.Custom)
            {
                float y = Math.Max(0, ClientToPage(current, Point.Empty).Y), old = zoom; bool top = scrollY < 1; ApplyFit();
                if (zoom != old) { if (rotation == 0 && !top) scrollY = PageBox(current).Y + y * Px1; else if (!top) scrollY *= zoom / old; ZoomMoved(); }
            }
            Scrolled(false);
        }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); ApplyFit(); Scrolled(false); }

        // ---------- scrolling ----------
        readonly Timer animation = new Timer { Interval = 15 }; double targetX, targetY; bool animating;
        readonly Timer settle = new Timer { Interval = 110 };
        readonly Timer auto = new Timer { Interval = 20 }; double autoSpeed, autoRest;
        int lastScrollTick, scrollDirection = 1; double lastY;
        void StopAnimation() { if (animating) { animation.Stop(); animating = false; } }

        internal void ScrollBy(double dx, double dy, bool smooth)
        {
            if (sizes.Length == 0) return;
            if (!Continuous && dy != 0 && !animating)
            {
                double max = ContentHeight - ViewH;
                if ((dy > 0 && scrollY >= max - 0.5) || (dy < 0 && scrollY <= 0.5)) { StepRow(Math.Sign(dy), dy < 0); return; }
            }
            if (!smooth || !Native.AnimationsEnabled) { StopAnimation(); scrollX += dx; scrollY += dy; Scrolled(true); return; }
            if (!animating) { targetX = scrollX; targetY = scrollY; }
            targetX = Math.Max(0, Math.Min(ContentWidth - ViewW, targetX + dx)); targetY = Math.Max(0, Math.Min(ContentHeight - ViewH, targetY + dy));
            if (!animating) { animating = true; animation.Start(); AnimationTick(null, null); }
        }
        void AnimationTick(object s, EventArgs e)
        {
            double dx = targetX - scrollX, dy = targetY - scrollY;
            if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1) { scrollX = targetX; scrollY = targetY; StopAnimation(); }
            else { scrollX += dx * 0.32; scrollY += dy * 0.32; }
            Scrolled(true);
        }
        void Scrolled(bool byUser)
        {
            if (sizes.Length == 0) { canvas.Invalidate(); ViewChanged?.Invoke(); return; }
            scrollX = Math.Max(0, Math.Min(ContentWidth - ViewW, scrollX)); scrollY = Math.Max(0, Math.Min(ContentHeight - ViewH, scrollY));
            if (scrollY != lastY) { scrollDirection = scrollY > lastY ? 1 : -1; lastY = scrollY; }
            if (byUser) { lastScrollTick = Environment.TickCount; if (Continuous) current = MostVisible(); if (!settle.Enabled) settle.Start(); }
            vbar.Set(ContentHeight, ViewH, scrollY); hbar.Set(ContentWidth, ViewW, scrollX);
            PlaceEditor(); canvas.Invalidate(); RequestRender(); ViewChanged?.Invoke();
        }
        int MostVisible()
        {
            VisibleRange(out int a, out int b); int best = current; double area = -1;
            var view = new Rectangle(0, 0, ViewW, ViewH);
            for (int p = a; p <= b; p++) { var r = Rectangle.Intersect(PageClient(p), view); double x = (double)r.Width * r.Height; if (x > area * 1.0001) { area = x; best = p; } }
            return best;
        }
        /// <summary>Previous or next row (spread in two-page modes).</summary>
        public void StepRow(int direction, bool toBottom = false)
        {
            if (sizes.Length == 0) return;
            int r = rowOf[current] + direction; if (r < 0 || r >= rowFirst.Length) return;
            CloseEditor(true); double x = scrollX; ScrollTo(rowFirst[r], PointF.Empty); scrollX = x;
            if (toBottom && !Continuous) scrollY = 1e15;
            Scrolled(false);
        }
        /// <param name="area">the part of the page to show from its corner on; empty = as much as the window holds</param>
        void ScrollTo(int page, PointF point, SizeF area = default(SizeF))
        {
            StopAnimation(); current = page;
            if (!Continuous && zoomMode != ZoomMode.Custom) zoom = FitZoom(zoomMode);
            var b = PageBox(page); var p = point.IsEmpty ? PointF.Empty : Rotate(page, point);
            if (!point.IsEmpty && rotation != 0)
            {
                // What follows the point on the page lies in another direction on the screen.
                if (area.IsEmpty) area = rotation % 180 != 0 ? new SizeF((float)((ViewH - EdgeGap) / Px1), (float)((ViewW - EdgeGap) / Px1)) : new SizeF((float)((ViewW - EdgeGap) / Px1), (float)((ViewH - EdgeGap) / Px1));
                var q = Rotate(page, new PointF(point.X + area.Width, point.Y + area.Height)); p = new PointF(Math.Max(0, Math.Min(p.X, q.X)), Math.Max(0, Math.Min(p.Y, q.Y)));
            }
            scrollY = b.Y + p.Y * Px1 - (p.Y <= 0 ? EdgeGap : 0);
            if (b.W > ViewW) scrollX = b.X + p.X * Px1 - EdgeGap; else scrollX = (ContentWidth - ViewW) / 2;
        }
        /// <summary>Scrolls so that a page point is at the top; recorded in the history.</summary>
        public void GoToPoint(int page, PointF point)
        {
            if (page < 0 || page >= sizes.Length) return;
            CloseEditor(true); Record(); ScrollTo(page, point); Scrolled(false);
        }
        /// <summary>Follows a bookmark or link, including the zoom it asks for; recorded in the history.</summary>
        internal void GoToView(int page, PointF? point, PdfTargetView v)
        {
            if (page < 0 || page >= sizes.Length) return;
            if (v == null) { if (point.HasValue) GoToPoint(page, point.Value); else GoTo(page); return; }
            CloseEditor(true); StopAnimation(); Record(); float was = zoom; current = page;
            if (v.Area is RectangleF a && a.Width > 0 && a.Height > 0) { bool side = rotation % 180 != 0; zoomMode = ZoomMode.Custom; zoom = Clamp((float)(zoom * Math.Min((ViewW - 2 * EdgeGap) / ((side ? a.Height : a.Width) * Px1), (ViewH - 2 * EdgeGap) / ((side ? a.Width : a.Height) * Px1)))); }
            else SetTarget(v.Fit, v.Zoom);
            ApplyFit(); if (v.Area is RectangleF shown) ScrollTo(page, shown.Location, shown.Size); else ScrollTo(page, point ?? PointF.Empty);
            if (zoomMode == ZoomMode.FitPage && Continuous) { var b = PageBox(page); scrollY = b.Y - (ViewH - b.H) / 2.0; }
            if (zoom != was) ZoomMoved(); Scrolled(false);
        }
        void SetTarget(PdfFit fit, float z)
        {
            switch (fit) { case PdfFit.Page: zoomMode = ZoomMode.FitPage; break; case PdfFit.Width: zoomMode = ZoomMode.FitWidth; break; case PdfFit.Height: zoomMode = ZoomMode.FitHeight; break; case PdfFit.Visible: zoomMode = ZoomMode.FitVisible; break; default: if (z > 0) { zoomMode = ZoomMode.Custom; zoom = Clamp(z); } break; }
        }
        /// <summary>The zoom of this window, to be stored in a bookmark.</summary>
        internal PdfTargetView TargetView() => zoomMode == ZoomMode.Custom ? new PdfTargetView { Zoom = zoom } : new PdfTargetView { Fit = zoomMode == ZoomMode.FitPage ? PdfFit.Page : zoomMode == ZoomMode.FitHeight ? PdfFit.Height : zoomMode == ZoomMode.FitVisible ? PdfFit.Visible : PdfFit.Width };
        public void GoTo(int page, RectangleF? area = null)
        {
            if (page < 0 || page >= sizes.Length) return;
            CloseEditor(true); Record();
            if (area == null) { ScrollTo(page, PointF.Empty); Scrolled(false); } else Reveal(page, area.Value);
        }
        /// <summary>Brings an area into view with as little movement as possible; not recorded.</summary>
        internal void Reveal(int page, RectangleF area)
        {
            if (!Continuous && rowOf[page] != rowOf[current]) ScrollTo(page, PointF.Empty);
            StopAnimation(); var r = PageToClient(page, area); int m = this.Px(24);
            if (r.Top < m || r.Bottom > ViewH - m) scrollY += r.Height > ViewH - 2 * m ? r.Top - m : r.Top + r.Height / 2 - ViewH / 2.5;
            if (r.Left < 0 || r.Right > ViewW) scrollX += r.Width > ViewW - 2 * m ? r.Left - m : r.Left + r.Width / 2 - ViewW / 2;
            current = page; Scrolled(false);
        }
        public int CurrentPage => current;
        internal int PageCount => sizes.Length;
        string[] labels;
        internal string[] Labels => labels;
        void ReadLabels()
        {
            labels = null; int n = Math.Min(sizes.Length, 50000); var all = sizes;
            System.Threading.Tasks.Task.Run(() =>
            {
                var l = new string[n]; bool any = false;
                try { for (int i = 0; i < n && !IsDisposed; i++) { l[i] = Document.GetPageLabel(i); any |= !string.IsNullOrEmpty(l[i]) && l[i] != (i + 1).ToString(); } } catch { return; }
                if (any) this.Post(() => { if (sizes.Length == all.Length) { labels = l; ViewChanged?.Invoke(); } });
            });
        }
        internal SizeF PageSize(int page) => sizes[page];
        /// <summary>"7", or "iv (4)" when the document has its own page labels.</summary>
        internal string PageLabel(int page)
        {
            string n = (page + 1).ToString(), l = labels != null && page < labels.Length ? labels[page] : null;
            return string.IsNullOrEmpty(l) || l == n ? n : l + " (" + n + ")";
        }
        internal Func<int[]> ThumbnailSelection;
        public int[] SelectedPages { get { var s = ThumbnailSelection?.Invoke(); return s != null && s.Length > 0 ? s : sizes.Length == 0 ? new int[0] : new[] { current }; } }
        /// <summary>The part of a page inside the window, in page space; empty when not visible.</summary>
        internal RectangleF VisiblePart(int page)
        {
            VisibleRange(out int a, out int b); if (page < a || page > b) return RectangleF.Empty;
            var r = Rectangle.Intersect(PageClient(page), new Rectangle(0, 0, ViewW, ViewH)); if (r.Width <= 0 || r.Height <= 0) return RectangleF.Empty;
            PointF p = ClientToPage(page, r.Location), q = ClientToPage(page, new Point(r.Right, r.Bottom));
            return RectangleF.FromLTRB(Math.Min(p.X, q.X), Math.Min(p.Y, q.Y), Math.Max(p.X, q.X), Math.Max(p.Y, q.Y));
        }

        // ---------- history ----------
        struct ViewState { public int Page; public double X, Y; public float Zoom; public ZoomMode Mode; }
        readonly List<ViewState> back = new List<ViewState>(), forward = new List<ViewState>();
        public bool CanGoBack => back.Count > 0;
        public bool CanGoForward => forward.Count > 0;
        ViewState Snapshot() { var b = PageBox(current); return new ViewState { Page = current, X = (scrollX - b.X) / Px1, Y = (scrollY - b.Y) / Px1, Zoom = zoom, Mode = zoomMode }; }
        void Record()
        {
            if (sizes.Length == 0) return;
            var s = Snapshot(); forward.Clear();
            if (back.Count > 0 && back[back.Count - 1].Equals(s)) return;
            back.Add(s); if (back.Count > 100) back.RemoveAt(0);
        }
        public void History(int direction)
        {
            var from = direction < 0 ? back : forward; var to = direction < 0 ? forward : back;
            if (from.Count == 0) return;
            to.Add(Snapshot()); var s = from[from.Count - 1]; from.RemoveAt(from.Count - 1); Restore(s);
        }
        void Restore(ViewState s)
        {
            CloseEditor(true); StopAnimation(); current = Math.Max(0, Math.Min(sizes.Length - 1, s.Page)); zoomMode = s.Mode; zoom = Clamp(s.Zoom); ApplyFit();
            var b = PageBox(current); scrollX = b.X + s.X * Px1; scrollY = b.Y + s.Y * Px1; Scrolled(false);
        }
        internal string SaveState()
        {
            if (sizes.Length == 0) return "";
            var s = Snapshot();
            return string.Join(",", new[] { s.Page, s.X, s.Y, s.Zoom, (int)s.Mode, (int)arrangement, cover ? 1 : 0, rotation }.Select(v => v.ToString("0.###", CultureInfo.InvariantCulture)));
        }
        /// <param name="turned">also the view rotation, which belongs to the session and not to the file</param>
        internal void LoadState(string text, bool turned = true)
        {
            var v = (text ?? "").Split(',').Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToArray();
            if (v.Length != 8 || v.Any(double.IsNaN) || sizes.Length == 0) return;
            arrangement = (PageArrangement)Math.Max(0, Math.Min(3, (int)v[5])); cover = v[6] == 1; int was = ((int)v[7] / 90 & 3) * 90; rotation = turned ? was : 0; Arrange(); if (was != rotation) v[1] = v[2] = -EdgeGap / Px1; // the position belongs to the turned page
            Restore(new ViewState { Page = (int)v[0], X = v[1], Y = v[2], Zoom = (float)v[3], Mode = (ZoomMode)Math.Max(0, Math.Min(4, (int)v[4])) });
        }
        internal void SetInitial(PageArrangement a, bool withCover, ZoomMode mode, float z)
        {
            arrangement = a; cover = withCover; zoomMode = mode; zoom = z; if (sizes.Length == 0) return;
            Arrange(); ApplyFit(); ScrollTo(0, PointF.Empty); Scrolled(false);
        }

        /// <summary>The view the author asked for. Anything not given keeps the user's settings.</summary>
        internal void SetInitial(PdfInitialView v)
        {
            if (sizes.Length == 0) return;
            switch (v.PageLayout)
            {
                case "SinglePage": arrangement = PageArrangement.Single; break;
                case "OneColumn": arrangement = PageArrangement.Continuous; break;
                case "TwoColumnLeft": case "TwoColumnRight": arrangement = PageArrangement.TwoUpContinuous; cover = v.PageLayout == "TwoColumnRight"; break;
                case "TwoPageLeft": case "TwoPageRight": arrangement = PageArrangement.TwoUp; cover = v.PageLayout == "TwoPageRight"; break;
            }
            Arrange(); int page = v.Page >= 0 && v.Page < sizes.Length ? v.Page : 0; current = page;
            SetTarget(v.Fit, v.Zoom); ApplyFit(); ScrollTo(page, v.Point ?? PointF.Empty); Scrolled(false);
        }

        // ---------- presentation ----------
        string beforePresentation;
        public bool Presentation
        {
            get => presentation;
            set
            {
                if (value == presentation || sizes.Length == 0) return;
                CloseEditor(true); auto.Stop();
                if (value) { beforePresentation = SaveState(); presentation = true; arrangement = PageArrangement.Single; zoomMode = ZoomMode.FitPage; Arrange(); PerformLayout(); ApplyFit(); ScrollTo(current, PointF.Empty); }
                else { int page = current; presentation = false; PerformLayout(); LoadState(beforePresentation); if (current != page) ScrollTo(page, PointF.Empty); }
                Scrolled(false);
            }
        }
        public PageColorMode ColorMode { get => colors; set { if (colors == value) return; colors = value; InvalidateContent(null, true); } }

        // ---------- automatic scrolling ----------
        public bool AutoScrolling => auto.Enabled;
        public void ToggleAutoScroll()
        {
            if (auto.Enabled) { auto.Stop(); return; }
            autoSpeed = 1; autoRest = 0; auto.Start(); canvas.Focus();
            shell.SetStatus("Automatic scrolling: Up/Down changes the speed, 0-9 sets it, minus reverses, Esc stops.");
        }
        void AutoTick(object s, EventArgs e)
        {
            autoRest += autoSpeed * DeviceDpi / 96.0; double step = Math.Truncate(autoRest); if (step == 0) return; autoRest -= step;
            double before = scrollY; int page = current; ScrollBy(0, step, false); if (scrollY == before && page == current) auto.Stop();
        }
    }
}
