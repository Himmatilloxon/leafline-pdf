using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;

namespace Leafline.Core
{
    // Facets that are still to come. Each block is replaced by a real implementation file.
    internal sealed partial class PdfDocument : IPdfAnnotations, IPdfForms, IPdfPages, IPdfContent, IPdfAttachments
    {
        public bool HasSignatures => _signedBase;
        private bool DetectSignatures() => false;
        private Leafline.Core.Cos.CosRevision Transform(PdfSaveOptions o, IProgress<double> p, CancellationToken ct)
        {
            if (o != null && (o.FlattenAnnotations || o.FlattenForms || o.Sanitize || o.ReduceSize)) throw new NotImplementedException();
            return null;
        }
        public PdfMetadata GetMetadata() => throw new NotImplementedException();
        public void SetMetadata(PdfMetadata metadata) => throw new NotImplementedException();
        public IReadOnlyList<PdfSignatureInfo> GetSignatures() => throw new NotImplementedException();
        PdfAnnotation IPdfAnnotations.Add(PdfAnnotation annotation) => throw new NotImplementedException();
        void IPdfAnnotations.Update(PdfAnnotation annotation) => throw new NotImplementedException();
        void IPdfAnnotations.Delete(string id) => throw new NotImplementedException();
        byte[] IPdfAnnotations.GetAttachment(string id) => throw new NotImplementedException();
        void IPdfAnnotations.ApplyRedactions() => throw new NotImplementedException();
        void IPdfAnnotations.FlattenAll() => throw new NotImplementedException();
        bool IPdfForms.HasForm => false;
        bool IPdfForms.HasXfa => false;
        IReadOnlyList<PdfFormField> IPdfForms.GetPage(int page) => new PdfFormField[0];
        PdfFormField IPdfForms.HitTest(int page, PointF point) => null;
        void IPdfForms.SetText(PdfFormField field, string value) => throw new NotImplementedException();
        void IPdfForms.SetChecked(PdfFormField field, bool value) => throw new NotImplementedException();
        void IPdfForms.SetSelected(PdfFormField field, int[] indices) => throw new NotImplementedException();
        void IPdfForms.Reset() => throw new NotImplementedException();
        void IPdfForms.Flatten() => throw new NotImplementedException();
        void IPdfForms.ExportData(string path) => throw new NotImplementedException();
        void IPdfForms.ImportData(string path) => throw new NotImplementedException();
        void IPdfPages.Rotate(int[] pages, int deltaDegrees) => throw new NotImplementedException();
        void IPdfPages.Delete(int[] pages) => throw new NotImplementedException();
        void IPdfPages.Move(int[] pages, int insertBefore) => throw new NotImplementedException();
        void IPdfPages.Duplicate(int[] pages) => throw new NotImplementedException();
        void IPdfPages.InsertBlank(int insertBefore, SizeF size, int count) => throw new NotImplementedException();
        int IPdfPages.InsertFromFile(string path, string password, int[] sourcePages, int insertBefore) => throw new NotImplementedException();
        void IPdfPages.ReplaceFromFile(int[] pages, string path, string password, int[] sourcePages) => throw new NotImplementedException();
        void IPdfPages.Crop(int[] pages, RectangleF box) => throw new NotImplementedException();
        void IPdfPages.Extract(int[] pages, string outputPath) => throw new NotImplementedException();
        string[] IPdfPages.Split(SplitOptions options, string outputDirectory, string baseName, IProgress<double> progress, CancellationToken ct) => throw new NotImplementedException();
        void IPdfPages.SetLabels(int fromPage, PageLabelStyle style, string prefix, int startNumber) => throw new NotImplementedException();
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
        IReadOnlyList<PdfAttachmentInfo> IPdfAttachments.Get() => throw new NotImplementedException();
        byte[] IPdfAttachments.GetData(int index) => throw new NotImplementedException();
        void IPdfAttachments.Add(string filePath) => throw new NotImplementedException();
        void IPdfAttachments.Delete(int index) => throw new NotImplementedException();
    }
}
