using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Leafline.Core;

namespace Leafline.App.Tools
{
    /// <summary>Helpers shared by the feature modules.</summary>
    internal static class Kit
    {
        public static AppCommand Cmd(string id, string text, string menu, int order, string icon, Action<IAppHost> execute,
            PdfPermissions requires = PdfPermissions.None, string tip = null, string toolbar = null, Keys shortcut = Keys.None,
            Func<IAppHost, bool> enabled = null, Func<IAppHost, bool> isChecked = null, bool needsDocument = true, bool rewrites = false)
        {
            bool edits = (requires & (PdfPermissions.Modify | PdfPermissions.Annotate | PdfPermissions.FillForms | PdfPermissions.Assemble)) != 0;
            return new AppCommand
            {
                Id = id, Text = text, Menu = menu, Order = order, Icon = icon, Requires = requires, ToolTip = tip ?? text.Replace("&", "").TrimEnd('.', '…'),
                ToolbarGroup = toolbar, Shortcut = shortcut, Enabled = enabled, Checked = isChecked, NeedsDocument = needsDocument,
                Execute = h => { if (!edits || rewrites || ConfirmSigned(h)) execute(h); }
            };
        }

        /// <summary>Tells once per document what an edit means for an existing certificate signature.</summary>
        public static bool ConfirmSigned(IAppHost host)
        {
            return !(host is MainForm shell) || shell.ConfirmSignatureChange();
        }
        /// <summary>Asks before an operation that writes the whole file anew, which no signature survives.</summary>
        public static bool ConfirmRewrite(IAppHost host, string what) => host.Document?.HasSignatures != true ||
            Confirm(host, "Signed document", "This document is digitally signed. " + what + " writes the whole file anew, so the signature will no longer be valid in the new file.\n\nKeep the signed original as well. Continue?");

