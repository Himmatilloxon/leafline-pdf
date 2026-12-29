using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using Leafline.Core.Cos;
using Leafline.Core.Native;

namespace Leafline.Core
{
    /// <summary>
    /// A document is the original bytes plus an append-only edit log (ByteStore). CosDocument reads and edits objects; PDFium
    /// renders the same bytes and is reopened lazily after an edit. Lock order: _sync, then the engine lock.
    /// </summary>
    internal sealed partial class PdfDocument : IPdfDocument, IPdfAnnotations, IPdfForms, IPdfPages, IPdfContent, IPdfAttachments
    {
        private readonly object _sync = new object();
        internal ByteStore Store; internal CosDocument Cos;
        private PageHost _host;
        private volatile bool _stale, _disposed;
        private string _password;
        private CosCrypt _protection;          // applied by the next full save
        private byte[] _fileId;
        private int _pageCount;
        private bool _signedBase, _forceFull;

        public string FilePath { get; private set; }
        public event EventHandler<DocumentChangedEventArgs> Changed;

        // ------------------------------------------------------------ opening

        public static PdfDocument Open(string path, string password)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            ByteStore store;
            try { path = Path.GetFullPath(path); store = ByteStore.OpenFile(path); }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException || e is ArgumentException || e is NotSupportedException)
            { throw new PdfOpenException(PdfOpenError.FileNotFound, "The file \"" + Path.GetFileName(path) + "\" was not found.", e); }
            catch (UnauthorizedAccessException e) { throw new PdfOpenException(PdfOpenError.AccessDenied, "Windows does not allow this file to be read.", e); }
            catch (IOException e) { throw new PdfOpenException(PdfOpenError.AccessDenied, "The file cannot be read: " + e.Message, e); }
            return FromStore(store, path, password);
        }

        internal static PdfDocument FromStore(ByteStore store, string path, string password)
        {
            var d = new PdfDocument { Store = store, FilePath = path, _password = string.IsNullOrEmpty(password) ? null : password };
            try { d.Init(); return d; }
            catch (Exception e)
            {
                d.Dispose();
                if (e is PdfOpenException) throw;
                if (e is OutOfMemoryException) throw new PdfOpenException(PdfOpenError.Unsupported, "There is not enough memory to open this file.", e);
                throw new PdfOpenException(PdfOpenError.Corrupt, "This file is damaged and could not be repaired.", e);
            }
        }

        private void Init()
        {
            if (Store.BaseLength == 0) throw new PdfOpenException(PdfOpenError.NotAPdf, "The file is empty.");
            var head = Store.ReadBytes(0, 1024);
            bool header = CosDocument.IndexOf(head, "%PDF-", 0) >= 0;
            if (!header) throw new PdfOpenException(PdfOpenError.NotAPdf, "This is not a PDF file.");
            bool repaired = false;
            try { Cos = CosDocument.Open(Store, _password); }
            catch (CosDamagedException) { Repair(); repaired = true; }
            using (EngineLock.Enter())
            {
                var n = NativeDoc.Load(Store, _password, out uint err);
                if (n == null && err == 5) throw new PdfOpenException(PdfOpenError.Unsupported, "This document uses a protection method that is not supported.");
                if (n == null && err == 4 && !repaired) throw new PdfOpenException(_password == null ? PdfOpenError.PasswordRequired : PdfOpenError.WrongPassword,
                    _password == null ? "This document is protected with a password." : "The password is not correct.");
                if (n == null && !repaired) { Repair(); repaired = true; n = NativeDoc.Load(Store, _password, out err); }
                if (n == null) throw new PdfOpenException(PdfOpenError.Corrupt, "This file is damaged and could not be repaired.");
                _host = new PageHost(n);
                _pageCount = Pdfium.FPDF_GetPageCount(n.Handle);
            }
            _protection = Cos.Crypt;
            _fileId = CosWriter.FileId(Cos);
            WasRepaired = repaired;
            // The page count is a claim made by the file. Check it when it cannot be true, or when objects may be missing.
            if (_pageCount <= 0 || _pageCount > Cos.ObjectCount || repaired && Cos.WalkPages(out _).Count != _pageCount)
            {
                WasRepaired = true;
                var pages = Cos.WalkPages(out _);
                if (pages.Count == 0 && !repaired) { Repair(); pages = Cos.WalkPages(out _); }
                if (pages.Count == 0) throw new PdfOpenException(PdfOpenError.Corrupt, "This document has no readable pages.");
                FlattenTree(pages);
                Cos.Commit();
                _stale = true;
                Refresh();
            }
            try { _signedBase = DetectSignatures(); } catch (CosDamagedException) { }
        }

        private void FlattenTree(List<int> pages) => Cos.SetPageTree(Cos.Catalog, pages.Select(p => new CosRef(p)).ToList());

        /// <summary>Rebuilds the base from whatever objects can be found.</summary>
        private void Repair()
        {
            var broken = CosDocument.Rebuild(Store, _password);
            var temp = Store.BaseLength < 8 << 20 ? (Stream)new MemoryStream() : TempFile.Create();
            CosWriter.WriteFull(broken, temp, broken.Crypt, CosWriter.FileId(broken), false);
            if (temp is FileStream) temp.Position = 0;
            var fixedStore = ByteStore.FromTemp(temp);
            var old = Store;
            Store = fixedStore;
            Cos = CosDocument.Open(fixedStore, _password);
            old.Dispose();
           
        }

        // ------------------------------------------------------------ access to the two views

        internal void CheckOpen() { if (_disposed) throw new ObjectDisposedException("PdfDocument"); }

        /// <summary>Runs a read under the document lock. A damaged object is reported as a normal error.</summary>
        internal T Read<T>(Func<T> f)
        {
            lock (_sync)
            {
                CheckOpen();
                if (_groupDepth == 0) Cos.TrimCache();
                try { return f(); }
                catch (CosDamagedException e) { throw new PdfException("This part of the document is damaged.", e); }
            }
        }

        /// <summary>Brings PDFium up to date with the edits.</summary>
        private void Refresh()
        {
            if (!_stale) return;
            lock (_sync)
            {
                if (!_stale) return;
                CheckOpen();
                var tail = Cos.BuildTail(LayerOverlay());
                using (EngineLock.Enter())
                {
                    _host?.Dispose(); _host = null;
                    Store.SetTail(tail);
                    var n = NativeDoc.Load(Store, _password, out _);
                    if (n == null) throw new PdfException("The changed document could not be displayed.");
                    _host = new PageHost(n);
                    _pageCount = Pdfium.FPDF_GetPageCount(n.Handle);
                    _stale = false;
                }
            }
        }

        internal T Native<T>(Func<PageHost, T> f)
        {
            while (true)
            {
                Refresh();
                using (EngineLock.Enter())
                {
                    CheckOpen();
                    if (_stale || _host == null) continue;
                    return f(_host);
                }
            }
        }

        internal void CheckPage(int page)
        {
            if (page < 0 || page >= PageCount) throw new ArgumentOutOfRangeException(nameof(page), "Page " + (page + 1) + " does not exist.");
        }
        internal int[] CheckPages(int[] pages, bool distinct = true)
        {
            pages = pages ?? Enumerable.Range(0, PageCount).ToArray();
            if (pages.Length == 0) throw new PdfException("No pages are selected.");
            foreach (var p in pages) CheckPage(p);
            return distinct ? pages.Distinct().ToArray() : pages;
        }

        // ------------------------------------------------------------ pages and geometry

        private readonly List<int> _pageNums = new List<int>();
        private IEnumerator<int> _pageWalk;
        private readonly Dictionary<int, PageGeometry> _geometry = new Dictionary<int, PageGeometry>();

        private IEnumerable<int> LazyPages()
        {
            var seen = new HashSet<int>(); var stack = new Stack<KeyValuePair<CosArray, int>>();
            var root = Cos.Catalog["Pages"] as CosRef;
            if (root == null) yield break;
            stack.Push(new KeyValuePair<CosArray, int>(new CosArray(new object[] { root }), 0));
            while (stack.Count > 0)
            {
                var top = stack.Pop();
                if (top.Value >= top.Key.Count) continue;
                stack.Push(new KeyValuePair<CosArray, int>(top.Key, top.Value + 1));
                if (!(top.Key[top.Value] is CosRef r) || !seen.Add(r.Num) || !(Cos.Resolve(r) is CosDict d)) continue;
                var kids = Cos.Array(d, "Kids");
                if (kids == null) yield return r.Num;
                else if (stack.Count < 60) stack.Push(new KeyValuePair<CosArray, int>(kids, 0));
            }
        }

        /// <summary>Object number of a page, or 0. Only walks as far as needed.</summary>
        internal int PageNum(int index)
        {
            if (_pageWalk == null && _pageNums.Count == 0) _pageWalk = LazyPages().GetEnumerator();
            while (_pageNums.Count <= index && _pageWalk != null)
                if (_pageWalk.MoveNext()) _pageNums.Add(_pageWalk.Current); else break;
            return index < _pageNums.Count ? _pageNums[index] : 0;
        }
        internal CosDict PageDict(int index) => PageNum(index) is int n && n > 0 ? Cos.Resolve(new CosRef(n)) as CosDict : null;
        internal CosDict NeedPage(int index) => PageDict(index) ?? throw new PdfException("Page " + (index + 1) + " is damaged.");
        internal List<int> AllPages() { PageNum(int.MaxValue - 1); return _pageNums; }
        internal int IndexOfPage(int num) => num <= 0 ? -1 : AllPages().IndexOf(num);

        internal PageGeometry Geometry(int index)
        {
            lock (_sync)
            {
                if (_geometry.TryGetValue(index, out var g)) return g;
                CheckOpen();
                try { g = PageGeometry.Read(Cos, PageDict(index)); }
                catch (CosDamagedException) { g = new PageGeometry(Box.Empty, Box.Empty, 0); }
                _geometry[index] = g;
                return g;
            }
        }

        public int PageCount { get { if (_stale) Refresh(); return _pageCount; } }

        private readonly Dictionary<int, SizeF> _sizes = new Dictionary<int, SizeF>();
        public SizeF GetPageSize(int page)
        {
            CheckPage(page);
            lock (_sizes) if (_sizes.TryGetValue(page, out var s)) return s;
            int version = _version;
            var size = Native(h => Pdfium.FPDF_GetPageSizeByIndexF(h.Doc.Handle, page, out var f) != 0 && f.W > 0 && f.H > 0 && f.W < 1e6 && f.H < 1e6
                ? new SizeF(f.W, f.H) : new SizeF(612, 792));
            lock (_sizes) if (version == _version) _sizes[page] = size;
            return size;
        }
        public int GetPageRotation(int page) { CheckPage(page); return Geometry(page).Rotation; }

        private int _version;
        /// <summary>Forgets everything derived from the objects.</summary>
        private void Invalidate()
        {
            _version++;
            _pageNums.Clear(); _pageWalk = null;
            _geometry.Clear(); _replaced.Clear(); _labels = null; _annotCache.Clear(); _names = null;
            lock (_sizes) _sizes.Clear();
            lock (_textCache) _textCache.Clear();
            _stale = true;
        }

        // ------------------------------------------------------------ rendering

        public Bitmap Render(int page, float scale, Rectangle pixelClip, int viewRotation, RenderFlags flags, CancellationToken ct)
        {
            CheckPage(page);
            ct.ThrowIfCancellationRequested();
            if (!(scale > 0) || float.IsInfinity(scale)) throw new ArgumentOutOfRangeException(nameof(scale));
            if (pixelClip.Width <= 0 || pixelClip.Height <= 0) throw new ArgumentException("The area to draw is empty.", nameof(pixelClip));
            if ((long)pixelClip.Width * pixelClip.Height > 1 << 28) throw new PdfException("The area to draw is too large.");
            var size = GetPageSize(page);
            int rot = ((viewRotation / 90 % 4) + 4) % 4;
            double w = (rot % 2 == 0 ? size.Width : size.Height) * (double)scale, h = (rot % 2 == 0 ? size.Height : size.Width) * (double)scale;
            if (w > 1 << 24 || h > 1 << 24) throw new PdfException("The zoom level is too high for this page.");
            int fullW = Math.Max(1, (int)Math.Round(w)), fullH = Math.Max(1, (int)Math.Round(h));

            Bitmap bmp;
            try { bmp = new Bitmap(pixelClip.Width, pixelClip.Height, PixelFormat.Format32bppPArgb); }
            catch (Exception e) when (e is ArgumentException || e is OutOfMemoryException) { throw new PdfException("Not enough memory to draw this page.", e); }
            BitmapData data = null;
            try
            {
                data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
                while (!Native(host => host.Render(page, data.Scan0, data.Stride, data.Width, data.Height, pixelClip.X, pixelClip.Y, fullW, fullH, rot, flags, ct)))
                {
                    ct.ThrowIfCancellationRequested();
                    CheckOpen();
                    if (page >= PageCount) throw new OperationCanceledException();
                }
                PageHost.Finish(data, (flags & RenderFlags.Grayscale) != 0);
                bmp.UnlockBits(data); data = null;
                return bmp;
            }
            catch
            {
                if (data != null) bmp.UnlockBits(data);
                bmp.Dispose();
                throw;
            }
        }

        // ------------------------------------------------------------ protection

        public bool WasRepaired { get; private set; }
        public bool IsEncrypted => _protection != null;
        public bool IsOwnerUnlocked => _protection == null || _protection.OwnerAuthenticated;
        public PdfPermissions Permissions => IsOwnerUnlocked ? PdfPermissions.All : CosCrypt.ToPermissions(_protection.P, _protection.R);

        /// <summary>Throws unless one of the permissions is granted.</summary>
        internal void Require(PdfPermissions any, string action)
        {
            if ((Permissions & any) == 0) throw new PdfException("The protection of this document does not allow " + action + ". Open it with the permissions password to do this.");
        }
        internal void RequireOwner(string action)
        {
            if (!IsOwnerUnlocked) throw new PdfException("The permissions password is needed for " + action + ".");
        }

        // ------------------------------------------------------------ edits and undo

        private sealed class UndoStep { public string Label; public CosRevision Rev; public List<DocumentChangedEventArgs> Events = new List<DocumentChangedEventArgs>(); public int Before, After; }
        private readonly List<UndoStep> _undo = new List<UndoStep>(), _redo = new List<UndoStep>();
        private const int MaxUndo = 200;
        private int _state, _savedState, _stateCounter, _groupDepth;
        private UndoStep _group;

        public bool IsModified { get { lock (_sync) return _state != _savedState; } }
        public bool CanUndo { get { lock (_sync) return _undo.Count > 0 && _groupDepth == 0; } }
        public bool CanRedo { get { lock (_sync) return _redo.Count > 0 && _groupDepth == 0; } }
        public string UndoLabel { get { lock (_sync) return _undo.Count > 0 ? _undo[_undo.Count - 1].Label : null; } }
        public string RedoLabel { get { lock (_sync) return _redo.Count > 0 ? _redo[_redo.Count - 1].Label : null; } }

        /// <summary>Runs one edit. Either everything it does is stored, or nothing.</summary>
        internal T Edit<T>(string label, DocumentChangedEventArgs change, Func<T> f, params DocumentChangedEventArgs[] more)
        {
            T result;
            lock (_sync)
            {
                CheckOpen();
                if (_groupDepth == 0) Cos.TrimCache();
                try
                {
                    result = f();
                    if (!Cos.HasPending) return result;
                }
                catch (Exception e)
                {
                    Cos.Rollback(); Invalidate();
                    if (e is CosDamagedException) throw new PdfException("The document is damaged at this place and cannot be changed.", e);
                    throw;
                }
                Record(label, Cos.Commit(), new[] { change }.Concat(more));
            }
            Raise(change);
            foreach (var c in more) Raise(c);
            return result;
        }
        internal void Edit(string label, DocumentChangedEventArgs change, Action f, params DocumentChangedEventArgs[] more) => Edit(label, change, () => { f(); return 0; }, more);
        internal static DocumentChangedEventArgs Change(ChangeKind k, params int[] pages) => new DocumentChangedEventArgs(k, pages.Length == 0 ? null : pages);

        private void Record(string label, CosRevision rev, IEnumerable<DocumentChangedEventArgs> events)
        {
            Invalidate();
            _redo.Clear();
            int before = _state;
            _state = ++_stateCounter;
            if (_group != null)
            {
                if (_group.Rev == null) { _group.Rev = rev; _group.Before = before; } else _group.Rev.Merge(rev);
                _group.After = _state; _group.Events.AddRange(events);
                return;
            }
            Push(new UndoStep { Label = label, Rev = rev, Before = before, After = _state, Events = events.ToList() });
        }
        private void Push(UndoStep s)
        {
            _undo.Add(s);
            if (_undo.Count > MaxUndo) _undo.RemoveAt(0);
        }

        private void Raise(DocumentChangedEventArgs e) => Changed?.Invoke(this, e);

        public void Undo() => Step(_undo, _redo, true);
        public void Redo() => Step(_redo, _undo, false);
        private void Step(List<UndoStep> from, List<UndoStep> to, bool undo)
        {
            UndoStep s;
            lock (_sync)
            {
                CheckOpen();
                if (_groupDepth > 0) throw new InvalidOperationException("An edit is still in progress.");
                if (from.Count == 0) return;
                s = from[from.Count - 1]; from.RemoveAt(from.Count - 1);
                Cos.Apply(s.Rev, undo);
                to.Add(s);
                _state = undo ? s.Before : s.After;
                Invalidate();
            }
            // One event per kind and page set.
            var seen = new HashSet<string>();
            foreach (var e in s.Events) if (seen.Add(e.Kind + ":" + (e.Pages == null ? "" : string.Join(",", e.Pages)))) Raise(e);
        }

        public IDisposable BeginEdit(string label)
        {
            lock (_sync)
            {
                CheckOpen();
                if (_groupDepth++ == 0) _group = new UndoStep { Label = label };
            }
            return new Group(this);
        }
        private sealed class Group : IDisposable
        {
            private PdfDocument _d;
            public Group(PdfDocument d) { _d = d; }
            public void Dispose()
            {
                var d = Interlocked.Exchange(ref _d, null);
                if (d == null) return;
                lock (d._sync)
                {
                    if (--d._groupDepth > 0) return;
                    if (d._group.Rev != null) d.Push(d._group);
                    d._group = null;
                }
            }
        }

        // ------------------------------------------------------------ facets

        public IPdfText Text => this;
        public IPdfAnnotations Annotations => this;
        public IPdfForms Forms => this;
        public IPdfPages Pages => this;
        public IPdfContent Content => this;
        public IPdfOutline Outline => this;
        public IPdfAttachments Attachments => this;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;           // a running render notices and stops
            using (EngineLock.Enter()) { _host?.Dispose(); _host = null; }
            lock (_sync) { Store?.Dispose(); _undo.Clear(); _redo.Clear(); lock (_textCache) _textCache.Clear(); }
        }
    }
}
