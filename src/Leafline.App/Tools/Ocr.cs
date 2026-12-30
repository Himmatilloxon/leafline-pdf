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
            var asm = Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"); int w, h; lock (bmp) { w = bmp.Width; h = bmp.Height; } var data = new byte[w * h * 4];
            lock (bmp) // two languages may read one picture at the same time
            {
                var d = bmp.LockBits(new Rectangle(0, 0, w, h), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(d.Scan0 + y * d.Stride, data, y * w * 4, w * 4);
                bmp.UnlockBits(d);
            }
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
            if ((doc.Permissions & PdfPermissions.Modify) == 0) { Kit.Info(h, "Recognise text", "This document does not allow changes."); return; }
            if (!Kit.ConfirmSigned(h)) return;
            using (var d = new FormDialog(h, "Recognise text (OCR)", "Start"))
            {
                var all = langs.Select(x => x.Key).ToList(); if (langs.Count > 1) langs.Insert(0, new KeyValuePair<string, string>("", "Automatic (all installed languages)")); var cur = h.Settings.Get("ocr.lang") ?? "";
                var l = d.Choice("Language of the text", langs.Select(x => x.Value), Math.Max(0, langs.FindIndex(x => x.Key == cur))); var pages = d.Pages(doc, h.View);
                var mode = d.Choice("Result", new[] { "Make this document searchable (looks the same)", "Editable text (replaces the words in the picture)", "Text to copy" }); var skip = d.Tick("Skip pages with typed text", true); var redo = d.Tick("Replace the hidden text that the scanner added", true);
                d.Note("Recognition runs on this PC with the engine built into Windows; nothing is sent anywhere. Results depend on the quality of the scan and may contain errors. More languages can be added in Windows Settings.");
                if (!d.Run()) return;
                var lang = langs[l.SelectedIndex].Key; h.Settings.Set("ocr.lang", lang); var todo = pages.GetSet().Where(p => mode.SelectedIndex == 1 || Wanted(doc, p, skip.Checked, redo.Checked)).ToArray(); var use = lang.Length == 0 ? all : ScanText.With(lang, all); if (mode.SelectedIndex == 1) { ScanText.Convert(h, todo, use); return; }
                if (todo.Length == 0) { Kit.Info(h, "Recognise text", "All these pages already have text."); return; }
                bool pdf = mode.SelectedIndex == 0;
                var found = new Dictionary<int, List<List<Word>>>();
                if (!h.RunWithProgress("Recognising text", (p, ct) =>
                {
                    for (int i = 0; i < todo.Length; i++) { ct.ThrowIfCancellationRequested(); found[todo[i]] = ScanText.Read(doc, todo[i], use, ct).Select(x => x.Words).ToList(); p.Report((i + 1.0) / (todo.Length + 1)); }
                    
                })) return;
                int n = found.Values.Sum(x => x.Sum(y => y.Count)); if (pdf) { WriteLayer(doc, found, redo.Checked); h.SetStatus(n + " words recognised. Save the document to keep them."); return; }
                var sb = new StringBuilder(); foreach (var kv in found.OrderBy(k => k.Key)) { foreach (var line in kv.Value) sb.AppendLine(string.Join(" ", line.Select(w => w.Text))); sb.AppendLine(); }
                using (var r = new FormDialog(h, "Recognised text", "Copy all"))
                {
                    var t = r.Custom(null, new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Text = sb.ToString(), Height = 380, MinimumSize = new Size(560, 380), AccessibleName = "Recognised text" });
                    if (r.Run() && t.Text.Length > 0) Clipboard.SetText(t.Text);
                }
            }
        }

        /// <summary>Whether a page is to be read. Scanners often add hidden text of their own, mostly in the wrong language; it does not make a page a typed one.</summary>
        internal static bool Wanted(IPdfDocument doc, int page, bool skipTyped, bool replaceHidden)
        {
            if ((doc.Text.GetText(page) ?? "").Trim().Length < 3) return true; bool typed = doc.Content.HasVisibleText(page); return typed ? !skipTyped : replaceHidden;
        }

        internal static List<List<Word>> ReadPage(IPdfDocument doc, int page, string lang, CancellationToken ct)
        {
            using (var b = Picture(doc, page, ct, out float k))
            {
                var r = Recognize(b, lang); foreach (var w in r.SelectMany(x => x)) w.Box = new RectangleF(w.Box.X / k, w.Box.Y / k, w.Box.Width / k, w.Box.Height / k); return r;
            }
        }
        /// <summary>The page at about 300 dpi, below the size limit of the recognition engine.</summary>
        internal static Bitmap Picture(IPdfDocument doc, int page, CancellationToken ct, out float k)
        {
            var s = doc.GetPageSize(page); k = Math.Min(300f / 72, 4200f / Math.Max(s.Width, s.Height));
            return doc.Render(page, k, new Rectangle(0, 0, Math.Max(40, (int)(s.Width * k)), Math.Max(40, (int)(s.Height * k))), 0, RenderFlags.None, ct);
        }

        /// <summary>Puts the recognised words on the pages as invisible text; one undo step.</summary>
        internal static void WriteLayer(IPdfDocument doc, Dictionary<int, List<List<Word>>> pages, bool replace = false)
        {
            using (doc.BeginEdit("Recognise text"))
                foreach (var kv in pages)
                {
                    if (kv.Value.Count == 0) continue; if (replace) doc.Content.RemoveHiddenText(kv.Key);
                    doc.Content.AddHiddenText(kv.Key, kv.Value.SelectMany(line =>
                    {
                        float top = line.Min(w => w.Box.Top), size = Math.Max(1, line.Max(w => w.Box.Bottom) - top);
                        return line.Select(w => new HiddenWord { Text = w.Text, Box = new RectangleF(w.Box.X, top, w.Box.Width, size) });
                    }).ToList());
                }
        }
    }
}