        public static void Try(IAppHost host, Action action)
        {
            try { action(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { host.ShowError(ex.Message); }
        }

        public static bool Confirm(IAppHost host, string title, string message, IWin32Window owner = null) =>
            host is MainForm m ? m.Ask(title, message, owner) : MessageBox.Show(owner ?? host.Window, message, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK;

        public static void Info(IAppHost host, string title, string message, IWin32Window owner = null)
        {
            if (host is MainForm m) m.Tell(title, message, owner); else MessageBox.Show(owner ?? host.Window, message, title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static string BaseName(IPdfDocument doc) =>
            doc?.FilePath == null ? "Untitled" : System.IO.Path.GetFileNameWithoutExtension(doc.FilePath);

        public const string PdfFilter = "PDF files (*.pdf)|*.pdf";
        public const string ImageFilter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff";

        public static string AskSave(IAppHost host, string title, string filter, string fileName, IWin32Window owner = null)
        {
            using (var d = new SaveFileDialog { Title = title, Filter = filter, FileName = fileName, OverwritePrompt = true, AddExtension = true })
            {
                if (host.Document?.FilePath != null) d.InitialDirectory = System.IO.Path.GetDirectoryName(host.Document.FilePath);
                return d.ShowDialog(owner ?? host.Window) == DialogResult.OK ? d.FileName : null;
            }
        }

        public static string[] AskOpen(IAppHost host, string title, string filter, bool multi = false, IWin32Window owner = null)
        {
            using (var d = new OpenFileDialog { Title = title, Filter = filter, Multiselect = multi, CheckFileExists = true })
                return d.ShowDialog(owner ?? host.Window) == DialogResult.OK ? d.FileNames : null;
        }

        /// <summary>Output must never be the file that is being read.</summary>
        public static void RequireOtherFile(string output, IPdfDocument doc)
        {
            if (doc?.FilePath != null && string.Equals(System.IO.Path.GetFullPath(output), System.IO.Path.GetFullPath(doc.FilePath), StringComparison.OrdinalIgnoreCase))
                throw new PdfException("Choose a different file name. The open document cannot be used as the output file here.");
        }

        public static string FormatPages(IEnumerable<int> pages)
        {
            var sb = new System.Text.StringBuilder(); var p = pages.ToList();
            for (int i = 0; i < p.Count;)
            {
                int j = i; while (j + 1 < p.Count && p[j + 1] == p[j] + 1) j++;
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(p[i] + 1); if (j > i) sb.Append('-').Append(p[j] + 1);
                i = j + 1;
            }
            return sb.ToString();
        }

        public static string FormatSize(long bytes) => bytes < 1024 ? bytes + " bytes" : bytes < 1024 * 1024 ? (bytes / 1024.0).ToString("0.#") + " KB" : (bytes / 1048576.0).ToString("0.##") + " MB";

        public static void Post(Control c, Action a)
        {
            if (c == null || c.IsDisposed) return;
            if (c.IsHandleCreated && !c.InvokeRequired) a(); else Ui.Post(c, a);
        }

        public static string Describe(AnnotationKind k)
        {
            switch (k)
            {
                case AnnotationKind.StrikeOut: return "Strikethrough";
                case AnnotationKind.FreeText: return "Text box";
                case AnnotationKind.Note: return "Note";
                case AnnotationKind.Ink: return "Drawing";
                case AnnotationKind.PolyLine: return "Connected lines";
                case AnnotationKind.FileAttachment: return "Attached file";
                case AnnotationKind.Redaction: return "Redaction mark";
                case AnnotationKind.Unknown: return "Comment";
                default: return k.ToString();
            }
        }
        public static string IconFor(AnnotationKind k)
        {
            switch (k)
            {
                case AnnotationKind.FreeText: return "textbox";
                case AnnotationKind.FileAttachment: return "attach";
                case AnnotationKind.Redaction: return "redact";
                case AnnotationKind.Unknown: return "note";
                default: return k.ToString().ToLowerInvariant();
            }
        }
    }

    /// <summary>Remembered look of a tool. One settings entry per tool.</summary>
    internal sealed class ToolStyle
    {
        public Color Color = Color.FromArgb(220, 38, 38);
        public Color? Fill;
        public float Opacity = 1f, Width = 1.5f, FontSize = 12f;
        public string FontName = "Arial";
        public Color TextColor = Color.Black;
        public float[] Dash; public string Overlay; public bool OverlayRepeat; public string Icon;

        public static string KeyFor(AnnotationKind kind) => "style." + kind.ToString().ToLowerInvariant();

        public static ToolStyle Load(AppSettings s, string key)
        {
            var r = Default(key);
            var v = (s.Get(key) ?? "").Split('|');
            if (v.Length < 7) return r;
            var ci = CultureInfo.InvariantCulture;
            if (int.TryParse(v[0], NumberStyles.HexNumber, ci, out int c)) r.Color = Color.FromArgb(255, Color.FromArgb(c));
            if (v[1] == "-") r.Fill = null; else if (int.TryParse(v[1], NumberStyles.HexNumber, ci, out c)) r.Fill = Color.FromArgb(255, Color.FromArgb(c));
            if (float.TryParse(v[2], NumberStyles.Float, ci, out float f)) r.Opacity = Math.Max(0.05f, Math.Min(1, f));
            if (float.TryParse(v[3], NumberStyles.Float, ci, out f)) r.Width = Math.Max(0, Math.Min(50, f));
            if (float.TryParse(v[4], NumberStyles.Float, ci, out f)) r.FontSize = Math.Max(2, Math.Min(300, f));
            if (v[5].Length > 0) r.FontName = v[5];
            if (int.TryParse(v[6], NumberStyles.HexNumber, ci, out c)) r.TextColor = Color.FromArgb(255, Color.FromArgb(c));
            if (v.Length < 10) return r; // written by an older version
            var d = v[7].Split(' ').Select(x => float.TryParse(x, NumberStyles.Float, ci, out float n) && n >= 0 ? n : 0).ToArray(); r.Dash = d.Sum() > 0 ? d : null;
            r.Overlay = v[8].Length == 0 ? null : Uri.UnescapeDataString(v[8]); r.OverlayRepeat = v[9] == "1"; if (v.Length > 10 && v[10].Length > 0) r.Icon = v[10];
            return r;
        }
        public void Save(AppSettings s, string key)
        {
            var ci = CultureInfo.InvariantCulture;
            s.Set(key, string.Join("|", Color.ToArgb().ToString("X8"), Fill.HasValue ? Fill.Value.ToArgb().ToString("X8") : "-", Opacity.ToString("0.###", ci),
                Width.ToString("0.###", ci), FontSize.ToString("0.###", ci), FontName.Replace("|", ""), TextColor.ToArgb().ToString("X8"),
                Dash == null ? "" : string.Join(" ", Dash.Select(x => x.ToString("0.###", ci))), Uri.EscapeDataString(Overlay ?? ""), OverlayRepeat ? "1" : "0", (Icon ?? "").Replace("|", "")));
        }
        private static ToolStyle Default(string key)
        {
            var r = new ToolStyle();
            switch (key)
            {
                case "style.highlight": r.Color = Color.FromArgb(255, 214, 51); break;
                case "style.note": case "style.fileattachment": r.Color = Color.FromArgb(255, 200, 40); break;
                case "style.underline": case "style.squiggly": r.Color = Color.FromArgb(22, 150, 72); break;
                case "style.ink": r.Color = Color.FromArgb(30, 90, 200); r.Width = 2f; break;
                case "style.freetext": r.Width = 1f; r.Fill = Color.White; r.Color = Color.FromArgb(120, 120, 120); break;
                case "style.callout": r.Width = 1f; r.Fill = Color.White; break;
                case "style.fill": r.Width = 0; r.Color = Color.Black; break;
                case "style.mark": r.Width = 1.8f; r.Color = Color.FromArgb(20, 40, 120); break;
                case "style.addtext": r.Width = 0; r.Color = Color.Black; break;
                case "style.redaction": r.Color = Color.Black; r.Fill = Color.Black; r.TextColor = Color.White; r.FontSize = 10; break;
            }
            return r;
        }
        public void ApplyTo(PdfAnnotation a)
        {
            a.Color = Color; a.FillColor = Fill; a.Opacity = Opacity; a.BorderWidth = Width; a.FontName = FontName; a.FontSize = FontSize; a.TextColor = TextColor; a.IconName = Icon; a.Dash = (float[])Dash?.Clone(); if (a.Kind == AnnotationKind.Redaction) { a.OverlayText = Overlay; a.OverlayRepeat = OverlayRepeat; }
        }
        public static ToolStyle From(PdfAnnotation a) => new ToolStyle
        {
            Color = a.Color, Fill = a.FillColor, Opacity = a.Opacity, Width = a.BorderWidth, FontName = a.FontName ?? "Arial", FontSize = a.FontSize, TextColor = a.TextColor, Dash = (float[])a.Dash?.Clone(), Overlay = a.OverlayText, OverlayRepeat = a.OverlayRepeat, Icon = a.IconName
        };
    }

    internal static class Geo
    {
        public static RectangleF Rect(PointF a, PointF b) => RectangleF.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        public static float Dist(PointF a, PointF b) => (float)Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        public static float SegDist(PointF p, PointF a, PointF b)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y, len = dx * dx + dy * dy;
            float t = len <= 0 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len));
            return Dist(p, new PointF(a.X + t * dx, a.Y + t * dy));
        }
        public static RectangleF BoundsOf(IEnumerable<PointF> pts, float pad = 0)
        {
            float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
            foreach (var p in pts) { l = Math.Min(l, p.X); t = Math.Min(t, p.Y); r = Math.Max(r, p.X); b = Math.Max(b, p.Y); }
            return l > r ? RectangleF.Empty : RectangleF.FromLTRB(l - pad, t - pad, r + pad, b + pad);
        }
        public static PointF Snap(PointF from, PointF to, bool line)
        {
            float dx = to.X - from.X, dy = to.Y - from.Y;
            if (line)
            {
                double ang = Math.Round(Math.Atan2(dy, dx) / (Math.PI / 4)) * (Math.PI / 4), len = Math.Sqrt(dx * dx + dy * dy);
                return new PointF(from.X + (float)(Math.Cos(ang) * len), from.Y + (float)(Math.Sin(ang) * len));
            }
            float s = Math.Max(Math.Abs(dx), Math.Abs(dy));
            return new PointF(from.X + (dx < 0 ? -s : s), from.Y + (dy < 0 ? -s : s));
        }
        public static PointF Clamp(PointF p, SizeF page) => new PointF(Math.Max(0, Math.Min(page.Width, p.X)), Math.Max(0, Math.Min(page.Height, p.Y)));
        /// <summary>Box dragged from one point to another that keeps width / height and stays on the page.</summary>
        public static RectangleF Proportional(PointF from, PointF to, float ratio, SizeF page)
        {
            bool left = to.X < from.X, up = to.Y < from.Y; float w = Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y) * ratio);
            w = Math.Max(1, Math.Min(w, Math.Min(left ? from.X : page.Width - from.X, (up ? from.Y : page.Height - from.Y) * ratio))); return new RectangleF(left ? from.X - w : from.X, up ? from.Y - w / ratio : from.Y, w, w / ratio);
        }
        public static RectangleF Clamp(RectangleF r, SizeF page)
        {
            r.X = Math.Max(0, Math.Min(r.X, page.Width - r.Width)); r.Y = Math.Max(0, Math.Min(r.Y, page.Height - r.Height));
            return r;
        }

