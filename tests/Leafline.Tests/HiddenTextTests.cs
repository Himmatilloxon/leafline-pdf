using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using Leafline.Core;
using Xunit;

namespace Leafline.Tests
{
    public class HiddenTextTests
    {
        [Fact]
        public void Hidden_text_is_searchable_invisible_and_in_place_on_every_page_geometry()
        {
            using (var w = new Work())
            {
                var box = new RectangleF(120, 210, 90, 16); var second = new RectangleF(216, 210, 80, 16);
                using (var d = PdfEngine.Open(Corpus.File("mixed_geometry.pdf")))
                {
                    int n = d.PageCount;
                    using (d.BeginEdit("Recognise text"))
                        for (int p = 0; p < n; p++)
                            using (var before = d.Page(p))
                            {
                                d.Content.AddHiddenText(p, new[] { new HiddenWord { Text = "Распознано", Box = box }, new HiddenWord { Text = "日本語" + p, Box = second }, new HiddenWord { Text = "", Box = box } });
                                using (var after = d.Page(p)) Assert.Equal(0, Util.Diff(before, after));
                            }
                    d.Save(w["o.pdf"]);
                    d.Undo(); Assert.Empty(d.Text.Search("Распознано", new SearchOptions(), 0, CancellationToken.None)); d.Redo();
                    Assert.Equal(n, d.Text.Search("Распознано", new SearchOptions(), 0, CancellationToken.None).Count());
                }
                using (var d = PdfEngine.Open(w["o.pdf"]))
                {
                    var hits = d.Text.Search("Распознано", new SearchOptions(), 0, CancellationToken.None).ToList(); Assert.Equal(d.PageCount, hits.Count);
                    foreach (var h in hits) { var r = h.Rects.Aggregate(RectangleF.Union); Assert.InRange(r.Left, box.Left - 1, box.Left + 1); Assert.InRange(r.Right, box.Right - 1, box.Right + 1); Assert.InRange(r.Top, box.Top - 1, box.Top + 1); Assert.InRange(r.Bottom, box.Bottom - 1, box.Bottom + 1); }
                    for (int p = 0; p < d.PageCount; p++) Assert.Contains("日本語" + p, d.Text.GetText(p));
                }
                var py = Util.Py("d = pymupdf.open(f)\nprint(sum('Распознано' in p.get_text() for p in d), d.page_count, sum(1 for x in range(1, d.xref_length()) if '/Subtype/Type0' in d.xref_object(x, compressed=True) and 'LeaflineInvisible' in d.xref_object(x, compressed=True)))", w["o.pdf"]).Split(' ');
                Assert.Equal(py[1], py[0]); Assert.Equal("1", py[2]); // one shared font
            }
        }
    }
}
