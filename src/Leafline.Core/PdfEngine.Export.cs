using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace Leafline.Core
{
    public static partial class PdfEngine
    {
        /// <summary>One file per page. TIFF gives a single file with all pages.</summary>
        public static void ExportImages(IPdfDocument doc, int[] pages, string directory, string baseName, ImageExportFormat format, int dpi, IProgress<double> progress, CancellationToken ct)
        {
            var d = Own(doc); d.Require(PdfPermissions.Copy, "exporting pages as pictures"); pages = d.CheckPages(pages, false);
            if (dpi < 10 || dpi > 2400) throw new PdfException("Choose a resolution between 10 and 2400 dpi.");
            if (!Directory.Exists(directory)) throw new PdfException("The folder \"" + directory + "\" does not exist.");
            baseName = PdfDocument.SafeName(string.IsNullOrWhiteSpace(baseName) ? "Page" : baseName); var files = new List<string>(); var digits = new string('0', Math.Max(2, d.PageCount.ToString().Length));
            string Free(string stem, string ext) { var p = Path.Combine(directory, stem + ext); for (int k = 2; File.Exists(p); k++) p = Path.Combine(directory, stem + " (" + k + ")" + ext); files.Add(p); return p; }
            Bitmap Draw(int page)
            {
                var s = d.GetPageSize(page); float scale = dpi / 72f; long w = Math.Max(1, (long)Math.Round(s.Width * scale)), h = Math.Max(1, (long)Math.Round(s.Height * scale));
                if (w * h > 1 << 28) throw new PdfException("Page " + (page + 1) + " is too large for " + dpi + " dpi. Choose a lower resolution.");
                using (var b = d.Render(page, scale, new Rectangle(0, 0, (int)w, (int)h), 0, RenderFlags.Default, ct)) { var r = b.Clone(new Rectangle(0, 0, b.Width, b.Height), PixelFormat.Format24bppRgb); r.SetResolution(dpi, dpi); return r; }
            }
            Bitmap tiff = null; EncoderParameters ep = null;
            try
            {
                if (format == ImageExportFormat.Tiff)
                {
                    var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Tiff.Guid); ep = new EncoderParameters(2); ep.Param[1] = new EncoderParameter(System.Drawing.Imaging.Encoder.Compression, (long)EncoderValue.CompressionLZW);
                    void Flag(EncoderValue v) => ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)v);
                    for (int i = 0; i < pages.Length; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (i == 0) { tiff = Draw(pages[0]); Flag(EncoderValue.MultiFrame); tiff.Save(Free(baseName, ".tif"), codec, ep); }
                        else using (var b = Draw(pages[i])) { Flag(EncoderValue.FrameDimensionPage); tiff.SaveAdd(b, ep); }
                        progress?.Report((i + 1.0) / pages.Length);
                    }
                    Flag(EncoderValue.Flush); using (var last = new EncoderParameters(1)) { last.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.Flush); tiff.SaveAdd(last); }
                    return;
                }
                for (int i = 0; i < pages.Length; i++)
                {
                    ct.ThrowIfCancellationRequested(); var path = Free(baseName + "_" + (pages[i] + 1).ToString(digits), format == ImageExportFormat.Png ? ".png" : ".jpg");
                    using (var b = Draw(pages[i]))
                        if (format == ImageExportFormat.Png) b.Save(path, ImageFormat.Png);
                        else using (var q = new EncoderParameters(1)) { q.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L); b.Save(path, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), q); }
                    progress?.Report((i + 1.0) / pages.Length);
                }
            }
            catch (Exception e)
            {
                tiff?.Dispose(); tiff = null; foreach (var f in files) try { File.Delete(f); } catch (Exception) { }
                if (e is System.Runtime.InteropServices.ExternalException || e is IOException || e is UnauthorizedAccessException) throw new PdfException("The pictures could not be written. Check the folder and the free space.", e);
                throw;
            }
            finally { tiff?.Dispose(); ep?.Dispose(); }
        }

        /// <summary>UTF-8 text; pages are separated by a form feed.</summary>
        public static void ExportText(IPdfDocument doc, int[] pages, string path)
        {
            var d = Own(doc); d.Require(PdfPermissions.Copy, "copying text"); pages = d.CheckPages(pages, false); var sb = new StringBuilder("\uFEFF");
            for (int i = 0; i < pages.Length; i++) { if (i > 0) sb.Append("\r\n\f"); sb.Append(System.Text.RegularExpressions.Regex.Replace(d.LoadText(pages[i]).AllText, "\r\n|\r|\n", "\r\n")); }
            sb.Append("\r\n"); PdfDocument.WriteFile(path, Encoding.UTF8.GetBytes(sb.ToString()));
        }

        // ------------------------------------------------------------ Word

        private sealed class Block { public RectangleF Box; public StringBuilder Text = new StringBuilder(); public Bitmap Image; public string Font; public float Size; public bool Bold, Italic; public Color Color; public float LastWidth, Left; }

        /// <summary>Paragraphs and pictures in reading order. Columns, tables and exact positions are not reproduced.</summary>
        public static void ExportDocx(IPdfDocument doc, int[] pages, string path, IProgress<double> progress, CancellationToken ct)
        {
            var d = Own(doc); d.Require(PdfPermissions.Copy, "copying the content"); pages = d.CheckPages(pages, false); var ms = new MemoryStream(); var body = new StringBuilder(); var rels = new StringBuilder(); int images = 0;
            string X(string s) => System.Security.SecurityElement.Escape(new string(s.Where((c, i) => System.Xml.XmlConvert.IsXmlChar(c) || char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) || char.IsLowSurrogate(c) && i > 0 && char.IsHighSurrogate(s[i - 1])).ToArray()));
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
            {
                void Part(string name, string xml) { using (var s = zip.CreateEntry(name).Open()) { var b = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + xml); s.Write(b, 0, b.Length); } }
                for (int k = 0; k < pages.Length; k++)
                {
                    ct.ThrowIfCancellationRequested(); var size = d.GetPageSize(pages[k]); bool first = k > 0;
                    foreach (var b in Blocks(d, pages[k]))
                    {
                        body.Append("<w:p><w:pPr>").Append(first ? "<w:pageBreakBefore/>" : "").Append("<w:spacing w:after=\"120\"/></w:pPr>"); first = false;
                        if (b.Image != null)
                        {
                            using (b.Image)
                            {
                                images++; bool alpha = HasAlpha(b.Image); var name = "image" + images + (alpha ? ".png" : ".jpg");
                                using (var s = zip.CreateEntry("word/media/" + name, CompressionLevel.NoCompression).Open())
                                    if (alpha) using (var t = new MemoryStream()) { b.Image.Save(t, ImageFormat.Png); t.WriteTo(s); } else { var j = PdfDocument.ToGrayAwareJpeg(b.Image, 90, out _); s.Write(j, 0, j.Length); }
                                rels.Append("<Relationship Id=\"rI" + images + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/" + name + "\"/>");
                                float fit = Math.Min(1, Math.Min((size.Width - 72) / Math.Max(1, b.Box.Width), (size.Height - 100) / Math.Max(1, b.Box.Height))); if (fit <= 0) fit = .1f; long cx = Math.Max(1, (long)(b.Box.Width * fit * 12700)), cy = Math.Max(1, (long)(b.Box.Height * fit * 12700));
                                body.Append("<w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"" + cx + "\" cy=\"" + cy + "\"/><wp:docPr id=\"" + images + "\" name=\"Picture " + images + "\"/><a:graphic xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:nvPicPr><pic:cNvPr id=\"" + images + "\" name=\"" + name + "\"/><pic:cNvPicPr/></pic:nvPicPr><pic:blipFill><a:blip r:embed=\"rI" + images + "\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"" + cx + "\" cy=\"" + cy + "\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r>");
                            }
                        }
                        else
                        {
                            var f = X(b.Font); int half = Math.Max(2, Math.Min(3276, (int)Math.Round(b.Size * 2)));
                            body.Append("<w:r><w:rPr><w:rFonts w:ascii=\"" + f + "\" w:hAnsi=\"" + f + "\" w:cs=\"" + f + "\"/>" + (b.Bold ? "<w:b/>" : "") + (b.Italic ? "<w:i/>" : "") + "<w:color w:val=\"" + (b.Color.ToArgb() & 0xFFFFFF).ToString("X6") + "\"/><w:sz w:val=\"" + half + "\"/><w:szCs w:val=\"" + half + "\"/></w:rPr><w:t xml:space=\"preserve\">" + X(b.Text.ToString().Trim()) + "</w:t></w:r>");
                        }
                        body.Append("</w:p>");
                    }
                    if (first && k > 0) body.Append("<w:p><w:pPr><w:pageBreakBefore/></w:pPr></w:p>");       // an empty page
                    progress?.Report((k + 1.0) / pages.Length);
                }
                var ps = d.GetPageSize(pages[0]); int T(float pt) => Math.Max(144, Math.Min(31680, (int)Math.Round(pt * 20)));
                Part("word/document.xml", "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\"><w:body>" + body +
                    "<w:sectPr><w:pgSz w:w=\"" + T(ps.Width) + "\" w:h=\"" + T(ps.Height) + "\"" + (ps.Width > ps.Height ? " w:orient=\"landscape\"" : "") + "/><w:pgMar w:top=\"720\" w:right=\"720\" w:bottom=\"720\" w:left=\"720\" w:header=\"360\" w:footer=\"360\" w:gutter=\"0\"/></w:sectPr></w:body></w:document>");
                Part("word/_rels/document.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + rels + "</Relationships>");
                Part("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
                Part("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"jpg\" ContentType=\"image/jpeg\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            }
            PdfDocument.WriteFile(path, ms.ToArray());
        }
        private static bool HasAlpha(Bitmap b)
        {
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb); var row = new byte[b.Width * 4];
            try { for (int y = 0; y < b.Height; y++) { System.Runtime.InteropServices.Marshal.Copy(d.Scan0 + y * d.Stride, row, 0, row.Length); for (int x = 3; x < row.Length; x += 4) if (row[x] != 255) return true; } return false; } finally { b.UnlockBits(d); }
        }

        private static List<Block> Blocks(PdfDocument d, int page)
        {
            var t = d.LoadText(page); var styles = d.Styles(page); var r = new List<Block>(); Block cur = null; float width = d.GetPageSize(page).Width;
            for (int i = 0; i < t.Chars.Length;)
            {
                int s = i; while (i < t.Chars.Length && t.Chars[i] != '\r' && t.Chars[i] != '\n') i++; int e = i; while (i < t.Chars.Length && (t.Chars[i] == '\r' || t.Chars[i] == '\n')) i++;
                var rects = PdfDocument.Rects(t, s, e - s); var text = t.String(s, e - s); if (rects.Length == 0 || string.IsNullOrWhiteSpace(text)) continue;
                var box = rects.Aggregate(RectangleF.Union); var mid = new PointF(box.Left + Math.Min(2, box.Width / 2), box.Top + box.Height / 2); var st = styles.LastOrDefault(x => RectangleF.Inflate(x.Bounds, 1, 1).Contains(mid));
                float size = st != null && st.FontSize > 0 ? st.FontSize : Math.Max(4, box.Height * .87f); var face = Fonts.FontFace.Parse(st?.FontName); int std = Fonts.FontFace.Standard(face.Family);
                var font = std == 0 ? "Arial" : std == 1 ? "Times New Roman" : std == 2 ? "Courier New" : face.Family; var color = st?.Color ?? Color.Black;
                // Same paragraph: next line, same look, previous line nearly full.
                float gap = cur == null ? 0 : box.Top - cur.Box.Bottom;
                if (cur != null && cur.Font == font && Math.Abs(cur.Size - size) < .6f && cur.Bold == face.Bold && cur.Italic == face.Italic && cur.Color == color && gap > -box.Height * .5f && gap < box.Height * .6f && Math.Abs(box.Left - cur.Left) < size * 2.5f && cur.LastWidth > cur.Box.Width * .8f && cur.Box.Width > width * .35f)
                {
                    int last = cur.Text.Length - 1; bool hyphen = t.Hyphens != null && s > 0 && LineHyphen(t, s); if (hyphen && last >= 0 && cur.Text[last] == '-') cur.Text.Length = last; else if (cur.Text[last] != ' ' && !(cur.Text[last] >= 0x2E80 && cur.Text[last] < 0xAC00)) cur.Text.Append(' ');
                    cur.Text.Append(text); cur.Box = RectangleF.Union(cur.Box, box); cur.LastWidth = box.Width; continue;
                }
                cur = new Block { Box = box, Font = font, Size = size, Bold = face.Bold, Italic = face.Italic, Color = color, LastWidth = box.Width, Left = box.Left }; cur.Text.Append(text); r.Add(cur);
            }
            foreach (var p in d.Read(() => d.Pictures(page))) { int at = r.FindIndex(b => b.Image == null && b.Box.Top > p.Key.Top); r.Insert(at < 0 ? r.Count : at, new Block { Box = p.Key, Image = p.Value }); }
            return r;
        }
        private static bool LineHyphen(TextPage t, int next) { for (int i = next - 1; i >= 0; i--) if (t.Chars[i] != '\r' && t.Chars[i] != '\n' && t.Chars[i] != ' ') return t.Hyphens[i]; return false; }
    }
}
