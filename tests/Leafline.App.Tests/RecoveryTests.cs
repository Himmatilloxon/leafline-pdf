using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Leafline.Core;
using Xunit;

namespace Leafline.App.Tests
{
    public class RecoveryTests
    {
        static string[] Copies() => Directory.Exists(MainForm.RecoveryFolder) ? Directory.GetFiles(MainForm.RecoveryFolder, "*.pdf") : new string[0];
        static string Origin => Path.Combine(Path.GetTempPath(), "leafline-original.pdf");
        /// <summary>Leaves a copy behind as a process that no longer exists would.</summary>
        static void Crashed(string source = "simple_text.pdf", byte[] content = null)
        {
            if (Directory.Exists(MainForm.RecoveryFolder)) Directory.Delete(MainForm.RecoveryFolder, true); Directory.CreateDirectory(MainForm.RecoveryFolder); var f = Path.Combine(MainForm.RecoveryFolder, "99999999-abc.pdf");
            if (content != null) File.WriteAllBytes(f, content); else File.Copy(Window.Corpus(source), f); File.WriteAllText(f + ".txt", Origin);
        }
        static void Recover(Window w, DialogResult answer = DialogResult.Yes) { w.Form.AskUser = (t, c, b) => answer; w.Form.OfferRecovery(); }
        static void Gone(Window w) => w.Until(() => Copies().Length == 0, "deleting the copy");

        [Fact]
        public void Recovered_document_is_unsaved_and_save_suggests_the_original() => Window.Run(null, w =>
        {
            Crashed(); Recover(w); Assert.Equal("leafline-original.pdf", w.Form.Tab.FileName); Assert.StartsWith("*", w.Form.Tab.Caption); Assert.Contains("leafline-original.pdf", w.Form.Text);
            string offered = null; w.Form.AskPath = s => { offered = s; return null; }; Assert.True(w.Form.Run("file.save")); Assert.Equal(Origin, offered); Assert.Single(Copies()); Assert.True(w.Form.Tab.Unsaved);
            var target = Path.Combine(Path.GetTempPath(), "leafline-" + Guid.NewGuid().ToString("N") + ".pdf");
            try { w.Form.AskPath = s => target; Assert.True(w.Form.Run("file.save")); Assert.True(new FileInfo(target).Length > 1000); Assert.False(w.Form.Tab.Unsaved); Assert.Equal(target, w.View.Document.FilePath); Gone(w); w.Form.AskUser = (t, c, b) => throw new InvalidOperationException("asked"); Assert.True(w.Form.CloseTab(w.Form.Tab)); }
            finally { File.Delete(target); }
        });
        [Fact]
        public void Closing_asks_and_only_dont_save_deletes_the_copy() => Window.Run(null, w =>
        {
            Crashed(); Recover(w); int asked = 0; w.Form.AskUser = (t, c, b) => { asked++; return DialogResult.Cancel; }; Assert.False(w.Form.CloseTab(w.Form.Tab)); w.Form.Close(); Assert.False(w.Form.IsDisposed); Assert.Equal(2, asked); Assert.Single(Copies());
            w.Form.AskUser = (t, c, b) => DialogResult.Yes; w.Form.AskPath = s => null; Assert.False(w.Form.CloseTab(w.Form.Tab)); Assert.Single(Copies());
            w.Form.AskPath = s => Path.Combine(Path.GetTempPath(), "no-such-folder-leafline", "x.pdf"); Assert.False(w.Form.CloseTab(w.Form.Tab)); Assert.Single(Copies()); // failed save
            w.Form.AskUser = (t, c, b) => DialogResult.No; Assert.True(w.Form.CloseTab(w.Form.Tab)); Gone(w);
        });
        [Fact]
        public void A_second_crash_keeps_the_copy_and_later_changes() => Window.Run(null, w =>
        {
            Crashed(); Recover(w); var first = Copies().Single(); Assert.Equal(Origin, File.ReadAllText(first + ".txt")); // offered again if this process dies now
            w.View.Document.SetMetadata(new PdfMetadata { Title = "Changed twice" }); w.Form.SaveRecovery(); w.Until(() => w.Form.Tab.RecoveryFile != first && Copies().Length == 1, "autosave"); var second = Copies().Single(); Assert.Equal(Origin, File.ReadAllText(second + ".txt"));
            using (var d = PdfEngine.Open(second)) Assert.Equal("Changed twice", d.GetMetadata().Title);
            w.View.Document.Undo(); w.Form.SaveRecovery(); Application.DoEvents(); Assert.True(w.Form.Tab.Unsaved); Assert.Single(Copies()); w.Form.AskUser = (t, c, b) => DialogResult.No;
        });
        [Fact]
        public void Cancelled_password_and_unreadable_copies_are_kept() => Window.Run(null, w =>
        {
            Crashed("encrypted_user_aes256.pdf"); w.Form.AskPassword = () => null; Recover(w); Assert.Empty(w.Form.Tabs); Assert.Single(Copies()); Assert.Equal(Origin, File.ReadAllText(Copies()[0] + ".txt")); w.Form.AskPassword = null;
            Crashed(content: new byte[] { 1, 2, 3 }); Recover(w); Assert.Empty(w.Form.Tabs); Assert.Single(Copies());
        });
        [Fact]
        public void Cancel_keeps_the_copies_and_no_deletes_them() => Window.Run(null, w => { Crashed(); Recover(w, DialogResult.Cancel); Assert.Single(Copies()); Assert.Empty(w.Form.Tabs); Recover(w, DialogResult.No); Gone(w); });
    }
}
