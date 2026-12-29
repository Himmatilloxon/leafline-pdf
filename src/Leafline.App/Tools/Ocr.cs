using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.App.Dialogs;
using Leafline.Core;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Leafline.App.Tools
{
    /// <summary>Text recognition with the engine built into Windows 10/11, called by reflection so that no SDK package is needed.
    /// The result is a copy of the document with an invisible text layer.</summary>
    internal static class Ocr
    {
        internal sealed class Word { public string Text; public RectangleF Box; }
        private static Type T(string name) => Type.GetType(name + ", Windows.Foundation, ContentType=WindowsRuntime", false);
        private static object Get(object o, string p) => o.GetType().GetProperty(p).GetValue(o, null);

        /// <summary>Language tag and display name of every installed recognition language.</summary>
        internal static List<KeyValuePair<string, string>> Languages()
        {
            var r = new List<KeyValuePair<string, string>>();
            try
            {
                var e = T("Windows.Media.Ocr.OcrEngine");
                if (e != null) foreach (var l in (IEnumerable)e.GetProperty("AvailableRecognizerLanguages").GetValue(null, null)) r.Add(new KeyValuePair<string, string>((string)Get(l, "LanguageTag"), (string)Get(l, "DisplayName")));
            }
            catch (Exception ex) when (ex is TargetInvocationException || ex is TypeLoadException || ex is IOException || ex is PlatformNotSupportedException) { /* not available on this Windows */ }
            return r;
        }

        /// <summary>Words of a bitmap in pixel coordinates, one list per line.</summary>
        internal static List<List<Word>> Recognize(Bitmap bmp, string language)
        {
            var asm = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"); int w = bmp.Width, h = bmp.Height; var data = new byte[w * h * 4];
            var d = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(d.Scan0 + y * d.Stride, data, y * w * 4, w * 4);
            bmp.UnlockBits(d);
            var buffer = asm.GetType("System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions").GetMethod("AsBuffer", new[] { typeof(byte[]) }).Invoke(null, new object[] { data });
            var bt = T("Windows.Graphics.Imaging.SoftwareBitmap"); var soft = Activator.CreateInstance(bt, Enum.Parse(T("Windows.Graphics.Imaging.BitmapPixelFormat"), "Bgra8"), w, h); bt.GetMethod("CopyFromBuffer").Invoke(soft, new[] { buffer });
            var et = T("Windows.Media.Ocr.OcrEngine"); var lang = Activator.CreateInstance(T("Windows.Globalization.Language"), language);
            var engine = et.GetMethod("TryCreateFromLanguage").Invoke(null, new[] { lang }) ?? throw new PdfException("Windows could not start text recognition for this language.");
            var op = et.GetMethod("RecognizeAsync").Invoke(engine, new[] { soft });
            var asTask = asm.GetType("System.WindowsRuntimeSystemExtensions").GetMethods().First(m => m.Name == "AsTask" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1").MakeGenericMethod(T("Windows.Media.Ocr.OcrResult"));
            var task = (Task)asTask.Invoke(null, new[] { op }); task.GetAwaiter().GetResult(); var result = Get(task, "Result"); (soft as IDisposable)?.Dispose();
            var lines = new List<List<Word>>();
            foreach (var line in (IEnumerable)Get(result, "Lines"))
            {
                var words = new List<Word>();
                foreach (var x in (IEnumerable)Get(line, "Words")) { var r = Get(x, "BoundingRect"); float V(string n) => Convert.ToSingle(Get(r, n)); words.Add(new Word { Text = (string)Get(x, "Text"), Box = new RectangleF(V("X"), V("Y"), V("Width"), V("Height")) }); }
                if (words.Count > 0) lines.Add(words);
            }
            return lines;
        }

        public static void Run(IAppHost h)
        {
            var doc = h.Document; var langs = Languages();
            if (langs.Count == 0) { Kit.Info(h, "Recognise text", "Text recognition is not available on this PC. Add a language with \"Optical character recognition\" in Windows Settings > Time & language > Language & region."); return; }
            if (doc.IsEncrypted && !doc.IsOwnerUnlocked) { Kit.Info(h, "Recognise text", "This document is protected. Open it with its owner password first."); return; }
            using (var d = new FormDialog(h, "Recognise text (OCR)", "Start"))
            {
                var cur = h.Settings.Get("ocr.lang") ?? System.Globalization.CultureInfo.CurrentUICulture.Name;
                var l = d.Choice("Language of the text", langs.Select(x => x.Value), Math.Max(0, langs.FindIndex(x => x.Key == cur))); var pages = d.Pages(doc, h.View);
                var mode = d.Choice("Result", new[] { "Searchable PDF (looks the same)", "Text to copy" }); var skip = d.Tick("Skip pages that already have text", true);
                d.Note("Recognition runs on this PC with the engine built into Windows; nothing is sent anywhere. Results depend on the quality of the scan and may contain errors. More languages can be added in Windows Settings." + (doc.IsEncrypted ? " The searchable copy will not be password protected." : ""));
                if (!d.Run()) return;
                var lang = langs[l.SelectedIndex].Key; h.Settings.Set("ocr.lang", lang); var todo = pages.GetSet().Where(p => !skip.Checked || (doc.Text.GetText(p) ?? "").Trim().Length < 3).ToArray();
                if (todo.Length == 0) { Kit.Info(h, "Recognise text", "All these pages already have text."); return; }
                bool pdf = mode.SelectedIndex == 0; string path = null;
                if (pdf) { path = Kit.AskSave(h, "Save searchable copy", Kit.PdfFilter, Kit.BaseName(doc) + "_ocr.pdf"); if (path == null) return; Kit.RequireOtherFile(path, doc); }
                var found = new Dictionary<int, List<List<Word>>>();
                if (!h.RunWithProgress("Recognising text", (p, ct) =>
                {
                    for (int i = 0; i < todo.Length; i++) { ct.ThrowIfCancellationRequested(); found[todo[i]] = ReadPage(doc, todo[i], lang, ct); p.Report((i + 1.0) / (todo.Length + 1)); }
                    if (pdf) WriteLayer(doc, path, found);
                })) return;
                int n = found.Values.Sum(x => x.Sum(y => y.Count)); if (pdf) { h.OpenFile(path); h.SetStatus(n + " words recognised."); return; }
                var sb = new StringBuilder(); foreach (var kv in found.OrderBy(k => k.Key)) { foreach (var line in kv.Value) sb.AppendLine(string.Join(" ", line.Select(w => w.Text))); sb.AppendLine(); }
                using (var r = new FormDialog(h, "Recognised text", "Copy all"))
                {
                    var t = r.Custom(null, new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Text = sb.ToString(), Height = 380, MinimumSize = new Size(560, 380), AccessibleName = "Recognised text" });
                    if (r.Run() && t.Text.Length > 0) Clipboard.SetText(t.Text);
                }
            }
        }

        internal static List<List<Word>> ReadPage(IPdfDocument doc, int page, string lang, CancellationToken ct)
        {
            var s = doc.GetPageSize(page); float k = Math.Min(300f / 72, 4200f / Math.Max(s.Width, s.Height)); // about 300 dpi, below the engine's size limit
            using (var b = doc.Render(page, k, new Rectangle(0, 0, Math.Max(40, (int)(s.Width * k)), Math.Max(40, (int)(s.Height * k))), 0, RenderFlags.None, ct))
            {
                var r = Recognize(b, lang); foreach (var w in r.SelectMany(x => x)) w.Box = new RectangleF(w.Box.X / k, w.Box.Y / k, w.Box.Width / k, w.Box.Height / k); return r;
            }
        }

        private const string CMap = "/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n" +
            "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n1 beginbfrange\n<0000> <FFFF> <0000>\nendbfrange\nendcmap\nCMapName currentdict /CMap defineresource pop\nend\nend";

        /// <summary>Adds invisible text (render mode 3) with a font that has no glyphs, only a map from codes to Unicode, so any script works.</summary>
        internal static void WriteLayer(IPdfDocument doc, string output, Dictionary<int, List<List<Word>>> pages)
        {
            var temp = Path.Combine(Path.GetTempPath(), "leafline-" + Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                doc.SaveCopy(temp, new PdfSaveOptions { RemoveSecurity = true });
                using (var pdf = PdfReader.Open(temp, PdfDocumentOpenMode.Modify))
                {
                    var font = InvisibleFont(pdf);
                    foreach (var kv in pages)
                    {
                        if (kv.Value.Count == 0) continue;
                        var page = pdf.Pages[kv.Key]; var res = page.Elements.GetDictionary("/Resources"); if (res == null) { res = new PdfDictionary(pdf); page.Elements["/Resources"] = res; }
                        var fonts = res.Elements.GetDictionary("/Font"); if (fonts == null) { fonts = new PdfDictionary(pdf); res.Elements["/Font"] = fonts; }
                        string name = "/LeafOcr"; while (fonts.Elements.ContainsKey(name)) name += "x"; fonts.Elements.SetReference(name, font);
                        page.Contents.PrependContent().CreateStream(Encoding.ASCII.GetBytes("q\n")); page.Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes("\nQ\n" + Layer(page, name, kv.Value)));
                    }
                    pdf.Save(output);
                }
            }
            finally { try { File.Delete(temp); } catch (IOException) { } }
        }

        private static PdfDictionary InvisibleFont(PdfDocument pdf)
        {
            var map = new PdfDictionary(pdf); map.CreateStream(Encoding.ASCII.GetBytes(CMap)); pdf.Internals.AddObject(map);
            var info = new PdfDictionary(pdf); info.Elements.SetString("/Registry", "Adobe"); info.Elements.SetString("/Ordering", "Identity"); info.Elements.SetInteger("/Supplement", 0);
            var desc = new PdfDictionary(pdf); desc.Elements.SetName("/Type", "/FontDescriptor"); desc.Elements.SetName("/FontName", "/LeaflineInvisible"); desc.Elements.SetInteger("/Flags", 4);
            desc.Elements["/FontBBox"] = new PdfArray(pdf, new PdfInteger(0), new PdfInteger(-200), new PdfInteger(500), new PdfInteger(800));
            foreach (var kv in new Dictionary<string, int> { ["/ItalicAngle"] = 0, ["/Ascent"] = 800, ["/Descent"] = -200, ["/CapHeight"] = 700, ["/StemV"] = 80 }) desc.Elements.SetInteger(kv.Key, kv.Value);
            pdf.Internals.AddObject(desc);
            var cid = new PdfDictionary(pdf); cid.Elements.SetName("/Type", "/Font"); cid.Elements.SetName("/Subtype", "/CIDFontType2"); cid.Elements.SetName("/BaseFont", "/LeaflineInvisible"); cid.Elements["/CIDSystemInfo"] = info;
            cid.Elements.SetReference("/FontDescriptor", desc); cid.Elements.SetInteger("/DW", 500); cid.Elements.SetName("/CIDToGIDMap", "/Identity"); pdf.Internals.AddObject(cid);
            var font = new PdfDictionary(pdf); font.Elements.SetName("/Type", "/Font"); font.Elements.SetName("/Subtype", "/Type0"); font.Elements.SetName("/BaseFont", "/LeaflineInvisible"); font.Elements.SetName("/Encoding", "/Identity-H");
            font.Elements["/DescendantFonts"] = new PdfArray(pdf, cid.Reference); font.Elements.SetReference("/ToUnicode", map); pdf.Internals.AddObject(font); return font;
        }

        private static string Layer(PdfPage page, string font, List<List<Word>> lines)
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture; var box = page.Elements.ContainsKey("/CropBox") ? page.CropBox : page.MediaBox;
            double x1 = Math.Min(box.X1, box.X2), y1 = Math.Min(box.Y1, box.Y2), x2 = Math.Max(box.X1, box.X2), y2 = Math.Max(box.Y1, box.Y2); int rot = ((page.Rotate % 360) + 360) % 360; var sb = new StringBuilder("q BT 3 Tr\n");
            foreach (var line in lines)
            {
                float top = line.Min(w => w.Box.Top), bottom = line.Max(w => w.Box.Bottom), size = Math.Max(1, bottom - top), y = bottom - size * 0.2f;
                foreach (var w in line)
                {
                    double ux, uy, c = 0, s = 0; float x = w.Box.X; if (w.Text.Length == 0) continue;
                    switch (rot)
                    {
                        case 90: ux = x1 + y; uy = y1 + x; s = 1; break;
                        case 180: ux = x2 - x; uy = y1 + y; c = -1; break;
                        case 270: ux = x2 - y; uy = y2 - x; s = -1; break;
                        default: ux = x1 + x; uy = y2 - y; c = 1; break;
                    }
                    double scale = w.Box.Width / (w.Text.Length * 0.5 * size) * 100;
                    sb.AppendFormat(ci, "{0} {1:0.###} Tf {2:0.##} Tz {3:0} {4:0} {5:0} {3:0} {6:0.##} {7:0.##} Tm <", font, size, scale, c, s, -s, ux, uy);
                    foreach (var ch in w.Text + " ") sb.Append(((int)ch).ToString("X4"));
                    sb.Append("> Tj\n");
                }
            }
            return sb.Append("ET Q\n").ToString();
        }
    }
}
