using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    /// <summary>Objects that are usually indirect may also be written directly inside their parent.</summary>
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
    }
}
