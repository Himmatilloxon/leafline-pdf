using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        /// <summary>
        /// Applies the save options that change the document. The caller either keeps the returned revision or takes it back after
        /// writing. Null when there is nothing to do.
        /// </summary>
        private CosRevision Transform(PdfSaveOptions o, IProgress<double> progress, CancellationToken ct)
        {
            if (o == null || !(o.FlattenAnnotations || o.FlattenForms || o.Sanitize || o.ReduceSize)) return null;
            if (_groupDepth > 0) throw new PdfException("Finish the current change before saving.");
            try
            {
                int n = AllPages().Count;
                if (o.FlattenForms) FlattenForm();
                if (o.FlattenAnnotations) for (int i = 0; i < n; i++) { ct.ThrowIfCancellationRequested(); FlattenPage(i, IsComment); }
                if (o.Sanitize) Sanitize(ct);
                if (o.ReduceSize) Shrink(o, progress, ct);
                if (!Cos.HasPending) return null;
                var rev = Cos.Commit(); Invalidate(); return rev;
            }
            catch (Exception e)
            {
                Cos.Rollback(); Invalidate();
                if (e is CosDamagedException) throw new PdfException("The document is damaged and cannot be converted.", e);
                throw;
            }
        }

        // ------------------------------------------------------------ hidden information

        private sealed class LayerStripper : ContentRewriter { public LayerStripper(PdfDocument d, Func<object, bool> hidden) : base(d) { HiddenLayer = hidden; } }

        private Func<object, bool> HiddenLayers()
        {
            var off = new HashSet<int>(ReadLayers().Where(l => !l.Visible).Select(l => int.Parse(l.Id))); if (off.Count == 0) return null;
            return o =>
            {
                if (o is CosRef r && off.Contains(r.Num)) return true;
                if (!(Cos.Resolve(o) is CosDict d) || Cos.Name(d, "Type") != "OCMD") return false;
                var g = d["OCGs"]; var refs = (g is CosRef gr && !(Cos.Resolve(gr) is CosArray) ? new List<object> { gr } : (Cos.Resolve(g) as CosArray)?.Items ?? new List<object>()).OfType<CosRef>().Select(x => off.Contains(x.Num)).ToList();
                if (refs.Count == 0) return false;
                switch (Cos.Name(d, "P")) { case "AllOn": return refs.Any(h => h); case "AnyOff": return !refs.Any(h => h); case "AllOff": return !refs.All(h => h); default: return refs.All(h => h); }
            };
        }

        private void Sanitize(CancellationToken ct)
        {
            var cat = Cos.Catalog; var hidden = HiddenLayers(); int n = AllPages().Count;
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (hidden != null && new LayerStripper(this, hidden).RunPage(i)) StripStructureText(new HashSet<int> { PageNum(i) });
                var page = NeedPage(i); var arr = Cos.Array(page, "Annots");
                if (arr != null)
                {
                    arr = OwnAnnots(page); var gone = new HashSet<int>();
                    foreach (var a in AnnotDicts(i))
                    {
                        var k = KindOf(a.Value); if ((k == AnnotationKind.Link || k == AnnotationKind.Widget) && !(hidden != null && a.Value.Has("OC") && hidden(a.Value["OC"]))) continue;
                        if (k == AnnotationKind.Widget) RemoveFields(new List<CosDict> { a.Value }, false);
                        if (a.Key > 0) { gone.Add(a.Key); Cos.Replace(a.Key, new CosDict()); }
                    }
                    arr.Items.RemoveAll(x => x is CosRef r ? gone.Contains(r.Num) : Cos.Resolve(x) is CosDict d && KindOf(d) != AnnotationKind.Link && KindOf(d) != AnnotationKind.Widget);
                }
                foreach (var k in new[] { "Thumb", "Metadata", "PieceInfo", "AA", "AF", "LastModified" }) page[k] = null; Cos.Touch(page);
            }
            foreach (var k in new[] { "Metadata", "PieceInfo", "AA", "AF", "OCProperties", "Collection", "SpiderInfo", "Threads", "LastModified" }) cat[k] = null;
            if (Unsafe(Cos.Get(cat, "OpenAction"))) cat["OpenAction"] = null;
            if (Cos.Dict(cat, "Names") is CosDict names) { foreach (var k in new[] { "JavaScript", "EmbeddedFiles", "AlternatePresentations", "Renditions", "Templates", "Pages" }) names[k] = null; if (names.Owner > 0) Cos.Touch(names); }
            if (AcroForm is CosDict form) { form["XFA"] = null; form["CO"] = null; if (form.Owner > 0) Cos.Touch(form); }
            Cos.Touch(cat); Cos.Touch(Cos.Trailer); Cos.Trailer["Info"] = null;

            // Scripts, launch actions and private data can sit in any object.
            var seen = new HashSet<int>(); var queue = new Queue<object>(); queue.Enqueue(Cos.Trailer["Root"]); int count = 0;
            while (queue.Count > 0)
            {
                if (++count % 256 == 0) ct.ThrowIfCancellationRequested();
                var x = queue.Dequeue(); if (x is CosRef r) { if (!seen.Add(r.Num)) continue; x = Cos.LoadObject(r.Num); }
                var stack = new Stack<object>(); stack.Push(x);
                while (stack.Count > 0)
                {
                    var o = stack.Pop();
                    if (o is CosRef rr) { queue.Enqueue(rr); continue; }
                    if (o is CosArray a) { foreach (var y in a.Items) if (y is CosRef || y is CosContainer) stack.Push(y); continue; }
                    var d = o as CosDict ?? (o as CosStream)?.Dict; if (d == null) continue; bool dirty = false;
                    foreach (var k in new[] { "Metadata", "PieceInfo", "AA", "JS", "LastModified" }) if (d.Has(k)) { d[k] = null; dirty = true; }
                    foreach (var k in new[] { "A", "Next" }) if (d.Has(k) && Unsafe(Cos.Get(d, k))) { d[k] = null; dirty = true; }
                    if (d.Has("OC")) { d["OC"] = null; dirty = true; }
                    if (dirty) Cos.Touch((CosContainer)(o is CosStream ? o : d));
                    foreach (var y in d.Items.Values) if (y is CosRef || y is CosContainer) stack.Push(y);
                }
            }
        }
        private bool Unsafe(object action)
        {
            if (action is CosArray l && !(l.Count > 0 && Cos.Resolve(l[0]) is CosDict pg && Cos.Name(pg, "Type") == "Page")) return l.Items.Any(x => Unsafe(Cos.Resolve(x)));
            var s = Cos.Name(action as CosDict, "S");
            return s == "JavaScript" || s == "Launch" || s == "SubmitForm" || s == "ImportData" || s == "Rendition" || s == "RichMediaExecute" || s == "Movie" || s == "Sound" || s == "GoToE" || s == "GoToR";
        }

        // ------------------------------------------------------------ smaller files

        private void Shrink(PdfSaveOptions o, IProgress<double> progress, CancellationToken ct)
        {
            int dpi = Math.Max(20, Math.Min(1200, o.ImageDpi)), quality = Math.Max(10, Math.Min(100, o.JpegQuality)), n = AllPages().Count;
            var sharp = new Dictionary<int, double>();        // highest resolution an image is shown at
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                var c = new Collector(this) { TextWanted = false }; try { c.RunPage(i); } catch (CosDamagedException) { continue; }
                foreach (var p in c.Items)
                {
                    if (p.ImageNum <= 0) continue; double w = Cos.Int(p.Image.Dict, "Width"), h = Cos.Int(p.Image.Dict, "Height"); var m = p.Placed;
                    double pw = Math.Sqrt(m.A * m.A + m.B * m.B) / 72, ph = Math.Sqrt(m.C * m.C + m.D * m.D) / 72, r = pw > 0 && ph > 0 ? Math.Min(w / pw, h / ph) : 0;
                    sharp[p.ImageNum] = sharp.TryGetValue(p.ImageNum, out var was) ? Math.Min(was, r) : r;
                }
                if (NeedPage(i).Has("Thumb")) { var pg = NeedPage(i); pg["Thumb"] = null; Cos.Touch(pg); }
                if (i % 32 == 0) Cos.TrimCache();
            }
            int done = 0;
            foreach (var kv in sharp)
            {
                ct.ThrowIfCancellationRequested(); progress?.Report(.8 * done++ / sharp.Count);
                if (!(Cos.LoadObject(kv.Key) is CosStream s)) continue; var d = s.Dict;
                int w = Cos.Int(d, "Width"), h = Cos.Int(d, "Height"), bits = Cos.Int(d, "BitsPerComponent", 8); var last = Cos.Filters(s).LastOrDefault(); long size = s.Raw?.Length ?? s.Length;
                if (Cos.Bool(d, "ImageMask") || bits == 1 || last == "JBIG2Decode" || last == "CCITTFaxDecode" || Cos.Get(d, "Mask") is CosArray || (long)w * h < 4096 || size < 4096) continue;
                double scale = kv.Value > dpi * 1.2 ? dpi / kv.Value : 1; bool jpeg = last == "DCTDecode" || last == "JPXDecode";
                if (scale >= 1 && jpeg && size < (long)w * h / 5) continue;      // already compact
                using (var src = DecodeImage(s))
                {
                    if (src == null) continue; int nw = Math.Max(1, (int)Math.Round(w * scale)), nh = Math.Max(1, (int)Math.Round(h * scale));
                    using (var small = scale < 1 ? Resize(src, nw, nh) : null)
                    {
                        var j = ToGrayAwareJpeg(small ?? src, quality, out bool gray); if (j.Length > size * .9) continue;
                        var nd = new CosDict().With(d); foreach (var k in new[] { "Filter", "DecodeParms", "Decode", "Length", "Alternates", "Intent", "DL" }) nd[k] = null;
                        nd["Width"] = (long)nw; nd["Height"] = (long)nh; nd["BitsPerComponent"] = 8L; nd.SetName("ColorSpace", gray ? "DeviceGray" : "DeviceRGB").SetName("Filter", "DCTDecode");
                        // A soft mask with its own size stays valid; colours premultiplied for a matte need equal sizes.
                        if (scale < 1 && Cos.Dict(d, "SMask")?.Has("Matte") == true) continue;
                        Cos.Replace(kv.Key, new CosStream(nd) { Raw = j });
                    }
                }
            }
            // Streams that were never compressed.
            foreach (var num in Cos.Numbers())
            {
                if (++done % 256 == 0) ct.ThrowIfCancellationRequested();
                object ob; try { ob = Cos.LoadObject(num); } catch (CosDamagedException) { continue; }
                if (!(ob is CosStream s) || s.Dict.Has("Filter") || Cos.Name(s.Dict, "Type") == "Metadata" || (s.Raw?.Length ?? s.Length) < 200) continue;
                var c = CosStream.Flate(new CosDict().With(s.Dict), Cos.RawBytes(s)); if (c.Raw.Length < (s.Raw?.Length ?? s.Length)) Cos.Replace(num, c);
            }
            progress?.Report(.85);
        }
        private static Bitmap Resize(Bitmap b, int w, int h)
        {
            var r = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(r)) using (var a = new ImageAttributes())
            {
                a.SetWrapMode(WrapMode.TileFlipXY); g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(b, new Rectangle(0, 0, w, h), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, a);
            }
            return r;
        }
    }
}
