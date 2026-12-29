using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using Leafline.Core;

namespace Leafline.App
{
    internal class RenderJob
    {
        public object Key;                 // identity within the owner
        public int Priority;               // lower runs first: 0 visible, 10 near, 20 page info, 30 thumbnails, 40 prefetch
        public Action<CancellationToken> Run; // on the worker thread
    }

    /// <summary>
    /// The one background thread that talks to PDFium for display. Each owner (viewer, thumbnail pane, print preview) replaces its whole
    /// list of wanted jobs, so obsolete work disappears by itself. The thread sleeps on a monitor when idle: no polling.
    /// </summary>
    internal static class RenderWorker
    {
        static readonly object gate = new object();
        static readonly Dictionary<object, List<RenderJob>> queues = new Dictionary<object, List<RenderJob>>();
        static Thread thread;
        static RenderJob current; static object currentOwner; static CancellationTokenSource currentCts;

        public static void Submit(object owner, List<RenderJob> jobs)
        {
            lock (gate)
            {
                if (jobs == null || jobs.Count == 0) queues.Remove(owner);
                else queues[owner] = jobs;
                if (current != null && !currentCts.IsCancellationRequested) // a cancelled run delivers nothing, so what is wanted stays queued
                {
                    if (currentOwner == owner)
                    {
                        int i = jobs?.FindIndex(j => j.Key.Equals(current.Key)) ?? -1;
                        if (i < 0) currentCts.Cancel(); else { jobs.RemoveAt(i); if (jobs.Count == 0) queues.Remove(owner); } // still wanted and already running
                    }
                    else if (jobs != null && current.Priority >= 20)
                        foreach (var j in jobs) if (j.Priority == 0)
                        {
                            // give way to visible tiles, then start again
                            if (!queues.TryGetValue(currentOwner, out var q)) queues[currentOwner] = q = new List<RenderJob>();
                            q.Insert(0, current); currentCts.Cancel(); break;
                        }
                }
                if (thread == null) { thread = new Thread(Loop) { IsBackground = true, Name = "Render", Priority = ThreadPriority.BelowNormal }; thread.Start(); }
                Monitor.PulseAll(gate);
            }
        }
        /// <summary>Drops an owner's work and waits until nothing of it is running.</summary>
        public static void Stop(object owner)
        {
            Submit(owner, null);
            lock (gate) for (int i = 0; i < 40 && currentOwner == owner; i++) Monitor.Wait(gate, 50);
        }
        public static bool IsIdle { get { lock (gate) return current == null && queues.Count == 0; } }

        static void Loop()
        {
            while (true)
            {
                CancellationTokenSource cts;
                lock (gate)
                {
                    current = null; currentOwner = null; currentCts?.Dispose(); currentCts = null;
                    Monitor.PulseAll(gate);
                    while (!Take()) Monitor.Wait(gate);
                    cts = currentCts = new CancellationTokenSource();
                }
                try { current.Run(cts.Token); }
                catch (OperationCanceledException) { }
                catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
            }
        }
        static bool Take()
        {
            object owner = null; RenderJob best = null;
            foreach (var q in queues) foreach (var j in q.Value) if (best == null || j.Priority < best.Priority) { best = j; owner = q.Key; }
            if (best == null) return false;
            var l = queues[owner]; l.Remove(best); if (l.Count == 0) queues.Remove(owner);
            current = best; currentOwner = owner; return true;
        }
    }

    /// <summary>Bitmaps in least-recently-used order, limited in bytes. UI thread only.</summary>
    internal sealed class BitmapCache
    {
        public sealed class Entry { public object Owner; public TileKey Key; public Bitmap Image; public int Version; internal long Bytes; internal LinkedListNode<Entry> Node; }
        public static readonly BitmapCache Shared = new BitmapCache();
        public long Limit = 96L << 20;
        public long Bytes { get; private set; }
        readonly LinkedList<Entry> order = new LinkedList<Entry>();
        readonly Dictionary<(object, TileKey), Entry> map = new Dictionary<(object, TileKey), Entry>();

