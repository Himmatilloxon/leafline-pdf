using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class AnnotationTests
    {
        private static PdfAnnotation Make(AnnotationKind k, int page, RectangleF b)
        {
            var a = new PdfAnnotation { Kind = k, Page = page, Bounds = b, Color = Color.FromArgb(200, 20, 40), Author = "Тест Author", Contents = "Комментарий\nline two", BorderWidth = 2 };
            var p = new[] { new PointF(b.Left, b.Bottom), new PointF(b.Right, b.Top) };
            switch (k)
            {
                case AnnotationKind.Ink: a.Strokes = new List<PointF[]> { new[] { p[0], new PointF(b.Left + 20, b.Top), p[1] }, new[] { new PointF(b.Left, b.Top), new PointF(b.Right, b.Bottom) } }; break;
                case AnnotationKind.Line: case AnnotationKind.Arrow: a.Strokes = new List<PointF[]> { p }; break;
                case AnnotationKind.Polygon: case AnnotationKind.PolyLine: a.Strokes = new List<PointF[]> { new[] { p[0], new PointF(b.Left + 10, b.Top), p[1] } }; break;
                case AnnotationKind.Callout: a.Strokes = new List<PointF[]> { new[] { new PointF(b.Left - 30, b.Bottom + 20), new PointF(b.Left - 10, b.Top + 5), new PointF(b.Left, b.Top + 5) } }; break;
                case AnnotationKind.Stamp: a.StampName = "APPROVED\nby Иван"; break;
                case AnnotationKind.Link: a.LinkPage = 3; break;
                case AnnotationKind.Highlight: a.Quads = new[] { new RectangleF(b.X, b.Y, b.Width, 12), new RectangleF(b.X, b.Y + 14, b.Width / 2, 12) }; break;
            }
            return a;
        }
        private static readonly AnnotationKind[] Kinds =
        {
            AnnotationKind.Highlight, AnnotationKind.Underline, AnnotationKind.StrikeOut, AnnotationKind.Squiggly, AnnotationKind.Note, AnnotationKind.FreeText, AnnotationKind.Callout, AnnotationKind.Ink,
            AnnotationKind.Rectangle, AnnotationKind.Ellipse, AnnotationKind.Line, AnnotationKind.Arrow, AnnotationKind.Polygon, AnnotationKind.PolyLine, AnnotationKind.Stamp, AnnotationKind.Redaction, AnnotationKind.Link
        };

        [Fact]
        public void Dash_subject_and_opacity_round_trip()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                var kinds = new[] { AnnotationKind.Rectangle, AnnotationKind.Ellipse, AnnotationKind.Line, AnnotationKind.Polygon, AnnotationKind.Ink, AnnotationKind.FreeText, AnnotationKind.Arrow }; int n = 0;
                foreach (var k in kinds) { var a = Make(k, 0, new RectangleF(60, 60 + 70 * n++, 200, 50)); a.Dash = new[] { 12f, 12f }; a.Subject = "Тема"; a.Opacity = .5f; a.Color = Color.Red; a.BorderWidth = 4; d.Annotations.Add(a); }
                d.SaveCopy(w["d.pdf"]); using (var b = d.Page(0, 1)) { int red = Util.Count(b, new Rectangle(60, 60, 200, 5), c => c.IsNear(Color.FromArgb(255, 127, 127), 12)); Assert.InRange(red, 250, 560); }   // half of the edge, half as strong
                using (var e = PdfEngine.Open(w["d.pdf"]))
                {
                    var l = e.Annotations.GetPage(0); Assert.Equal(kinds.Length, l.Count); foreach (var a in l) { Assert.Equal(new[] { 12f, 12f }, a.Dash); Assert.Equal("Тема", a.Subject); Assert.Equal(.5f, a.Opacity, 2); }
                    var r = l[0]; r.Dash = null; e.Annotations.Update(r); Assert.Null(e.Annotations.GetPage(0)[0].Dash); using (var b = e.Page(0, 1)) Assert.True(Util.Count(b, new Rectangle(60, 60, 200, 5), c => c.IsNear(Color.FromArgb(255, 127, 127), 12)) > 700);
                }
                Assert.Equal("ok", Util.Py("p=pymupdf.open(f)[0]\nfor a in p.annots():\n  assert a.info['subject']=='Тема' and abs(a.opacity-.5)<.01 and a.border['style']=='D' and list(a.border['dashes'])==[12,12], (a.type,a.border)\nx=p.get_pixmap().pixel(64,62)\nassert abs(x[1]-127)<12 or x==(255,255,255), x\nprint('ok')", w["d.pdf"]));
            }
        }

        [Fact]
        public void Note_icons_differ_round_trip_and_foreign_ones_are_kept()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                var icons = new[] { null, "Note", "Help", "Insert", "Key", "NewParagraph", "Paragraph", "Odd" }; d.Pages.InsertBlank(0, new SizeF(300, 60)); int n = 0;
                foreach (var k in icons) { var a = Make(AnnotationKind.Note, 0, new RectangleF(10 + 35 * n++, 20, 24, 24)); a.IconName = k; a.Color = Color.Gold; d.Annotations.Add(a); }
                d.SaveCopy(w["n.pdf"]);
                using (var e = PdfEngine.Open(w["n.pdf"]))
                {
                    var l = e.Annotations.GetPage(0); Assert.Equal("Comment,Note,Help,Insert,Key,NewParagraph,Paragraph,Odd", string.Join(",", l.Select(a => a.IconName)));
                    var looks = new HashSet<string>();
                    using (var b = e.Page(0, 4)) { var keep = Environment.GetEnvironmentVariable("LEAFLINE_ICONS"); if (keep != null) b.Save(keep); for (int i = 0; i < 7; i++) { var s = new System.Text.StringBuilder(); for (int y = 80; y < 176; y += 3) for (int x = 0; x < 96; x += 3) s.Append(b.GetPixel(40 + 140 * i + x, y).ToArgb() == Color.White.ToArgb() ? '.' : '#'); Assert.Contains("#", s.ToString()); Assert.True(looks.Add(s.ToString()), icons[i] + " looks like another icon"); } }
                    l[1].IconName = "Key"; e.Annotations.Update(l[1]); l[7].Contents = "x"; e.Annotations.Update(l[7]); l = e.Annotations.GetPage(0); Assert.Equal("Key", l[1].IconName); Assert.Equal("Odd", l[7].IconName); e.Undo(); e.Undo(); Assert.Equal("Note", e.Annotations.GetPage(0)[1].IconName);
                }
            }
        }

        [Theory, InlineData(0), InlineData(1), InlineData(2), InlineData(3), InlineData(8), InlineData(9), InlineData(10)]
        public void Every_kind_round_trips_on_rotated_and_cropped_pages(int page)
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                var added = new List<PdfAnnotation>(); int n = 0;
                foreach (var k in Kinds)
                {
                    var b = new RectangleF(60 + n % 3 * 125, 30 + n / 3 * 62, 70, 40); n++;
                    using (var before = d.Page(page))
                    {
                        var a = d.Annotations.Add(Make(k, page, b));
                        Assert.Equal(k, a.Kind); Assert.False(string.IsNullOrEmpty(a.Id));
                        added.Add(a);
                        using (var after = d.Page(page))
                        {
                            // Drawn where it was asked for, and only there.
                            var around = Rectangle.Round(b); around.Inflate(34, 24);
                            int inside = 0, outside = 0; Color[] pa = Util.Pixels(after), pb = Util.Pixels(before);
                            for (int y = 0; y < after.Height; y++) for (int x = 0; x < after.Width; x++)
                                    if (!pa[y * after.Width + x].IsNear(pb[y * after.Width + x], 12)) if (around.Contains(x, y)) inside++; else outside++;
                            Assert.True(outside == 0, k + " outside " + outside);
                            if (k != AnnotationKind.Link) Assert.True(inside > 25, k + " invisible"); else Assert.Equal(0, inside);
                        }
                    }
                }
                d.SaveCopy(w["a.pdf"]);
                var shots = Environment.GetEnvironmentVariable("LEAFLINE_SHOTS");
                if (shots != null) using (var p = d.Page(page, 2)) p.Save(Path.Combine(shots, "annots" + page + ".png"));
                using (var e = PdfEngine.Open(w["a.pdf"]))
                {
                    var got = e.Annotations.GetPage(page);
                    Assert.Equal(added.Select(a => a.Id), got.Select(a => a.Id));
                    for (int i = 0; i < got.Count; i++)
                    {
                        PdfAnnotation a = added[i], g = got[i];
                        Assert.Equal(a.Kind, g.Kind); Util.Near(a.Bounds, g.Bounds, .05f);
                        if (a.Kind == AnnotationKind.Link) { Assert.Equal(3, g.LinkPage); continue; }
                        Assert.Equal("Тест Author", g.Author); Assert.Equal("Комментарий\nline two", g.Contents); Assert.True((DateTime.Now - g.Modified.Value).TotalMinutes < 5);
                        Assert.True(a.Color.IsNear(g.Color, 1)); Assert.Equal(a.Quads?.Length, g.Quads?.Length); Assert.Equal(a.Strokes?.Count, g.Strokes?.Count);
                        if (a.Strokes != null) for (int s = 0; s < a.Strokes.Count; s++) for (int p = 0; p < a.Strokes[s].Length; p++) Assert.True(Math.Abs(a.Strokes[s][p].X - g.Strokes[s][p].X) < .05 && Math.Abs(a.Strokes[s][p].Y - g.Strokes[s][p].Y) < .05);
                        if (a.Kind == AnnotationKind.Callout) Assert.Equal(60 + 6 % 3 * 125 - 30, g.Strokes[0][0].X, 1);
                    }
                    using (var x = d.Page(page)) using (var y = e.Page(page)) Assert.Equal(0, Util.Diff(x, y));
                }
                // Another reader draws the same thing.
                Util.Py("d=pymupdf.open(f)\np=d[int(sys.argv[2])]\nassert len(list(p.annots()))==16, len(list(p.annots()))\nassert all(a.type[1]=='Redact' or d.xref_get_key(a.xref,'AP')[0]!='null' for a in p.annots())\np.get_pixmap(annots=True).save(sys.argv[3])", w["a.pdf"], page + " \"" + w["m.png"] + "\"");
                using (var m = new Bitmap(w["m.png"])) using (var x = d.Page(page)) Assert.True(Util.Diff(m, x) < .03, "mupdf differs " + Util.Diff(m, x));
            }
        }

        [Fact]
        public void Foreign_annotations_are_listed_and_survive_edits()
        {
            var want = ((ArrayList)Corpus.Facts("annotations.pdf")["annotation_types"]).Cast<string>().ToList();
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("annotations.pdf")))
            {
                Assert.Equal(want.Count, d.Annotations.GetPage(0).Count + d.Annotations.GetPage(1).Count);
                Assert.Equal(AnnotationKind.Redaction, d.Annotations.GetPage(1).Single().Kind);
                Assert.Equal("payload", System.Text.Encoding.ASCII.GetString(d.Annotations.GetAttachment(d.Annotations.GetPage(0).Single(a => a.Kind == AnnotationKind.FileAttachment).Id)));
                foreach (var a in d.Annotations.GetPage(0)) { a.Contents = "changed"; d.Annotations.Update(a); a.Bounds = new RectangleF(a.Bounds.X + 5, a.Bounds.Y + 7, a.Bounds.Width, a.Bounds.Height); d.Annotations.Update(a); }
                foreach (var a in d.Annotations.GetPage(0)) Assert.Equal("changed", a.Contents);
                d.Save(w["a.pdf"]);
                Assert.Equal(string.Join(",", want), Util.Py("print(','.join(a.type[1] for p in pymupdf.open(f) for a in p.annots()))", w["a.pdf"]));
            }
        }

        [Fact]
        public void Move_resize_restyle()
        {
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                var a = d.Annotations.Add(Make(AnnotationKind.Ink, 1, new RectangleF(100, 100, 80, 40)));
                var b0 = a.Bounds;
                a.Bounds = new RectangleF(b0.X + 50, b0.Y + 60, b0.Width, b0.Height); d.Annotations.Update(a);
                var m = d.Annotations.GetPage(1).Single(); Util.Near(a.Bounds, m.Bounds, .05f); Assert.Equal(150, m.Strokes[0][0].X, 1); Assert.Equal(200, m.Strokes[0][0].Y, 1);
                m.Bounds = new RectangleF(m.Bounds.X, m.Bounds.Y, m.Bounds.Width * 2, m.Bounds.Height * 2); d.Annotations.Update(m);
                var r = d.Annotations.GetPage(1).Single(); Assert.InRange(r.Strokes[0].Last().X - r.Strokes[0][0].X, 155, 165); Assert.Equal(2, r.BorderWidth);
                r.Color = Color.Blue; r.Opacity = .5f; r.BorderWidth = 6; d.Annotations.Update(r);
                r = d.Annotations.GetPage(1).Single(); Assert.Equal(.5f, r.Opacity); Assert.Equal(6, r.BorderWidth);
                using (var p = d.Page(1)) Assert.True(Util.Count(p, new Rectangle(0, 0, p.Width, p.Height), c => c.B > 230 && c.R > 100 && c.R < 160) > 100);
                Assert.Equal("Change drawing", d.UndoLabel);
            }
        }

        [Fact]
        public void Text_box_grows_and_shows_Cyrillic()
        {
            using (var w = new Work())
            using (var d = PdfEngine.CreateBlank(new SizeF(400, 400)))
            {
                foreach (var font in new[] { "Helvetica", "Times New Roman", "Segoe UI Bold", "No Such Font" })
                {
                    var a = d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.FreeText, Page = 0, Bounds = new RectangleF(20, 20, 120, 10), Contents = "Съешь ещё этих мягких французских булок да выпей чаю", FontName = font, FontSize = 14, BorderWidth = 1 });
                    Assert.True(a.Bounds.Height > 45); Assert.Equal(font, a.FontName); Assert.Equal(14, a.FontSize);
                    using (var p = d.Page(0, 2)) Assert.True(Util.Count(p, new Rectangle(44, 44, 230, 120), c => c.GetBrightness() < .4) > 1500);
                    d.Save(w["t.pdf"]);
                    Assert.Contains("французских", Util.Py("d=pymupdf.open(f)\np=d[0]\na=p.first_annot\nprint(a.get_text().replace(chr(10),' '))", w["t.pdf"]));
                    d.Annotations.Delete(a.Id);
                }
            }
        }

        [Fact]
        public void Image_stamp_keeps_transparency_and_is_upright_on_a_rotated_page()
        {
            using (var img = new Bitmap(40, 20))
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                using (var g = Graphics.FromImage(img)) { g.FillRectangle(Brushes.Lime, 0, 0, 20, 20); }
                var a = d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Stamp, Page = 1, Bounds = new RectangleF(200, 200, 80, 40), Image = img });
                using (var p = d.Page(1)) { Assert.True(p.GetPixel(210, 220).IsNear(Color.Lime)); Assert.True(p.GetPixel(270, 220).IsNear(Color.White)); }
                a.Bounds = new RectangleF(300, 100, 160, 80); d.Annotations.Update(a);
                using (var p = d.Page(1)) { Assert.True(p.GetPixel(320, 140).IsNear(Color.Lime)); Assert.True(p.GetPixel(210, 220).IsNear(Color.White)); }
            }
        }

        [Fact]
        public void Replies_status_lock_and_delete()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                var a = d.Annotations.Add(Make(AnnotationKind.Rectangle, 0, new RectangleF(50, 50, 60, 60)));
                var r = d.Annotations.Add(new PdfAnnotation { Kind = AnnotationKind.Note, Page = 0, ReplyToId = a.Id, Contents = "Ответ", Author = "B" });
                a = d.Annotations.GetPage(0).First(); a.ReviewStatus = "Accepted"; d.Annotations.Update(a);
                a.ReviewStatus = "Rejected"; a.StatusAuthor = "Second Reviewer"; d.Annotations.Update(a);
                d.Save(w["r.pdf"]);
                using (var e = PdfEngine.Open(w["r.pdf"]))
                {
                    var l = e.Annotations.GetPage(0); Assert.Equal(2, l.Count);
                    Assert.Equal("Rejected", l[0].ReviewStatus); Assert.Equal(l[0].Id, l[1].ReplyToId); Assert.Equal(r.Id, l[1].Id);
                    l[0].Locked = true; e.Annotations.Update(l[0]);
                    Assert.Throws<PdfException>(() => e.Annotations.Delete(l[0].Id));
                    l[0].Color = Color.Green; Assert.Throws<PdfException>(() => e.Annotations.Update(l[0]));
                    l[0].Locked = false; e.Annotations.Update(l[0]);
                    e.Annotations.Delete(l[0].Id);
                    Assert.Empty(e.Annotations.GetPage(0));
                    e.Save(w["r2.pdf"]);
                    Assert.DoesNotContain("IRT", Util.Dump(w["r2.pdf"]));
                    e.Undo(); Assert.Equal(2, e.Annotations.GetPage(0).Count);
                }
            }
        }

        [Fact]
        public void Undo_and_redo_restore_every_state()
        {
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                string State() => string.Join(";", Enumerable.Range(0, 3).SelectMany(p => d.Annotations.GetPage(p)).Select(a => a.Id + a.Bounds + a.Color.ToArgb() + a.Contents));
                var states = new List<string> { State() }; var ids = new List<string>(); var rnd = new Random(5);
                for (int i = 0; i < 25; i++)
                {
                    var all = Enumerable.Range(0, 3).SelectMany(p => d.Annotations.GetPage(p)).ToList();
                    if (all.Count == 0 || rnd.Next(3) == 0) d.Annotations.Add(Make(Kinds[rnd.Next(Kinds.Length - 1)], rnd.Next(3), new RectangleF(rnd.Next(60, 200), rnd.Next(60, 200), 50, 50)));
                    else if (rnd.Next(3) == 0) d.Annotations.Delete(all[rnd.Next(all.Count)].Id);
                    else { var a = all[rnd.Next(all.Count)]; a.Bounds = new RectangleF(a.Bounds.X + 3, a.Bounds.Y, a.Bounds.Width + rnd.Next(2) * 5, a.Bounds.Height); a.Contents = "v" + i; d.Annotations.Update(a); }
                    states.Add(State());
                }
                for (int i = 24; i >= 0; i--) { d.Undo(); Assert.Equal(states[i], State()); }
                Assert.False(d.CanUndo); Assert.False(d.IsModified);
                for (int i = 1; i <= 25; i++) { d.Redo(); Assert.Equal(states[i], State()); }
                Assert.False(d.CanRedo); d.Page(0).Dispose();
            }
        }

        [Fact]
        public void Groups_are_one_step_and_events_fire()
        {
            using (var d = PdfEngine.Open(Corpus.File("simple_text.pdf")))
            {
                var ev = new List<string>(); d.Changed += (s, e) => ev.Add(e.Kind + ":" + string.Join(",", e.Pages ?? new int[0]));
                using (d.BeginEdit("Many")) for (int i = 0; i < 5; i++) d.Annotations.Add(Make(AnnotationKind.Note, i, new RectangleF(10, 10, 0, 0)));
                Assert.Equal(5, ev.Count); Assert.Equal("Annotations:4", ev[4]); Assert.Equal("Many", d.UndoLabel);
                d.Undo(); Assert.False(d.CanUndo); Assert.All(Enumerable.Range(0, 5), i => Assert.Empty(d.Annotations.GetPage(i)));
                d.Redo(); Assert.Single(d.Annotations.GetPage(4));
            }
        }

        [Fact]
        public void Hit_test()
        {
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                var a = d.Annotations.Add(Make(AnnotationKind.Rectangle, 1, new RectangleF(100, 100, 100, 100)));
                var l = d.Annotations.Add(Make(AnnotationKind.Line, 1, new RectangleF(300, 100, 100, 100)));
                Assert.Equal(a.Id, d.Annotations.HitTest(1, new PointF(101, 150), 3).Id);
                Assert.Null(d.Annotations.HitTest(1, new PointF(150, 150), 3));
                Assert.Equal(l.Id, d.Annotations.HitTest(1, new PointF(350, 150), 3).Id);
                Assert.Null(d.Annotations.HitTest(1, new PointF(310, 110), 3));
            }
        }

        [Fact]
        public void Flatten_keeps_the_look_and_the_links()
        {
            using (var w = new Work())
            using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
            {
                foreach (var p in new[] { 0, 1, 10 }) foreach (var k in new[] { AnnotationKind.Rectangle, AnnotationKind.Stamp, AnnotationKind.Highlight, AnnotationKind.Link }) d.Annotations.Add(Make(k, p, new RectangleF(80 + 90 * (int)k % 200, 60 + 40 * ((int)k % 5), 70, 40)));
                using (var b1 = d.Page(1)) using (var b10 = d.Page(10))
                {
                    d.Annotations.FlattenAll();
                    using (var a1 = d.Page(1)) using (var a10 = d.Page(10)) { Assert.True(Util.Diff(b1, a1) < .002); Assert.True(Util.Diff(b10, a10) < .002); }
                }
                Assert.Equal(AnnotationKind.Link, d.Annotations.GetPage(1).Single().Kind);
                using (var n = d.Page(1, 1, RenderFlags.None)) using (var y = d.Page(1)) Assert.Equal(0, Util.Diff(n, y));
            }
        }

        [Fact]
        public void Protection_is_enforced_and_kept()
        {
            using (var w = new Work())
            {
                using (var d = PdfEngine.Open(Corpus.File("encrypted_owner_only.pdf"))) Assert.Throws<PdfException>(() => d.Annotations.Add(Make(AnnotationKind.Note, 0, new RectangleF(10, 10, 20, 20))));
                foreach (var n in new[] { "encrypted_owner_only.pdf", "encrypted_user_aes256.pdf", "encrypted_user_rc4.pdf" })
                    using (var d = PdfEngine.Open(Corpus.File(n), "owner-secret"))
                    {
                        d.Annotations.Add(Make(AnnotationKind.FreeText, 0, new RectangleF(100, 100, 150, 60))); d.Save(w[n]);
                        d.Undo(); d.Redo(); Assert.Equal("Комментарий\nline two", d.Annotations.GetPage(0).Single().Contents);
                        using (var e = PdfEngine.Open(w[n], OpenTests.Password(n))) { Assert.True(e.IsEncrypted); Assert.False(e.IsOwnerUnlocked && n.Contains("owner")); Assert.Equal("Комментарий\nline two", e.Annotations.GetPage(0).Single().Contents); }
                        Assert.Equal("Комментарий\nline two", Util.Py("d=pymupdf.open(f)\nassert d.is_encrypted or d.metadata['encryption']\nd.authenticate('owner-secret')\nprint(d[0].first_annot.info['content'].replace('\\r','\\n'))", w[n]));
                    }
            }
        }
    }
}
