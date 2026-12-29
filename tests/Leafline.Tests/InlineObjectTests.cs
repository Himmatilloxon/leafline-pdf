using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    /// <summary>Small hand-written files. Objects that are usually indirect may also be written directly inside their parent.</summary>
    public class InlineObjectTests
    {
        static void Write(string path, params string[] objects)
        {
            var s = new StringBuilder("%PDF-1.7\n"); var at = new List<int>();
            for (int i = 0; i < objects.Length; i++) { at.Add(s.Length); s.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
            int x = s.Length; s.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n"); foreach (var a in at) s.Append(a.ToString("D10")).Append(" 00000 n \n");
            s.Append("trailer\n<</Size ").Append(objects.Length + 1).Append("/Root 1 0 R>>\nstartxref\n").Append(x).Append("\n%%EOF\n"); File.WriteAllBytes(path, Encoding.ASCII.GetBytes(s.ToString()));
        }
        static string Spec(int n) => "(f" + n + ".txt) <</Type/Filespec/F(f" + n + ".txt)/UF(f" + n + ".txt)/EF<</F " + (3 + n) + " 0 R>>>>";
        static void Attached(string path) => Write(path, "<</Type/Catalog/Pages 2 0 R/Names<</EmbeddedFiles<</Names[" + Spec(1) + Spec(2) + Spec(3) + "]>>>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>",
            "<</Type/EmbeddedFile/Length 4>>stream\none1\nendstream", "<</Type/EmbeddedFile/Length 4>>stream\ntwo2\nendstream", "<</Type/EmbeddedFile/Length 4>>stream\nthr3\nendstream");
        static string Files(IPdfDocument d) => string.Join(" ", d.Attachments.Get().Select(a => a.Name + "=" + Encoding.ASCII.GetString(d.Attachments.GetData(a.Index))));

        [Theory, InlineData(false), InlineData(true)]
        public void Changing_one_inline_attachment_keeps_the_others(bool copy)
        {
            using (var w = new Work())
            {
                Attached(w["a.pdf"]); File.WriteAllText(w["new.txt"], "new4"); var saved = w[copy ? "b.pdf" : "a.pdf"];
                using (var d = PdfEngine.Open(w["a.pdf"]))
                {
                    Assert.Equal("f1.txt=one1 f2.txt=two2 f3.txt=thr3", Files(d)); d.Attachments.Delete(0); Assert.Equal("f2.txt=two2 f3.txt=thr3", Files(d)); d.Attachments.Add(w["new.txt"]);
                    d.Undo(); d.Undo(); Assert.Equal("f1.txt=one1 f2.txt=two2 f3.txt=thr3", Files(d)); d.Redo(); d.Redo(); if (copy) d.SaveCopy(saved); else d.Save(saved);
                }
                using (var d = PdfEngine.Open(saved)) { Assert.Equal("f2.txt=two2 f3.txt=thr3 new.txt=new4", Files(d)); d.Attachments.Delete(2); d.Attachments.Delete(1); Assert.Equal("f2.txt=two2", Files(d)); }
            }
        }

        [Theory, InlineData(true), InlineData(false)]
        public void A_deleted_attachment_leaves_nothing_behind_in_associated_files(bool addFirst)
        {
            using (var w = new Work())
            {
                string Bare(int n) => Spec(n).Substring(Spec(n).IndexOf('<'));
                Write(w["a.pdf"], "<</Type/Catalog/Pages 2 0 R/Names<</EmbeddedFiles<</Names[" + Spec(1) + Spec(2) + Spec(3) + "]>>>>/AF[" + Bare(1) + Bare(2) + Bare(3) + "]>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/AF[" + Bare(2) + "]>>",
                    "<</Type/EmbeddedFile/Length 4>>stream\none1\nendstream", "<</Type/EmbeddedFile/Length 4>>stream\ntwo2\nendstream", "<</Type/EmbeddedFile/Length 4>>stream\nthr3\nendstream");
                File.WriteAllText(w["zz.txt"], "new4");
                using (var d = PdfEngine.Open(w["a.pdf"])) { if (addFirst) d.Attachments.Add(w["zz.txt"]); d.Attachments.Delete(1); d.SaveCopy(w["b.pdf"]); d.Save(w["c.pdf"]); }
                foreach (var f in new[] { "b.pdf", "c.pdf" })
                {
                    using (var d = PdfEngine.Open(w[f])) Assert.Equal("f1.txt=one1 f3.txt=thr3" + (addFirst ? " zz.txt=new4" : ""), Files(d));
                    Assert.Equal("ok", Util.Py("d=pymupdf.open(f)\nfor x in range(1,d.xref_length()):\n  o=d.xref_object(x)\n  assert 'f2.txt' not in o, o\n  assert not d.xref_is_stream(x) or d.xref_stream(x)!=b'two2', x\nprint('ok')", w[f]));
                }
            }
        }

        [Fact]
        public void A_deleted_attachment_is_found_wherever_it_is_associated()
        {
            using (var w = new Work())
            {
                const string F2 = "8 0 R"; string Body(string s) => "<</Type/EmbeddedFile/Length 4>>stream\n" + s + "\nendstream";
                Write(w["a.pdf"], "<</Type/Catalog/Pages 2 0 R/AF " + F2 + "/StructTreeRoot 10 0 R/Names<</EmbeddedFiles<</Names[" + Spec(1) + "(f2.txt) 8 0 R(twin) 9 0 R]>>>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>",
                    "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Resources<</XObject<</X 7 0 R>>/Properties<</P " + F2 + "/Q[" + F2 + "]>>>>/Annots[<</Type/Annot/Subtype/Square/Rect[9 9 50 50]/F 4/AF[" + F2 + " 9 0 R]>>]>>",
                    Body("one1"), Body("two2"), Body("twin"), "<</Type/XObject/Subtype/Form/BBox[0 0 9 9]/AF[" + F2 + "]/Length 0>>stream\n\nendstream",
                    "<</Type/Filespec/F(f2.txt)/UF(f2.txt)/EF<</F 5 0 R>>>>", "<</Type/Filespec/F(twin.txt)/UF(twin.txt)/EF<</F 6 0 R>>>>", "<</Type/StructTreeRoot/K 11 0 R>>", "<</Type/StructElem/S/Figure/P 10 0 R/AF[" + F2 + "]/K[]>>");
                using (var d = PdfEngine.Open(w["a.pdf"])) { d.Attachments.Delete(1); d.SaveCopy(w["b.pdf"]); d.Undo(); Assert.Equal("f1.txt=one1 f2.txt=two2 twin.txt=twin", Files(d)); d.Redo(); d.Save(w["c.pdf"]); }
                foreach (var f in new[] { "b.pdf", "c.pdf" })
                {
                    using (var d = PdfEngine.Open(w[f])) Assert.Equal("f1.txt=one1 twin.txt=twin", Files(d));
                    Assert.Equal("ok", Util.Py("d=pymupdf.open(f)\nassert any('/AF' in d.xref_object(x) and 'Square' in d.xref_object(x) for x in range(1,d.xref_length()))\nfor x in range(1,d.xref_length()):\n  o=d.xref_object(x)\n  assert 'f2.txt' not in o, o\n  assert not d.xref_is_stream(x) or d.xref_stream(x)!=b'two2', x\nprint('ok')", w[f]));
                }
                // Two entries with one stream: the other one keeps its data, the deleted name goes.
                Write(w["s.pdf"], "<</Type/Catalog/Pages 2 0 R/AF[5 0 R 6 0 R]/Names<</EmbeddedFiles<</Names[(a) 5 0 R(b) 6 0 R]>>>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>", Body("both"), "<</Type/Filespec/UF(first.txt)/EF<</F 4 0 R>>>>", "<</Type/Filespec/UF(second.txt)/EF<</F 4 0 R>>>>");
                using (var d = PdfEngine.Open(w["s.pdf"])) { d.Attachments.Delete(0); d.SaveCopy(w["t.pdf"]); }
                using (var d = PdfEngine.Open(w["t.pdf"])) Assert.Equal("second.txt=both", Files(d)); var x2 = Util.Dump(w["t.pdf"]); Assert.DoesNotContain("first.txt", x2); Assert.Contains("/AF", x2);
            }
        }

        [Fact]
        public void Inline_form_fields_survive_copying_pages_between_files()
        {
            using (var w = new Work())
            {
                string Field(string n, int y) => "<</Type/Annot/Subtype/Widget/FT/Tx/T(" + n + ")/V(" + n + "!)/F 4/Rect[20 " + y + " 120 " + (y + 20) + "]>>";
                Write(w["form.pdf"], "<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[]/DA(/Helv 10 Tf 0 g)>>>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Annots[" + Field("one", 20) + Field("two", 60) + "]>>");
                using (var d = PdfEngine.Open(w.Copy("simple_text.pdf"))) { d.Pages.InsertFromFile(w["form.pdf"], null, new[] { 0 }, 1); d.SaveCopy(w["out.pdf"]); }
                using (var d = PdfEngine.Open(w["out.pdf"]))
                {
                    Assert.Equal(6, d.PageCount); Assert.Equal("one=one! two=two!", string.Join(" ", d.Forms.GetPage(1).OrderBy(f => f.Name).Select(f => f.Name + "=" + f.Value)));
                    var raw = Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(w["out.pdf"])); Assert.DoesNotContain("/Type/Page/T(", raw.Replace(" ", ""));
                }
            }
        }

        internal static void Destinations(string path)
        {
            var views = new[] { "/FitH 150", "/Fit", "/XYZ 0 200 2", "/XYZ 0 200 0", "/FitR 20 30 120 80", "/FitV 0", "/XYZ null null null" }; string marks = "";
            var o = new List<string> { "<</Type/Catalog/Pages 2 0 R/Outlines 6 0 R>>", "<</Type/Pages/Kids[3 0 R 4 0 R 5 0 R]/Count 3>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]/Annots[<</Type/Annot/Subtype/Link/Rect[10 10 60 30]/Dest[5 0 R/XYZ 0 200 3]>>]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 400 300]>>", "<</Type/Outlines/First 7 0 R/Last " + (6 + views.Length) + " 0 R/Count " + views.Length + ">>" };
            for (int i = 0; i < views.Length; i++) { marks = "<</Title(b" + i + ")/Parent 6 0 R/Dest[5 0 R" + views[i] + "]" + (i > 0 ? "/Prev " + (6 + i) + " 0 R" : "") + (i < views.Length - 1 ? "/Next " + (8 + i) + " 0 R" : "") + ">>"; o.Add(marks); }
            Write(path, o.ToArray());
        }
        static string Views(IPdfDocument d, IEnumerable<PdfBookmark> l = null) => string.Join(" ", (l ?? d.Outline.Get()).Select(b => b.Page + ":" + (b.View == null ? "keep" : b.View.Area.HasValue ? "area" + b.View.Area.Value.Width + "x" + b.View.Area.Value.Height : b.View.Fit + "/" + b.View.Zoom)));

        [Fact]
        public void Destinations_keep_their_zoom_through_edits_copies_and_combining()
        {
            using (var w = new Work())
            {
                Destinations(w["d.pdf"]); const string want = "2:Width/0 2:Page/0 2:None/2 2:keep 2:area100x50 2:Height/0 2:keep";
                using (var d = PdfEngine.Open(w["d.pdf"]))
                {
                    Assert.Equal(want, Views(d)); Assert.Equal(3f, d.Text.GetLinks(0).Single().TargetView.Zoom); var l = d.Outline.Get().ToList(); l[0].Title = "x"; d.Outline.Set(l); Assert.Equal(want, Views(d));
                    l = d.Outline.Get().ToList(); foreach (var b in l) b.Page = 1; d.Outline.Set(l); Assert.Equal(want.Replace("2:", "1:"), Views(d)); // written anew
                    l = d.Outline.Get().ToList(); l[1].View = new PdfTargetView { Zoom = 1.5f }; l[3].View = new PdfTargetView { Fit = PdfFit.Visible }; l.Add(new PdfBookmark { Title = "n", Page = 0 }); d.Outline.Set(l); d.SaveCopy(w["e.pdf"]);
                }
                using (var d = PdfEngine.Open(w["e.pdf"])) Assert.Equal("1:Width/0 1:None/1.5 1:None/2 1:Visible/0 1:area100x50 1:Height/0 1:keep 0:keep", Views(d));
                Assert.Equal("ok", Util.Py("d=pymupdf.open(f)\nassert len(d.get_toc())==8\nprint('ok')", w["e.pdf"]));
            }
        }
    }
}