        public static PdfAnnotation Copy(PdfAnnotation a)
        {
            var c = a.Clone();
            if (a.Quads != null) c.Quads = (RectangleF[])a.Quads.Clone();
            if (a.Strokes != null) c.Strokes = a.Strokes.Select(s => (PointF[])s.Clone()).ToList();
            return c;
        }
        /// <summary>Copy of the annotation with every coordinate mapped from one rectangle to another.</summary>
        public static PdfAnnotation Remap(PdfAnnotation a, RectangleF from, RectangleF to)
        {
            var c = Copy(a);
            float sx = from.Width < 0.01f ? 1 : to.Width / from.Width, sy = from.Height < 0.01f ? 1 : to.Height / from.Height;
            PointF M(PointF p) => new PointF(to.X + (p.X - from.X) * sx, to.Y + (p.Y - from.Y) * sy);
            RectangleF R(RectangleF r) => Rect(M(r.Location), M(new PointF(r.Right, r.Bottom)));
            c.Bounds = R(a.Bounds);
            if (c.Quads != null) c.Quads = c.Quads.Select(R).ToArray();
            if (c.Strokes != null) c.Strokes = c.Strokes.Select(s => s.Select(M).ToArray()).ToList();
            return c;
        }
        public static bool IsVertexKind(AnnotationKind k) => k == AnnotationKind.Line || k == AnnotationKind.Arrow || k == AnnotationKind.Polygon || k == AnnotationKind.PolyLine;
        public static bool IsMarkup(AnnotationKind k) => k == AnnotationKind.Highlight || k == AnnotationKind.Underline || k == AnnotationKind.StrikeOut || k == AnnotationKind.Squiggly;

