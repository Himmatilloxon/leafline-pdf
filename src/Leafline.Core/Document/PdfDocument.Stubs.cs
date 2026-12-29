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
    }
}
