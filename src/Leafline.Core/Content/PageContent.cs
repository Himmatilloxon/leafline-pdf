using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        // ------------------------------------------------------------ resources

        /// <summary>The page's own resource dictionary, copied first when it is inherited or shared.</summary>
        internal CosDict OwnResources(CosDict page)
        {
            if (page["Resources"] is CosDict own) return own;
            var c = new CosDict();
            if (Cos.Resolve(Cos.Inherited(page, "Resources")) is CosDict old) foreach (var kv in old.Items) c.Items[kv.Key] = kv.Value is CosDict cat ? new CosDict().With(cat) : kv.Value;
            page["Resources"] = c;
            Cos.Touch(page);
            return c;
        }
        /// <summary>A category (XObject, Font...) that may be modified without affecting other pages.</summary>
        internal CosDict OwnCategory(CosDict res, string category)
        {
            if (res[category] is CosDict d) return d;
            var c = new CosDict();
            if (Cos.Get(res, category) is CosDict old) foreach (var kv in old.Items) c.Items[kv.Key] = kv.Value;
            res[category] = c;
            return c;
        }
        internal string AddResource(CosDict res, string category, object value, string prefix)
        {
            var c = OwnCategory(res, category);
            if (value is CosRef vr) foreach (var kv in c.Items) if (kv.Key.StartsWith(prefix, StringComparison.Ordinal) && kv.Value is CosRef r && r.Num == vr.Num) return kv.Key;
            int i = c.Items.Count;
            while (c.Has(prefix + i)) i++;
            c[prefix + i] = value;
            return prefix + i;
        }

        // ------------------------------------------------------------ content streams

        internal List<CosStream> ContentStreams(CosDict page)
        {
            var o = Cos.Get(page, "Contents");
            if (o is CosStream s) return new List<CosStream> { s };
            return (o as CosArray)?.Items.Select(x => Cos.Resolve(x) as CosStream).Where(x => x != null).ToList() ?? new List<CosStream>();
        }
        internal byte[] ContentBytes(CosDict page)
        {
            var ms = new MemoryStream();
            foreach (var s in ContentStreams(page)) { var b = Cos.Decode(s); ms.Write(b, 0, b.Length); ms.WriteByte(10); }
            return ms.ToArray();
        }

        /// <summary>
        /// Adds operators behind or on top of the page content. Existing content is isolated once with q/Q so that its leftover
        /// graphics state cannot affect the addition.
        /// </summary>
        internal void AddPageContent(CosDict page, string ops, bool behind, bool background = false)
        {
            var arr = new CosArray();
            var old = Cos.Get(page, "Contents");
            if (page["Contents"] is CosRef cr && old is CosStream) arr.Add(cr);
            else if (old is CosArray oa) foreach (var x in oa.Items) if (Cos.Resolve(x) is CosStream) arr.Add(x);
            bool isolated = arr.Count > 0 && (Cos.Resolve(arr[0]) as CosStream)?.Dict["LFIsolate"] != null
                || arr.Count > 1 && arr.Items.Take(20).Any(x => (Cos.Resolve(x) as CosStream)?.Dict["LFIsolate"] != null);
            CosRef New(string s, string mark)
            {
                var d = new CosDict();
                if (mark != null) d[mark] = true;
                return Cos.Add(CosStream.Flate(d, CosText.Latin1.GetBytes(s)));
            }
            if (!isolated && arr.Count > 0)
            {
                ContentScan.Balance(ContentBytes(page), out int open, out int under, out bool inText);
                var pre = new StringBuilder(); for (int i = 0; i <= under; i++) pre.Append("q ");
                var post = new StringBuilder("\n"); if (inText) post.Append("ET "); for (int i = 0; i <= open; i++) post.Append("Q ");
                arr.Items.Insert(0, New(pre + "\n", "LFIsolate")); arr.Add(New(post + "\n", null));
            }
            bool HasBackground() => (Cos.Resolve(arr[0]) as CosStream)?.Dict["LFBackground"] != null;
            if (background) { if (HasBackground()) arr.Items.RemoveAt(0); arr.Items.Insert(0, New("q\n" + ops + "Q\n", "LFBackground")); }
            else if (behind) arr.Items.Insert(HasBackground() ? 1 : 0, New("q\n" + ops + "Q\n", null)); else arr.Add(New("\nq\n" + ops + "Q\n", null));
            page["Contents"] = arr;
            Cos.Touch(page);
        }

        // ------------------------------------------------------------ images

        /// <summary>Stores a bitmap as an image XObject. Transparency becomes a soft mask.</summary>
        internal CosRef AddImageObject(Bitmap bmp, int jpegQuality = 0)
        {
            int w = bmp.Width, h = bmp.Height;
            var rgb = new byte[checked(w * h * 3)]; var alpha = new byte[w * h]; bool transparent = false, gray = true;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    for (int x = 0; x < w; x++)
                    {
                        int i = (y * w + x) * 3; byte b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2], a = row[x * 4 + 3];
                        if (a == 0) r = g = b = 255;
                        rgb[i] = r; rgb[i + 1] = g; rgb[i + 2] = b; alpha[y * w + x] = a;
                        if (a != 255) transparent = true;
                        if (r != g || g != b) gray = false;
                    }
                }
            }
            finally { bmp.UnlockBits(data); }
            if (gray) { var g1 = new byte[w * h]; for (int i = 0; i < g1.Length; i++) g1[i] = rgb[i * 3]; rgb = g1; }
            bool mono = gray && !transparent; for (int i = 0; mono && i < rgb.Length; i++) mono = rgb[i] == 0 || rgb[i] == 255;
            if (mono)
            {
                int row1 = (w + 7) / 8; var bits = new byte[row1 * h];
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (rgb[y * w + x] != 0) bits[y * row1 + x / 8] |= (byte)(0x80 >> x % 8);
                return Cos.Add(CosStream.Flate(new CosDict().SetName("Type", "XObject").SetName("Subtype", "Image").Set("Width", (long)w).Set("Height", (long)h).SetName("ColorSpace", "DeviceGray").Set("BitsPerComponent", 1L)
                    , bits));
            }
            CosDict Dict(string cs) => new CosDict().SetName("Type", "XObject").SetName("Subtype", "Image").Set("Width", (long)w).Set("Height", (long)h).SetName("ColorSpace", cs).Set("BitsPerComponent", 8L);
            if (jpegQuality > 0 && !transparent && (long)w * h > 4000000)
            {
                // Packing a large scan without loss takes seconds; a sample of rows tells whether that would be smaller at all.
                int line = w * (gray ? 1 : 3), rows = Math.Min(h, 96); var some = new byte[line * rows]; for (int i = 0; i < rows; i++) Buffer.BlockCopy(rgb, (int)((long)i * h / rows) * line, some, i * line, line);
                var j = ToGrayAwareJpeg(bmp, jpegQuality, out bool jg); if (j.Length < (double)CosStream.Flate(null, some).Raw.Length * h / rows) return Cos.Add(new CosStream(Dict(jg ? "DeviceGray" : "DeviceRGB").SetName("Filter", "DCTDecode")) { Raw = j });
            }
            var s = CosStream.Flate(Dict(gray ? "DeviceGray" : "DeviceRGB"), rgb);
            // Photographs are far smaller as JPEG; drawings and signatures stay lossless.
            if (!transparent && (jpegQuality > 0 || s.Raw.Length > 400000))
            {
                var j = ToGrayAwareJpeg(bmp, jpegQuality > 0 ? jpegQuality : 92, out bool jgray);
                if (j.Length < s.Raw.Length * (jpegQuality > 0 ? 1.0 : .5)) s = new CosStream(Dict(jgray ? "DeviceGray" : "DeviceRGB").SetName("Filter", "DCTDecode")) { Raw = j };
            }
            if (transparent) s.Dict["SMask"] = Cos.Add(CosStream.Flate(Dict("DeviceGray"), alpha));
            return Cos.Add(s);
        }

        /// <summary>JPEG with the number of components its content needs.</summary>
        internal static byte[] ToGrayAwareJpeg(Bitmap b, int quality, out bool gray)
        {
            gray = true; int w = b.Width, h = b.Height; var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb); byte[] g8 = new byte[(w + 3 & ~3) * h];
            try
            {
                var row = new byte[w * 4];
                for (int y = 0; y < h && gray; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    for (int x = 0; x < w; x++) { byte v = row[x * 4 + 1]; if (Math.Abs(row[x * 4] - v) > 2 || Math.Abs(row[x * 4 + 2] - v) > 2) { gray = false; break; } g8[y * (w + 3 & ~3) + x] = v; }
                }
            }
            finally { b.UnlockBits(data); }
            if (!gray) return EncodeJpeg(b, quality, out _);
            // GDI+ writes one component for 8-bit images with a grey palette.
            using (var i = new Bitmap(w, h, PixelFormat.Format8bppIndexed))
            {
                var pal = i.Palette; for (int k = 0; k < 256; k++) pal.Entries[k] = Color.FromArgb(k, k, k); i.Palette = pal;
                var d = i.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed); int st = w + 3 & ~3; for (int y = 0; y < h; y++) Marshal.Copy(g8, y * st, d.Scan0 + y * d.Stride, w); i.UnlockBits(d);
                using (var ms = new MemoryStream()) using (var p = new EncoderParameters(1))
                {
                    p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)quality); i.Save(ms, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), p);
                    var o = ms.ToArray(); gray = Components(o) == 1; return o;
                }
            }
        }
        private static int Components(byte[] b)
        {
            for (int i = 2; i + 9 < b.Length && b[i] == 0xFF;) { int m = b[i + 1]; if (m >= 0xC0 && m <= 0xC2) return b[i + 9]; i += 2 + (b[i + 2] << 8 | b[i + 3]); }
            return 3;
        }

        internal static byte[] EncodeJpeg(Bitmap bmp, int quality, out bool gray)
        {
            gray = false;
            var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
            using (var p = new EncoderParameters(1))
            using (var rgb = new Bitmap(bmp.Width, bmp.Height, PixelFormat.Format24bppRgb))
            using (var ms = new MemoryStream())
            {
                using (var g = Graphics.FromImage(rgb)) { g.Clear(Color.White); g.DrawImage(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel); }
                p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)Math.Max(1, Math.Min(100, quality)));
                rgb.Save(ms, codec, p);
                return ms.ToArray();
            }
        }

        // ------------------------------------------------------------ small helpers

        internal static string Rgb(Color c, bool stroke) => Mx.N(Math.Round(c.R / 255.0, 4)) + " " + Mx.N(Math.Round(c.G / 255.0, 4)) + " " + Mx.N(Math.Round(c.B / 255.0, 4)) + (stroke ? " RG " : " rg ");
        internal static CosArray RgbArray(Color c) => CosArray.Of(Math.Round(c.R / 255.0, 4), Math.Round(c.G / 255.0, 4), Math.Round(c.B / 255.0, 4));

        internal CosRef AddForm(string ops, Box bbox, Mx matrix, CosDict resources)
        {
            var d = new CosDict().SetName("Type", "XObject").SetName("Subtype", "Form").Set("FormType", 1L).Set("BBox", bbox.ToCos()).Set("Resources", resources ?? new CosDict());
            if (matrix.A != 1 || matrix.B != 0 || matrix.C != 0 || matrix.D != 1 || matrix.E != 0 || matrix.F != 0) d["Matrix"] = matrix.ToCos();
            return Cos.Add(CosStream.Flate(d, CosText.Latin1.GetBytes(ops)));
        }
    }

    internal static class ContentScan
    {
        /// <summary>Unclosed q, surplus Q and an unclosed text object of a content stream.</summary>
        public static void Balance(byte[] content, out int open, out int under, out bool inText)
        {
            open = under = 0; inText = false;
            foreach (var op in ContentParser.Parse(content))
                switch (op.Name)
                {
                    case "q": open++; break;
                    case "Q": if (open > 0) open--; else under++; break;
                    case "BT": inText = true; break;
                    case "ET": inText = false; break;
                }
        }
    }

    /// <summary>One operator with its operands.</summary>
    internal sealed class ContentOp
    {
        public string Name; public List<object> Args = new List<object>();
        public CosDict ImageDict; public byte[] ImageData;      // BI ... ID ... EI
        public ContentOp() { }
        public ContentOp(string name, params object[] args) { Name = name; Args.AddRange(args); }
        public double Num(int i) => i < Args.Count ? CosDocument.ToNum(Args[i]) : 0;
        public string NameArg(int i) => i >= 0 && i < Args.Count ? (Args[i] as CosName)?.Value : null;
    }

    internal static class ContentParser
    {
        public static IEnumerable<ContentOp> Parse(byte[] b)
        {
            var lx = new CosLexer(b, 0, b.Length, false);
            var op = new ContentOp();
            while (true)
            {
                var o = lx.Read();
                if (o == CosLexer.Eof) yield break;
                if (o == CosLexer.EndArray || o == CosLexer.EndDict) continue;
                if (!(o is CosKeyword k)) { if (op.Args.Count < 100) op.Args.Add(o); continue; }
                op.Name = k.Value;
                if (k.Value == "BI") { op.Args.Clear(); ReadInline(b, lx, op); }
                yield return op;
                op = new ContentOp();
            }
        }

        private static void ReadInline(byte[] b, CosLexer lx, ContentOp op)
        {
            var d = new CosDict();
            while (true)
            {
                var k = lx.Read();
                if (k == CosLexer.Eof || k is CosKeyword) break;
                if (!(k is CosName n)) continue;
                var v = lx.Read();
                if (v is CosKeyword || v == CosLexer.Eof) break;
                d[n.Value] = v;
            }
            int s = lx.Pos;
            if (s < b.Length && CosLexer.IsWhite(b[s])) s++;
            op.ImageDict = d;
            // Unfiltered data has a known length; otherwise look for a plausible EI.
            int e = -1;
            for (int i = s; i + 1 < b.Length; i++)
            {
                if (b[i] != 'E' || b[i + 1] != 'I' || i > s && !CosLexer.IsWhite(b[i - 1])) continue;
                if (i + 2 < b.Length && !CosLexer.IsWhite(b[i + 2])) continue;
                bool text = true;
                for (int q = i + 2; q < Math.Min(b.Length, i + 14); q++) if (b[q] > 127 || b[q] < 32 && !CosLexer.IsWhite(b[q])) { text = false; break; }
                if (text) { e = i; break; }
            }
            if (e < 0) { op.ImageData = new byte[0]; lx.Pos = b.Length; return; }
            int len = Math.Max(0, e - s);
            if (len > 0 && CosLexer.IsWhite(b[s + len - 1])) len--;
            op.ImageData = new byte[len];
            Buffer.BlockCopy(b, s, op.ImageData, 0, len);
            lx.Pos = e + 2;
        }

        public static byte[] Write(IEnumerable<ContentOp> ops)
        {
            var ms = new MemoryStream(); var w = new CosOutput(ms);
            foreach (var op in ops)
            {
                if (op.Name == "BI")
                {
                    w.Raw("BI ");
                    foreach (var kv in op.ImageDict.Items) { w.Object(new CosName(kv.Key), null, null); w.Raw(" "); w.Object(kv.Value, null, null); w.Raw(" "); }
                    w.Raw("ID "); w.Bytes(op.ImageData, 0, op.ImageData.Length); w.Raw("\nEI\n");
                    continue;
                }
                foreach (var a in op.Args) { w.Object(a, null, null); w.Raw(" "); }
                w.Raw(op.Name); w.Raw("\n");
            }
            w.Flush();
            return ms.ToArray();
        }
    }
}
