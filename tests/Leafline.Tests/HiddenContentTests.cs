using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    /// <summary>Text that readers and search report differently from what is shown, and what redaction must do about it.</summary>
    public class HiddenContentTests
    {
        [Fact]
        public void Hidden_text_of_a_scanner_can_be_taken_off_and_typed_text_stays()
        {
            using (var w = new Work())
            {
                Page(w["a.pdf"], "BT 3 Tr /F1 12 Tf 72 700 Td (SCANNERTEXT) Tj ET", ""); Page(w["b.pdf"], "BT 3 Tr /F1 12 Tf 72 700 Td (SCANNERTEXT) Tj 0 Tr 0 -40 Td (typed words) Tj ET", "");
                using (var d = PdfEngine.Open(w["a.pdf"])) { Assert.False(d.Content.HasVisibleText(0)); d.Content.RemoveHiddenText(0); Assert.DoesNotContain("SCANNER", d.Text.GetText(0) ?? ""); d.Undo(); Assert.Contains("SCANNERTEXT", d.Text.GetText(0)); }
                using (var d = PdfEngine.Open(w["b.pdf"])) using (var before = d.Page(0))
                {
                    Assert.True(d.Content.HasVisibleText(0)); d.Content.RemoveHiddenText(0); using (var after = d.Page(0)) Assert.Equal(0, Util.Diff(before, after)); d.Save(w["c.pdf"]);
                }
                using (var d = PdfEngine.Open(w["c.pdf"])) { var t = d.Text.GetText(0); Assert.DoesNotContain("SCANNER", t); Assert.Contains("typed words", t); }
            }
        }
        private const string Font = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>";
        /// <summary>Objects: 4 content, 5 font, then the extra ones from 6.</summary>
        internal static void Page(string path, string content, string resources = "", string catalog = "", params string[] extra) => Raw.Write(path, new[]
        {
            "<</Type/Catalog/Pages 2 0 R" + catalog + ">>", "<</Type/Pages/Count 1/Kids[3 0 R]>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/StructParents 0/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>" + resources + ">>>>", Raw.Stream("", content), Font
        }.Concat(extra).ToArray());
        private const string Keep = " BT /F1 12 Tf 72 600 Td (KEEP) Tj ET";
        private const string Show = "BT /F1 12 Tf 72 700 Td (SECRETONE) Tj ET";
        private static string Hex(string s) => "<FEFF" + string.Concat(s.Select(c => ((int)c).ToString("X4"))) + ">";

        public static IEnumerable<object[]> Actual()
        {
            object[] C(string name, string content, string res = "", params string[] extra) => new object[] { name, content, res, extra };
            yield return C("inline", "/Span<</ActualText(SECRETONE)>>BDC " + Show + " EMC" + Keep);
            yield return C("split", "/P<</MCID 0>>BDC BT /F1 12 Tf 72 700 Td (before ) Tj /Span<</ActualText(SECRETONE)>>BDC (SECRET) Tj (ONE) Tj EMC ( after) Tj ET EMC" + Keep);
            yield return C("split over lines", "/Span<</ActualText(SECRETONE)>>BDC BT /F1 12 Tf 400 700 Td (SECRET) Tj -328 -14 Td (ONE) Tj ET EMC" + Keep);
            yield return C("property", "/P/P0 BDC " + Show + " EMC" + Keep, "/Properties<</P0 6 0 R>>", "<</ActualText" + Hex("SECRETONE") + "/MCID 3>>");
            yield return C("nested", "/P/P0 BDC /Span<</Alt(SECRETONE)/E(SECRETONE)>>BDC " + Show + " EMC EMC" + Keep, "/Properties<</P0 6 0 R>>", "<</ActualText(SECRETONE)/MCID 3>>");
            yield return C("form", "/Span<</ActualText(SECRETONE)>>BDC /Fm Do EMC" + Keep, "/XObject<</Fm 6 0 R>>", Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 612 792]/Resources<</Font<</F1 5 0 R>>>>", Show));
            yield return C("form in form", "/P/P0 BDC /Fm Do EMC" + Keep, "/XObject<</Fm 6 0 R>>/Properties<</P0 8 0 R>>", Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 612 792]/Resources<</XObject<</Gm 7 0 R>>>>", "/Span<</Alt(SECRETONE)>>BDC /Gm Do EMC"),
                Raw.Stream("/Type/XObject/Subtype/Form/BBox[0 0 612 792]/Resources<</Font<</F1 5 0 R>>>>", Show), "<</ActualText(SECRETONE)>>");
            yield return C("never closed", "/Span<</ActualText(SECRETONE)>>BDC " + Show + Keep);
            yield return C("different words", "/Span<</ActualText(replacement words)>>BDC " + Show + " EMC" + Keep);
        }

        [Theory, MemberData(nameof(Actual))]
        public void Found_words_are_covered_and_disappear(string name, string content, string res, string[] extra)
        {
            using (var w = new Work())
            {
                Page(w["a.pdf"], content, res, "", extra);
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    var hits = d.Text.Search("secretone", null, 0, CancellationToken.None).ToList(); Assert.NotEmpty(hits); Assert.NotEmpty(d.Annotations.FindRemaining(new[] { "SecretOne" }));
                    // Every glyph of the word lies under the marks: nothing dark may remain outside them.
                    var rects = hits.SelectMany(h => h.Rects).ToArray(); if (name != "split over lines") Assert.True(rects.Max(r => r.Right) >= (name == "split" ? 183 : 146) - 1, name + " " + rects.Max(r => r.Right));
                    d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Redaction, Quads = rects, FillColor = Color.Black }); d.Annotations.ApplyRedactions();
                    Assert.Empty(d.Annotations.LastRasterizedPages); Assert.Empty(d.Annotations.FindRemaining(new[] { "SECRETONE", "SECRET", "replacement" })); d.Save(w["b.pdf"]);
                }
                var x = Util.Dump(w["b.pdf"]); foreach (var s in new[] { "SECRET", "(ONE)", "replacement", Hex("SECRETONE").Trim('<', '>') }) Assert.DoesNotContain(s, x);
                using (var e = PdfEngine.Open(w["b.pdf"])) { var t = e.Text.GetText(0); Assert.Contains("KEEP", t); if (name == "split") { Assert.Contains("before", t); Assert.Contains("after", t); } }
            }
        }

        [Fact]
        public void Structure_texts_of_the_content_and_its_parents_go()
        {
            using (var w = new Work())
            {
                Page(w["a.pdf"], "/P<</MCID 0>>BDC " + Show + " EMC" + Keep, "", "/StructTreeRoot 6 0 R", "<</Type/StructTreeRoot/K 7 0 R>>", "<</Type/StructElem/S/Document/P 6 0 R/T(SECRETONE title)/K[8 0 R]>>",
                    "<</Type/StructElem/S/P/P 7 0 R/ActualText(SECRETONE)/Alt(SECRETONE)/E(SECRETONE)/K<</Type/MCR/Pg 3 0 R/MCID 0>>>>");
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    Assert.Contains(d.Annotations.FindRemaining(new[] { "secretone" }), h => h.Context.StartsWith("Text for screen readers")); Redact(d, "SECRETONE"); Assert.Empty(d.Annotations.FindRemaining(new[] { "secretone" })); d.Save(w["b.pdf"]);
                }
                Assert.DoesNotContain("SECRETONE", Util.Dump(w["b.pdf"]));
            }
        }
        internal static void Redact(IPdfDocument d, string word)
        {
            d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Redaction, Quads = d.Text.Search(word, null, 0, CancellationToken.None).SelectMany(h => h.Rects).ToArray(), FillColor = Color.Black }); d.Annotations.ApplyRedactions();
        }

        [Fact]
        public void FindRemaining_looks_everywhere()
        {
            using (var w = new Work())
            {
                Page(w["a.pdf"], "BT /F1 12 Tf 72 700 Td (S E C R E T O N E) Tj 3 Tr 0 -50 Td (NEEDLEINV) Tj ET", "/Pattern<</P 6 0 R>>", "/Outlines 7 0 R/Metadata 9 0 R/Lang(en)", Raw.Stream("/Type/Pattern/PatternType 1/PaintType 1/TilingType 1/BBox[0 0 9 9]/XStep 9/YStep 9/Resources<</Font<</F1 5 0 R>>>>", "BT /F1 4 Tf (NEEDLEPAT) Tj ET"),
                    "<</First 8 0 R/Last 8 0 R/Count 1>>", "<</Title(NEEDLEBOOK)/Parent 7 0 R>>", Raw.Stream("/Type/Metadata/Subtype/XML", "<x>NEEDLEXMP</x>"));
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    Assert.StartsWith("Document properties", d.Annotations.FindRemaining(new[] { "needlexmp" }).Single().Context);
                    d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.FreeText, Bounds = new RectangleF(100, 100, 200, 40), Contents = "needlenote иголка" }); var m = d.GetMetadata(); m.Subject = "NeedleInfo"; d.SetMetadata(m);
                    foreach (var s in new[] { "NEEDLEINV", "needlepat", "needlebook", "NEEDLENOTE", "Иголка", "needleinfo" }) Assert.True(d.Annotations.FindRemaining(new[] { s }).Count > 0, s);
                    Assert.Contains("spaced", d.Annotations.FindRemaining(new[] { "SECRETONE" }).Single().Context); Assert.Empty(d.Annotations.FindRemaining(new[] { "absent", "", null }));
                    var hit = d.Annotations.FindRemaining(new[] { "needleinv" }).Single(); Assert.Equal(0, hit.Page); Assert.NotEmpty(hit.Rects);
                }
                using (var d = PdfEngine.Open(Corpus.File("acroform.pdf"))) { d.Forms.SetText(d.Forms.GetPage(0).First(f => f.Name == "full_name"), "Zebrafish"); Assert.Contains(d.Annotations.FindRemaining(new[] { "zebrafish" }), h => h.Page == 0 && h.Context.StartsWith("Form field")); }
            }
        }

        [Fact]
        public void Pattern_text_is_removed_without_a_picture()
        {
            using (var w = new Work())
            {
                Page(w["a.pdf"], "/Pattern cs /P1 scn 72 690 200 40 re f" + Keep, "/Pattern<</P1 6 0 R>>", "", Raw.Stream("/Type/Pattern/PatternType 1/PaintType 1/TilingType 1/BBox[0 0 100 20]/XStep 100/YStep 20/Resources<</Font<</F1 5 0 R>>>>", "0 0 1 rg 0 0 5 5 re f BT /F1 12 Tf 12 2 Td (SECRETMU) Tj ET"));
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Redaction, Bounds = new RectangleF(100, 65, 120, 20), FillColor = Color.Black }); d.Annotations.ApplyRedactions(); Assert.Empty(d.Annotations.LastRasterizedPages); d.Save(w["b.pdf"]);
                    using (var b = d.Page(0)) { Shots.Save(b, "pattern"); int blue = 0; for (int x = 72; x < 272; x++) for (int y = 60; y < 102; y++) { var c = b.GetPixel(x, y); if (c.B > 200 && c.R < 60) blue++; } Assert.True(blue > 40, "the rest of the pattern stays: " + blue); }
                }
                Assert.DoesNotContain("SECRETMU", Util.Dump(w["b.pdf"])); using (var e = PdfEngine.Open(w["b.pdf"])) Assert.Contains("KEEP", e.Text.GetText(0));
            }
        }

        [Fact]
        public void Freed_objects_do_not_stop_saving()
        {
            using (var w = new Work())
            {
                Page(w["a.pdf"], Show); var b = File.ReadAllText(w["a.pdf"], Encoding.GetEncoding(28591)); int prev = int.Parse(b.Substring(b.LastIndexOf("startxref") + 9).Trim().Split('\n')[0]);
                b += "\n"; int at = b.Length; b += "xref\n0 1\n0000000009 65535 f \n9 1\n0000000000 00001 f \ntrailer\n<</Size 10/Root 1 0 R/Prev " + prev + ">>\nstartxref\n" + at + "\n%%EOF\n"; File.WriteAllText(w["a.pdf"], b, Encoding.GetEncoding(28591));
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    Assert.False(d.WasRepaired); d.SaveCopy(w["b.pdf"]); d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Bounds = new RectangleF(9, 9, 20, 20), Contents = "x" }); d.Save(w["c.pdf"]); d.Undo(); d.Save(w["d.pdf"]);
                    foreach (var o in new[] { new PdfSaveOptions { ReduceSize = true }, new PdfSaveOptions { Sanitize = true }, new PdfSaveOptions { FlattenAnnotations = true } }) d.SaveCopy(w["e.pdf"], o);
                }
                foreach (var f in new[] { "b", "c", "d", "e" }) using (var e = PdfEngine.Open(w[f + ".pdf"])) Assert.Contains("SECRETONE", e.Text.GetText(0));
            }
        }

        [Theory, InlineData("damaged_truncated.pdf"), InlineData("damaged_startxref.pdf"), InlineData("damaged_page_tree_loop.pdf")]
        public void Repaired_documents_can_be_saved(string file)
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File(file)))
            {
                Assert.True(d.WasRepaired); int n = d.PageCount; d.SaveCopy(w["a.pdf"]); d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Bounds = new RectangleF(9, 9, 20, 20), Contents = "x" }); d.Save(w["b.pdf"]);
                foreach (var f in new[] { "a", "b" }) { using (var e = PdfEngine.Open(w[f + ".pdf"])) { Assert.False(e.WasRepaired); Assert.Equal(n, e.PageCount); } Assert.Equal(n.ToString(), Util.Py("d=pymupdf.open(f)\nassert not d.is_repaired\nprint(len(d))", w[f + ".pdf"])); }
            }
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf"))) Assert.False(d.WasRepaired);
        }

        [Fact]
        public void Wrong_page_count_in_a_sound_file_can_be_saved()
        {
            using (var w = new Work())
            {
                Page(w["a.pdf"], Show); var b = File.ReadAllText(w["a.pdf"], Encoding.GetEncoding(28591)).Replace("/Count 1", "/Count 3"); File.WriteAllText(w["a.pdf"], b, Encoding.GetEncoding(28591));
                using (var d = PdfEngine.Open(w["a.pdf"])) { d.SaveCopy(w["b.pdf"]); d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Bounds = new RectangleF(9, 9, 20, 20), Contents = "x" }); d.SaveCopy(w["c.pdf"]); Assert.Single(d.Annotations.GetPage(0)); d.Save(w["d.pdf"]); }
                foreach (var f in new[] { "c", "d" }) using (var e = PdfEngine.Open(w[f + ".pdf"])) { Assert.Equal(1, e.PageCount); Assert.Single(e.Annotations.GetPage(0)); }
            }
        }

        /// <summary>Copies the program without, and then with a wrong, pdfium.dll and opens a file in a process of its own.</summary>
        [Fact]
        public void Missing_program_file_is_reported_as_such()
        {
            using (var w = new Work())
            {
                File.Copy(typeof(PdfEngine).Assembly.Location, w["Leafline.Core.dll"]); var setup = new AppDomainSetup { ApplicationBase = w.Dir };
                string Try() { var dom = AppDomain.CreateDomain("bare", null, setup); try { var p = (Probe)dom.CreateInstanceFromAndUnwrap(typeof(Probe).Assembly.Location, typeof(Probe).FullName); return p.Open(w["Leafline.Core.dll"], Corpus.File("simple_text.pdf")); } finally { AppDomain.Unload(dom); } }
                Assert.StartsWith("ProgramFileMissing|A program file is missing", Try());
                foreach (var a in new[] { "x86", "x64" }) { Directory.CreateDirectory(w[a]); File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, a == "x64" ? "x86" : "x64", "pdfium.dll"), Path.Combine(w[a], "pdfium.dll")); }
                Assert.StartsWith("ProgramFileMissing|The program file", Try());
            }
        }
        public sealed class Probe : MarshalByRefObject
        {
            /// <summary>By reflection, so that the copied engine is used and not the one of the tests.</summary>
            public string Open(string engine, string file)
            {
                var asm = System.Reflection.Assembly.LoadFile(engine);
                try { ((IDisposable)asm.GetType("Leafline.Core.PdfEngine").GetMethod("Open").Invoke(null, new object[] { file, null })).Dispose(); return "opened"; }
                catch (System.Reflection.TargetInvocationException e) { var x = e.InnerException; return x.GetType().GetProperty("Error")?.GetValue(x) + "|" + x.Message; }
            }
        }
    }
}

namespace Leafline.Tests
{
    internal static class Shots
    {
        /// <summary>Keeps a picture for looking at when a folder is given.</summary>
        public static void Save(Bitmap b, string name) { var d = Environment.GetEnvironmentVariable("LEAFLINE_SHOTS"); if (!string.IsNullOrEmpty(d)) b.Save(Path.Combine(d, name + ".png")); }
    }
}
