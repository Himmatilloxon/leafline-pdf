using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Threading;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    /// <summary>Entry points of the engine.</summary>
    public static partial class PdfEngine
    {
        /// <exception cref="PdfOpenException">The file cannot be opened; Error tells why.</exception>
        public static IPdfDocument Open(string path, string password = null) => PdfDocument.Open(path, password);

        public static IPdfDocument CreateBlank(SizeF size, int pages = 1) => NewDocument(size, pages);

        internal static PdfDocument NewDocument(SizeF size, int pages)
        {
            if (pages < 1 || pages > 100000) throw new ArgumentOutOfRangeException(nameof(pages));
            if (!(size.Width >= 1 && size.Height >= 1 && size.Width <= 14400 && size.Height <= 14400)) throw new ArgumentOutOfRangeException(nameof(size), "Pages must be between 1 and 14400 points.");
            var sb = new StringBuilder("%PDF-1.7\n%\u00E2\u00E3\u00CF\u00D3\n"); var at = new List<int>();
            void Obj(string s) { at.Add(sb.Length); sb.Append(at.Count).Append(" 0 obj\n").Append(s).Append("\nendobj\n"); }
            Obj("<</Type/Catalog/Pages 2 0 R>>");
            var kids = new StringBuilder();
            for (int i = 0; i < pages; i++) kids.Append(i + 3).Append(" 0 R ");
            Obj("<</Type/Pages/Count " + pages + "/Kids[" + kids + "]>>");
            for (int i = 0; i < pages; i++) Obj("<</Type/Page/Parent 2 0 R/MediaBox[0 0 " + CosOutput.Number(size.Width) + " " + CosOutput.Number(size.Height) + "]/Resources<<>>>>");
            int x = sb.Length;
            sb.Append("xref\n0 ").Append(at.Count + 1).Append("\n0000000000 65535 f \n");
            foreach (var o in at) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
            sb.Append("trailer\n<</Size ").Append(at.Count + 1).Append("/Root 1 0 R>>\nstartxref\n").Append(x).Append("\n%%EOF\n");
            return PdfDocument.FromStore(new ByteStore(CosText.Latin1.GetBytes(sb.ToString())), null, null);
        }

        public static IPdfDocument CreateFromImages(IEnumerable<string> imagePaths) => throw new NotImplementedException();
        public static void Combine(IReadOnlyList<CombineItem> items, string outputPath, bool addBookmarks, IProgress<double> progress, CancellationToken ct) => throw new NotImplementedException();
        public static IReadOnlyList<PageDifference> Compare(IPdfDocument a, IPdfDocument b, IProgress<double> progress, CancellationToken ct) => throw new NotImplementedException();
        public static void ExportImages(IPdfDocument doc, int[] pages, string directory, string baseName, ImageExportFormat format, int dpi, IProgress<double> progress, CancellationToken ct) => throw new NotImplementedException();
        public static void ExportText(IPdfDocument doc, int[] pages, string path) => throw new NotImplementedException();
        public static void ExportDocx(IPdfDocument doc, int[] pages, string path, IProgress<double> progress, CancellationToken ct) => throw new NotImplementedException();
    }
}
