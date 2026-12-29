using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class OpenTests
    {
        public static IEnumerable<object[]> Valid() => new[] { "simple_text.pdf", "thousand_pages.pdf", "unicode_text.pdf", "scan_images.pdf", "vector_heavy.pdf", "mixed_geometry.pdf",
            "big_dimensions.pdf", "bookmarks_nested.pdf", "links.pdf", "attachments.pdf", "annotations.pdf", "acroform.pdf", "object_streams.pdf", "encrypted_owner_only.pdf",
            "encrypted_user_aes256.pdf", "encrypted_user_rc4.pdf" }.Select(x => new object[] { x });

        internal static string Password(string name) => Corpus.Facts(name).TryGetValue("user_password", out var p) ? (string)p : null;

        [Theory, MemberData(nameof(Valid))]
        public void Opens_with_the_right_pages_sizes_and_text(string name)
        {
            var f = Corpus.Facts(name);
            using (var d = PdfEngine.Open(Corpus.File(name), Password(name)))
            {
                Assert.Equal((int)f["page_count"], d.PageCount);
                Assert.False(d.IsModified); Assert.False(d.CanUndo);
                if (f.TryGetValue("page_sizes", out var ps))
                {
                    int i = 0;
                    foreach (ArrayList s in (ArrayList)ps)
                    {
                        var got = d.GetPageSize(i++);
                        Assert.Equal(Convert.ToSingle(s[0]), got.Width, 1); Assert.Equal(Convert.ToSingle(s[1]), got.Height, 1);
                    }
                }
                if (f.TryGetValue("text", out var t))
                    foreach (var kv in (Dictionary<string, object>)t)
                        foreach (string want in kv.Value is string s ? new ArrayList { s } : (ArrayList)kv.Value)
                            Assert.Contains(want.Replace(" ", ""), d.Text.GetText(int.Parse(kv.Key) - 1).Replace(" ", ""));
            }
        }

        [Theory]
        [InlineData("zero_byte.pdf", PdfOpenError.NotAPdf)]
        [InlineData("not_a_pdf.pdf", PdfOpenError.NotAPdf)]
        [InlineData("does_not_exist.pdf", PdfOpenError.FileNotFound)]
        [InlineData("encrypted_user_aes256.pdf", PdfOpenError.PasswordRequired)]
        [InlineData("encrypted_user_rc4.pdf", PdfOpenError.PasswordRequired)]
        public void Reports_the_reason(string name, PdfOpenError want) =>
            Assert.Equal(want, Assert.Throws<PdfOpenException>(() => PdfEngine.Open(Corpus.File(name))).Error);

        [Theory, InlineData("encrypted_user_aes256.pdf"), InlineData("encrypted_user_rc4.pdf")]
        public void Wrong_password(string name) => Assert.Equal(PdfOpenError.WrongPassword, Assert.Throws<PdfOpenException>(() => PdfEngine.Open(Corpus.File(name), "nope")).Error);

        [Fact]
        public void Permissions_follow_the_password()
        {
            using (var d = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf")))
            {
                Assert.True(d.IsEncrypted); Assert.False(d.IsOwnerUnlocked);
                Assert.Equal(PdfPermissions.Accessibility, d.Permissions);
            }
            using (var d = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf"), "owner-secret")) { Assert.True(d.IsOwnerUnlocked); Assert.Equal(PdfPermissions.All, d.Permissions); }
            using (var d = PdfEngine.Open(Corpus.File("encrypted_user_aes256.pdf"), "user-pässword"))
            {
                Assert.True((d.Permissions & PdfPermissions.Copy) != 0); Assert.True((d.Permissions & (PdfPermissions.Modify | PdfPermissions.Annotate)) == 0);
            }
            foreach (var n in new[] { "encrypted_user_aes256.pdf", "encrypted_user_rc4.pdf" })
                using (var d = PdfEngine.Open(Corpus.File(n), "owner-secret")) Assert.True(d.IsOwnerUnlocked);
        }

        [Fact]
        public void Damaged_xref_is_rebuilt()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("damaged_startxref.pdf")))
            {
                Assert.Equal(5, d.PageCount); Assert.Contains("Simple page 3 of 5", d.Text.GetText(2));
                d.SaveCopy(w["r.pdf"]);
                Assert.Equal("5", Util.Py("import pypdfium2 as p\nprint(len(p.PdfDocument(f)))", w["r.pdf"]));
            }
        }

        [Fact]
        public void Truncated_file_is_recovered()
        {
            using (var d = PdfEngine.Open(Corpus.File("damaged_truncated.pdf")))
            {
                Assert.InRange(d.PageCount, 1, 5);
                Assert.Contains("Simple page 1 of 5", string.Concat(Enumerable.Range(0, d.PageCount).Select(d.Text.GetText)));
            }
        }

        [Fact]
        public void Looping_page_tree_gives_the_real_page_count()
        {
            var sw = Stopwatch.StartNew();
            using (var d = PdfEngine.Open(Corpus.File("damaged_page_tree_loop.pdf"))) { Assert.Equal(1, d.PageCount); Assert.Equal(new SizeF(200, 200), d.GetPageSize(0)); d.Page(0).Dispose(); }
            Assert.True(sw.ElapsedMilliseconds < 5000);
        }

        [Fact]
        public void Corrupted_bytes_never_crash()
        {
            var files = new[] { "annotations.pdf", "acroform.pdf", "object_streams.pdf", "attachments.pdf", "encrypted_user_rc4.pdf", "links.pdf" };
            using (var w = new Work())
                for (int seed = 0; seed < 90; seed++)
                {
                    var name = files[seed % files.Length]; var rnd = new Random(seed); var b = File.ReadAllBytes(Corpus.File(name));
                    for (int i = 0; i < 1 + seed % 40; i++) b[rnd.Next(b.Length)] = (byte)rnd.Next(256);
                    if (seed % 7 == 0) Array.Resize(ref b, rnd.Next(1, b.Length));
                    File.WriteAllBytes(w["x.pdf"], b);
                    try
                    {
                        using (var d = PdfEngine.Open(w["x.pdf"], Password(name)))
                            for (int p = 0; p < Math.Min(3, d.PageCount); p++)
                            {
                                d.Page(p, .3f).Dispose(); d.Text.GetText(p);
                                try { d.Annotations.GetPage(p); d.Text.GetLinks(p); d.Outline.Get(); d.Forms.GetPage(p); d.GetPageLabel(p); d.GetMetadata(); d.Attachments.Get(); d.SaveCopy(w["y.pdf"]); } catch (PdfException) { }
                            }
                    }
                    catch (PdfOpenException) { }
                }
        }

        [Fact]
        public void Deeply_nested_objects_do_not_overflow_the_stack()
        {
            using (var w = new Work())
            {
                File.WriteAllText(w["n.pdf"], "%PDF-1.4\n1 0 obj\n<</Type/Catalog/Pages 2 0 R/X " + new string('[', 200000) + ">>\nendobj\n2 0 obj\n<</Type/Pages/Kids[3 0 R]/Count 1>>\nendobj\n3 0 obj\n<</Type/Page/Parent 2 0 R>>\nendobj\ntrailer\n<</Root 1 0 R>>");
                try { PdfEngine.Open(w["n.pdf"]).Dispose(); } catch (PdfOpenException) { }
            }
        }

        [Fact]
        public void Open_document_does_not_lock_the_file()
        {
            using (var w = new Work())
            {
                var p = w.Copy("scan_images.pdf");
                using (var d = PdfEngine.Open(p))
                {
                    File.Move(p, w["moved.pdf"]); File.Copy(w["moved.pdf"], p);
                    d.Page(3, .2f).Dispose();
                    d.Save(p);
                    d.Page(4, .2f).Dispose();
                }
                using (var d = PdfEngine.Open(p)) Assert.Equal(20, d.PageCount);
            }
        }
    }

    [Collection("alone")]
    public class RenderTests
    {
        [Fact]
        public void Geometry_is_right_for_every_rotation_and_crop()
        {
            var pages = (ArrayList)Corpus.Facts("mixed_geometry.pdf")["page_boxes"];
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
                for (int i = 0; i < d.PageCount; i++)
                {
                    int rot = Convert.ToInt32(((Dictionary<string, object>)pages[i])["rotate"]);
                    Assert.Equal(rot, d.GetPageRotation(i));
                    var s = d.GetPageSize(i);
                    // The red square sits 10..30 pt from the unrotated lower-left corner.
                    var c = rot == 0 ? new PointF(20, s.Height - 20) : rot == 90 ? new PointF(20, 20) : rot == 180 ? new PointF(s.Width - 20, 20) : new PointF(s.Width - 20, s.Height - 20);
                    using (var b = d.Page(i))
                    {
                        Assert.True(b.GetPixel((int)c.X, (int)c.Y).IsNear(Color.Red), "page " + (i + 1));
                        Assert.Equal(255, b.GetPixel(0, 0).A);
                    }
                    // The label's text box must lie where the label is drawn.
                    var hit = d.Text.Search("Geometry " + (i + 1) + " ", null, i, CancellationToken.None).First();
                    Assert.Equal(i, hit.Page);
                    var r = hit.Rects.Single();
                    using (var b = d.Page(i))
                        Assert.True(Util.Count(b, Rectangle.Round(r), x => x.GetBrightness() < .5f) > 30, "text page " + (i + 1) + " " + r);
                }
        }

        [Fact]
        public void Clip_equals_the_same_part_of_the_full_page()
        {
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
                foreach (var rot in new[] { 0, 90, 180, 270 })
                    using (var full = d.Page(1, 2, RenderFlags.Default, rot))
                    using (var part = d.Render(1, 2, new Rectangle(30, 40, 200, 150), rot, RenderFlags.Default, CancellationToken.None))
                    using (var same = full.Clone(new Rectangle(30, 40, 200, 150), full.PixelFormat)) Assert.Equal(0, Util.Diff(part, same));
        }

        [Fact]
        public void Flags_select_annotations_and_forms()
        {
            using (var d = PdfEngine.Open(Corpus.File("annotations.pdf")))
            using (var a = d.Page(0)) using (var b = d.Page(0, 1, RenderFlags.Forms)) Assert.True(Util.Diff(a, b) > .002);
            using (var d = PdfEngine.Open(Corpus.File("acroform.pdf")))
            using (var a = d.Page(0)) using (var b = d.Page(0, 1, RenderFlags.Annotations)) Assert.True(Util.Diff(a, b) > .001);
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            using (var g = d.Page(0, 1, RenderFlags.Grayscale)) { var c = g.GetPixel(20, 822); Assert.True(c.R == c.G && c.G == c.B && c.R < 200); }
        }

        [Fact]
        public void Heavy_render_can_be_cancelled_and_shares_the_engine()
        {
            using (var d = PdfEngine.Open(Corpus.File("vector_heavy.pdf")))
            using (var other = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                d.GetPageSize(0); other.Text.GetText(0);
                var cts = new CancellationTokenSource();
                var t = Task.Run(() => d.Render(0, 2, new Rectangle(0, 0, 2382, 1684), 0, RenderFlags.Default, cts.Token));
                Thread.Sleep(250);
                Assert.False(t.IsCompleted, "The page was too fast for this test.");
                var sw = Stopwatch.StartNew();
                other.Text.GetText(2);
                Assert.True(sw.ElapsedMilliseconds < 150, "waited " + sw.ElapsedMilliseconds);
                sw.Restart();
                cts.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => t.GetAwaiter().GetResult());
                Assert.True(sw.ElapsedMilliseconds < 250, "cancel took " + sw.ElapsedMilliseconds);
            }
        }

        [Fact]
        public void Closing_during_a_render_is_safe()
        {
            for (int i = 0; i < 3; i++)
            {
                var d = PdfEngine.Open(Corpus.File("vector_heavy.pdf"));
                var t = Task.Run(() => d.Page(0, 2));
                Thread.Sleep(80);
                var sw = Stopwatch.StartNew();
                d.Dispose();
                Assert.True(sw.ElapsedMilliseconds < 1000);
                Assert.ThrowsAny<Exception>(() => t.GetAwaiter().GetResult());
            }
        }

        [Fact]
        public void Many_threads()
        {
            using (var d = PdfEngine.Open(Corpus.File("thousand_pages.pdf")))
                Parallel.For(0, 60, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
                {
                    using (var b = d.Page(i % 13 * 7, .5f)) Assert.True(b.Width > 200);
                    Assert.Contains("PAGE-" + (i + 1).ToString("D4"), d.Text.GetText(i));
                });
        }

        [Fact]
        public void Huge_page_tile_at_high_zoom()
        {
            using (var d = PdfEngine.Open(Corpus.File("big_dimensions.pdf")))
                for (int p = 0; p < 3; p++) d.Render(p, 64, new Rectangle(4000, 3000, 512, 512), 0, RenderFlags.Default, CancellationToken.None).Dispose();
        }
    }

    public class TextTests
    {
        [Fact]
        public void Search_finds_one_needle_in_a_thousand_pages()
        {
            using (var d = PdfEngine.Open(Corpus.File("thousand_pages.pdf")))
            {
                var h = d.Text.Search("uniqueneedle777", new SearchOptions(), 900, CancellationToken.None).ToList();
                Assert.Single(h); Assert.Equal(776, h[0].Page); Assert.Contains("UNIQUENEEDLE777", h[0].Context);
                Assert.Equal("UNIQUENEEDLE777", d.Text.GetText(776, h[0].CharIndex, h[0].Length));
                Assert.Empty(d.Text.Search("uniqueneedle777", new SearchOptions { MatchCase = true }, 0, CancellationToken.None));
                Assert.Equal(1000, d.Text.Search("marker page-", null, 500, CancellationToken.None).Count());
                Assert.Equal(500, d.Text.Search("marker", null, 500, CancellationToken.None).First().Page);
                Assert.Empty(d.Text.Search("arker", new SearchOptions { WholeWord = true }, 0, CancellationToken.None));
                var cts = new CancellationTokenSource(); cts.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => d.Text.Search("marker", null, 0, cts.Token).ToList());
            }
        }

        [Fact]
        public void Search_crosses_line_ends_and_scripts()
        {
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                var t = d.Text.GetText(0); int nl = t.IndexOf('\n', t.IndexOf('\n') + 1);
                var before = t.Substring(0, nl).TrimEnd().Split(' ').Last(); var after = t.Substring(nl + 1).Split(' ')[0];
                var h = d.Text.Search(before + " " + after, null, 0, CancellationToken.None).First();
                Assert.Equal(2, h.Rects.Length);
            }
            using (var d = PdfEngine.Open(Corpus.File("unicode_text.pdf")))
                foreach (var q in new[] { "МЯГКИХ булок", "ψυχοφθόρα", "测试文档", "문서", "未嵌入" }) Assert.NotEmpty(d.Text.Search(q, null, 0, CancellationToken.None));
        }

        [Fact]
        public void Words_lines_and_hits()
        {
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                var t = d.Text.GetText(0); int i = t.IndexOf("page", StringComparison.Ordinal);
                var r = d.Text.GetRects(0, i, 4).Single();
                Assert.Equal(i + 1, d.Text.GetCharIndexAt(0, new PointF(r.Left + r.Width * .35f, r.Top + r.Height / 2), 0));
                Assert.Equal(-1, d.Text.GetCharIndexAt(0, new PointF(5, 5), 4));
                d.Text.GetWordAt(0, i + 2, out int s, out int n); Assert.Equal("page", d.Text.GetText(0, s, n));
                d.Text.GetLineAt(0, i + 2, out s, out n); Assert.Equal("Simple page 1 of 5", d.Text.GetText(0, s, n).Trim());
                Assert.Equal(t.Length, d.Text.GetCharCount(0));
                Assert.Equal(41, d.Text.GetRects(0, 0, t.Length).Length);
            }
        }

        [Fact]
        public void Links_have_targets_and_launch_is_ignored()
        {
            using (var d = PdfEngine.Open(Corpus.File("links.pdf")))
            {
                var l = d.Text.GetLinks(0);
                Assert.Equal(3, l.Count);
                Assert.Equal(2, l[0].TargetPage); Assert.Equal(60, l[0].TargetPoint.Value.Y, 0); Util.Near(new RectangleF(72, 200, 228, 20), l[0].Bounds, 1);
                Assert.Equal("https://example.com/corpus", l[1].Uri); Assert.Equal("mailto:nobody@example.com", l[2].Uri);
                Assert.Equal(0, d.Text.GetLinks(2).Single().TargetPage);
            }
        }
    }

    public class OutlineTests
    {
        private static IEnumerable<string> Flat(IEnumerable<PdfBookmark> b, int level) => b.SelectMany(x => new[] { level + "|" + x.Title + "|" + (x.Page + 1) }.Concat(Flat(x.Children, level + 1)));

        [Fact]
        public void Nested_bookmarks_match_the_manifest()
        {
            var want = ((ArrayList)Corpus.Facts("bookmarks_nested.pdf")["bookmarks"]).Cast<Dictionary<string, object>>().Select(b => b["level"] + "|" + b["title"] + "|" + b["page"]);
            using (var d = PdfEngine.Open(Corpus.File("bookmarks_nested.pdf"))) Assert.Equal(want, Flat(d.Outline.Get(), 1));
        }

        [Fact]
        public void Set_save_undo()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                var root = new PdfBookmark { Title = "Раздел", Page = 10, Point = new PointF(12, 34), Open = true };
                root.Children.Add(new PdfBookmark { Title = "Web", Uri = "https://example.com/ä" });
                root.Children.Add(new PdfBookmark { Title = "Second", Page = 1 });
                d.Outline.Set(new[] { root, new PdfBookmark { Title = "Last", Page = 3 } });
                Assert.True(d.IsModified); Assert.Equal("Edit bookmarks", d.UndoLabel);
                d.Save(w["o.pdf"]);
                Assert.Equal("[[1, 'Раздел', 11], [2, 'Web', -1], [2, 'Second', 2], [1, 'Last', 4]]", Util.Py("print(pymupdf.open(f).get_toc())", w["o.pdf"]));
                using (var e = PdfEngine.Open(w["o.pdf"]))
                {
                    var b = e.Outline.Get();
                    Assert.Equal(12, b[0].Point.Value.X, 1); Assert.Equal(34, b[0].Point.Value.Y, 1); Assert.True(b[0].Open); Assert.Equal("https://example.com/%C3%A4", b[0].Children[0].Uri);
                }
                d.Undo(); Assert.Empty(d.Outline.Get()); d.Redo(); Assert.Equal(2, d.Outline.Get().Count);
            }
        }
    }

    public class SaveTests
    {
        [Theory, MemberData(nameof(OpenTests.Valid), MemberType = typeof(OpenTests))]
        public void Full_rewrite_keeps_every_page(string name)
        {
            if (name == "vector_heavy.pdf" || name == "thousand_pages.pdf") return;    // covered by the others, slow in python
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File(name), name.StartsWith("enc") ? "owner-secret" : null))
            {
                d.Outline.Set(new[] { new PdfBookmark { Title = "x", Page = 0 } });
                d.Save(w["o.pdf"]);
                Assert.False(d.IsModified); Assert.Equal(w["o.pdf"], d.FilePath);
                using (var e = PdfEngine.Open(w["o.pdf"], OpenTests.Password(name)))
                {
                    Assert.Equal(d.IsEncrypted, e.IsEncrypted);
                    for (int i = 0; i < Math.Min(4, d.PageCount); i++)
                    {
                        Assert.Equal(d.Text.GetText(i), e.Text.GetText(i));
                        using (var a = d.Page(i, .25f)) using (var b = e.Page(i, .25f)) Assert.Equal(0, Util.Diff(a, b));
                    }
                }
                Assert.Equal(d.PageCount.ToString(), Util.Py("d=pymupdf.open(f)\nif d.needs_pass: assert d.authenticate(sys.argv[2])\nassert not d.is_repaired\nfor p in d: p.get_text()\nprint(len(d))", w["o.pdf"], "owner-secret"));
            }
        }

        [Fact]
        public void Save_over_the_open_file_and_failures_keep_the_original()
        {
            using (var w = new Work())
            {
                var p = w.Copy("simple_text.pdf");
                using (var d = PdfEngine.Open(p))
                {
                    d.Outline.Set(new[] { new PdfBookmark { Title = "x", Page = 4 } });
                    d.Save(p);
                    Assert.Equal(new[] { p }, Directory.GetFiles(w.Dir));
                    var good = File.ReadAllBytes(p);
                    d.Outline.Set(new PdfBookmark[0]);
                    File.SetAttributes(p, FileAttributes.ReadOnly);
                    Assert.Throws<PdfException>(() => d.Save(p));
                    File.SetAttributes(p, FileAttributes.Normal);
                    using (File.Open(p, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Throws<PdfException>(() => d.Save(p));
                    Assert.Throws<PdfException>(() => d.Save(Path.Combine(w.Dir, "missing", "a.pdf")));
                    Assert.Equal(good, File.ReadAllBytes(p));
                    Assert.Equal(new[] { p }, Directory.GetFiles(w.Dir));
                    Assert.True(d.IsModified);
                }
            }
        }

        [Fact]
        public void Blank_document()
        {
            using (var w = new Work())
            using (var d = PdfEngine.CreateBlank(new SizeF(300, 400), 3))
            {
                Assert.Null(d.FilePath); Assert.Equal(3, d.PageCount); Assert.Equal(new SizeF(300, 400), d.GetPageSize(2));
                d.Save(w["b.pdf"]);
                using (var e = PdfEngine.Open(w["b.pdf"])) Assert.Equal(3, e.PageCount);
            }
        }
    }
}