        public static bool Hit(PdfAnnotation a, PointF p, float tol)
        {
            var b = a.Bounds; b.Inflate(tol, tol);
            if ((IsMarkup(a.Kind) || a.Kind == AnnotationKind.Redaction) && a.Quads != null && a.Quads.Length > 0) return a.Quads.Any(q => { q.Inflate(tol / 2, tol / 2); return q.Contains(p); });
            if (IsVertexKind(a.Kind) || a.Kind == AnnotationKind.Ink)
            {
                if (a.Strokes == null || a.Strokes.Count == 0) return b.Contains(p);
                float d = tol + a.BorderWidth / 2;
                foreach (var s in a.Strokes)
                {
                    if (s.Length == 1 && Dist(s[0], p) <= d) return true;
                    for (int i = 1; i < s.Length; i++) if (SegDist(p, s[i - 1], s[i]) <= d) return true;
                    if (a.Kind == AnnotationKind.Polygon && s.Length > 2)
                    {
                        if (SegDist(p, s[s.Length - 1], s[0]) <= d) return true;
                        if (a.FillColor.HasValue) using (var path = new GraphicsPath()) { path.AddPolygon(s); if (path.IsVisible(p)) return true; }
                    }
                }
                return false;
            }
            if ((a.Kind == AnnotationKind.Rectangle || a.Kind == AnnotationKind.Ellipse) && !a.FillColor.HasValue && a.Bounds.Width > tol * 5 && a.Bounds.Height > tol * 5)
            {
                var inner = a.Bounds; inner.Inflate(-tol * 1.5f - a.BorderWidth, -tol * 1.5f - a.BorderWidth);
                if (a.Kind == AnnotationKind.Ellipse) using (var o = new GraphicsPath()) using (var i = new GraphicsPath()) { o.AddEllipse(b); i.AddEllipse(inner); return o.IsVisible(p) && !i.IsVisible(p); }
                return b.Contains(p) && !inner.Contains(p);
            }
            return b.Contains(p);
        }
    }

    /// <summary>Draws a live preview of an annotation in the viewer overlay.</summary>
    internal static class Ghost
    {
        public static PointF Pt(Func<RectangleF, RectangleF> map, PointF p) => map(new RectangleF(p, SizeF.Empty)).Location;
        public static float Scale(Func<RectangleF, RectangleF> map) => Math.Max(0.01f, map(new RectangleF(0, 0, 100, 100)).Width / 100f);

