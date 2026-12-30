using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Leafline.App.Tools;
using Leafline.Core;
using Xunit;

namespace Leafline.App.Tests
{
    /// <summary>Editing the words of scanned pages. The scans are drawn here: grain, tint, tilt and JPEG noise included.</summary>
    public class ScanTests
    {
        private static bool Has(string lang) => Ocr.Languages().Any(x => x.Key.StartsWith(lang, StringComparison.OrdinalIgnoreCase));
        private static List<string> Langs => Ocr.Languages().Select(x => x.Key).ToList();
        private static T Bg<T>(Func<T> f) => Task.Run(f).Result;

        private static IPdfDocument Scan(string[] text, string font = "Times New Roman", FontStyle style = FontStyle.Regular, float pt = 13, float tilt = 0, Color? paper = null, Color? ink = null, bool rules = false, int noise = 10, int dpi = 200)
        {
            float k = dpi / 72f; int w = (int)(595 * k), h = (int)(842 * k); var p = paper ?? Color.FromArgb(243, 238, 224); var rnd = new Random(5);
            using (var b = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(b)) using (var f = new Font(font, pt * k, style, GraphicsUnit.Pixel)) using (var br = new SolidBrush(ink ?? Color.FromArgb(38, 36, 40)))
                {
                    g.Clear(p); g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias; g.RotateTransform(tilt);
                    for (int i = 0; i < text.Length; i++) { g.DrawString(text[i], f, br, 70 * k, (90 + i * pt * 1.75f) * k, StringFormat.GenericTypographic); if (rules) using (var pen = new Pen(Color.Black, k)) g.DrawLine(pen, 60 * k, (90 + (i + 1) * pt * 1.75f - pt * .28f) * k, 520 * k, (90 + (i + 1) * pt * 1.75f - pt * .28f) * k); }
                }
                if (noise > 0) { var d = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, b.PixelFormat); var row = new byte[d.Stride]; for (int y = 0; y < h; y++) { var at = d.Scan0 + y * d.Stride; System.Runtime.InteropServices.Marshal.Copy(at, row, 0, row.Length); for (int x = 0; x < w; x++) { int n = rnd.Next(-noise, noise + 1); for (int c = 0; c < 3; c++) row[x * 3 + c] = (byte)Math.Max(0, Math.Min(255, row[x * 3 + c] + n)); } System.Runtime.InteropServices.Marshal.Copy(row, 0, at, row.Length); } b.UnlockBits(d); }
                using (var m = new MemoryStream()) { b.Save(m, ImageFormat.Jpeg); m.Position = 0; using (var j = new Bitmap(m)) { var doc = PdfEngine.CreateBlank(new SizeF(595, 842)); doc.Content.AddImage(0, new RectangleF(0, 0, 595, 842), j); return doc; } }
            }
        }
        private static Bitmap Shot(IPdfDocument d, float k = 2) { var s = d.GetPageSize(0); return d.Render(0, k, new Rectangle(0, 0, (int)(s.Width * k), (int)(s.Height * k)), 0, RenderFlags.None, default); }
        private static void Dump(IPdfDocument d, string name) { var o = Environment.GetEnvironmentVariable("LEAF_SHOTS"); if (o != null) using (var b = Shot(d)) b.Save(Path.Combine(o, name + ".png")); }
        private static double Darkness(IPdfDocument d, RectangleF r) { using (var b = Shot(d)) { double s = 0; int n = 0; for (int y = (int)(r.Top * 2); y < r.Bottom * 2; y++) for (int x = (int)(r.Left * 2); x < r.Right * 2; x++) { s += 1 - b.GetPixel(x, y).GetBrightness(); n++; } return s / n; } }

        private static readonly string[] Letter = { "Invoice number 40817 of March 2026", "Payment is due within thirty days", "Please contact the office by phone", "Total amount payable: 1,250.00" };

        [Theory]
        [InlineData("times", "Times New Roman", FontStyle.Regular, 13f, 0f)]
        [InlineData("arialbold", "Arial", FontStyle.Bold, 14f, 0f)]
        [InlineData("tilted", "Arial", FontStyle.Regular, 12f, .8f)]
        [InlineData("small", "Times New Roman", FontStyle.Italic, 9.5f, -.5f)]
        [InlineData("courier", "Courier New", FontStyle.Regular, 11f, 0f)]
        public void ALineOfAScanIsReplacedByMatchingText(string name, string font, FontStyle style, float pt, float tilt)
        {
            if (!Has("en")) return;
            using (var d = Scan(Letter, font, style, pt, tilt))
            {
                Dump(d, name + "-0"); var lines = Bg(() => ScanText.Read(d, 0, Langs, default)); foreach (var x in lines) Console.WriteLine(name + " | " + x.Text); Assert.Equal(4, lines.Count); var l = lines[1];
                var sw = System.Diagnostics.Stopwatch.StartNew(); var k = Bg(() => ScanText.Look(d, 0, l, default)); Console.WriteLine(l.Text + " look ms match " + sw.ElapsedMilliseconds); Assert.Equal(Letter[1], l.Text); Console.WriteLine(name + ": " + k.FontName + " " + k.Size + " angle " + k.Angle + " stretch " + k.Stretch + " match " + k.Match + " ink " + k.Ink);
                Assert.Equal(font, k.Family); Assert.Equal(style & FontStyle.Bold, k.Style & FontStyle.Bold); Assert.InRange(k.Size, pt * .95f, pt * 1.05f); Assert.InRange(k.Angle, tilt - .25f, tilt + .25f); Assert.True(k.Match > .6);
                d.Content.ReplaceScannedText(0, new[] { ScanText.Make(l, k, "Payment is due within sixty days") }); Dump(d, name + "-1");
                Assert.Contains("sixty days", d.Text.GetText(0)); var again = Bg(() => ScanText.Read(d, 0, Langs, default)).Select(x => x.Text).ToList();
                if (name != "courier") Assert.Equal(new[] { Letter[0], "Payment is due within sixty days", Letter[2], Letter[3] }.Select(x => x.Replace(" ", "")), again.Select(x => x.Replace(" ", ""))); // the neighbours did not change
                d.Undo(); Assert.Equal("", (d.Text.GetText(0) ?? "").Trim()); if (name != "courier") Assert.Contains(Bg(() => ScanText.Read(d, 0, Langs, default)), x => x.Text == Letter[1]);
            }
        }

        [Fact]
        public void RemovedWordsAreGoneFromThePictureAndLinesOfTheFormStay()
        {
            if (!Has("en")) return;
            using (var d = Scan(Letter, "Arial", rules: true))
            {
                Dump(d, "rules-0"); var l = Bg(() => ScanText.Read(d, 0, Langs, default)).Single(x => x.Text.StartsWith("Payment")); var k = Bg(() => ScanText.Look(d, 0, l, default)); double was = Darkness(d, l.Box);
                d.Content.ReplaceScannedText(0, new[] { ScanText.Make(l, k, "") }); Dump(d, "rules-1"); Assert.True(Darkness(d, new RectangleF(l.Box.X, l.Box.Y, l.Box.Width, l.Box.Height * .7f)) < .1 && was > .1);
                Assert.True(Darkness(d, new RectangleF(75, 90 + 2 * 13 * 1.75f - 13 * .28f - .3f, 300, .7f)) > .4);
                var pic = d.Content.HitTestObject(0, new PointF(l.Box.X + 20, l.Box.Y + 5), 0); Assert.True(pic.IsImage); // nothing lies on top: the pixels themselves changed
                Assert.DoesNotContain(Bg(() => ScanText.Read(d, 0, Langs, default)), x => x.Text.Contains("Payment"));
            }
        }

        [Fact]
        public void RussianIsRecognisedWithoutChoosingALanguage()
        {
            if (!Has("ru") || !Has("en")) return; var t = new[] { "Договор поставки оборудования", "Оплата производится в течение месяца", "Стороны подписали настоящий договор" };
            using (var d = Scan(t, "Times New Roman", pt: 14))
            {
                var l = Bg(() => ScanText.Read(d, 0, Langs.OrderBy(x => x).ToList(), default)).Single(x => x.Text.StartsWith("Оплата")); Assert.Equal(t[1], l.Text); var k = Bg(() => ScanText.Look(d, 0, l, default)); Assert.Equal("Times New Roman", k.Family);
                d.Content.ReplaceScannedText(0, new[] { ScanText.Make(l, k, "Оплата производится в течение недели") }); Dump(d, "russian-1"); Assert.Contains("недели", d.Text.GetText(0));
            }
        }

        [Fact]
        public void ColouredTextAndSearchableLayer()
        {
            if (!Has("en")) return;
            using (var d = Scan(Letter, "Arial", FontStyle.Bold, 15, ink: Color.FromArgb(170, 30, 30), paper: Color.White))
            {
                Ocr.WriteLayer(d, new Dictionary<int, List<List<Ocr.Word>>> { [0] = Bg(() => Ocr.ReadPage(d, 0, Langs.First(x => x.StartsWith("en")), default)) }); Assert.Contains("Payment", d.Text.GetText(0));
                var l = Bg(() => ScanText.Read(d, 0, Langs, default)).Single(x => x.Text.StartsWith("Payment")); var k = Bg(() => ScanText.Look(d, 0, l, default)); Assert.InRange(k.Ink.R, 150, 190); Assert.InRange(k.Ink.G, 10, 60);
                d.Content.ReplaceScannedText(0, new[] { ScanText.Make(l, k, "Payment was received, thank you") }); Dump(d, "red-1"); var text = d.Text.GetText(0); Assert.DoesNotContain("thirty", text); Assert.Contains("received", text); Assert.Contains("contact", text); Assert.Contains("40817", text);
                var hit = d.Content.HitTestObject(0, new PointF(l.Box.X + 30, l.Box.Y + l.Box.Height / 2), 1); Assert.False(hit.IsImage); d.Content.SetObjectText(hit, "Payment arrived"); Assert.Contains("arrived", d.Text.GetText(0)); // it is ordinary text now
            }
        }

        [Fact]
        public void PageTurnedInTheFileIsEditedUpright()
        {
            if (!Has("en")) return; // a sideways scan that the file shows upright through its rotation
            using (var d = Scan(Letter, "Arial"))
            {
                using (var up = Shot(d, 200 / 72f)) { up.RotateFlip(RotateFlipType.Rotate270FlipNone); d.Pages.InsertBlank(1, new SizeF(842, 595)); d.Content.AddImage(1, new RectangleF(0, 0, 842, 595), up); } d.Pages.Delete(new[] { 0 }); d.Pages.Rotate(new[] { 0 }, 90); Assert.InRange(d.GetPageSize(0).Width, 594, 596);
                var l = Bg(() => ScanText.Read(d, 0, Langs, default)).Single(x => x.Text.StartsWith("Payment")); d.Content.ReplaceScannedText(0, new[] { ScanText.Make(l, Bg(() => ScanText.Look(d, 0, l, default)), "Payment is due within sixty days") }); Dump(d, "turned-1");
                Assert.Equal(new[] { Letter[0], "Payment is due within sixty days", Letter[2], Letter[3] }, Bg(() => ScanText.Read(d, 0, Langs, default)).Select(x => x.Text));
            }
        }

        [Fact]
        public void BlackAndWhiteScanStaysBlackAndWhite()
        {
            if (!Has("en")) return;
            using (var d = Scan(Letter, "Times New Roman", noise: 0, paper: Color.White, ink: Color.Black)) using (var b = Shot(d, 200 / 72f))
            {
                for (int y = 0; y < b.Height; y++) for (int x = 0; x < b.Width; x++) b.SetPixel(x, y, b.GetPixel(x, y).GetBrightness() < .5 ? Color.Black : Color.White); d.Pages.InsertBlank(1, new SizeF(595, 842)); d.Content.AddImage(1, new RectangleF(0, 0, 595, 842), b); d.Pages.Delete(new[] { 0 });
                var l = Bg(() => ScanText.Read(d, 0, Langs, default)).Single(x => x.Text.StartsWith("Payment")); d.Content.ReplaceScannedText(0, new[] { ScanText.Make(l, Bg(() => ScanText.Look(d, 0, l, default)), "Payment is due within sixty days") }); Dump(d, "mono-1");
                var f = Path.Combine(Path.GetTempPath(), "leafline-" + Guid.NewGuid().ToString("N") + ".pdf"); try { d.Save(f); Assert.True(new FileInfo(f).Length < 80000, "size " + new FileInfo(f).Length); using (var again = PdfEngine.Open(f)) Assert.Contains("sixty", again.Text.GetText(0)); } finally { File.Delete(f); }
            }
        }

        [Fact]
        public void EnglishStaysLatinWhenRussianIsInstalledToo()
        {
            if (!Has("ru") || !Has("en")) return;
            var t = new[] { "The committee met on Tuesday to review the page layout of the annual", "Old paper records are kept for ten years because the law says so.", "Please open the window, take a cup of tea and read the note again.", "The course begins at noon; seats are free but places are few.", "A map of the area shows the park, the cape and the ocean shore.", "Our code on the paper reads AB-1207. Some words: age, open, pope." };
            using (var d = Scan(t, "Arial", pt: 11, dpi: 150, noise: 4)) foreach (var langs in new[] { new[] { "en", "ru" }, new[] { "ru", "en" } })
            {
                var use = langs.Select(x => Langs.First(y => y.StartsWith(x))).ToArray(); var got = Bg(() => ScanText.Lines(d, 0, use.ToList(), default, out _)); foreach (var l in got) Console.WriteLine(" | " + l.Text); Assert.Equal(t, got.Select(x => x.Text));
            }
        }

        [Fact]
        public void RussianLinesKeepTheirLatinWords()
        {
            if (!Has("ru") || !Has("en")) return; var t = new[] { "Скачайте программу Leafline для Windows", "Сумма", "Invoice number 40817 of March", "Счёт отправлен в office сегодня утром", "Ответ на вопрос", "Она тут", "Мама", "Всего 25 тонн", "The manager Иван Щукин" };
            using (var d = Scan(t, "Arial", pt: 14, noise: 4)) { var got = Bg(() => ScanText.Read(d, 0, Langs, default)).Select(x => x.Text).ToList(); foreach (var l in got) Console.WriteLine(" | " + l); Assert.Equal(t.Select(x => x.Replace('ё', 'е')), got.Select(x => x.Replace('ё', 'е'))); }
        }

        [Fact]
        public void ScanCutIntoThinStripsIsCleanedToo()
        {
            if (!Has("en")) return;
            using (var d = Scan(Letter, "Arial", noise: 0, dpi: 150)) using (var b = Shot(d, 150 / 72f))
            {
                d.Pages.InsertBlank(1, new SizeF(595, 842)); int n = 8; float k = 842f / b.Height; for (int y = 0; y < 60 * n; y += n) using (var strip = b.Clone(new Rectangle(0, 150 + y, b.Width, n), b.PixelFormat)) d.Content.AddImage(1, new RectangleF(0, (150 + y) * k, 595, n * k), strip); d.Pages.Delete(new[] { 0 });
                var l = Bg(() => ScanText.Read(d, 0, Langs, default)).Single(x => x.Text.StartsWith("Payment")); d.Content.ReplaceScannedText(0, new[] { ScanText.Make(l, Bg(() => ScanText.Look(d, 0, l, default)), "") }); Dump(d, "strips-1"); Assert.DoesNotContain(Bg(() => ScanText.Read(d, 0, Langs, default)), x => Math.Abs(x.Box.Y - l.Box.Y) < 4);
                using (var after = Shot(d)) for (float x = l.Box.Left; x < l.Box.Right; x += .5f) for (float y = l.Box.Top + 1; y < l.Box.Bottom - 1; y += .5f) Assert.True(after.GetPixel((int)(x * 2), (int)(y * 2)).GetBrightness() > .6, x + "," + y);
            }
        }

        [Fact]
        public void TheWholePageBecomesText()
        {
            if (!Has("en")) return;
            using (var d = Scan(Letter, "Arial"))
            {
                Assert.Equal(Letter, Bg(() => ScanText.Lines(d, 0, Langs.Where(x => x.StartsWith("en")).ToList(), default, out _)).Select(x => x.Text));
                var r = Bg(() => { var x = ScanText.Clear(d, 0, Langs, default, out var skipped); foreach (var s in skipped) Console.WriteLine("left " + s.Text + " unsure " + s.Unsure + " match " + s.Look?.Match); Assert.Empty(skipped); return x; }); Assert.Equal(4, r.Count); d.Content.ReplaceScannedText(0, r); Assert.Equal(Letter, r.Select(x => x.Text)); Dump(d, "all-1"); var t = d.Text.GetText(0); foreach (var l in Letter) Assert.Contains(l, t);
                Assert.Empty(ScanText.Lines(d, 0, Langs, default, out _)); d.Undo(); Assert.Equal("", (d.Text.GetText(0) ?? "").Trim());
            }
        }

        /// <summary>The window as it opens, Start pressed: a scan with hidden gibberish from the scanner must not count as done. LEAF_SCAN may name another file.</summary>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void RecogniseTextWorksOnAScanThatHasHiddenTextAlready(int result) => Window.Run(Environment.GetEnvironmentVariable("LEAF_SCAN") ?? "scan_images.pdf", w =>
        {
            if (!Has("en")) return; w.Settle(); var doc = w.Form.Tab.Document; if (doc.PageCount > 1) doc.Pages.Delete(Enumerable.Range(1, doc.PageCount - 1).ToArray()); doc.Content.AddHiddenText(0, new[] { new HiddenWord { Text = "gibber3axa3", Box = new RectangleF(70, 90, 80, 14) } }); int started = 0; string said = null; var log = new List<string>();
            using (var t = new System.Windows.Forms.Timer { Interval = 50 })
            {
                t.Tick += (s, e) =>
                {
                    var d = Application.OpenForms.OfType<Leafline.App.Dialogs.FormDialog>().FirstOrDefault(); if (d == null || !d.Visible) return; if (started++ > 0) { said = d.Text; d.Close(); return; }
                    IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x))); var lists = All(d).OfType<ComboBox>().Where(x => x.Items.Count == 3 && x.Items[0].ToString().Contains("searchable")).ToList(); lists.Single().SelectedIndex = result; ((Button)d.AcceptButton).PerformClick();
                };
                t.Start(); int t0 = Environment.TickCount; Assert.True(w.Form.Run("doc.ocr")); t.Stop(); Console.WriteLine("ms " + (Environment.TickCount - t0) + " pages " + doc.PageCount + " | " + (doc.Text.GetText(0) ?? "").Replace("\r\n", " / "));
            }
            Assert.Equal(1, started); Assert.Null(said); var text = doc.Text.GetText(0); Assert.DoesNotContain("gibber3axa3", text); if (Environment.GetEnvironmentVariable("LEAF_SCAN") == null) Assert.Contains("Scanned sheet 1", text); Assert.Equal(result == 1, doc.Content.HasVisibleText(0));
            int asked = 0; w.Form.AskUser = (message, caption, buttons) => { asked++; Assert.Contains("Save changes", message); return DialogResult.Cancel; }; w.Form.Close(); Assert.Equal(1, asked); w.Form.CloseTab(w.Form.Tab); Assert.Equal(2, asked); Assert.NotNull(w.Form.Tab); w.Form.AskUser = null; // nothing is lost by closing
            Assert.True(w.Form.Run("edit.undo")); Assert.Contains("gibber3axa3", doc.Text.GetText(0)); // one step back
        });

        [Theory]
        [InlineData("З. Mazkur qaror", "", "3. Mazkur qaror")]
        [InlineData("З. Бошка", "2. Аввал", "3. Бошка")]
        [InlineData("З. Петров", "", "З. Петров")]
        public void TheNumberOfAParagraphIsNotALetter(string line, string before, string expected)
        {
            var l = new[] { before, line }.Where(s => s != "").Select((s, n) => new ScanLine(s.Split(' ').Select((t, i) => new Ocr.Word { Text = t, Box = new RectangleF(10 + i * 60, 10 + n * 20, 50, 12) }).ToList())).ToList();
            ScanText.Numbered(l); Assert.Equal(expected, l.Last().Text);
        }

        [Theory]
        [InlineData("forty boxes on Monday", "forty boxes оп Monday", "forty boxes on Monday")]
        [InlineData("AoroBop ot Monday", "Договор от Monday", "Договор от Monday")]
        public void AWordThatLooksTheSameInBothAlphabetsFollowsItsLine(string latin, string other, string expected)
        {
            List<ScanLine> Line(string s) => new List<ScanLine> { new ScanLine(s.Split(' ').Select((t, i) => new Ocr.Word { Text = t, Box = new RectangleF(10 + i * 60, 10, 50, 12) }).ToList()) };
            // The Russian reading of the line is a trace better, as on a page where both readings are nearly the same.
            Assert.Equal(expected, ScanText.Merge(Line(latin), Line(other), w => w.Text.Any(c => c > 0x400) ? .884 : .88).Single().Text);
        }

        [Theory]
        [InlineData("Arial")]
        [InlineData("Times New Roman")]
        public void ShortEnglishWordsKeepTheirAlphabet(string font)
        {
            if (!Has("ru") || !Has("en")) return; var t = new[] { "We will deliver forty boxes on Monday", "Come to me on the way home", "He can be at the top on time" };
            foreach (var pt in new[] { 11f, 13f }) using (var d = Scan(t, font, pt: pt, noise: 6)) Assert.Equal(t, Bg(() => ScanText.Read(d, 0, Langs, default)).Select(x => x.Text));
        }

        private static readonly string[] Russian = { "Заказчик оплатил ремонт автомобиля", "Итого на сумму 735 000 сум", "Invoice number 40817 of March" };
        [Fact]
        public void HiddenTextOfTheScannerIsReplacedByAReadingInTheRightAlphabet()
        {
            if (!Has("ru") || !Has("en")) return;
            using (var d = Scan(Russian, "Arial", pt: 14, noise: 4))
            {
                d.Content.AddHiddenText(0, new[] { new HiddenWord { Text = "3axa3qxK", Box = new RectangleF(70, 90, 80, 14) } }); Assert.False(d.Content.HasVisibleText(0));
                Assert.True(Ocr.Wanted(d, 0, true, true)); Assert.False(Ocr.Wanted(d, 0, true, false)); // hidden text alone does not make it a typed page
                Ocr.WriteLayer(d, new Dictionary<int, List<List<Ocr.Word>>> { [0] = Bg(() => ScanText.Read(d, 0, Langs, default)).Select(x => x.Words).ToList() }, true);
                var t = d.Text.GetText(0); Assert.DoesNotContain("3axa3qxK", t); Assert.Contains("Заказчик", t); Assert.Contains("Invoice", t); Assert.False(d.Content.HasVisibleText(0));
                d.Undo(); Assert.Contains("3axa3qxK", d.Text.GetText(0)); Assert.DoesNotContain("Заказчик", d.Text.GetText(0));
                var made = Bg(() => { var m = ScanText.Clear(d, 0, Langs, default, out var rest); return new { m, rest }; }); Assert.NotEmpty(made.m); ScanText.Write(d, 0, made.m, made.rest); t = d.Text.GetText(0); Assert.DoesNotContain("3axa3qxK", t); Assert.Contains("Заказчик", t); Assert.Contains("735 000", t);
                Assert.True(d.Content.HasVisibleText(0)); Assert.False(Ocr.Wanted(d, 0, true, true)); Assert.True(Ocr.Wanted(d, 0, false, true));
            }
        }
        [Theory]
        [InlineData("k0Ma$1t", true)] [InlineData("V!N", true)] [InlineData("KAP5hOPATOPA", true)] [InlineData("ОЛО", true)] [InlineData("0.0()", true)] [InlineData("КОМПаНИИ", true)]
        [InlineData("ООО", false)] [InlineData("QQA1B23CDEF456789", false)] [InlineData("JShODS", false)] [InlineData("заказ-наряду", false)] [InlineData("1,250.00", false)] [InlineData("O'zbekiston", false)] [InlineData("AB-1207.", false)]
        public void WordsThatCannotBeRightAreNotWrittenIntoAPage(string word, bool unlikely) => Assert.Equal(unlikely, ScanText.Unlikely(word));
        [Theory]
        [InlineData("- 735 000", true)] [InlineData("сумма 6 138,", true)] [InlineData("з", true)] [InlineData("I-bo'lim", true)] [InlineData("1 5 8", true)] [InlineData("№ 1 10-25", true)] [InlineData("сло=ани", true)]
        [InlineData("1 250 000", false)] [InlineData("01.09.2025 -", false)] [InlineData("З. Петров", true)] [InlineData("Петров З. А.", false)] [InlineData("I agree with you", false)] [InlineData("за 12 дней", false)]
        public void LinesWithSignsOfAMisreadingStayAPicture(string text, bool stays)
        {
            var words = text.Split(' ').Select((t, i) => new Ocr.Word { Text = t, Box = new RectangleF(10 + i * 40, 10, 35, 10) }).ToList(); Assert.Equal(stays, ScanText.Doubtful(new ScanLine(words), new ScanLine[0]));
        }
        [Fact]
        public void ABorderOfATableDividesALineAndOverlappingLinesAreLeftAlone()
        {
            if (!Has("en")) return;
            using (var d = Scan(new[] { "Discount        735 000" }, "Arial", pt: 13, noise: 4)) using (var b = Shot(d, 200 / 72f))
            {
                float k = 200 / 72f; var first = Bg(() => ScanText.Read(d, 0, Langs, default)); var right = first.SelectMany(l => l.Words).First(w => w.Text.StartsWith("Disc")).Box.Right; using (var g = Graphics.FromImage(b)) using (var pen = new Pen(Color.Black, 2)) g.DrawLine(pen, (right + 6) * k, 60 * k, (right + 6) * k, 140 * k);
                d.Pages.InsertBlank(1, new SizeF(595, 842)); d.Content.AddImage(1, new RectangleF(0, 0, 595, 842), b); d.Pages.Delete(new[] { 0 }); Assert.DoesNotContain(Bg(() => ScanText.Read(d, 0, Langs, default)), l => l.Text.Contains("Disc") && l.Text.Contains("735"));
            }
            ScanLine L(float y) => new ScanLine(new List<Ocr.Word> { new Ocr.Word { Text = "words", Box = new RectangleF(10, y, 40, 12) } }); var a = L(10); Assert.True(ScanText.Doubtful(a, new[] { a, L(16) })); Assert.False(ScanText.Doubtful(a, new[] { a, L(21) }));
        }
        [Fact]
        public void AnAmountThatTwoReadingsDisagreeOnIsNotTrusted()
        {
            Ocr.Word W(string t, float x, float w) => new Ocr.Word { Text = t, Box = new RectangleF(x, 10, w, 10) }; bool Same(Ocr.Word[] a, params Ocr.Word[] b) => ScanText.Agreed(a.ToList(), new List<List<Ocr.Word>> { b.ToList() });
            Assert.False(Same(new[] { W("47", 0, 20), W("31692", 25, 50) }, W("47", 0, 20), W("316.92", 25, 50))); Assert.True(Same(new[] { W("47", 0, 20), W("316.92", 25, 50) }, W("47", 0, 20), W("316,92", 25, 50)));
            Assert.True(Same(new[] { W("2.75", 0, 30) }, W("275", 0, 30))); Assert.False(Same(new[] { W("275", 0, 30) }, W("2.75", 0, 30))); // a lost point is the usual mistake
            Assert.True(Same(new[] { W("735", 0, 30), W("000", 35, 30) }, W("735", 0, 30), W("ООО", 35, 30))); Assert.True(Same(new[] { W("Заказ", 0, 50), W("125", 55, 30) }, W("3aKa3", 0, 50), W("125", 55, 30)));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ClosingWhileTypingAsksToSave(bool tab) => Window.Run("simple_text.pdf", w =>
        {
            w.Settle(); int asked = 0; w.Form.AskUser = (text, caption, buttons) => { asked++; return DialogResult.Cancel; }; var doc = w.Form.Tab.Document;
            InPlaceEditor.Open(w.View, 0, new RectangleF(100, 100, 100, 20), "", new ToolStyle(), true, true, (text, box, style) => doc.Content.AddText(0, box, text, "Arial", 12, Color.Black)); w.View.Canvas.Controls.Find("InPlaceText", true).Single().Text = "typed words";
            if (tab) w.Form.CloseTab(w.Form.Tab); else w.Form.Close(); Assert.Equal(1, asked); Assert.NotNull(w.Form.Tab); Assert.Contains("typed words", doc.Text.GetText(0));
        });

        [Fact]
        public void ClickingALineOpensItAndTypingChangesTheScan() => Window.Run("scan_images.pdf", w =>
        {
            if (!Has("en")) return; w.Settle(); var doc = w.Form.Tab.Document; var line = Bg(() => ScanText.Read(doc, 0, Langs, default)).First(x => x.Text.StartsWith("Scanned"));
            Assert.True(w.Form.Run("edit.object")); var c = w.View.PageToClient(0, line.Box); var at = new PointF(c.X + c.Width / 2, c.Y + c.Height / 2); w.Down(at); w.Up(at); w.Until(() => InPlaceEditor.IsOpen, "line editor", 30000);
            var box = w.View.Canvas.Controls.Find("InPlaceText", true).Single(); Assert.Equal("Scanned sheet 1", box.Text); var shots = Environment.GetEnvironmentVariable("LEAF_SHOTS"); if (shots != null) { Application.DoEvents(); using (var b = new Bitmap(w.Form.Width, w.Form.Height)) { w.Form.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height)); b.Save(Path.Combine(shots, "ui.png")); } } box.Text = "Edited sheet 1"; InPlaceEditor.CommitActive(); Application.DoEvents();
            var next = Bg(() => ScanText.Read(doc, 0, Langs, default))[3]; c = w.View.PageToClient(0, next.Box); at = new PointF(c.X + c.Width / 2, c.Y + c.Height / 2); int t0 = Environment.TickCount; w.Down(at); w.Up(at); w.Until(() => InPlaceEditor.IsOpen, "second line"); Console.WriteLine("second click match ms " + (Environment.TickCount - t0)); Assert.Equal(next.Text, w.View.Canvas.Controls.Find("InPlaceText", true).Single().Text); InPlaceEditor.CommitActive();
            Assert.Contains("Edited sheet 1", doc.Text.GetText(0)); Assert.True(w.Form.Run("edit.undo")); Assert.DoesNotContain("Edited", doc.Text.GetText(0) ?? "");
        });
    }
}
