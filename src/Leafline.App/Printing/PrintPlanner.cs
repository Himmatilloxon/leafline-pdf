using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace Leafline.App.Printing
{
    public enum PageScaling { Fit, Shrink, Actual, Custom }
    public enum SheetMode { Normal, Multiple, Booklet }
    public enum SheetOrientation { Auto, Portrait, Landscape }
    public enum BookletSides { Both, Front, Back }

    public sealed class PlanOptions
    {
        public int[] Pages = new int[0];     // in printing order
        public SheetMode Mode; public PageScaling Scaling = PageScaling.Shrink; public float CustomScale = 1; public SheetOrientation Orientation;
        public int PerSheet = 2; public bool ColumnsFirst; public bool ReverseOrder; public bool RotatePages = true;
        public BookletSides Sides; public bool BindRight;
        public bool PaperFromPage;           // the sheet takes the size of the page (normal mode only)
    }
    /// <summary>Bounds are points on the physical sheet, top-left origin. Rotation is clockwise.</summary>
    public struct Placement { public int Page; public RectangleF Bounds; public int Rotation; }
    public sealed class Sheet { public SizeF Size; public bool Landscape; public readonly List<Placement> Items = new List<Placement>(); public readonly List<RectangleF> Cells = new List<RectangleF>(); }

    /// <summary>Pure layout: pages and paper in, placements out. No printer needed.</summary>
    public static class PrintPlanner
    {
        /// <param name="paper">portrait paper size in points</param>
        /// <param name="printable">printable area of the portrait paper, in points</param>
        public static List<Sheet> Plan(Func<int, SizeF> sizeOf, SizeF paper, RectangleF printable, PlanOptions o)
        {
            switch (o.Mode)
            {
                case SheetMode.Multiple: return Multiple(sizeOf, paper, printable, o);
                case SheetMode.Booklet: return Booklet(sizeOf, paper, printable, o);
                default: return o.Pages.Select(p => Single(sizeOf, paper, printable, o, p)).ToList();
            }
        }
        /// <summary>Range filter: subset 0 all, 1 odd, 2 even page numbers.</summary>
        public static int[] Select(IEnumerable<int> pages, int subset, bool reverse)
        {
            var l = pages.Where(p => subset == 0 || (subset == 1) == (p % 2 == 0)).ToList(); if (reverse) l.Reverse(); return l.ToArray();
        }

        static Sheet New(SizeF paper, bool landscape) => new Sheet { Landscape = landscape, Size = landscape ? new SizeF(paper.Height, paper.Width) : paper };
        /// <summary>Windows turns the sheet by 90 degrees for landscape; the left margin becomes the top or bottom one, so use the larger on both sides.</summary>
        static RectangleF Area(SizeF paper, RectangleF p, bool landscape)
        {
            float l = p.X, t = p.Y, r = paper.Width - p.Right, b = paper.Height - p.Bottom; if (!landscape) return p;
            float v = Math.Max(l, r); return RectangleF.FromLTRB(Math.Max(t, b), v, paper.Height - Math.Max(t, b), paper.Width - v);
        }
        static Placement Fit(int page, SizeF s, RectangleF cell, float scale, bool rotate) { float w = (rotate ? s.Height : s.Width) * scale, h = (rotate ? s.Width : s.Height) * scale; return new Placement { Page = page, Rotation = rotate ? 90 : 0, Bounds = new RectangleF(cell.X + (cell.Width - w) / 2, cell.Y + (cell.Height - h) / 2, w, h) }; }
        static float Ratio(SizeF s, SizeF into, bool rotate = false) => rotate ? Math.Min(into.Width / s.Height, into.Height / s.Width) : Math.Min(into.Width / s.Width, into.Height / s.Height);

        static Sheet Single(Func<int, SizeF> sizeOf, SizeF paper, RectangleF printable, PlanOptions o, int page)
        {
            var s = sizeOf(page);
            if (o.PaperFromPage) { bool wide = s.Width > s.Height; var own = new Sheet { Landscape = wide, Size = s }; own.Items.Add(new Placement { Page = page, Bounds = new RectangleF(PointF.Empty, s) }); return own; }
            bool landscape = o.Orientation == SheetOrientation.Landscape || (o.Orientation == SheetOrientation.Auto && s.Width > s.Height); var sheet = New(paper, landscape); var area = Area(paper, printable, landscape);
            float fit = Ratio(s, area.Size), k = o.Scaling == PageScaling.Fit ? fit : o.Scaling == PageScaling.Shrink ? Math.Min(1, fit) : o.Scaling == PageScaling.Custom ? o.CustomScale : 1;
            bool inside = s.Width * k <= area.Width + 0.01f && s.Height * k <= area.Height + 0.01f; sheet.Items.Add(Fit(page, s, inside ? area : new RectangleF(PointF.Empty, sheet.Size), k, false)); return sheet;
        }
        /// <summary>Columns and rows with the largest pages for a given number per sheet.</summary>
        static void Grid(int n, SizeF first, SizeF paper, RectangleF printable, SheetOrientation orientation, out int cols, out int rows, out bool landscape)
        {
            cols = n; rows = 1; landscape = false; float best = -1;
            foreach (var l in new[] { false, true })
            {
                if (orientation != SheetOrientation.Auto && l != (orientation == SheetOrientation.Landscape)) continue; var a = Area(paper, printable, l);
                for (int c = 1; c <= n; c++) { if (n % c != 0) continue; float k = Ratio(first, new SizeF(a.Width / c, a.Height / (n / c))); if (k > best * 1.0001f) { best = k; cols = c; rows = n / c; landscape = l; } }
            }
        }
        const float Gap = 6;
        static List<Sheet> Multiple(Func<int, SizeF> sizeOf, SizeF paper, RectangleF printable, PlanOptions o)
        {
            var result = new List<Sheet>(); int n = Math.Max(1, Math.Min(99, o.PerSheet)); if (o.Pages.Length == 0) return result;
            Grid(n, sizeOf(o.Pages[0]), paper, printable, o.Orientation, out int cols, out int rows, out bool landscape); var a = Area(paper, printable, landscape); float cw = a.Width / cols, ch = a.Height / rows;
            for (int i = 0; i < o.Pages.Length; i += n)
            {
                var sheet = New(paper, landscape);
                for (int k = 0; k < n && i + k < o.Pages.Length; k++)
                {
                    int c = o.ColumnsFirst ? k / rows : k % cols, r = o.ColumnsFirst ? k % rows : k / cols; if (o.ReverseOrder) c = cols - 1 - c;
                    var cell = new RectangleF(a.X + c * cw + Gap / 2, a.Y + r * ch + Gap / 2, cw - Gap, ch - Gap); int p = o.Pages[i + k]; var s = sizeOf(p); bool turn = o.RotatePages && Ratio(s, cell.Size, true) > Ratio(s, cell.Size) * 1.05f;
                    var item = Fit(p, s, cell, Ratio(s, cell.Size, turn), turn); sheet.Items.Add(item); sheet.Cells.Add(item.Bounds);
                }
                result.Add(sheet);
            }
            return result;
        }
        static List<Sheet> Booklet(Func<int, SizeF> sizeOf, SizeF paper, RectangleF printable, PlanOptions o)
        {
            var result = new List<Sheet>(); int count = o.Pages.Length, n = (count + 3) / 4 * 4; var a = Area(paper, printable, true); float half = paper.Height / 2;
            // equal cells left and right of the fold
            float cw = Math.Min(half - a.X, a.Right - half);
            for (int s = 0; s < n / 4; s++) for (int side = 0; side < 2; side++)
            {
                if ((side == 0 && o.Sides == BookletSides.Back) || (side == 1 && o.Sides == BookletSides.Front)) continue;
                int left = side == 0 ? n - 1 - 2 * s : 2 * s + 1, right = side == 0 ? 2 * s : n - 2 - 2 * s; if (o.BindRight) { int x = left; left = right; right = x; }
                var sheet = New(paper, true);
                for (int k = 0; k < 2; k++) { int i = k == 0 ? left : right; if (i >= count) continue; var cell = new RectangleF(k == 0 ? half - cw : half, a.Y, cw, a.Height); var size = sizeOf(o.Pages[i]); sheet.Items.Add(Fit(o.Pages[i], size, cell, Ratio(size, cell.Size), false)); }
                result.Add(sheet);
            }
            return result;
        }
    }
}
