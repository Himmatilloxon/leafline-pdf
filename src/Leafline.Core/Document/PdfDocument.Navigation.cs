using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    internal sealed partial class PdfDocument : IPdfOutline
    {
        // ------------------------------------------------------------ destinations

        private Dictionary<string, object> _names;
        private Dictionary<int, int> _pageIndex; private int _pageIndexVersion = -1;

        internal int PageIndex(int num)
        {
            if (_pageIndex == null || _pageIndexVersion != _version)
            {
                _pageIndex = new Dictionary<int, int>(); var l = AllPages();
                for (int i = 0; i < l.Count; i++) _pageIndex[l[i]] = i;
                _pageIndexVersion = _version;
            }
            return _pageIndex.TryGetValue(num, out int p) ? p : -1;
        }

        /// <summary>Visits every pair of a name or number tree. Safe against loops.</summary>
        internal static void WalkTree(CosDocument d, CosDict node, string leaf, Action<object, object> visit, HashSet<int> seen = null, int depth = 0)
        {
            if (node == null || depth > 40) return;
            seen = seen ?? new HashSet<int>();
            var a = d.Array(node, leaf);
            if (a != null) for (int i = 0; i + 1 < a.Count; i += 2) visit(d.Resolve(a[i]), a[i + 1]);
            var kids = d.Array(node, "Kids");
            if (kids == null) return;
            foreach (var k in kids.Items)
                if (k is CosRef r ? seen.Add(r.Num) && seen.Count < 100000 : true) WalkTree(d, d.Resolve(k) as CosDict, leaf, visit, seen, depth + 1);
        }

        internal object NamedDestination(string name)
        {
            if (_names == null)
            {
                var n = new Dictionary<string, object>();
                var old = Cos.Dict(Cos.Catalog, "Dests");
                if (old != null) foreach (var kv in old.Items) n[kv.Key] = kv.Value;
                WalkTree(Cos, Cos.Dict(Cos.Dict(Cos.Catalog, "Names"), "Dests"), "Names", (k, v) => { if (k is CosString s) n[CosText.Latin1.GetString(s.Bytes)] = v; });
                _names = n;
            }
            return _names.TryGetValue(name, out var o) ? o : null;
        }

        /// <summary>Resolves /Dest or /A of a link or bookmark. Launch and script actions yield no target.</summary>
        internal void ReadTarget(CosDict d, out int page, out PointF? point, out string uri) => ReadTarget(d, out page, out point, out uri, out _);
        internal void ReadTarget(CosDict d, out int page, out PointF? point, out string uri, out PdfTargetView view)
        {
            page = -1; point = null; uri = null; view = null;
            var dest = Cos.Get(d, "Dest");
            var a = Cos.Dict(d, "A");
            if (dest == null && a != null)
            {
                var s = Cos.Name(a, "S");
                if (s == "GoTo") dest = Cos.Get(a, "D");
                else if (s == "URI") { uri = (Cos.Get(a, "URI") as CosString) is CosString u ? Encoding.UTF8.GetString(u.Bytes) : null; return; }
            }
            ReadDestination(dest, out page, out point, out view);
        }

        internal void ReadDestination(object dest, out int page, out PointF? point, out PdfTargetView view)
        {
            page = -1; point = null; view = null;
            for (int i = 0; i < 5 && !(dest is CosArray); i++)
            {
                if (dest is CosDict dd) dest = Cos.Get(dd, "D");
                else if (dest is CosName n) dest = Cos.Resolve(NamedDestination(n.Value));
                else if (dest is CosString s) dest = Cos.Resolve(NamedDestination(CosText.Latin1.GetString(s.Bytes)));
                else return;
            }
            if (!(dest is CosArray arr) || arr.Count == 0) return;
            if (arr[0] is CosRef r) page = PageIndex(r.Num);
            else if (arr[0] is long l && l >= 0 && l < AllPages().Count) page = (int)l;
            if (page < 0) return;
            double? N(int i) => Cos.Resolve(arr[i]) is object o && (o is long || o is double) ? CosDocument.ToNum(o) : (double?)null;
            double? x = null, y = null;
            switch ((Cos.Resolve(arr[1]) as CosName)?.Value)
            {
                case "XYZ": x = N(2); y = N(3); break;
                case "FitH": case "FitBH": y = N(2); break;
                case "FitV": case "FitBV": x = N(2); break;
                case "FitR": x = N(2); y = N(5); break;
            }
            switch ((Cos.Resolve(arr[1]) as CosName)?.Value)
            {
                case "Fit": case "FitB": view = new PdfTargetView { Fit = PdfFit.Page }; break;
                case "FitH": view = new PdfTargetView { Fit = PdfFit.Width }; break;
                case "FitBH": view = new PdfTargetView { Fit = PdfFit.Visible }; break;
                case "FitV": case "FitBV": view = new PdfTargetView { Fit = PdfFit.Height }; break;
                case "XYZ": if (N(4) is double z && z > 0) view = new PdfTargetView { Zoom = (float)Math.Min(64, z) }; break;
                case "FitR": if (N(2) is double l0 && N(3) is double b0 && N(4) is double r0 && N(5) is double t0 && Math.Abs(r0 - l0) > 1 && Math.Abs(t0 - b0) > 1) view = new PdfTargetView { Area = Geometry(page).ToPageRect(new Box(Math.Min(l0, r0), Math.Min(b0, t0), Math.Max(l0, r0), Math.Max(b0, t0))) }; break;
            }
            if (x == null && y == null) return;
            var g = Geometry(page);
            point = g.ToPagePoint(x ?? g.Visible.X0, y ?? g.Visible.Y1);
        }

        public PdfInitialView GetInitialView() => Read(() =>
        {
            var v = new PdfInitialView { PageMode = Cos.Name(Cos.Catalog, "PageMode"), PageLayout = Cos.Name(Cos.Catalog, "PageLayout") };
            var dest = Cos.Get(Cos.Catalog, "OpenAction");
            if (dest is CosDict a) dest = Cos.Name(a, "S") == "GoTo" ? Cos.Get(a, "D") : null; // everything else is ignored
            ReadDestination(dest, out v.Page, out v.Point, out var view); if (view != null) { v.Fit = view.Fit; v.Zoom = view.Zoom; }
            return v;
        });

        /// <summary>Destination array for a page-space point.</summary>
        internal CosArray MakeDestination(int page, PointF? point, PdfTargetView view = null)
        {
            var num = PageNum(page);
            if (num == 0) throw new PdfException("Page " + (page + 1) + " does not exist.");
            var a = new CosArray(); a.Add(new CosRef(num));
            // An area that no longer contains the point belongs to an earlier position.
            if (view?.Area is RectangleF part && (point == null || RectangleF.Inflate(part, .1f, .1f).Contains(point.Value))) { var u = Geometry(page).ToUserBox(part); a.Add(new CosName("FitR")); foreach (var n in new[] { u.X0, u.Y0, u.X1, u.Y1 }) a.Add(Math.Round(n, 3)); return a; }
            if (view != null && view.Fit != PdfFit.None)
            {
                a.Add(new CosName(view.Fit == PdfFit.Page ? "Fit" : view.Fit == PdfFit.Width ? "FitH" : view.Fit == PdfFit.Visible ? "FitBH" : "FitV"));
                if (view.Fit != PdfFit.Page) { double ux = 0, uy = 0; if (point != null) Geometry(page).ToUser.Apply(point.Value.X, point.Value.Y, out ux, out uy); a.Add(point == null ? null : (object)Math.Round(view.Fit == PdfFit.Height ? ux : uy, 3)); }
                return a;
            }
            if (point == null && view?.Zoom > 0) point = PointF.Empty;
            a.Add(new CosName("XYZ")); if (point == null) for (int i = 0; i < 3; i++) a.Add(null);   // only the page: position and zoom stay the reader's
            if (point != null)
            {
                Geometry(page).ToUser.Apply(point.Value.X, point.Value.Y, out var x, out var y);
                a.Add(Math.Round(x, 3)); a.Add(Math.Round(y, 3)); a.Add(view?.Zoom > 0 ? (object)Math.Round((double)view.Zoom, 4) : null);
            }
            return a;
        }

        // ------------------------------------------------------------ outline

        IReadOnlyList<PdfBookmark> IPdfOutline.Get() => Read(() =>
        {
            var seen = new HashSet<int>();
            List<PdfBookmark> Level(object first, int depth)
            {
                var r = new List<PdfBookmark>();
                while (first is CosRef cr && seen.Add(cr.Num) && seen.Count < 200000 && Cos.Resolve(cr) is CosDict d)
                {
                    var b = new PdfBookmark { Title = Clean(Cos.Text(d, "Title")), Open = Cos.Int(d, "Count") > 0, Source = _outlineKey + cr.Num, Italic = (Cos.Int(d, "F") & 1) != 0, Bold = (Cos.Int(d, "F") & 2) != 0, Color = d.Has("C") ? ReadColor(d, "C") : null };
                    ReadTarget(d, out b.Page, out b.Point, out b.Uri, out b.View);
                    if (depth < 64) b.Children = Level(d["First"], depth + 1);
                    r.Add(b);
                    first = d["Next"];
                }
                return r;
            }
            return (IReadOnlyList<PdfBookmark>)Level(Cos.Dict(Cos.Catalog, "Outlines")?["First"], 0);
        });

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (var c in s) sb.Append(c < ' ' ? ' ' : c);
            return sb.ToString().Trim();
        }

        /// <summary>Makes sure that references from another document, or from before a rebase, are not mistaken for ours.</summary>
        private string _outlineKey = NewOutlineKey();
        private static string NewOutlineKey() => Guid.NewGuid().ToString("N").Substring(0, 12) + ":";

        void IPdfOutline.Set(IReadOnlyList<PdfBookmark> roots)
        {
            Require(PdfPermissions.Modify | PdfPermissions.Assemble, "changing bookmarks");
            Edit("Edit bookmarks", Change(ChangeKind.Outline), () =>
            {
                // What the UI cannot show (actions on other files, colours, unknown entries) stays. New lists without references are matched by title.
                var special = new Dictionary<string, Queue<CosDict>>(); var seenOld = new HashSet<int>(); var byRef = new Dictionary<string, CosDict>(); var claimed = new HashSet<CosDict>();
                void Collect(object f, int depth)
                {
                    while (f is CosRef cr && depth < 64 && seenOld.Add(cr.Num) && Cos.Resolve(cr) is CosDict d)
                    {
                        var t = Clean(Cos.Text(d, "Title"));
                        if (!special.TryGetValue(t, out var q)) special[t] = q = new Queue<CosDict>();
                        q.Enqueue(d); byRef[_outlineKey + cr.Num] = d;
                        Collect(d["First"], depth + 1); f = d["Next"];
                    }
                }
                Collect(Cos.Dict(Cos.Catalog, "Outlines")?["First"], 0);

                var cat = Cos.Catalog;
                if (roots == null || roots.Count == 0) { cat["Outlines"] = null; Cos.Touch(cat); return; }
                var root = new CosDict().SetName("Type", "Outlines"); var rootRef = Cos.Add(root);
                void Claim(IReadOnlyList<PdfBookmark> l, int depth) { if (depth < 64) foreach (var b in l) { if (b.Source != null && byRef.TryGetValue(b.Source, out var o)) claimed.Add(o); if (b.Children != null) Claim(b.Children, depth + 1); } }
                Claim(roots, 0); var used = new HashSet<CosDict>();
                int Fill(CosDict parent, CosRef parentRef, IReadOnlyList<PdfBookmark> items, int depth)
                {
                    if (depth > 60) throw new PdfException("Bookmarks are nested too deeply.");
                    int visible = 0; CosDict prev = null; CosRef prevRef = null;
                    foreach (var b in items)
                    {
                        CosDict old = null; if (b.Source != null && byRef.TryGetValue(b.Source, out old) && !used.Add(old)) old = null; bool known = old != null;
                        if (old == null && special.TryGetValue(Clean(b.Title), out var q)) while (q.Count > 0 && old == null) { old = q.Dequeue(); if (claimed.Contains(old) || !used.Add(old)) old = null; }
                        var d = new CosDict(); bool same = false;
                        if (old != null)
                        {
                            d.With(old); foreach (var k in new[] { "First", "Last", "Next", "Prev", "Count", "Dest", "A" }) d[k] = null;
                            ReadTarget(old, out int op, out var ot, out var ou, out var ov); bool Near(PointF? x, PointF? y) => x == null || y == null ? x == null && y == null : Math.Abs(x.Value.X - y.Value.X) < .1f && Math.Abs(x.Value.Y - y.Value.Y) < .1f;
                            same = op == b.Page && (ou ?? "") == (b.Uri ?? "") && Near(ot, b.Point) && (b.View == null || ov != null && ov.Fit == b.View.Fit && Math.Abs(ov.Zoom - b.View.Zoom) < 1e-4 && ov.Area == b.View.Area);
                        }
                        if (old == null || Clean(Cos.Text(old, "Title")) != b.Title) d.SetText("Title", b.Title ?? "");
                        // A list made without references says nothing about styles: what the file has stays.
                        if (known || b.Bold || b.Italic) { long f = ((long)Cos.Int(d, "F") & ~3L) | (b.Italic ? 1L : 0) | (b.Bold ? 2L : 0); d["F"] = f == 0 ? null : (object)f; }
                        if (known ? b.Color?.ToArgb() != (old.Has("C") ? ReadColor(old, "C") : null)?.ToArgb() : b.Color != null) d["C"] = b.Color == null ? null : RgbArray(b.Color.Value);
                        var r = Cos.Add(d); d["Parent"] = parentRef;
                        if (same) { d["A"] = old["A"]; d["Dest"] = old["Dest"]; }
                        else if (b.Page >= 0) d["Dest"] = MakeDestination(b.Page, b.Point, b.View);
                        else if (!string.IsNullOrEmpty(b.Uri)) d["A"] = UriAction(b.Uri);
                        if (prev == null) parent["First"] = r; else { prev["Next"] = r; d["Prev"] = prevRef; }
                        prev = d; prevRef = r; visible++;
                        if (b.Children != null && b.Children.Count > 0)
                        {
                            int n = Fill(d, r, b.Children, depth + 1);
                            d["Count"] = (long)(b.Open ? n : -n);
                            if (b.Open) visible += n;
                        }
                    }
                    parent["Last"] = prevRef;
                    return visible;
                }
                root["Count"] = (long)Fill(root, rootRef, roots, 0);
                cat["Outlines"] = rootRef; Cos.Touch(cat);
            });
        }

        internal static CosDict UriAction(string uri)
        {
            // URIs are 7-bit; anything else is percent-encoded.
            var sb = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(uri.Trim())) if (b > 32 && b < 127) sb.Append((char)b); else sb.Append('%').Append(b.ToString("X2"));
            return new CosDict().SetName("S", "URI").Set("URI", new CosString(CosText.Latin1.GetBytes(sb.ToString())));
        }

        // ------------------------------------------------------------ page labels

        internal sealed class LabelRange { public int Start; public string Style, Prefix = ""; public int First = 1; }
        private List<LabelRange> _labels;

        internal List<LabelRange> LabelRanges()
        {
            if (_labels != null) return _labels;
            var r = new List<LabelRange>();
            WalkTree(Cos, Cos.Dict(Cos.Catalog, "PageLabels"), "Nums", (k, v) =>
            {
                if (!(k is long n) || n < 0 || n > int.MaxValue || !(Cos.Resolve(v) is CosDict d)) return;
                r.Add(new LabelRange { Start = (int)n, Style = Cos.Name(d, "S"), Prefix = Cos.Text(d, "P") ?? "", First = Math.Max(1, Cos.Int(d, "St", 1)) });
            });
            return _labels = r.OrderBy(x => x.Start).ToList();
        }

        public string GetPageLabel(int page)
        {
            CheckPage(page);
            return Read(() => LabelOf(LabelRanges(), page));
        }
        internal static string LabelOf(List<LabelRange> ranges, int page)
        {
            LabelRange l = null;
            foreach (var x in ranges) if (x.Start <= page) l = x; else break;
            if (l == null) return (page + 1).ToString();
            long n = (long)l.First + page - l.Start;
            switch (l.Style)
            {
                case "D": return l.Prefix + n;
                case "R": return l.Prefix + Roman(n);
                case "r": return l.Prefix + Roman(n).ToLowerInvariant();
                case "A": return l.Prefix + Letters(n);
                case "a": return l.Prefix + Letters(n).ToLowerInvariant();
                default: return l.Prefix;
            }
        }
        private static string Roman(long n)
        {
            if (n > 9999) return n.ToString();
            var v = new[] { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 }; var s = new[] { "M", "CM", "D", "CD", "C", "XC", "L", "XL", "X", "IX", "V", "IV", "I" };
            var sb = new StringBuilder();
            for (int i = 0; i < v.Length; i++) while (n >= v[i]) { sb.Append(s[i]); n -= v[i]; }
            return sb.ToString();
        }
        private static string Letters(long n) => new string((char)('A' + (n - 1) % 26), (int)Math.Min(40, (n - 1) / 26 + 1));

        internal void WriteLabels(List<LabelRange> ranges)
        {
            var cat = Cos.Catalog;
            Cos.Touch(cat);
            if (ranges.Count == 0) { cat["PageLabels"] = null; return; }
            if (ranges[0].Start > 0) ranges.Insert(0, new LabelRange { Start = 0, Style = "D" });
            var nums = new CosArray();
            foreach (var l in ranges)
            {
                var d = new CosDict().SetName("S", l.Style);
                if (!string.IsNullOrEmpty(l.Prefix)) d.SetText("P", l.Prefix);
                if (l.First != 1) d["St"] = (long)l.First;
                nums.Add((long)l.Start); nums.Add(d);
            }
            cat["PageLabels"] = new CosDict().Set("Nums", nums);
        }

        // ------------------------------------------------------------ layers

        private readonly Dictionary<int, bool> _layerState = new Dictionary<int, bool>();   // view state only, never saved

        private List<PdfLayer> ReadLayers()
        {
            var r = new List<PdfLayer>();
            var oc = Cos.Dict(Cos.Catalog, "OCProperties");
            var groups = Cos.Array(oc, "OCGs");
            if (groups == null) return r;
            var cfg = Cos.Dict(oc, "D");
            HashSet<int> Set(string k) => new HashSet<int>((Cos.Array(cfg, k)?.Items ?? new List<object>()).OfType<CosRef>().Select(x => x.Num));
            var on = Set("ON"); var off = Set("OFF"); bool baseOn = Cos.Name(cfg, "BaseState") != "OFF";
            var seen = new HashSet<int>();
            foreach (var g in groups.Items.OfType<CosRef>())
            {
                if (!seen.Add(g.Num) || !(Cos.Resolve(g) is CosDict d)) continue;
                bool vis = baseOn ? !off.Contains(g.Num) : on.Contains(g.Num);
                if (_layerState.TryGetValue(g.Num, out bool o)) vis = o;
                r.Add(new PdfLayer { Id = g.Num.ToString(), Name = Clean(Cos.Text(d, "Name")), Visible = vis });
            }
            return r;
        }
        public IReadOnlyList<PdfLayer> GetLayers() => Read(ReadLayers);

        public void SetLayerVisible(string id, bool visible)
        {
            lock (_sync)
            {
                CheckOpen();
                var l = ReadLayers().FirstOrDefault(x => x.Id == id) ?? throw new PdfException("This layer does not exist.");
                if (l.Visible == visible) return;
                _layerState[int.Parse(id)] = visible;
                _version++;
                lock (_textCache) _textCache.Clear();
                _stale = true;
            }
            Raise(Change(ChangeKind.Page));
        }

        /// <summary>Catalog variant with the chosen layer states, seen by the renderer only.</summary>
        private Dictionary<int, object> LayerOverlay()
        {
            if (_layerState.Count == 0 || !(Cos.Trailer["Root"] is CosRef rr)) return null;
            var layers = ReadLayers();
            if (layers.Count == 0) return null;
            return new Dictionary<int, object> { [rr.Num] = CatalogWithLayers(layers) };
        }
        private CosDict CatalogWithLayers(List<PdfLayer> layers)
        {
            CosDict Copy(CosDict d) { var c = new CosDict(); if (d != null) foreach (var kv in d.Items) c.Items[kv.Key] = kv.Value; return c; }
            var cat = Copy(Cos.Catalog); var oc = Copy(Cos.Dict(cat, "OCProperties")); var cfg = Copy(Cos.Dict(oc, "D"));
            cfg.SetName("BaseState", "ON");
            cfg["ON"] = new CosArray(layers.Where(l => l.Visible).Select(l => (object)new CosRef(int.Parse(l.Id))));
            cfg["OFF"] = new CosArray(layers.Where(l => !l.Visible).Select(l => (object)new CosRef(int.Parse(l.Id))));
            cfg["AS"] = null;
            oc["D"] = cfg; cat["OCProperties"] = oc;
            return cat;
        }
    }
}
