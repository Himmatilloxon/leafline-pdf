using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    public static partial class PdfEngine
    {
        public static IPdfDocument CreateFromImages(IEnumerable<string> imagePaths)
        {
            var paths = (imagePaths ?? new string[0]).ToList();
            if (paths.Count == 0) throw new PdfException("Choose at least one image.");
            var d = NewDocument(new SizeF(612, 792), 1);
            try
            {
                var pages = new List<int>();
                // Each picture is committed on its own, so that only one is in memory at a time.
                foreach (var p in paths) d.Edit("", new DocumentChangedEventArgs(ChangeKind.Structure), () => pages.AddRange(d.ImagePages(p)));
                d.Edit("", new DocumentChangedEventArgs(ChangeKind.Structure), () => d.ReplaceAllPages(pages));
                d.ForgetHistory();
                return d;
            }
            catch { d.Dispose(); throw; }
        }

        private static bool IsPdf(string path)
        {
            try
            {
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[1024]; int n = f.Read(b, 0, b.Length);
                    return CosDocument.IndexOf(b.Take(n).ToArray(), "%PDF-", 0) >= 0;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return true; }     // Open gives the proper message
        }

        public static void Combine(IReadOnlyList<CombineItem> items, string outputPath, bool addBookmarks, IProgress<double> progress, CancellationToken ct)
        {
            if (items == null || items.Count == 0) throw new PdfException("Choose at least one file.");
            using (var d = NewDocument(new SizeF(612, 792), 1))
            {
                var pages = new List<int>(); var marks = new List<PdfBookmark>(); var change = new DocumentChangedEventArgs(ChangeKind.Structure);
                for (int i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var it = items[i]; int first = pages.Count; var mark = new PdfBookmark { Title = Path.GetFileNameWithoutExtension(it.Path), Page = first, Open = false };
                    if (IsPdf(it.Path))
                    {
                        using (var src = PdfDocument.OpenSource(it.Path, it.Password))
                        {
                            var list = src.CheckPages(it.Pages, false);
                            d.Edit("", change, () => { pages.AddRange(d.ImportPages(src, list, out var im)); if (it.Pages == null) d.CopyAttachments(src, im); });
                            var to = new Dictionary<int, int>(); for (int k = list.Length - 1; k >= 0; k--) to[list[k]] = first + k;
                            mark.Children = PdfDocument.Remap(src.Outline.Get(), to, true);
                        }
                    }
                    else d.Edit("", change, () =>
                    {
                        var l = d.ImagePages(it.Path);
                        pages.AddRange(it.Pages == null ? l : it.Pages.Select(p => p >= 0 && p < l.Count ? l[p] : throw new PdfException(Path.GetFileName(it.Path) + " has no page " + (p + 1) + ".")).Distinct());
                    });
                    marks.Add(mark);
                    progress?.Report((i + 1) * .7 / items.Count);
                }
                d.Edit("", change, () => d.ReplaceAllPages(pages));
                if (addBookmarks) d.Outline.Set(marks);
                else { var own = marks.SelectMany(m => m.Children).ToList(); if (own.Count > 0) d.Outline.Set(own); }
                d.SaveCopy(outputPath, null, progress == null ? null : new Scaled(progress), ct);
            }
        }
        private sealed class Scaled : IProgress<double> { private readonly IProgress<double> _p; public Scaled(IProgress<double> p) { _p = p; } public void Report(double v) => _p.Report(.7 + .3 * v); }
    }

    internal sealed partial class PdfDocument
    {
        internal void ReplaceAllPages(List<int> pages) => SetPages(pages);
        /// <summary>A freshly created document starts without undo steps but counts as unsaved.</summary>
        internal void ForgetHistory() { lock (_sync) { _undo.Clear(); _redo.Clear(); } }

        internal void CopyAttachments(PdfDocument src, CosImporter im)
        {
            var files = src.EmbeddedFiles(); if (files.Count == 0) return;
            var l = EmbeddedFiles();
            foreach (var f in files)
            {
                var name = f.Key.Text; var key = name; for (int n = 2; l.Any(x => x.Key.Text == key); n++) key = name + " (" + n + ")";
                l.Add(new KeyValuePair<CosString, object>(new CosString(key), im.Import(f.Value)));
            }
            WriteEmbeddedFiles(l);
        }

        /// <summary>One page per picture (per frame for TIFF), sized by its resolution. JPEG data is stored unchanged.</summary>
        internal List<int> ImagePages(string path)
        {
            var r = new List<int>(); var name = Path.GetFileName(path);
            byte[] data;
            try { data = File.ReadAllBytes(path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException) { throw new PdfException("\"" + name + "\" cannot be read.", e); }
            Bitmap bmp;
            try { bmp = new Bitmap(new MemoryStream(data)); }
            catch (ArgumentException e) { throw new PdfException("\"" + name + "\" is not a supported picture or PDF.", e); }
            using (bmp)
            {
                bool tiff = bmp.RawFormat.Guid == ImageFormat.Tiff.Guid, jpeg = bmp.RawFormat.Guid == ImageFormat.Jpeg.Guid;
                int frames = tiff ? bmp.GetFrameCount(FrameDimension.Page) : 1;
                for (int i = 0; i < frames; i++)
                {
                    try { if (frames > 1) bmp.SelectActiveFrame(FrameDimension.Page, i); }
                    catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException || e is OutOfMemoryException) { throw new PdfException("\"" + name + "\" is damaged.", e); }
                    int o = 1; const int Orientation = 0x112;
                    if (bmp.PropertyIdList.Contains(Orientation)) { var v = bmp.GetPropertyItem(Orientation).Value; if (v != null && v.Length > 0) o = v[0]; }
                    CosStream raw = jpeg ? JpegObject(data) : null; int rotate = 0;
                    if (raw != null && (o == 1 || o == 3 || o == 6 || o == 8)) rotate = o == 3 ? 180 : o == 6 ? 90 : o == 8 ? 270 : 0;
                    else
                    {
                        raw = null;
                        var turn = new[] { RotateFlipType.RotateNoneFlipNone, RotateFlipType.RotateNoneFlipX, RotateFlipType.Rotate180FlipNone, RotateFlipType.RotateNoneFlipY, RotateFlipType.Rotate90FlipX, RotateFlipType.Rotate90FlipNone, RotateFlipType.Rotate270FlipX, RotateFlipType.Rotate270FlipNone };
                        if (o > 1 && o <= 8) bmp.RotateFlip(turn[o - 1]);
                    }
                    double dx = bmp.HorizontalResolution, dy = bmp.VerticalResolution;
                    if (!(dx >= 20 && dx <= 5000)) dx = 96; if (!(dy >= 20 && dy <= 5000)) dy = dx;
                    double w = bmp.Width * 72 / dx, h = bmp.Height * 72 / dy, k = Math.Min(1, 14400 / Math.Max(w, h)); w = Math.Max(3, w * k); h = Math.Max(3, h * k);
                    var img = raw != null ? Cos.Add(raw) : AddImageObject(bmp);
                    var pr = NewPage(new SizeF((float)w, (float)h)); var p = (CosDict)Cos.Resolve(pr);
                    p["Rotate"] = (long)rotate; p["Resources"] = new CosDict().Set("XObject", new CosDict().Set("Im0", img));
                    p["Contents"] = Cos.Add(CosStream.Flate(null, CosText.Latin1.GetBytes("q " + Mx.N(Math.Round(w, 3)) + " 0 0 " + Mx.N(Math.Round(h, 3)) + " 0 0 cm /Im0 Do Q\n")));
                    r.Add(pr.Num);
                }
            }
            return r;
        }

        /// <summary>Image object around unmodified JPEG data, or null when the data is unusual.</summary>
        internal static CosStream JpegObject(byte[] b)
        {
            int i = 2; bool adobe = false;
            while (i + 9 < b.Length && b[i] == 0xFF)
            {
                int m = b[i + 1], len = b[i + 2] << 8 | b[i + 3];
                if (m == 0xFF) { i++; continue; }
                if (m == 0xEE && len >= 12 && b[i + 4] == 'A' && b[i + 5] == 'd') adobe = true;
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                {
                    if (b[i + 4] != 8 || m > 0xC2) return null;
                    int h = b[i + 5] << 8 | b[i + 6], w = b[i + 7] << 8 | b[i + 8], n = b[i + 9];
                    if (w == 0 || h == 0 || n != 1 && n != 3 && n != 4) return null;
                    var d = new CosDict().SetName("Type", "XObject").SetName("Subtype", "Image").Set("Width", (long)w).Set("Height", (long)h).Set("BitsPerComponent", 8L)
                        .SetName("ColorSpace", n == 1 ? "DeviceGray" : n == 3 ? "DeviceRGB" : "DeviceCMYK").SetName("Filter", "DCTDecode");
                    if (n == 4 && adobe) d["Decode"] = new CosArray(new object[] { 1L, 0L, 1L, 0L, 1L, 0L, 1L, 0L });
                    return new CosStream(d) { Raw = b };
                }
                i += 2 + len;
            }
            return null;
        }
    }
}
