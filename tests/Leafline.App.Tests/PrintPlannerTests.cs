using System.Drawing;
using System.Linq;
using Leafline.App.Printing;
using Leafline.Core;
using Xunit;

namespace Leafline.App.Tests
{
    public class PrintPlannerTests
    {
        static readonly SizeF A4 = new SizeF(595, 842), A5 = new SizeF(420, 595), Letter = new SizeF(612, 792);
        static RectangleF Inner(SizeF s, float m = 12) => new RectangleF(m, m, s.Width - 2 * m, s.Height - 2 * m);
        static int[] Pages(int n) => Enumerable.Range(0, n).ToArray();

        [Fact]
        public void Shrink_reduces_large_pages_and_never_enlarges()
        {
            var big = PrintPlanner.Plan(p => A4, Letter, Inner(Letter), new PlanOptions { Pages = Pages(1) })[0].Items[0].Bounds; Assert.True(big.Width < 595 && Inner(Letter).Contains(big));
            Assert.Equal(420, PrintPlanner.Plan(p => A5, Letter, Inner(Letter), new PlanOptions { Pages = Pages(1) })[0].Items[0].Bounds.Width, 2);
            Assert.True(PrintPlanner.Plan(p => A5, Letter, Inner(Letter), new PlanOptions { Pages = Pages(1), Scaling = PageScaling.Fit })[0].Items[0].Bounds.Width > 500);
        }
        [Fact]
        public void Actual_and_custom_scale() { Assert.Equal(595, PrintPlanner.Plan(p => A4, Letter, Inner(Letter), new PlanOptions { Pages = Pages(1), Scaling = PageScaling.Actual })[0].Items[0].Bounds.Width, 2); Assert.Equal(297.5, PrintPlanner.Plan(p => A4, Letter, Inner(Letter), new PlanOptions { Pages = Pages(1), Scaling = PageScaling.Custom, CustomScale = .5f })[0].Items[0].Bounds.Width, 2); }
        [Fact]
        public void Landscape_pages_turn_the_sheet() { var s = PrintPlanner.Plan(p => new SizeF(842, 595), A4, Inner(A4), new PlanOptions { Pages = Pages(1) })[0]; Assert.True(s.Landscape); Assert.Equal(842, s.Size.Width); }
        [Fact]
        public void Subset_then_reverse() => Assert.Equal(new[] { 9, 7, 1 }, PrintPlanner.Select(PageRange.Parse("2,7-10", 12), 2, true));
        [Fact]
        public void Five_pages_four_up_make_two_sheets()
        {
            var l = PrintPlanner.Plan(p => A4, A4, Inner(A4), new PlanOptions { Pages = Pages(5), Mode = SheetMode.Multiple, PerSheet = 4 }); Assert.Equal(2, l.Count); Assert.Single(l[1].Items); Assert.True(l[1].Items[0].Bounds.Right < 298 && l[1].Items[0].Bounds.Bottom < 422); Assert.False(l[0].Landscape);
            Assert.True(PrintPlanner.Plan(p => A4, A4, Inner(A4), new PlanOptions { Pages = Pages(2), Mode = SheetMode.Multiple, PerSheet = 2 })[0].Landscape);
        }
        [Fact]
        public void Booklet_order_and_blanks()
        {
            var o = new PlanOptions { Pages = Pages(8), Mode = SheetMode.Booklet }; string Text(PlanOptions x) => string.Join(" ", PrintPlanner.Plan(p => A5, A4, Inner(A4), x).Select(s => string.Join("-", s.Items.OrderBy(i => i.Bounds.X).Select(i => i.Page + 1))));
            Assert.Equal("8-1 2-7 6-3 4-5", Text(o)); o.BindRight = true; Assert.Equal("1-8 7-2 3-6 5-4", Text(o)); o = new PlanOptions { Pages = Pages(6), Mode = SheetMode.Booklet }; var six = PrintPlanner.Plan(p => A5, A4, Inner(A4), o); Assert.Equal(4, six.Count); Assert.Equal(6, six.Sum(s => s.Items.Count)); o.Sides = BookletSides.Front; Assert.Equal(2, PrintPlanner.Plan(p => A5, A4, Inner(A4), o).Count);
        }
    }
}
