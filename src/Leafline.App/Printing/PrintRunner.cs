using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.Threading;
using Leafline.Core;

namespace Leafline.App.Printing
{
    /// <summary>Sends planned sheets to a printer. Pages are drawn in bands, so memory does not depend on resolution or paper size.</summary>
    internal static class PrintRunner
    {
        const int BandPixels = 2 << 20; // 8 MB

        public static void Print(IPdfDocument doc, List<Sheet> sheets, PrinterSettings printer, PageSettings page, RenderFlags flags, int dpi, bool borders, bool paperFromPage, IProgress<double> progress, CancellationToken ct)
        {
            if ((doc.Permissions & PdfPermissions.Print) == 0) throw new PdfException("The author of this document does not allow printing.");
            if ((doc.Permissions & PdfPermissions.PrintHighQuality) == 0) dpi = Math.Min(dpi, 150); if (sheets.Count == 0) throw new PdfException("There are no pages to print.");
            using (var job = new PrintDocument { PrinterSettings = printer, DefaultPageSettings = page, PrintController = new StandardPrintController(), OriginAtMargins = false, DocumentName = doc.FilePath == null ? "Leafline PDF" : System.IO.Path.GetFileName(doc.FilePath) })
            {
                int i = 0; Exception problem = null; var sizes = paperFromPage ? new Papers(printer) : null;
                job.QueryPageSettings += (s, e) => { if (ct.IsCancellationRequested) { e.Cancel = true; return; } var sheet = sheets[i]; e.PageSettings.Landscape = sheet.Landscape; if (paperFromPage) { var z = sheet.Size; float w = Math.Min(z.Width, z.Height), h = Math.Max(z.Width, z.Height); e.PageSettings.PaperSize = sizes.Match(w, h); } };
                job.PrintPage += (s, e) =>
                {
                    try
                    {
                        var g = e.Graphics; g.PageUnit = GraphicsUnit.Point; g.TranslateTransform(-e.PageSettings.HardMarginX * 0.72f, -e.PageSettings.HardMarginY * 0.72f);
                        Draw(g, doc, sheets[i], flags | RenderFlags.Printing, dpi, borders, ct); i++; progress?.Report((double)i / sheets.Count); e.HasMorePages = i < sheets.Count;
                    }
                    catch (Exception x) { problem = x; e.Cancel = true; }
                };
                job.Print(); if (problem != null && !(problem is OperationCanceledException)) throw new PdfException("Printing stopped: " + problem.Message, problem); ct.ThrowIfCancellationRequested();
            }
        }
        /// <summary>Asking the driver for its sizes is slow, so it is done once per job.</summary>
        sealed class Papers
        {
            readonly List<PaperSize> all = new List<PaperSize>(); readonly Dictionary<(int, int), PaperSize> found = new Dictionary<(int, int), PaperSize>();
            public Papers(PrinterSettings p) { foreach (PaperSize s in p.PaperSizes) all.Add(s); }
            public PaperSize Match(float w, float h) { var k = ((int)(w * 10), (int)(h * 10)); return found.TryGetValue(k, out var s) ? s : found[k] = Find(w, h); }
            PaperSize Find(float w, float h)
            {
            foreach (var s in all) if (Math.Abs(s.Width * 0.72f - w) < 4 && Math.Abs(s.Height * 0.72f - h) < 4) return s; return new PaperSize("PDF page", (int)Math.Round(w / 0.72f), (int)Math.Round(h / 0.72f));
            }
        }
        /// <summary>g uses points with the origin at the corner of the sheet. Also used for the preview.</summary>
        public static void Draw(Graphics g, IPdfDocument doc, Sheet sheet, RenderFlags flags, float dpi, bool borders, CancellationToken ct)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.PixelOffsetMode = PixelOffsetMode.Half;
            foreach (var it in sheet.Items)
            {
                var s = doc.GetPageSize(it.Page); float k = it.Bounds.Width / (it.Rotation % 180 == 0 ? s.Width : s.Height), px = dpi / 72f * k; int w = Math.Max(1, (int)Math.Round(it.Bounds.Width * dpi / 72)), h = Math.Max(1, (int)Math.Round(it.Bounds.Height * dpi / 72));
                int band = Math.Max(16, Math.Min(h, BandPixels / w));
                for (int y = 0; y < h; y += band)
                {
                    ct.ThrowIfCancellationRequested(); int rows = Math.Min(band, h - y), extra = Math.Min(rows + 1, h - y); // one row of overlap hides seams
                    using (var b = doc.Render(it.Page, px, new Rectangle(0, y, w, extra), it.Rotation, flags, ct)) if (b != null) g.DrawImage(b, new RectangleF(it.Bounds.X, it.Bounds.Y + y * it.Bounds.Height / h, it.Bounds.Width, extra * it.Bounds.Height / h), new RectangleF(0, 0, b.Width, b.Height), GraphicsUnit.Pixel);
                }
            }
            if (borders) using (var p = new Pen(Color.Black, 0.5f)) foreach (var c in sheet.Cells) g.DrawRectangle(p, c.X, c.Y, c.Width, c.Height);
        }
    }
}
