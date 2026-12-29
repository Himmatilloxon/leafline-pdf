using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App
{
    partial class PdfViewerControl
    {
        const int PreviewSize = 320, WholePagePixels = 4 << 20;
        sealed class PageInfo { public int Version = -1; public IReadOnlyList<PdfLink> Links = new PdfLink[0]; public IReadOnlyList<PdfFormField> Fields = new PdfFormField[0]; public RectangleF[] Chars; public int Used; }
        readonly Dictionary<int, PageInfo> infos = new Dictionary<int, PageInfo>();
        readonly Dictionary<int, int> versions = new Dictionary<int, int>(); int baseVersion;
        readonly HashSet<TileKey> failed = new HashSet<TileKey>();
        bool zoomChanging, renderingEnabled = true;
        int Version(int page) => baseVersion + (versions.TryGetValue(page, out var v) ? v : 0);

        void DocumentChanged(object s, DocumentChangedEventArgs e)
        {
            if (InvokeRequired) { this.Post(() => DocumentChanged(s, e)); return; }
            switch (e.Kind)
            {
                case ChangeKind.Structure: case ChangeKind.Reloaded: Reset(); break;
                case ChangeKind.Page:
                    if (Document.PageCount != sizes.Length || (e.Pages ?? Enumerable.Range(0, sizes.Length)).Any(p => p < sizes.Length && SizeOf(p) != sizes[p])) Reset();
                    else { selection.Clear(); InvalidateContent(e.Pages, false); }
                    break;
                case ChangeKind.Annotations: case ChangeKind.FormFields: InvalidateContent(e.Pages, false); break;
            }
        }
        void Reset()
        {
            CloseEditor(false); StopAnimation(); selection.Clear(); focusField = null; contentPage = -1; back.Clear(); forward.Clear();
            var at = sizes.Length > 0 ? Snapshot() : new ViewState { Zoom = 1, Mode = zoomMode };
            ReadSizes(); ReadLabels(); InvalidateContent(null, true);
            if (sizes.Length > 0) Restore(at); else Scrolled(false);
        }
        /// <summary>Marks pages for rendering again. The old picture stays until the new one arrives unless drop is set.</summary>
        internal void InvalidateContent(int[] pages, bool drop)
        {
            if (pages == null) baseVersion += 1000000; else foreach (var p in pages) versions[p] = (versions.TryGetValue(p, out var v) ? v : 0) + 1;
            failed.Clear(); contentPage = -1;
            if (drop) BitmapCache.Shared.RemoveWhere(this, e => pages == null || pages.Contains(e.Key.Page));
            canvas.Invalidate(); RequestRender();
        }
        public void InvalidatePage(int page)
        {
            VisibleRange(out int a, out int b); if (page < a || page > b) return;
            var r = Rectangle.Intersect(PageClient(page), new Rectangle(0, 0, ViewW, ViewH)); r.Inflate(this.Px(12), this.Px(12)); canvas.Invalidate(r);
        }
        /// <summary>Off for hidden tabs and a minimised window: work stops and sharp tiles are released.</summary>
        internal bool RenderingEnabled
        {
            get => renderingEnabled;
            set
            {
                if (renderingEnabled == value) return; renderingEnabled = value;
                if (value) RequestRender();
                else { StopAnimation(); auto.Stop(); RenderWorker.Submit(this, null); BitmapCache.Shared.RemoveWhere(this, e => !e.Key.IsPreview); }
            }
        }
        RenderFlags Flags => shell.Preferences.Flag("smoothText", true) ? RenderFlags.Default : RenderFlags.Default | RenderFlags.NoSmoothing;
        int ScaleKey => (int)Math.Round(Px1 * 10000);
        bool IsFresh(TileKey k, int version) { var e = BitmapCache.Shared.Peek(this, k); return e != null && e.Version == version; }
        /// <summary>One bitmap up to 4 megapixels: every tile costs a pass over the whole page. Larger pages are cut up.</summary>
        static Size TileSize(int w, int h) => (long)w * h <= WholePagePixels ? new Size(w, h) : new Size(Math.Min(w, 2048), 640);

        void RequestRender()
        {
            if (!renderingEnabled || !IsHandleCreated || sizes.Length == 0 || ViewW < 4 || ViewH < 4) return;
            var jobs = new List<RenderJob>(); VisibleRange(out int first, out int last);
            bool moving = settle.Enabled; int sk = ScaleKey; var view = new Rectangle(0, 0, ViewW, ViewH);
            var tiles = new List<(double Distance, RenderJob Job)>();
            for (int p = first; p <= last; p++)
            {
                if (moving && !BitmapCache.Shared.Of(this, p).Any()) AddPreview(jobs, p, -1);
                if (!zoomChanging) AddTiles(tiles, p, view, sk, 0);
                if (!infos.TryGetValue(p, out var info) || info.Version != Version(p)) AddInfo(jobs, p, 20);
            }
            jobs.AddRange(tiles.OrderBy(t => t.Distance).Select(t => t.Job));
            if (!moving && !(shell.IsLowMemory && presentation))
            {
                // one screenful ahead in the scroll direction, then neighbour previews
                if (Continuous && 4L * ViewW * ViewH * 4 < BitmapCache.Shared.Limit)
                {
                    var ahead = new Rectangle(0, scrollDirection > 0 ? ViewH : -ViewH / 2, ViewW, ViewH / 2); tiles.Clear();
                    for (int p = Math.Max(0, first - 1); p <= Math.Min(sizes.Length - 1, last + (TwoUp ? 2 : 1)); p++) AddTiles(tiles, p, ahead, sk, 25);
                    jobs.AddRange(tiles.OrderBy(t => t.Distance).Select(t => t.Job));
                }
                else if (!Continuous) for (int p = last + 1; p <= Math.Min(sizes.Length - 1, last + (TwoUp ? 2 : 1)); p++) AddPreview(jobs, p, 25);
            }
            Program.warm.Cancel(); RenderWorker.Submit(this, jobs);
        }
        void Settled(object s, EventArgs e)
        {
            if (!zoomChanging && Environment.TickCount - lastScrollTick < 100) return; // still scrolling
            settle.Stop(); zoomChanging = false; RequestRender();
        }
        void AddTiles(List<(double, RenderJob)> list, int page, Rectangle view, int sk, int priority)
        {
            var r = PageClient(page); var part = Rectangle.Intersect(r, view); if (part.Width <= 0 || part.Height <= 0) return;
            int version = Version(page); float scale = (float)Px1; var t = TileSize(r.Width, r.Height);
            foreach (var o in Origins(r, part, t))
            {
                var key = new TileKey { Page = page, Scale = sk, Rotation = rotation, X = o.X, Y = o.Y };
                if (IsFresh(key, version) || failed.Contains(key)) continue;
                var clip = new Rectangle(o.X, o.Y, Math.Min(t.Width, r.Width - o.X), Math.Min(t.Height, r.Height - o.Y));
                double dist = Math.Abs(r.Top + clip.Top + clip.Height / 2.0 - (view.Top + view.Height * 0.4)) + Math.Abs(r.Left + clip.Left + clip.Width / 2.0 - view.Width / 2.0) * 0.2;
                list.Add((dist, Job(key, scale, clip, version, priority, clip.Size == r.Size)));
            }
        }
        static IEnumerable<Point> Origins(Rectangle page, Rectangle part, Size t)
        {
            for (int y = (part.Top - page.Top) / t.Height; y <= (part.Bottom - 1 - page.Top) / t.Height; y++)
                for (int x = (part.Left - page.Left) / t.Width; x <= (part.Right - 1 - page.Left) / t.Width; x++) yield return new Point(x * t.Width, y * t.Height);
        }
        TileKey PreviewKey(int page) => new TileKey { Page = page, Rotation = rotation, X = -1 };
        void AddPreview(List<RenderJob> jobs, int page, int priority)
        {
            var key = PreviewKey(page); int version = Version(page); if (IsFresh(key, version) || failed.Contains(key)) return;
            var s = Shown(page); float scale = PreviewSize / Math.Max(s.Width, s.Height);
            jobs.Add(Job(key, scale, new Rectangle(0, 0, Math.Max(1, (int)Math.Round(s.Width * scale)), Math.Max(1, (int)Math.Round(s.Height * scale))), version, priority, false));
        }
        RenderJob Job(TileKey key, float scale, Rectangle clip, int version, int priority, bool wholePage)
        {
            var mode = colors; var flags = Flags; int rot = rotation; bool makePreview = wholePage && Math.Max(clip.Width, clip.Height) > PreviewSize && !IsFresh(PreviewKey(key.Page), version);
            return new RenderJob
            {
                Key = (key, version, mode), Priority = priority,
                Run = ct =>
                {
                    Bitmap bmp = null, small = null; bool bad = false;
                    try
                    {
                        bmp = Document.Render(key.Page, scale, clip, rot, flags, ct);
                        if (bmp != null) { PageColors.Apply(bmp, mode); if (makePreview) small = Shrink(bmp, PreviewSize); }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (ObjectDisposedException) { return; }
                    catch { bad = true; }
                    if (bmp == null && !bad) return;
                    this.Post(() => { if (small != null) Arrived(new TileKey { Page = key.Page, Rotation = key.Rotation, X = -1 }, small, version, mode); Arrived(key, bmp, version, mode); });
                }
            };
        }
        static Bitmap Shrink(Bitmap b, int size)
        {
            float k = (float)size / Math.Max(b.Width, b.Height); var small = new Bitmap(Math.Max(1, (int)(b.Width * k)), Math.Max(1, (int)(b.Height * k)), PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half; g.DrawImage(b, new Rectangle(Point.Empty, small.Size), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel); }
            return small;
        }
        void Arrived(TileKey key, Bitmap bmp, int version, PageColorMode mode)
        {
            if (bmp == null) { failed.Add(key); canvas.Invalidate(); return; }
            if (IsDisposed || mode != colors || key.Rotation != rotation || version < baseVersion || (!renderingEnabled && !key.IsPreview)) { bmp.Dispose(); return; }
            BitmapCache.Shared.Put(this, key, bmp, version);
            VisibleRange(out int a, out int b); if (key.Page < a || key.Page > b) return;
            var r = PageClient(key.Page);
            if (!key.IsPreview) r = new Rectangle(r.X + key.X, r.Y + key.Y, bmp.Width, bmp.Height);
            canvas.Invalidate(Rectangle.Intersect(r, new Rectangle(0, 0, ViewW, ViewH)));
            if (key.IsPreview) return;
            if (IsSettled) { int sk = ScaleKey; BitmapCache.Shared.RemoveWhere(this, e => !e.Key.IsPreview && e.Key.Scale != sk); }
            shownOnce = true; SharpTile?.Invoke();
        }
        /// <summary>Raised whenever a sharp tile arrives (start-up measurement, screenshots).</summary>
        internal event Action SharpTile;
        internal bool IsSettled
        {
            get
            {
                if (settle.Enabled || animating || zoomChanging) return false; if (sizes.Length == 0) return true;
                var list = new List<(double, RenderJob)>(); VisibleRange(out int a, out int b);
                for (int p = a; p <= b; p++) AddTiles(list, p, new Rectangle(0, 0, ViewW, ViewH), ScaleKey, 0);
                return list.Count == 0;
            }
        }

        // ---------- page facts, so that hit testing never waits for the engine ----------
        void AddInfo(List<RenderJob> jobs, int page, int priority)
        {
            int version = Version(page);
            jobs.Add(new RenderJob { Key = ("info", page, version), Priority = priority, Run = ct =>
            {
                var info = new PageInfo { Version = version };
                try { info.Links = Document.Text.GetLinks(page) ?? info.Links; } catch { }
                ct.ThrowIfCancellationRequested();
                try { if (Document.Forms.HasForm) info.Fields = Document.Forms.GetPage(page) ?? info.Fields; } catch { }
                ct.ThrowIfCancellationRequested();
                try { info.Chars = LoadChars(page, ct); } catch (OperationCanceledException) { throw; } catch { info.Chars = new RectangleF[0]; }
                this.Post(() => StoreInfo(page, info));
            } });
        }
        RectangleF[] LoadChars(int page, CancellationToken ct)
        {
            int n = Math.Max(0, Math.Min(Document.Text.GetCharCount(page), 100000)); var boxes = new RectangleF[n];
            for (int i = 0; i < n; i++)
            {
                if ((i & 63) == 0) ct.ThrowIfCancellationRequested();
                var r = Document.Text.GetRects(page, i, 1); if (r != null && r.Length > 0) boxes[i] = r[0];
            }
            return boxes;
        }
        void StoreInfo(int page, PageInfo info)
        {
            infos[page] = info; info.Used = Environment.TickCount;
            if (infos.Count > 40) foreach (var old in infos.OrderBy(p => p.Value.Used).Take(10).Select(p => p.Key).ToArray()) if (old != page) infos.Remove(old);
            if (info.Fields.Count > 0 || !selection.IsEmpty) InvalidatePage(page);
        }
        PageInfo Info(int page) { if (!infos.TryGetValue(page, out var i)) return null; i.Used = Environment.TickCount; return i; }
        /// <summary>Character boxes; loads them now when the background has not come round to it yet.</summary>
        RectangleF[] Chars(int page)
        {
            var i = Info(page); if (i?.Chars != null) return i.Chars;
            try { return (infos[page] = new PageInfo { Chars = LoadChars(page, CancellationToken.None), Used = Environment.TickCount }).Chars; }
            catch { return new RectangleF[0]; }
        }

        // ---------- painting ----------
        void PaintCanvas(PaintEventArgs e)
        {
            var g = e.Graphics; var t = Theme.Current; var view = new Rectangle(0, 0, ViewW, ViewH);
            g.Clear(presentation ? Color.Black : t.Canvas);
            if (sizes.Length == 0) return;
            VisibleRange(out int first, out int last); int sk = ScaleKey;
            for (int p = first; p <= last; p++)
            {
                var r = PageClient(p); var part = Rectangle.Intersect(r, Rectangle.Intersect(view, e.ClipRectangle));
                if (!presentation && shell.Preferences.Flag("pageShadow", true))
                    using (var pen = new Pen(t.Shadow)) { var f = Rectangle.Intersect(Rectangle.Inflate(r, 1, 1), Rectangle.Inflate(view, 9, 9)); g.DrawRectangle(pen, f.X, f.Y, f.Width - 1, f.Height - 1); }
                if (part.Width > 0 && part.Height > 0) PaintPage(g, p, r, part, sk);
                var st = g.Save(); PaintPageOverlay(g, p, part); g.Restore(st);
            }
            PaintInteraction(g);
        }
        void PaintPage(Graphics g, int p, Rectangle r, Rectangle part, int sk)
        {
            var cache = BitmapCache.Shared; var t = TileSize(r.Width, r.Height); bool complete = true, bad = false;
            foreach (var o in Origins(r, part, t))
            {
                var k = new TileKey { Page = p, Scale = sk, Rotation = rotation, X = o.X, Y = o.Y };
                if (cache.Peek(this, k) == null) { complete = false; bad |= failed.Contains(k); }
            }
            g.CompositingMode = CompositingMode.SourceCopy; g.PixelOffsetMode = PixelOffsetMode.Half; g.InterpolationMode = InterpolationMode.NearestNeighbor;
            if (!complete)
            {
                // One layer per spot: scaling every picture left from earlier zoom steps took hundreds of milliseconds.
                RectangleF Place(BitmapCache.Entry e) { float f = (float)sk / e.Key.Scale; return new RectangleF(r.X + e.Key.X * f, r.Y + e.Key.Y * f, e.Image.Width * f, e.Image.Height * f); }
                var old = cache.Of(this, p).Where(e => !e.Key.IsPreview && e.Key.Scale != sk && e.Key.Rotation == rotation).ToArray(); var inner = RectangleF.Inflate(part, -1.5f, -1.5f);
                var whole = old.Where(e => Place(e).Contains(inner)).OrderByDescending(e => e.Version).ThenBy(e => Math.Abs(Math.Log((double)e.Key.Scale / sk))).FirstOrDefault();
                if (whole != null) DrawScaled(g, whole.Image, Place(whole), part);
                else
                {
                    using (var b = new SolidBrush(PageColors.Paper(colors))) g.FillRectangle(b, part);
                    var pv = cache.Get(this, PreviewKey(p)); if (pv != null) DrawScaled(g, pv.Image, r, part);
                    if (old.Length > 0) { int near = old[0].Key.Scale; foreach (var e in old) if (e.Key.Scale == near) DrawScaled(g, e.Image, Place(e), part); } // most recently used level
                }
            }
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            foreach (var o in Origins(r, part, t))
            {
                var e = cache.Get(this, new TileKey { Page = p, Scale = sk, Rotation = rotation, X = o.X, Y = o.Y }); if (e == null) continue;
                var dest = new Rectangle(r.X + o.X, r.Y + o.Y, e.Image.Width, e.Image.Height); var seen = Rectangle.Intersect(dest, part); if (seen.Width <= 0 || seen.Height <= 0) continue;
                g.DrawImage(e.Image, seen, seen.X - dest.X, seen.Y - dest.Y, seen.Width, seen.Height, GraphicsUnit.Pixel);
            }
            g.CompositingMode = CompositingMode.SourceOver; g.PixelOffsetMode = PixelOffsetMode.Default;
            if (bad) TextRenderer.DrawText(g, "This page cannot be displayed", Font, Rectangle.Intersect(r, new Rectangle(0, 0, ViewW, ViewH)), Color.Firebrick, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        /// <summary>Draws the visible part of a stretched bitmap. Fixed-point bilinear, about ten times as fast as GDI+.</summary>
        static unsafe void DrawScaled(Graphics g, Bitmap b, RectangleF dest, Rectangle part)
        {
            var seen = Rectangle.Intersect(Rectangle.Round(dest), part); int w = seen.Width, h = seen.Height, sw = b.Width, sh = b.Height; if (w < 1 || h < 1) return;
            var x0 = new int[w]; var wx = new int[w]; Axis(x0, wx, seen.X - dest.X, sw / dest.Width, sw); var y0 = new int[h]; var wy = new int[h]; Axis(y0, wy, seen.Y - dest.Y, sh / dest.Height, sh);
            using (var o = new Bitmap(w, h, PixelFormat.Format32bppPArgb))
            {
                var s = b.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb); var d = o.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb); int right = sw > 1 ? 1 : 0;
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        uint* q = (uint*)((byte*)d.Scan0 + (long)y * d.Stride), a = (uint*)((byte*)s.Scan0 + (long)y0[y] * s.Stride), c = sh > 1 ? (uint*)((byte*)a + s.Stride) : a; uint v = (uint)wy[y];
                        for (int x = 0; x < w; x++)
                        {
                            int i = x0[x]; uint u = (uint)wx[x], p = a[i], n = a[i + right], k = c[i], m = c[i + right]; if (p == n && p == k && p == m) { q[x] = p; continue; } // paper
                            uint tl = ((p & 0xFF00FF) * (256 - u) + (n & 0xFF00FF) * u) >> 8 & 0xFF00FF, th = ((p >> 8 & 0xFF00FF) * (256 - u) + (n >> 8 & 0xFF00FF) * u) >> 8 & 0xFF00FF;
                            uint bl = ((k & 0xFF00FF) * (256 - u) + (m & 0xFF00FF) * u) >> 8 & 0xFF00FF, bh = ((k >> 8 & 0xFF00FF) * (256 - u) + (m >> 8 & 0xFF00FF) * u) >> 8 & 0xFF00FF;
                            q[x] = ((tl * (256 - v) + bl * v) >> 8 & 0xFF00FF) | ((th * (256 - v) + bh * v) & 0xFF00FF00);
                        }
                    }
                }
                finally { b.UnlockBits(s); o.UnlockBits(d); }
                g.DrawImage(o, seen, 0, 0, w, h, GraphicsUnit.Pixel);
            }
        }
        static void Axis(int[] at, int[] weight, float offset, float step, int size)
        {
            for (int i = 0; i < at.Length; i++) { float f = Math.Max(0, Math.Min(size - 1, (offset + i + 0.5f) * step - 0.5f)); int k = Math.Max(0, Math.Min(size - 2, (int)f)); at[i] = k; weight[i] = size > 1 ? (int)((f - k) * 256) : 0; }
        }
        void PaintPageOverlay(Graphics g, int p, Rectangle part)
        {
            var info = Info(p);
            if (info != null && info.Fields.Count > 0 && HighlightFields && !presentation)
                using (var b = new SolidBrush(Color.FromArgb(40, 66, 133, 244)))
                    foreach (var f in info.Fields) if (!f.ReadOnly && f.Kind != FormFieldKind.PushButton) g.FillRectangle(b, PageToClient(p, f.Bounds));
            using (var b = new SolidBrush(Color.FromArgb(95, 255, 196, 0))) using (var a = new SolidBrush(Color.FromArgb(125, 255, 110, 0)))
            {
                if (searchHits != null && searchHits.TryGetValue(p, out var hits))
                    foreach (var h in hits) if (h != activeHit) foreach (var q in h.Rects) { var c = PageToClient(p, q); if (c.IntersectsWith(part)) g.FillRectangle(b, c); }
                if (activeHit != null && activeHit.Page == p) foreach (var q in activeHit.Rects) g.FillRectangle(a, PageToClient(p, q));
            }
            if (selection.TryGetRange(p, out int from, out int to))
                using (var b = new SolidBrush(Color.FromArgb(80, 30, 120, 215)))
                    foreach (var q in Selection.Merge(Chars(p), from, to)) { var c = PageToClient(p, q); if (c.IntersectsWith(part)) g.FillRectangle(b, c); }
            if (focusField != null && focusField.Page == p && editor == null)
                using (var pen = new Pen(Theme.Current.Accent, this.Px(2))) { var c = PageToClient(p, focusField.Bounds); g.DrawRectangle(pen, c.X - 1, c.Y - 1, c.Width + 2, c.Height + 2); }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try { (tool ?? defaultTool)?.PaintOverlay(g, p, q => PageToClient(p, q)); } catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
        }

        /// <summary>Bounds of the marks on a page, from a small rendering.</summary>
        unsafe RectangleF VisibleContent(int page)
        {
            if (contentPage == page) return contentBox;
            var s = sizes[page]; float k = 240 / Math.Max(s.Width, s.Height); var box = new RectangleF(PointF.Empty, s); int w = Math.Max(1, (int)(s.Width * k)), h = Math.Max(1, (int)(s.Height * k));
            try
            {
                using (var b = Document.Render(page, k, new Rectangle(0, 0, w, h), 0, RenderFlags.Default, CancellationToken.None))
                {
                    int x0 = w, y0 = h, x1 = 0, y1 = 0; var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    for (int y = 0; y < b.Height; y++)
                    {
                        byte* q = (byte*)d.Scan0 + (long)y * d.Stride;
                        for (int x = 0; x < b.Width; x++, q += 4) if (q[0] < 245 || q[1] < 245 || q[2] < 245) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x + 1); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y + 1); }
                    }
                    b.UnlockBits(d); if (x1 > x0) box = RectangleF.FromLTRB(x0 / k, y0 / k, x1 / k, y1 / k);
                }
            }
            catch { }
            contentPage = page; return contentBox = box;
        }
        int contentPage = -1; RectangleF contentBox;
    }
}