        public static void Draw(Graphics g, PdfAnnotation a, Func<RectangleF, RectangleF> map)
        {
            var old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            int alpha = (int)(Math.Max(0.15f, a.Opacity) * 255);
            var r = map(a.Bounds); float unit = Math.Max(0.1f, a.BorderWidth);
            using (var pen = new Pen(Color.FromArgb(alpha, a.Color), Math.Max(1f, a.BorderWidth * Scale(map))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var fill = a.FillColor.HasValue ? new SolidBrush(Color.FromArgb(alpha, a.FillColor.Value)) : null)
                {
                if (a.Dash != null && a.Dash.Length > 0 && a.Dash.Length % 2 == 0 && a.Dash.All(x => x > 0)) pen.DashPattern = a.Dash.Select(x => x / unit).ToArray();
                switch (a.Kind)
                {
                    case AnnotationKind.Highlight:
                        using (var b = new SolidBrush(Color.FromArgb(110, a.Color))) foreach (var q in a.Quads ?? new RectangleF[0]) g.FillRectangle(b, map(q));
                        break;
                    case AnnotationKind.Underline: case AnnotationKind.Squiggly: case AnnotationKind.StrikeOut:
                        pen.Width = 1.5f;
                        foreach (var q in a.Quads ?? new RectangleF[0])
                        {
                            float y = a.Kind == AnnotationKind.StrikeOut ? q.Top + q.Height * 0.55f : q.Bottom - q.Height * 0.08f;
                            g.DrawLine(pen, Pt(map, new PointF(q.Left, y)), Pt(map, new PointF(q.Right, y)));
                        }
                        break;
                    case AnnotationKind.Redaction:
                        using (var b = new SolidBrush(Color.FromArgb(70, 200, 0, 0))) using (var p2 = new Pen(Color.FromArgb(200, 0, 0), 1.5f))
                            foreach (var q in a.Quads ?? new[] { a.Bounds }) { var m = map(q); g.FillRectangle(b, m); g.DrawRectangle(p2, m.X, m.Y, m.Width, m.Height); }
                        break;
                    case AnnotationKind.Rectangle:
                        if (fill != null) g.FillRectangle(fill, r);
                        if (a.BorderWidth > 0) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                        break;
                    case AnnotationKind.Ellipse:
                        if (fill != null) g.FillEllipse(fill, r);
                        if (a.BorderWidth > 0) g.DrawEllipse(pen, r);
                        break;
                    case AnnotationKind.Ink: case AnnotationKind.Line: case AnnotationKind.Arrow: case AnnotationKind.PolyLine: case AnnotationKind.Polygon: case AnnotationKind.Callout:
                        foreach (var s in a.Strokes ?? new List<PointF[]>())
                        {
                            var pts = s.Select(p => Pt(map, p)).ToArray();
                            if (pts.Length == 1) { using (var b = new SolidBrush(pen.Color)) g.FillEllipse(b, pts[0].X - pen.Width / 2, pts[0].Y - pen.Width / 2, pen.Width, pen.Width); continue; }
                            if (a.Kind == AnnotationKind.Polygon && pts.Length > 2) { if (fill != null) g.FillPolygon(fill, pts); g.DrawPolygon(pen, pts); }
                            else g.DrawLines(pen, pts);
                            if (a.Kind == AnnotationKind.Arrow) Head(g, pen, pts[pts.Length - 2], pts[pts.Length - 1]);
                            if (a.Kind == AnnotationKind.Callout) Head(g, pen, pts[1], pts[0]);
                        }
                        if (a.Kind == AnnotationKind.Callout) Dashed(g, r);
                        break;
                    case AnnotationKind.Stamp:
                        if (a.Image != null) g.DrawImage(a.Image, r); else Dashed(g, r);
                        break;
                    default: Dashed(g, r); break;
                }
                }
            g.SmoothingMode = old;
        }
        public static void Head(Graphics g, Pen pen, PointF from, PointF tip)
        {
            double ang = Math.Atan2(tip.Y - from.Y, tip.X - from.X), len = 6 + pen.Width * 3; pen.DashStyle = DashStyle.Solid;
            foreach (var d in new[] { 2.6, -2.6 }) g.DrawLine(pen, tip, new PointF(tip.X + (float)(Math.Cos(ang + d) * len), tip.Y + (float)(Math.Sin(ang + d) * len)));
        }
        public static void Dashed(Graphics g, RectangleF r, Color? color = null)
        {
            using (var w = new Pen(Color.White, 1f)) g.DrawRectangle(w, r.X, r.Y, r.Width, r.Height);
            using (var p = new Pen(color ?? Color.FromArgb(0, 110, 200), 1f) { DashStyle = DashStyle.Dash }) g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
        }
        public static void Handle(Graphics g, PointF c, int size = 7)
        {
            var r = new RectangleF(c.X - size / 2f, c.Y - size / 2f, size, size);
            g.FillRectangle(Brushes.White, r);
            using (var p = new Pen(Color.FromArgb(0, 110, 200), 1.4f)) g.DrawRectangle(p, r.X, r.Y, r.Width, r.Height);
        }
    }
}