        public Entry Get(object owner, TileKey key)
        {
            if (!map.TryGetValue((owner, key), out var e)) return null;
            order.Remove(e.Node); order.AddFirst(e.Node); return e;
        }
        public Entry Peek(object owner, TileKey key) => map.TryGetValue((owner, key), out var e) ? e : null;
        public void Put(object owner, TileKey key, Bitmap image, int version)
        {
            Remove(owner, key);
            var e = new Entry { Owner = owner, Key = key, Image = image, Version = version, Bytes = 4L * image.Width * image.Height };
            e.Node = order.AddFirst(e); map[(owner, key)] = e; Bytes += e.Bytes;
            while (Bytes > Limit && order.Count > 1) Drop(order.Last.Value);
        }
        public void Remove(object owner, TileKey key) { if (map.TryGetValue((owner, key), out var e)) Drop(e); }
        public void RemoveWhere(object owner, Func<Entry, bool> match)
        {
            for (var n = order.First; n != null;) { var next = n.Next; if (n.Value.Owner == owner && match(n.Value)) Drop(n.Value); n = next; }
        }
        public IEnumerable<Entry> Of(object owner, int page) { foreach (var e in order) if (e.Owner == owner && e.Key.Page == page) yield return e; }
        void Drop(Entry e) { order.Remove(e.Node); map.Remove((e.Owner, e.Key)); Bytes -= e.Bytes; e.Image.Dispose(); }
    }

    /// <summary>Scale is pixels per point times 10000; X and Y are the tile's pixel origin on the page; X = -1 is the whole-page preview.</summary>
    internal struct TileKey : IEquatable<TileKey>
    {
        public int Page, Scale, Rotation, X, Y;
        public bool Equals(TileKey o) => Page == o.Page && Scale == o.Scale && Rotation == o.Rotation && X == o.X && Y == o.Y;
        public override bool Equals(object o) => o is TileKey k && Equals(k);
        public override int GetHashCode() => ((((Page * 397) ^ Scale) * 397 ^ Rotation) * 397 ^ X) * 397 ^ Y;
        public bool IsPreview => X < 0;
    }

    public enum PageColorMode { Normal, Night, Sepia }

    internal static class PageColors
    {
        public static Color Paper(PageColorMode m) => m == PageColorMode.Night ? Color.FromArgb(30, 30, 30) : m == PageColorMode.Sepia ? Color.FromArgb(244, 236, 216) : Color.White;

        /// <summary>Night inverts lightness but keeps hue; sepia tints the paper. Display only: printing and saving never use this.</summary>
        public static unsafe void Apply(Bitmap b, PageColorMode mode)
        {
            if (mode == PageColorMode.Normal) return;
            var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < b.Height; y++)
                {
                    byte* p = (byte*)d.Scan0 + (long)y * d.Stride, end = p + 4 * b.Width;
                    if (mode == PageColorMode.Night)
                        for (; p < end; p += 4)
                        {
                            int c0 = p[0], c1 = p[1], c2 = p[2];
                            int max = c0 > c1 ? c0 : c1, min = c0 < c1 ? c0 : c1; if (c2 > max) max = c2; if (c2 < min) min = c2;
                            int s = 255 - max - min;
                            p[0] = (byte)(30 + (c0 + s) * 200 / 255); p[1] = (byte)(30 + (c1 + s) * 200 / 255); p[2] = (byte)(30 + (c2 + s) * 200 / 255);
                        }
                    else
                        for (; p < end; p += 4) { p[0] = (byte)(p[0] * 216 / 255); p[1] = (byte)(p[1] * 236 / 255); p[2] = (byte)(p[2] * 244 / 255); }
                }
            }
            finally { b.UnlockBits(d); }
        }
    }
}
