using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Leafline.Core.Cos;
using Leafline.Core.Native;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        private static readonly Dictionary<string, string> InlineKeys = new Dictionary<string, string>
        { ["BPC"] = "BitsPerComponent", ["CS"] = "ColorSpace", ["D"] = "Decode", ["DP"] = "DecodeParms", ["F"] = "Filter", ["H"] = "Height", ["IM"] = "ImageMask", ["I"] = "Interpolate", ["W"] = "Width" };
        private static readonly Dictionary<string, string> InlineSpaces = new Dictionary<string, string> { ["G"] = "DeviceGray", ["RGB"] = "DeviceRGB", ["CMYK"] = "DeviceCMYK", ["I"] = "Indexed" };

        /// <summary>An inline image as a normal image object, with abbreviations expanded.</summary>
        internal CosStream InlineImage(ContentOp op, CosDict resources)
        {
            object Space(object o)
            {
                if (o is CosName n) return InlineSpaces.TryGetValue(n.Value, out var full) ? new CosName(full) : Cos.Dict(resources, "ColorSpace")?[n.Value] ?? n;
                if (o is CosArray a) { var c = new CosArray(); foreach (var x in a.Items) c.Add(Space(x)); return c; }
                return o;
            }
            var d = new CosDict().SetName("Type", "XObject").SetName("Subtype", "Image");
            foreach (var kv in op.ImageDict.Items) { var k = InlineKeys.TryGetValue(kv.Key, out var full) ? full : kv.Key; d[k] = k == "ColorSpace" ? Space(kv.Value) : kv.Value; }
            return new CosStream(d) { Raw = op.ImageData };
        }

        /// <summary>
        /// Decodes an image of any format through PDFium into an opaque bitmap at its own resolution. Stencil masks give black where
        /// they paint. Null when the data cannot be decoded.
        /// </summary>
        internal Bitmap DecodeImage(CosStream s, bool withMask = false)
        {
            long w = Cos.Int(s.Dict, "Width"), h = Cos.Int(s.Dict, "Height");
            if (w <= 0 || h <= 0 || w * h > 200000000) return null;
            Bitmap r;
            try
            {
                using (var d = PdfEngine.NewDocument(new SizeF(100, 100), 1))
                {
                    d.Edit("", Change(ChangeKind.Page), () =>
                    {
                        var im = new CosImporter(Cos, d.Cos); var copy = new CosDict();
                        foreach (var kv in s.Dict.Items)
                            if (kv.Key != "SMask" && kv.Key != "OC" && kv.Key != "Metadata" && kv.Key != "Length" && kv.Key != "ImageMask" && kv.Key != "Alternates" && kv.Key != "SMaskInData" && !(kv.Key == "Mask" && !(Cos.Resolve(kv.Value) is CosArray)))
                                copy[kv.Key] = im.Import(kv.Value);
                        if (Cos.Bool(s.Dict, "ImageMask")) { copy.SetName("ColorSpace", "DeviceGray"); copy["BitsPerComponent"] = 1L; }
                        var p = d.NeedPage(0); p["Resources"] = new CosDict().Set("XObject", new CosDict().Set("I", d.Cos.Add(new CosStream(copy) { Raw = Cos.RawBytes(s) })));
                        p["Contents"] = d.Cos.Add(CosStream.Flate(null, CosText.Latin1.GetBytes("100 0 0 100 0 0 cm /I Do"))); d.Cos.Touch(p);
                    });
                    r = d.Native(host => Extract(host.Doc.Handle));
                }
            }
            catch (Exception e) when (e is PdfException || e is CosDamagedException || e is ArgumentException || e is OutOfMemoryException || e is OverflowException) { return null; }
            if (r == null || !withMask) return r;
            var sm = Cos.Stream(s.Dict, "SMask"); bool stencil = sm == null && (sm = Cos.Stream(s.Dict, "Mask")) != null;
            if (sm == null) return r;
            using (var m = DecodeImage(sm))
            {
                if (m == null) return r;
                using (r) return WithAlpha(r, m, stencil);
            }
        }

        private static Bitmap Extract(IntPtr doc)
        {
            var page = Pdfium.FPDF_LoadPage(doc, 0); if (page == IntPtr.Zero) return null;
            var b = IntPtr.Zero;
            try
            {
                if (Pdfium.FPDFPage_CountObjects(page) < 1) return null;
                var o = Pdfium.FPDFPage_GetObject(page, 0); if (o == IntPtr.Zero || Pdfium.FPDFPageObj_GetType(o) != 3) return null;
                b = Pdfium.FPDFImageObj_GetBitmap(o); if (b == IntPtr.Zero) return null;
                int w = Pdfium.FPDFBitmap_GetWidth(b), h = Pdfium.FPDFBitmap_GetHeight(b), st = Pdfium.FPDFBitmap_GetStride(b), f = Pdfium.FPDFBitmap_GetFormat(b); var src = Pdfium.FPDFBitmap_GetBuffer(b);
                int n = f == 1 ? 1 : f == 2 ? 3 : f == 3 || f == 4 ? 4 : 0; if (n == 0 || src == IntPtr.Zero || w <= 0 || h <= 0 || st < w * n) return null;
                var r = new Bitmap(w, h, PixelFormat.Format32bppArgb); var data = r.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var row = new byte[w * n]; var o4 = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(src + y * st, row, 0, row.Length);
                        for (int x = 0; x < w; x++)
                        {
                            int i = x * n; byte bl = row[i], g = n == 1 ? bl : row[i + 1], rd = n == 1 ? bl : row[i + 2];
                            o4[x * 4] = bl; o4[x * 4 + 1] = g; o4[x * 4 + 2] = rd; o4[x * 4 + 3] = f == 4 ? row[i + 3] : (byte)255;
                        }
                        Marshal.Copy(o4, 0, data.Scan0 + y * data.Stride, o4.Length);
                    }
                }
                finally { r.UnlockBits(data); }
                return r;
            }
            finally { if (b != IntPtr.Zero) Pdfium.FPDFBitmap_Destroy(b); Pdfium.FPDF_ClosePage(page); }
        }

        /// <summary>Combines a picture with the brightness of a mask. A stencil mask is opaque where it is black.</summary>
        private static Bitmap WithAlpha(Bitmap image, Bitmap mask, bool stencil)
        {
            int w = Math.Max(image.Width, mask.Width), h = Math.Max(image.Height, mask.Height);
            var r = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(r)) using (var m = new Bitmap(w, h, PixelFormat.Format32bppArgb)) using (var gm = Graphics.FromImage(m)) using (var tile = new ImageAttributes())
            {
                tile.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                foreach (var x in new[] { new { G = g, I = image }, new { G = gm, I = mask } })
                {
                    x.G.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy; x.G.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    x.G.InterpolationMode = x.I.Width == w && x.I.Height == h ? System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor : System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    x.G.DrawImage(x.I, new Rectangle(0, 0, w, h), 0, 0, x.I.Width, x.I.Height, GraphicsUnit.Pixel, tile);
                }
                g.Flush(); gm.Flush();
                var dr = r.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb); var dm = m.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                var a = new byte[w * 4]; var b = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(dr.Scan0 + y * dr.Stride, a, 0, a.Length); Marshal.Copy(dm.Scan0 + y * dm.Stride, b, 0, b.Length);
                    for (int x = 3; x < a.Length; x += 4) a[x] = (byte)(a[x] * (stencil ? 255 - b[x - 1] : b[x - 1]) / 255);
                    Marshal.Copy(a, 0, dr.Scan0 + y * dr.Stride, a.Length);
                }
                r.UnlockBits(dr); m.UnlockBits(dm);
            }
            return r;
        }
    }
}
