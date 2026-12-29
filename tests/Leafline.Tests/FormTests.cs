using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class FormTests
    {
        private static PdfFormField F(IPdfDocument d, string name, int nth = 0) => d.Forms.GetPage(0).Where(f => f.Name == name).ElementAt(nth);
        private static int Ink(IPdfDocument d, RectangleF b) { using (var p = d.Page(0, 2)) return Util.Count(p, Rectangle.Round(new RectangleF(b.X * 2 + 6, b.Y * 2 + 6, b.Width * 2 - 12, b.Height * 2 - 12)), c => c.GetBrightness() < .5); }

        [Fact]
        public void Lists_the_fields_of_the_manifest()
        {
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            {
                Assert.True(d.Forms.HasForm); Assert.False(d.Forms.HasXfa);
                var l = d.Forms.GetPage(0); Assert.Equal(9, l.Count);
                Assert.Equal("Sample Value", F(d, "full_name").Value); Assert.Equal(FormFieldKind.Text, F(d, "full_name").Kind);
                Assert.True(F(d, "comments").Multiline); Assert.Equal("Line one\nLine two", F(d, "comments").Value.Replace("\r\n", "\n").Replace('\r', '\n'));
                Assert.True(F(d, "subscribe").Checked); Assert.False(F(d, "terms").Checked);
                Assert.Equal(FormFieldKind.ComboBox, F(d, "colour").Kind); Assert.Equal(new[] { "Red", "Green", "Blue" }, F(d, "colour").Options); Assert.Equal(new[] { 1 }, F(d, "colour").SelectedIndices);
                Assert.Equal(FormFieldKind.ListBox, F(d, "fruit").Kind); Assert.Equal(new[] { 1 }, F(d, "fruit").SelectedIndices);
                Assert.Equal(3, l.Count(f => f.Kind == FormFieldKind.Radio)); Assert.Equal(1, l.Count(f => f.Kind == FormFieldKind.Radio && f.Checked));
                var b = F(d, "full_name").Bounds; Assert.Equal("full_name", d.Forms.HitTest(0, new PointF(b.X + 3, b.Y + 3)).Name);
                Assert.Null(d.Forms.HitTest(0, new PointF(1, 1)));
            }
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf"))) { Assert.False(d.Forms.HasForm); Assert.Empty(d.Forms.GetPage(0)); }
        }

        [Fact]
        public void Fill_save_and_read_with_another_reader()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            {
                d.Forms.SetText(F(d, "full_name"), "Иван Петров");
                Assert.True(Ink(d, F(d, "full_name").Bounds) > 100);
                d.Forms.SetText(F(d, "comments"), "Первая строка\nSecond line, long enough that it has to be wrapped somewhere in the box because it is wide");
                d.Forms.SetChecked(F(d, "subscribe"), false); d.Forms.SetChecked(F(d, "terms"), true);
                d.Forms.SetSelected(F(d, "colour"), new[] { 2 }); d.Forms.SetSelected(F(d, "fruit"), new[] { 3 });
                var radios = d.Forms.GetPage(0).Where(f => f.Kind == FormFieldKind.Radio).ToList();
                d.Forms.SetChecked(radios[2], true);
                Assert.Equal(new[] { false, false, true }, d.Forms.GetPage(0).Where(f => f.Kind == FormFieldKind.Radio).Select(f => f.Checked));
                d.Save(w["f.pdf"]);
                using (var e = PdfEngine.Open(w["f.pdf"]))
                {
                    Assert.Equal("Иван Петров", F(e, "full_name").Value); Assert.True(F(e, "terms").Checked); Assert.False(F(e, "subscribe").Checked);
                    Assert.Equal("Blue", F(e, "colour").Value); Assert.Equal("Quince", F(e, "fruit").Value);
                    using (var x = d.Page(0)) using (var y = e.Page(0)) Assert.Equal(0, Util.Diff(x, y));
                }
                var py = Util.Py("d=pymupdf.open(f)\nfor x in d[0].widgets(): print(x.field_name, x.field_value, sep='=')", w["f.pdf"]);
                Assert.Contains("full_name=Иван Петров", py); Assert.Contains("colour=Blue", py); Assert.Contains("fruit=Quince", py); Assert.Contains("subscribe=Off", py); Assert.DoesNotContain("terms=Off", py);
                Util.Py("d=pymupdf.open(f)\nd[0].get_pixmap(annots=True).save(sys.argv[2])", w["f.pdf"], "\"" + w["m.png"] + "\"");
                using (var m = new Bitmap(w["m.png"])) using (var x = d.Page(0)) { var diff = Util.Diff(m, x); Assert.True(diff < .03, "mupdf differs " + diff); }
                var shots = Environment.GetEnvironmentVariable("LEAFLINE_SHOTS"); if (shots != null) using (var p = d.Page(0, 2)) p.Save(Path.Combine(shots, "form.png"));
                while (d.CanUndo) d.Undo();
                Assert.Equal("Sample Value", F(d, "full_name").Value); Assert.True(F(d, "subscribe").Checked);
            }
        }

        [Fact]
        public void Rejects_wrong_input()
        {
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            {
                Assert.Throws<PdfException>(() => d.Forms.SetText(F(d, "colour"), "Purple"));
                Assert.Throws<PdfException>(() => d.Forms.SetSelected(F(d, "colour"), new[] { 9 }));
                Assert.Throws<PdfException>(() => d.Forms.SetSelected(F(d, "colour"), new[] { 0, 1 }));
                Assert.Throws<PdfException>(() => d.Forms.SetChecked(F(d, "full_name"), true));
                Assert.Throws<PdfException>(() => d.Forms.SetText(F(d, "subscribe"), "x"));
                Assert.False(d.IsModified);
            }
        }

        [Fact]
        public void Export_import_reset()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            using (var e = PdfEngine.Open(Corpus.File("acroform.pdf")))
            {
                d.Forms.SetText(F(d, "full_name"), "Ünï (код) \\"); d.Forms.SetSelected(F(d, "colour"), new[] { 0 }); d.Forms.SetChecked(F(d, "terms"), true);
                d.Forms.ExportData(w["d.fdf"]); d.Forms.ExportData(w["d.csv"]);
                Assert.Contains("\"full_name\",\"Ünï (код) \\\"", File.ReadAllText(w["d.csv"]));
                e.Forms.ImportData(w["d.fdf"]);
                Assert.Equal("Ünï (код) \\", F(e, "full_name").Value); Assert.Equal("Red", F(e, "colour").Value); Assert.True(F(e, "terms").Checked);
                e.Undo(); Assert.Equal("Sample Value", F(e, "full_name").Value);
                d.Forms.Reset(); Assert.Equal("", F(d, "full_name").Value); Assert.False(F(d, "terms").Checked);
                Assert.Throws<PdfException>(() => d.Forms.ExportData(w["d.txt"]));
                File.WriteAllText(w["bad.fdf"], "hello"); Assert.Throws<PdfException>(() => d.Forms.ImportData(w["bad.fdf"]));
            }
        }

        [Fact]
        public void Flatten_keeps_the_look()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            {
                d.Forms.SetText(F(d, "full_name"), "Плоский");
                using (var a = d.Page(0))
                {
                    d.Forms.Flatten();
                    Assert.False(d.Forms.HasForm); Assert.Empty(d.Forms.GetPage(0));
                    using (var b = d.Page(0, 1, RenderFlags.None)) Assert.True(Util.Diff(a, b) < .003);
                }
                Assert.Contains("Плоский", d.Text.GetText(0));
                d.Save(w["x.pdf"]); Assert.DoesNotContain("/Widget", Util.Dump(w["x.pdf"]));
                d.Undo(); Assert.True(d.Forms.HasForm);
            }
        }

        /// <summary>Comb, password, centred, rotated widget, sizes set to auto, NeedAppearances and a shared field.</summary>
        internal static void MakeForm(string path)
        {
            var objs = new[] {
                "<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[4 0 R 5 0 R 6 0 R 7 0 R 10 0 R 11 0 R]/NeedAppearances true/DA(/Helv 0 Tf 0 g)/DR<</Font<</Helv 9 0 R>>>>>>>>",
                "<</Type/Pages/Count 1/Kids[3 0 R]>>",
                "<</Type/Page/Parent 2 0 R/MediaBox[0 0 400 400]/Rotate 90/Annots[4 0 R 5 0 R 6 0 R 7 0 R 8 0 R 10 0 R 11 0 R 12 0 R]>>",
                "<</Type/Annot/Subtype/Widget/FT/Tx/T(comb)/Ff 16777216/MaxLen 8/Rect[20 20 60 220]/MK<</R 90/BC[0]>>/F 4>>",
                "<</Type/Annot/Subtype/Widget/FT/Tx/T(secret)/Ff 8192/Rect[80 20 110 220]/MK<</R 90/BC[0]>>/F 4>>",
                "<</Type/Annot/Subtype/Widget/FT/Tx/T(ro)/Ff 1/V(fixed)/Rect[120 20 150 220]/MK<</R 90>>/F 4>>",
                "<</FT/Tx/T(shared)/Kids[8 0 R 12 0 R]>>",
                "<</Type/Annot/Subtype/Widget/Parent 7 0 R/Rect[160 20 190 220]/MK<</R 90/BC[0]>>/F 4>>",
                "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>",
                "<</Type/Annot/Subtype/Widget/FT/Btn/T(box)/Rect[200 20 230 50]/MK<</BC[0]>>/F 4>>",
                "<</Type/Annot/Subtype/Widget/FT/Ch/T(ed)/Ff 393216/Opt[[(k1)(One)][(k2)(Two)]]/Rect[240 20 270 220]/MK<</R 90/BC[0]>>/F 4>>",
                "<</Type/Annot/Subtype/Widget/Parent 7 0 R/Rect[280 20 310 220]/MK<</R 90/BC[0]>>/F 4>>" };
            Raw.Write(path, objs);
        }

        [Fact]
        public void Special_fields_on_a_rotated_page()
        {
            using (var w = new Work())
            {
                MakeForm(w["s.pdf"]);
                using (var d = PdfEngine.Open(w["s.pdf"]))
                {
                    d.Forms.SetText(F(d, "comb"), "1234567890"); Assert.Equal("12345678", F(d, "comb").Value); Assert.Equal(8, F(d, "comb").MaxLength);
                    d.Forms.SetText(F(d, "secret"), "hidden"); Assert.True(F(d, "secret").Password); Assert.DoesNotContain("hidden", d.Text.GetText(0));
                    Assert.True(F(d, "ro").ReadOnly); Assert.Throws<PdfException>(() => d.Forms.SetText(F(d, "ro"), "x"));
                    d.Forms.SetText(F(d, "shared", 1), "both"); Assert.All(d.Forms.GetPage(0).Where(f => f.Name == "shared"), f => { Assert.Equal("both", f.Value); Assert.True(Ink(d, f.Bounds) > 40); });
                    d.Forms.SetChecked(F(d, "box"), true); Assert.True(F(d, "box").Checked); Assert.True(Ink(d, F(d, "box").Bounds) > 60);
                    d.Forms.SetChecked(F(d, "box"), false); Assert.Equal(0, Ink(d, F(d, "box").Bounds));
                    d.Forms.SetText(F(d, "ed"), "Свой вариант"); Assert.Equal("Свой вариант", F(d, "ed").Value);
                    d.Forms.SetSelected(F(d, "ed"), new[] { 1 }); Assert.Equal("Two", F(d, "ed").Value); Assert.Equal("k2", F(d, "ed").ExportValue);
                    // Upright: the text is wider than high on the displayed page.
                    var b = F(d, "shared").Bounds; Assert.True(b.Width > b.Height);
                    d.Save(w["o.pdf"]); Assert.DoesNotContain("NeedAppearances", Util.Dump(w["o.pdf"]));
                    var shots = Environment.GetEnvironmentVariable("LEAFLINE_SHOTS"); if (shots != null) using (var p = d.Page(0, 2)) p.Save(Path.Combine(shots, "form2.png"));
                }
            }
        }

        [Fact]
        public void Protection()
        {
            using (var d = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf"))) Assert.Throws<PdfException>(() => d.Forms.Reset());
        }
    }

    /// <summary>Writes small hand-made PDFs. Objects are numbered from 1.</summary>
    internal static class Raw
    {
        public static void Write(string path, params string[] objects)
        {
            var e = System.Text.Encoding.GetEncoding(28591); var sb = new System.Text.StringBuilder("%PDF-1.7\n"); var at = new List<int>();
            for (int i = 0; i < objects.Length; i++) { at.Add(sb.Length); sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
            int x = sb.Length; sb.Append("xref\n0 ").Append(at.Count + 1).Append("\n0000000000 65535 f \n"); foreach (var a in at) sb.Append(a.ToString("D10")).Append(" 00000 n \n");
            sb.Append("trailer\n<</Size ").Append(at.Count + 1).Append("/Root 1 0 R>>\nstartxref\n").Append(x).Append("\n%%EOF\n");
            File.WriteAllBytes(path, e.GetBytes(sb.ToString()));
        }
        public static string Stream(string dict, string data) => "<<" + dict + "/Length " + data.Length + ">>\nstream\n" + data + "\nendstream";
    }
}
