using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace Leafline.Core
{
    // Facets that are still to come. Each block is replaced by a real implementation file.
    internal sealed partial class PdfDocument : IPdfAnnotations, IPdfForms, IPdfPages, IPdfContent, IPdfAttachments
    {
        private Leafline.Core.Cos.CosRevision Transform(PdfSaveOptions o, IProgress<double> p, CancellationToken ct)
        {
            if (o != null && (o.FlattenAnnotations || o.FlattenForms || o.Sanitize || o.ReduceSize)) throw new NotImplementedException();
            return null;
        }
        void IPdfAnnotations.ApplyRedactions() => throw new NotImplementedException();
        void IPdfContent.AddText(int page, RectangleF box, string text, string fontName, float fontSize, Color color) => throw new NotImplementedException();
        void IPdfContent.AddImage(int page, RectangleF box, Bitmap image) => throw new NotImplementedException();
        PageObjectInfo IPdfContent.HitTestObject(int page, PointF point, float tolerance) => throw new NotImplementedException();
        void IPdfContent.SetObjectText(PageObjectInfo obj, string text) => throw new NotImplementedException();
        void IPdfContent.MoveObject(PageObjectInfo obj, RectangleF newBounds) => throw new NotImplementedException();
        void IPdfContent.DeleteObject(PageObjectInfo obj) => throw new NotImplementedException();
        void IPdfContent.AddWatermark(int[] pages, WatermarkOptions options) => throw new NotImplementedException();
        void IPdfContent.AddHeaderFooter(int[] pages, HeaderFooterOptions options) => throw new NotImplementedException();
        void IPdfContent.SetBackground(int[] pages, Color color) => throw new NotImplementedException();
        IReadOnlyList<Bitmap> IPdfContent.ExtractImages(int page) => throw new NotImplementedException();
    }
}
