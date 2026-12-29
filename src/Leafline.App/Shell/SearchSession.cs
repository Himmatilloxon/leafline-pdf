using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Leafline.Core;

namespace Leafline.App
{
    /// <summary>One search in one document. Results stream in from a worker; the lists are only touched on the UI thread.</summary>
    internal sealed class SearchSession : IDisposable
    {
        public readonly string Query; public readonly SearchOptions Options;
        public readonly List<SearchHit> Hits = new List<SearchHit>(); // document order
        public readonly Dictionary<int, List<SearchHit>> ByPage = new Dictionary<int, List<SearchHit>>();
        public bool Running { get; private set; } = true;
        public bool NoText { get; private set; }
        public bool Limited { get; private set; }
        public event Action Updated;
        public const int Limit = 50000;
        readonly CancellationTokenSource cts = new CancellationTokenSource();

        public SearchSession(PdfViewerControl view, string query, SearchOptions options, bool comments, bool bookmarks)
        {
            Query = query; Options = options; var doc = view.Document; int start = view.CurrentPage; var ct = cts.Token;
            Task.Run(() =>
            {
                var batch = new List<SearchHit>(); int last = Environment.TickCount, total = 0; bool noText = false;
                void Flush(bool done) { var b = batch; batch = new List<SearchHit>(); last = Environment.TickCount; view.Post(() => Add(b, done, noText)); }
                try
                {
                    foreach (var h in doc.Text.Search(query, options, start, ct))
                    {
                        if (ct.IsCancellationRequested) return; batch.Add(h); total++;
                        if (total == 1 || unchecked(Environment.TickCount - last) > 120) Flush(false);
                        if (total >= Limit) break;
                    }
                    if (comments) for (int p = 0; p < doc.PageCount && !ct.IsCancellationRequested; p++)
                        foreach (var a in doc.Annotations.GetPage(p)) if (Matches(a.Contents, query, options)) { total++; batch.Add(new SearchHit { Page = p, CharIndex = int.MaxValue - 1, Rects = new[] { a.Bounds }, Context = "Comment: " + a.Contents }); }
                    if (bookmarks) foreach (var b in Flat(doc.Outline.Get())) if (b.Page >= 0 && Matches(b.Title, query, options)) { total++; batch.Add(new SearchHit { Page = b.Page, CharIndex = -1, Rects = new RectangleF[0], Context = "Bookmark: " + b.Title }); }
                    if (total == 0) { noText = true; for (int p = 0; p < Math.Min(doc.PageCount, 50) && noText; p++) { ct.ThrowIfCancellationRequested(); if (doc.Text.GetCharCount(p) > 0) noText = false; } }
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
                if (!ct.IsCancellationRequested) Flush(true);
            });
        }
        static IEnumerable<PdfBookmark> Flat(IEnumerable<PdfBookmark> l) { foreach (var b in l) { yield return b; foreach (var c in Flat(b.Children)) yield return c; } }
        static bool Matches(string text, string query, SearchOptions o)
        {
            if (string.IsNullOrEmpty(text)) return false; var cmp = o.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            for (int i = text.IndexOf(query, cmp); i >= 0; i = text.IndexOf(query, i + 1, cmp))
                if (!o.WholeWord || ((i == 0 || !char.IsLetterOrDigit(text[i - 1])) && (i + query.Length >= text.Length || !char.IsLetterOrDigit(text[i + query.Length])))) return true;
            return false;
        }
        static int Compare(SearchHit a, SearchHit b) => a.Page != b.Page ? a.Page.CompareTo(b.Page) : a.CharIndex.CompareTo(b.CharIndex);
        void Add(List<SearchHit> batch, bool done, bool noText)
        {
            if (cts.IsCancellationRequested) return;
            foreach (var h in batch)
            {
                h.Rects = h.Rects ?? new RectangleF[0]; if (!ByPage.TryGetValue(h.Page, out var l)) ByPage[h.Page] = l = new List<SearchHit>(); l.Add(h);
                if (Hits.Count == 0 || Compare(Hits[Hits.Count - 1], h) <= 0) Hits.Add(h);
                else { int lo = 0, hi = Hits.Count; while (lo < hi) { int m = (lo + hi) / 2; if (Compare(Hits[m], h) <= 0) lo = m + 1; else hi = m; } Hits.Insert(lo, h); }
            }
            if (done) { Running = false; NoText = noText; Limited = Hits.Count >= Limit; }
            Updated?.Invoke();
        }
        /// <summary>First hit at or after a page, wrapping round.</summary>
        public SearchHit FirstFrom(int page) => Hits.FirstOrDefault(h => h.Page >= page) ?? Hits.FirstOrDefault();
        public void Dispose() { cts.Cancel(); }
    }
}
