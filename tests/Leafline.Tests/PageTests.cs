using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class PageTests
    {
        private static string Order(IPdfDocument d) => string.Join("", Enumerable.Range(0, d.PageCount).Select(i => { var t = d.Text.GetText(i); var m = System.Text.RegularExpressions.Regex.Match(t, @"page (\d+)"); return m.Success ? m.Groups[1].Value : "-"; }));

        [Fact]
        public void Reorder_delete_duplicate_insert_undo_and_save()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(w.Copy("simple_text.pdf")))
            {
                Assert.Equal("12345", Order(d));
                d.Pages.Move(new[] { 3, 0 }, 3); Assert.Equal("23415", Order(d));
                d.Pages.Delete(new[] { 1, 4 }); Assert.Equal("241", Order(d));
                d.Pages.Duplicate(new[] { 0, 2 }); Assert.Equal("22411", Order(d));
                d.Pages.InsertBlank(2, new SizeF(300, 200), 2); Assert.Equal("22--411", Order(d)); Assert.Equal(new SizeF(300, 200), d.GetPageSize(3));
                d.Pages.Rotate(new[] { 0 }, -90); Assert.Equal(270, d.GetPageRotation(0)); Assert.Equal(new SizeF(842, 595), d.GetPageSize(0)); Assert.Equal(0, d.GetPageRotation(1));
                Assert.Throws<PdfException>(() => d.Pages.Delete(Enumerable.Range(0, 7).ToArray()));
                Assert.Throws<ArgumentException>(() => d.Pages.Rotate(new[] { 0 }, 45));
                d.Save(d.FilePath);
                using (var e = PdfEngine.Open(d.FilePath)) Assert.Equal("22--411", Order(e));
                Assert.Equal("7", Util.Py("print(len(pymupdf.open(f)))", d.FilePath));
                var dump = Util.Dump(d.FilePath); Assert.DoesNotContain("page 3 of 5", dump); Assert.DoesNotContain("page 5 of 5", dump);
                foreach (var s in new[] { "22--411", "22411", "241", "23415", "12345" }) { d.Undo(); Assert.Equal(s, Order(d)); }
                Assert.False(d.CanUndo); Assert.True(d.IsModified);
                while (d.CanRedo) d.Redo(); Assert.Equal("22--411", Order(d)); Assert.False(d.IsModified);
            }
        }

        [Fact]
        public void Crop_is_in_displayed_space_and_can_be_reset()
        {
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
                foreach (var p in new[] { 0, 1, 2, 3, 8, 9, 10 })
                {
                    var box = new RectangleF(40, 30, 150, 100);
                    using (var a = d.Page(p, 2)) using (var part = a.Clone(new Rectangle(80, 60, 300, 200), PixelFormat.Format32bppArgb))
                    {
                        d.Pages.Crop(new[] { p }, box); Assert.Equal(150, d.GetPageSize(p).Width, 1); Assert.Equal(100, d.GetPageSize(p).Height, 1);
                        using (var b = d.Page(p, 2)) Assert.True(Util.Diff(part, b) < .02, "page " + p + " " + Util.Diff(part, b));
                    }
                    d.Undo();
                    Assert.Throws<PdfException>(() => d.Pages.Crop(new[] { p }, new RectangleF(-500, -500, 20, 20)));
                }
        }

        [Fact]
        public void Insert_replace_and_extract()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                Assert.Equal(2, d.Pages.InsertFromFile(Corpus.File("encrypted_user_aes256.pdf"), "owner-secret", null, 1));
                Assert.Contains("User locked page 1", d.Text.GetText(1)); Assert.Equal(7, d.PageCount);
                Assert.Throws<PdfOpenException>(() => d.Pages.InsertFromFile(Corpus.File("encrypted_user_aes256.pdf"), "bad", null, 0));
                Assert.Throws<PdfException>(() => d.Pages.InsertFromFile(Corpus.File("encrypted_owner_only.pdf"), null, null, 0));
                d.Pages.InsertFromFile(Corpus.File("unicode_text.pdf"), null, new[] { 1, 0, 1 }, 7);
                Assert.Contains("简体中文", d.Text.GetText(7)); Assert.Contains("Кириллица", d.Text.GetText(8)); Assert.Contains("简体中文", d.Text.GetText(9));
                d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Rectangle, Page = 0, Bounds = new RectangleF(20, 20, 50, 50), Contents = "stay" });
                d.Pages.ReplaceFromFile(new[] { 0 }, Corpus.File("mixed_geometry.pdf"), null, new[] { 1 });
                Assert.Contains("Geometry 2", d.Text.GetText(0)); Assert.Equal(90, d.GetPageRotation(0)); Assert.Equal("stay", d.Annotations.GetPage(0).Single().Contents);
                d.Pages.InsertFromFile(Corpus.File("annotations.pdf"), null, null, 0); Assert.Equal(15, d.Annotations.GetPage(0).Count);
                d.Pages.Extract(new[] { 9, 2 }, w["x.pdf"]);
                using (var e = PdfEngine.Open(w["x.pdf"])) { Assert.Equal(2, e.PageCount); Assert.Contains("简体中文", e.Text.GetText(0)); Assert.Contains("Geometry 2", e.Text.GetText(1)); using (var a = d.Page(9)) using (var b = e.Page(0)) Assert.Equal(0, Util.Diff(a, b)); }
            }
        }

        [Fact]
        public void Pages_are_copied_inside_and_between_open_documents()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            using (var o = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                int n = 0; d.Changed += (s, e) => { if (e.Kind == ChangeKind.Structure) n++; };
                d.Pages.Copy(new[] { 3, 0 }, 2); Assert.Equal("1214345", Order(d)); Assert.Equal(1, n); d.Undo(); Assert.Equal("12345", Order(d)); Assert.False(d.CanUndo); d.Redo();
                d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Rectangle, Page = 1, Bounds = new RectangleF(20, 20, 50, 50) }); Assert.Empty(d.Annotations.GetPage(0)); Assert.Empty(d.Annotations.GetPage(2));
                o.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Page = 4, Bounds = new RectangleF(20, 20, 18, 18), Contents = "not saved yet" });
                Assert.Equal(2, d.Pages.InsertFrom(o, new[] { 4, 1 }, 7)); Assert.Equal("121434552", Order(d)); Assert.Equal("not saved yet", d.Annotations.GetPage(7).Single().Contents); Assert.Equal("12345", Order(o));
                d.Undo(); Assert.Equal("1214345", Order(d)); d.Redo(); d.Pages.InsertFrom(d, new[] { 0 }, 0); Assert.Equal("1121434552", Order(d));
                d.Save(w["c.pdf"]); Assert.Equal("10", Util.Py("print(len(pymupdf.open(f)))", w["c.pdf"]));
                using (var b = PdfEngine.Open(Corpus.File("bookmarks_nested.pdf")))
                {
                    var was = b.Outline.Get()[0]; var text = b.Text.GetText(was.Page); b.Pages.Copy(new[] { b.PageCount - 1 }, 0); Assert.Equal(text, b.Text.GetText(b.Outline.Get()[0].Page));
                    using (var locked = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf"))) Assert.Throws<PdfException>(() => b.Pages.InsertFrom(locked, new[] { 0 }, 0));
                }
            }
        }

        [Fact]
        public void Bookmark_styles_are_kept_by_every_edit()
        {
            using (var w = new Work())
            {
                using (var d = PdfEngine.Open(w.Copy("bookmarks_nested.pdf")))
                {
                    var l = d.Outline.Get(); l[0].Bold = l[0].Italic = true; l[0].Color = Color.FromArgb(200, 0, 0); l[1].Italic = true; l[0].Children[0].Bold = true; d.Outline.Set(l); d.Save(d.FilePath);
                }
                Assert.Equal("3 True [0.78, 0, 0]", Util.Py("d=pymupdf.open(f)\nfor x in range(1,d.xref_length()):\n  o=d.xref_get_key(x,'F')\n  c=d.xref_get_key(x,'C')\n  if o[1]=='3' and d.xref_get_key(x,'Title')[0]=='string': print(o[1], True, [round(float(v),2) if float(v) else 0 for v in c[1].strip('[]').split()])", w["bookmarks_nested.pdf"]));
                using (var d = PdfEngine.Open(w["bookmarks_nested.pdf"]))
                {
                    var l = d.Outline.Get().ToList(); Assert.True(l[0].Bold && l[0].Italic && l[1].Italic && !l[1].Bold && l[0].Children[0].Bold); Assert.Equal(Color.FromArgb(200, 0, 0).ToArgb(), l[0].Color.Value.ToArgb()); Assert.Null(l[1].Color);
                    var a = l[0]; l.RemoveAt(0); a.Title = "Глава"; l[0].Children.Add(a); d.Outline.Set(l); d.Pages.Delete(new[] { d.PageCount - 1 }); d.Save(w["n.pdf"]);
                    using (var e = PdfEngine.Open(w["n.pdf"])) { var b = e.Outline.Get()[0].Children.Last(); Assert.Equal("Глава", b.Title); Assert.True(b.Bold && b.Italic && b.Children[0].Bold); Assert.Equal(200, b.Color.Value.R); }
                    l = d.Outline.Get().ToList(); var q = l[0].Children.Last(); q.Bold = q.Italic = false; q.Color = null; d.Outline.Set(l); q = d.Outline.Get()[0].Children.Last(); Assert.False(q.Bold || q.Italic); Assert.Null(q.Color); d.Undo(); Assert.True(d.Outline.Get()[0].Children.Last().Bold);
                }
            }
        }

        [Fact]
        public void Form_fields_come_along_with_unique_names()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            {
                d.Pages.InsertFromFile(Corpus.File("acroform.pdf"), null, null, 1); d.Pages.Duplicate(new[] { 0 });
                Assert.Equal(3, d.PageCount);
                for (int p = 0; p < 3; p++) Assert.Equal(9, d.Forms.GetPage(p).Count);
                Assert.Equal(3, Enumerable.Range(0, 3).Select(p => d.Forms.GetPage(p)[0].Name).Distinct().Count());
                d.Forms.SetText(d.Forms.GetPage(1).First(f => f.Kind == FormFieldKind.Text), "only here");
                Assert.Equal("Sample Value", d.Forms.GetPage(0).First(f => f.Kind == FormFieldKind.Text).Value); Assert.Equal("Sample Value", d.Forms.GetPage(2).First(f => f.Kind == FormFieldKind.Text).Value);
                d.Pages.Delete(new[] { 1 }); d.Save(w["f.pdf"]);
                Assert.Equal("18", Util.Py("d=pymupdf.open(f)\nprint(sum(len(list(p.widgets())) for p in d))", w["f.pdf"])); Assert.DoesNotContain("only here", Util.Dump(w["f.pdf"]));
            }
        }

        [Fact]
        public void Links_to_deleted_pages_do_not_keep_them()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("links.pdf")))
            {
                d.Pages.Delete(new[] { 2 }); d.Save(w["l.pdf"]);
                using (var e = PdfEngine.Open(w["l.pdf"])) { Assert.Equal(2, e.PageCount); Assert.DoesNotContain(e.Text.GetLinks(0), l => l.TargetPage >= 2); Assert.Contains(e.Text.GetLinks(0), l => l.Uri == "https://example.com/corpus"); }
                Assert.Equal("2", Util.Py("d=pymupdf.open(f)\nprint(sum(1 for x in range(1,d.xref_length()) if d.xref_get_key(x,'Type')[1]=='/Page'))", w["l.pdf"]));
            }
        }

        [Fact]
        public void Labels()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("bookmarks_nested.pdf")))
            {
                d.Pages.SetLabels(0, PageLabelStyle.LowerRoman, "", 1); d.Pages.SetLabels(3, PageLabelStyle.Decimal, "A-", 5);
                Assert.Equal("iii", d.GetPageLabel(2)); Assert.Equal("A-5", d.GetPageLabel(3)); Assert.Equal("A-6", d.GetPageLabel(4));
                d.Pages.InsertBlank(1, new SizeF(100, 100)); Assert.Equal("iv", d.GetPageLabel(3)); Assert.Equal("A-5", d.GetPageLabel(4));
                d.Save(w["l.pdf"]); Assert.Equal("iv A-5", Util.Py("d=pymupdf.open(f)\nprint(d[3].get_label(), d[4].get_label())", w["l.pdf"]));
            }
        }

        [Fact]
        public void Split_in_every_mode()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("bookmarks_nested.pdf")))
            {
                string[] S(SplitOptions o, string n) => d.Pages.Split(o, w.Dir, n, null, CancellationToken.None);
                int[] N(string[] f) => f.Select(x => { using (var e = PdfEngine.Open(x)) return e.PageCount; }).ToArray();
                Assert.Equal(new[] { 5, 5, 2 }, N(S(new SplitOptions { Mode = SplitMode.PageCount, PagesPerFile = 5 }, "a")));
                Assert.Equal(new[] { 2, 1 }, N(S(new SplitOptions { Mode = SplitMode.Ranges, Ranges = new List<int[]> { new[] { 0, 1 }, new[] { 4 } } }, "b")));
                var c = S(new SplitOptions { Mode = SplitMode.TopLevelBookmarks }, "c"); Assert.Equal(12, N(c).Sum()); Assert.Contains("Chapter 1", c[0]); Assert.Equal(4, N(c)[0]);
                using (var e = PdfEngine.Open(c[0])) Assert.Equal("Chapter 1", e.Outline.Get().Single().Title);
                long limit = 6000; var z = S(new SplitOptions { Mode = SplitMode.FileSize, MaxBytes = limit }, "d");
                Assert.Equal(12, N(z).Sum()); Assert.True(z.Length > 1); Assert.All(z, f => { using (var e = PdfEngine.Open(f)) Assert.True(new FileInfo(f).Length <= limit || e.PageCount == 1, f + new FileInfo(f).Length); });
                using (var cts = new CancellationTokenSource()) { cts.Cancel(); Assert.Throws<OperationCanceledException>(() => d.Pages.Split(new SplitOptions(), w.Dir, "e", null, cts.Token)); Assert.Empty(Directory.GetFiles(w.Dir, "e*")); }
            }
        }

        private static string Picture(Work w, string name, ImageFormat f, int width, int height, float dpi, int orientation = 0)
        {
            using (var b = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                b.SetResolution(dpi, dpi);
                using (var g = Graphics.FromImage(b)) { g.Clear(Color.White); g.FillRectangle(Brushes.Red, 0, 0, width / 2, height / 2); }
                if (orientation > 0) { var p = (PropertyItem)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(PropertyItem)); p.Id = 0x112; p.Type = 3; p.Len = 2; p.Value = BitConverter.GetBytes((short)orientation); b.SetPropertyItem(p); }
                b.Save(w[name], f);
            }
            return w[name];
        }

        [Fact]
        public void Images_become_pages()
        {
            using (var w = new Work())
            {
                var files = new[] { Picture(w, "a.png", ImageFormat.Png, 300, 150, 150), Picture(w, "b.jpg", ImageFormat.Jpeg, 200, 100, 72), Picture(w, "c.jpg", ImageFormat.Jpeg, 200, 100, 72, 6) };
                var tiff = w["d.tif"]; var enc = ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/tiff");
                using (var x = new Bitmap(files[0])) using (var y = new Bitmap(files[1])) using (var ps = new EncoderParameters(1))
                {
                    ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.MultiFrame); x.Save(tiff, enc, ps);
                    ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.FrameDimensionPage); x.SaveAdd(y, ps);
                    ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.SaveFlag, (long)EncoderValue.Flush); x.SaveAdd(ps);
                }
                using (var d = PdfEngine.CreateFromImages(files.Concat(new[] { tiff })))
                {
                    Assert.Equal(5, d.PageCount); Assert.True(d.IsModified); Assert.False(d.CanUndo); Assert.Null(d.FilePath);
                    Assert.Equal(144, d.GetPageSize(0).Width, 0); Assert.Equal(200, d.GetPageSize(1).Width, 0); Assert.Equal(100, d.GetPageSize(2).Width, 0); Assert.Equal(200, d.GetPageSize(2).Height, 0);
                    using (var p = d.Page(1)) { Assert.True(p.GetPixel(20, 20).IsNear(Color.Red)); Assert.True(p.GetPixel(150, 20).IsNear(Color.White)); }
                    using (var p = d.Page(2)) { Assert.True(p.GetPixel(80, 20).IsNear(Color.Red)); Assert.True(p.GetPixel(20, 20).IsNear(Color.White)); }
                    d.Save(w["o.pdf"]);
                    Assert.Equal("True", Util.Py("d=pymupdf.open(f)\nb=open(sys.argv[2],'rb').read()\nprint(any(d.xref_is_stream(x) and d.xref_stream_raw(x)==b for x in range(1,d.xref_length())))", w["o.pdf"], "\"" + files[1] + "\""));
                }
                File.WriteAllText(w["x.png"], "no"); Assert.Throws<PdfException>(() => PdfEngine.CreateFromImages(new[] { w["x.png"] }));
            }
        }

        [Fact]
        public void Combine_with_bookmarks()
        {
            using (var w = new Work())
            {
                var items = new[] { new CombineItem { Path = Corpus.File("bookmarks_nested.pdf") }, new CombineItem { Path = Picture(w, "p.png", ImageFormat.Png, 100, 100, 72) }, new CombineItem { Path = Corpus.File("encrypted_user_rc4.pdf"), Password = "owner-secret", Pages = new[] { 1 } },
                    new CombineItem { Path = Corpus.File("links.pdf") }, new CombineItem { Path = Corpus.File("attachments.pdf") } };
                PdfEngine.Combine(items, w["c.pdf"], true, null, CancellationToken.None);
                using (var d = PdfEngine.Open(w["c.pdf"]))
                {
                    Assert.Equal(12 + 1 + 1 + 3 + 1, d.PageCount); Assert.False(d.IsEncrypted);
                    var o = d.Outline.Get(); Assert.Equal(new[] { "bookmarks_nested", "p", "encrypted_user_rc4", "links", "attachments" }, o.Select(b => b.Title)); Assert.Equal(new[] { 0, 12, 13, 14, 17 }, o.Select(b => b.Page));
                    Assert.Equal(4, o[0].Children[1].Page);
                    Assert.Contains(d.Text.GetLinks(14), l => l.TargetPage == 16); Assert.Contains(d.Text.GetLinks(16), l => l.TargetPage == 14);
                    Assert.Equal(3, d.Attachments.Get().Count);
                }
                Assert.Throws<PdfOpenException>(() => PdfEngine.Combine(new[] { new CombineItem { Path = w["missing.pdf"] } }, w["z.pdf"], true, null, CancellationToken.None)); Assert.False(File.Exists(w["z.pdf"]));
            }
        }
    }

    public class InfoTests
    {
        [Fact]
        public void Metadata_in_info_and_xmp()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("unicode_text.pdf")))
            {
                var m = d.GetMetadata(); Assert.Equal("Юникод 文档", m.Title); Assert.NotEmpty(m.Fonts); Assert.StartsWith("1.", m.PdfVersion);
                m.Title = "Заголовок <&> \"x\""; m.Author = "A; B"; m.Subject = null; m.Keywords = "k1, k2"; d.SetMetadata(m); d.Save(w["m.pdf"]);
                using (var e = PdfEngine.Open(w["m.pdf"])) { var n = e.GetMetadata(); Assert.Equal(m.Title, n.Title); Assert.Equal("A; B", n.Author); Assert.True(string.IsNullOrEmpty(n.Subject)); Assert.True((DateTime.Now - n.Modified.Value).TotalMinutes < 5); }
                var x = Util.Py("d=pymupdf.open(f)\nimport xml.dom.minidom as m\ns=d.get_xml_metadata()\nm.parseString(s.strip())\nprint(d.metadata['title'], s)", w["m.pdf"]);
                Assert.StartsWith(m.Title, x); Assert.Contains("Заголовок &lt;&amp;&gt;", x);
                d.Undo(); Assert.Equal("Юникод 文档", d.GetMetadata().Title);
            }
        }

        [Fact]
        public void Attachments_round_trip()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("attachments.pdf")))
            using (var sha = SHA256.Create())
            {
                var l = d.Attachments.Get(); var want = ((ArrayList)Corpus.Facts("attachments.pdf")["attachments"]).Cast<Dictionary<string, object>>().ToList();
                Assert.Equal(want.Select(x => (string)x["name"]).OrderBy(x => x), l.Select(x => x.Name).OrderBy(x => x));
                foreach (var a in l) { var b = d.Attachments.GetData(a.Index); Assert.Equal(a.Size, b.Length); Assert.Equal((string)want.First(x => (string)x["name"] == a.Name)["sha256"], BitConverter.ToString(sha.ComputeHash(b)).Replace("-", "").ToLowerInvariant()); }
                var file = w["Отчёт №1.txt"]; File.WriteAllText(file, "содержимое"); d.Attachments.Add(file); d.Attachments.Add(file);
                Assert.Equal(5, d.Attachments.Get().Count); d.Attachments.Delete(d.Attachments.Get().First(a => a.Name == "blob.bin").Index);
                d.Save(w["a.pdf"]);
                using (var e = PdfEngine.Open(w["a.pdf"])) { var a = e.Attachments.Get(); Assert.Equal(4, a.Count); Assert.Equal(File.ReadAllBytes(file), e.Attachments.GetData(a.First(q => q.Name == "Отчёт №1.txt").Index)); }
                Assert.Equal("4", Util.Py("print(pymupdf.open(f).embfile_count())", w["a.pdf"]));
                Assert.Throws<PdfException>(() => d.Attachments.Add(w["none.bin"]));
            }
        }

        [Fact]
        public void Attachment_names_are_harmless()
        {
            foreach (var x in new[] { @"..\..\evil.exe", "C:/x/evil.exe", "evil.exe. . " }) Assert.Equal("evil.exe", PdfDocument.SafeName(x));
            Assert.Equal("_CON.txt", PdfDocument.SafeName("CON.txt")); Assert.Equal("attachment", PdfDocument.SafeName("/")); Assert.True(PdfDocument.SafeName("a\u202Etxt.exe").IndexOf((char)0x202E) < 0);
        }

        /// <summary>A detached signature over a document written here, made with a throwaway certificate.</summary>
        internal static void Sign(string path)
        {
            const int Room = 8192; var e = Encoding.GetEncoding(28591);
            Raw.Write(path, "<</Type/Catalog/Pages 2 0 R/AcroForm<</SigFlags 3/Fields[4 0 R]>>>>", "<</Type/Pages/Count 1/Kids[3 0 R]>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Annots[4 0 R]>>",
                "<</Type/Annot/Subtype/Widget/FT/Sig/T(sig)/Rect[0 0 0 0]/F 132/V 5 0 R/P 3 0 R>>",
                "<</Type/Sig/Filter/Adobe.PPKLite/SubFilter/adbe.pkcs7.detached/M(D:20240102030405Z)/Reason(Test reason)/ByteRange[0000000000 0000000000 0000000000 0000000000]/Contents<" + new string('0', Room) + ">>>");
            var s = e.GetString(File.ReadAllBytes(path)); int a = s.IndexOf("/Contents<") + 9, b = a + Room + 2;
            s = s.Replace("[0000000000 0000000000 0000000000 0000000000]", "[" + 0.ToString("D10") + " " + a.ToString("D10") + " " + b.ToString("D10") + " " + (s.Length - b).ToString("D10") + "]");
            using (var rsa = RSA.Create())
            {
                rsa.KeySize = 2048;
                var req = new CertificateRequest("CN=Test Signer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using (var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1)))
                {
                    var cms = new SignedCms(new ContentInfo(e.GetBytes(s.Substring(0, a) + s.Substring(b))), true);
                    cms.ComputeSignature(new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, cert) { DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1"), IncludeOption = X509IncludeOption.EndCertOnly });
                    var hex = BitConverter.ToString(cms.Encode()).Replace("-", ""); s = s.Substring(0, a + 1) + hex.PadRight(Room, '0') + s.Substring(b - 1);
                }
            }
            File.WriteAllBytes(path, e.GetBytes(s));
        }

        [Fact]
        public void Signatures_are_checked_and_survive_edits()
        {
            using (var w = new Work())
            {
                Sign(w["s.pdf"]);
                using (var d = PdfEngine.Open(w["s.pdf"]))
                {
                    Assert.True(d.HasSignatures); var s = d.GetSignatures().Single();
                    Assert.True(s.DigestValid, s.Status); Assert.True(s.CoversWholeDocument); Assert.False(s.CertificateTrusted); Assert.Equal("Test Signer", s.SignerName); Assert.Equal("Test reason", s.Reason); Assert.Equal(2024, s.Time.Value.Year);
                    d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Rectangle, Bounds = new RectangleF(20, 20, 50, 50) });
                    d.Save(w["t.pdf"]);
                    var was = File.ReadAllBytes(w["s.pdf"]); Assert.Equal(was, File.ReadAllBytes(w["t.pdf"]).Take(was.Length));   // incremental
                    using (var e = PdfEngine.Open(w["t.pdf"])) { s = e.GetSignatures().Single(); Assert.True(s.DigestValid, s.Status); Assert.False(s.CoversWholeDocument); Assert.Single(e.Annotations.GetPage(0)); }
                }
                var bytes = File.ReadAllBytes(w["s.pdf"]); bytes[Encoding.ASCII.GetString(bytes).IndexOf("300 300")] = (byte)'2'; File.WriteAllBytes(w["bad.pdf"], bytes);
                using (var d = PdfEngine.Open(w["bad.pdf"])) { var s = d.GetSignatures().Single(); Assert.False(s.DigestValid); Assert.Contains("Invalid", s.Status); }
            }
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf"))) { Assert.False(d.HasSignatures); Assert.Empty(d.GetSignatures()); }
        }
    }
}
