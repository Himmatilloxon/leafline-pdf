using System;
using System.IO;
using System.Linq;
using System.Threading;
using Leafline.Core.Cos;
using Leafline.Core.Native;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument
    {
        public void Save(string path, PdfSaveOptions options = null)
        {
            lock (_sync)
            {
                CheckOpen();
                path = Path.GetFullPath(path);
                CheckOptions(options);
                CosRevision rev = null, tree = SoundTree(options);
                if (tree != null) Record("Repair pages", tree, new[] { Change(ChangeKind.Structure) });
                try
                {
                    rev = Transform(options, null, CancellationToken.None);
                    var crypt = OutputCrypt(options);
                    WriteAtomic(path, options, crypt, null, CancellationToken.None);
                    if (options != null && options.RemoveSecurity || options?.Security != null)
                    {
                        _protection = crypt;
                        _forceFull = true;       // the working copy still has the old protection
                        _savePassword = options.Security == null ? null : options.Security.OwnerPassword ?? options.Security.UserPassword;
                        _securityChanged = true;
                    }
                }
                catch { if (rev != null) { Cos.Apply(rev, true); Invalidate(); } throw; }
                if (rev != null) Record("Optimise document", rev, new[] { Change(ChangeKind.Reloaded) });
                FilePath = path;
                _savedState = _state;
                if (_redacted) Rebase(path);
            }
            if (options != null && (options.FlattenAnnotations || options.FlattenForms || options.Sanitize || options.ReduceSize)) Raise(Change(ChangeKind.Reloaded));
            Raise(Change(ChangeKind.Saved));
        }

        public void SaveCopy(string path, PdfSaveOptions options = null, IProgress<double> progress = null, CancellationToken ct = default)
        {
            lock (_sync)
            {
                CheckOpen();
                CheckOptions(options);
                CosRevision rev = null, tree = SoundTree(options);
                try
                {
                    rev = Transform(options, progress, ct);
                    WriteAtomic(Path.GetFullPath(path), options, OutputCrypt(options), progress, ct);
                }
                finally { if (rev != null) Cos.Apply(rev, true); if (tree != null) Cos.Apply(tree, true); if (rev != null || tree != null) Invalidate(); }
            }
        }

        /// <summary>
        /// The page tree may claim another number of pages than it has, for example after damage. A rewrite would then not pass its
        /// check, so the tree is put right first. Null when it is fine or when the file is only copied or extended.
        /// </summary>
        private CosRevision SoundTree(PdfSaveOptions o)
        {
            if (!Cos.HasLogChanges && !_forceFull && o == null || AllPages().Count == PageCount) return null;
            if (_signedBase && !_forceFull && o == null && DetectSignatures()) return null;
            if (_groupDepth > 0) throw new PdfException("Finish the current change before saving.");
            FlattenTree(AllPages().ToList()); var r = Cos.Commit(); Invalidate(); return r;
        }

        private bool _securityChanged, _redacted;
        private string _savePassword;

        private void CheckOptions(PdfSaveOptions o)
        {
            if (o == null) return;
            if (o.Security != null || o.RemoveSecurity) RequireOwner("changing the protection");
            if (o.Sanitize || o.ReduceSize) Require(PdfPermissions.Modify, "changing the document");
            if (o.FlattenAnnotations || o.FlattenForms) Require(PdfPermissions.Modify, "flattening");
        }

        private CosCrypt OutputCrypt(PdfSaveOptions o)
        {
            if (o?.Security != null) return CosCrypt.Create(o.Security, _fileId);
            return o != null && o.RemoveSecurity ? null : _protection;
        }

        private void WriteAtomic(string path, PdfSaveOptions o, CosCrypt crypt, IProgress<double> progress, CancellationToken ct)
        {
            var dir = Path.GetDirectoryName(path);
            if (!Directory.Exists(dir)) throw new PdfException("The folder \"" + dir + "\" does not exist.");
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0) throw new PdfException("The file is read-only. Save it under another name.");
            var temp = Path.Combine(dir, "~lf" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".tmp");
            bool full = _forceFull || crypt != Cos.Crypt || o != null && (o.Sanitize || o.ReduceSize || o.FlattenForms || o.FlattenAnnotations);
            try
            {
                int pages = PageCount;
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536))
                {
                    if (!full && !Cos.HasLogChanges) Store.CopyTo(0, Store.BaseLength, f);
                    else if (!full && _signedBase && DetectSignatures()) Cos.WriteIncremental(f);
                    else CosWriter.WriteFull(Cos, f, crypt, _fileId, o != null && o.ReduceSize, progress, ct);
                    f.Flush(true);
                }
                Verify(temp, o, pages);
                ct.ThrowIfCancellationRequested();
                Replace(temp, path);
            }
            catch (Exception e)
            {
                try { File.Delete(temp); } catch (Exception) { }
                if (e is UnauthorizedAccessException) throw new PdfException("Windows does not allow saving here. Choose another folder.", e);
                if (e is IOException) throw new PdfException("The file could not be saved: " + e.Message, e);
                throw;
            }
        }

        internal static void Replace(string temp, string path)
        {
            for (int i = 0; ; i++)
            {
                try
                {
                    if (File.Exists(path)) File.Replace(temp, path, null, true); else File.Move(temp, path);
                    return;
                }
                catch (IOException) when (i < 4) { Thread.Sleep(60 << i); }     // virus scanners and indexers hold files briefly
            }
        }

        /// <summary>Reads the written file back before it replaces anything.</summary>
        private void Verify(string file, PdfSaveOptions o, int pages)
        {
            string pw = o?.Security != null ? (string.IsNullOrEmpty(o.Security.UserPassword) ? o.Security.OwnerPassword : o.Security.UserPassword)
                : o != null && o.RemoveSecurity ? null : _securityChanged ? _savePassword : _password;
            using (var s = ByteStore.OpenFile(file))
            using (EngineLock.Enter())
            {
                var n = NativeDoc.Load(s, pw, out uint err);
                if (n == null) throw new PdfException("The saved file failed its check (" + err + "). The original was not changed.");
                try { if (Pdfium.FPDF_GetPageCount(n.Handle) != pages) throw new PdfException("The saved file failed its check (page count). The original was not changed."); }
                finally { n.Dispose(); }
            }
        }

        /// <summary>Continues on the saved file, so that content removed by redaction is gone from the working copy too.</summary>
        private void Rebase(string path)
        {
            var layers = _layerState.Count > 0 ? ReadLayers() : null;
            var store = ByteStore.OpenFile(path);
            var pw = _securityChanged ? _savePassword : _password;
            CosDocument cos;
            try { cos = CosDocument.Open(store, pw); } catch { store.Dispose(); throw; }
            using (EngineLock.Enter()) { _host?.Dispose(); _host = null; _stale = true; }
            Store.Dispose();
            Store = store; Cos = cos; _password = pw; _protection = cos.Crypt; _fileId = CosWriter.FileId(cos);
            _securityChanged = false; _forceFull = false; _redacted = false; _signedBase = false;
            _undo.Clear(); _redo.Clear(); _outlineKey = NewOutlineKey();
            _layerState.Clear();
            if (layers != null)
            {
                // Object numbers may differ in the new file; the order of the layers does not.
                var now = ReadLayers(); for (int i = 0; i < now.Count && i < layers.Count; i++) if (now[i].Name == layers[i].Name && now[i].Visible != layers[i].Visible) _layerState[int.Parse(now[i].Id)] = layers[i].Visible;
            }
            Invalidate();
            Refresh();
        }
    }
}
