using System.IO;
using Leafline.Core;
using Xunit;

namespace Leafline.App.Tests
{
    public class AttachmentTests
    {
        [Fact]
        public void Saving_all_attachments_writes_every_one_and_reports_none_missing()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LeaflineAtt-" + Path.GetRandomFileName()); Directory.CreateDirectory(dir);
            try
            {
                using (var d = PdfEngine.Open(Window.Corpus("attachments.pdf")))
                {
                    Assert.Empty(AttachmentsPane.ExtractAll(d, dir)); Assert.Equal(d.Attachments.Get().Count, Directory.GetFiles(dir).Length);
                    Assert.Equal(d.Attachments.Get().Count, AttachmentsPane.ExtractAll(d, Path.Combine(dir, "missing")).Count); // every failure is listed, none stops the rest
                }
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
