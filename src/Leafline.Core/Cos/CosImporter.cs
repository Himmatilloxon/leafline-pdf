using System;
using System.Collections.Generic;
using System.Linq;

namespace Leafline.Core.Cos
{
    /// <summary>
    /// Copies object graphs between documents. Pages are copied only through ImportPage; references to other pages become null, so
    /// a link never drags a whole document along. Within one document everything except annotations and fields is shared.
    /// </summary>
    internal sealed class CosImporter
    {
        private readonly CosDocument _from, _to;
        private readonly Dictionary<int, CosRef> _map = new Dictionary<int, CosRef>();
        private readonly Queue<Action> _todo = new Queue<Action>();
        private readonly HashSet<int> _pages = new HashSet<int>();
        /// <summary>Source object number of every layer that was copied.</summary>
        public readonly Dictionary<int, CosRef> Layers = new Dictionary<int, CosRef>();
        public Func<string, object> NamedDestination = n => null;

        public CosImporter(CosDocument from, CosDocument to) { _from = from; _to = to; }

        public bool HasPage(int num) => _pages.Contains(num);
        public CosRef Mapped(int num) => _map.TryGetValue(num, out var r) ? r : null;

        /// <summary>Announces pages before they are filled, so that links between them survive.</summary>
        public CosRef ReservePage(int num)
        {
            var r = _to.Add(new CosDict());
            _map[num] = r; _pages.Add(num);
            return r;
        }

        public CosDict FillPage(int num)
        {
            var src = (CosDict)_from.Resolve(new CosRef(num)); var dst = (CosDict)_to.Resolve(_map[num]);
            foreach (var kv in src.Items)
            {
                if (kv.Key == "Parent" || kv.Key == "StructParents" || kv.Key == "B" || kv.Key == "Annots") continue;
                dst[kv.Key] = Copy(kv.Value);
            }
            foreach (var k in CosDocument.Inheritable) if (dst[k] == null) dst[k] = Copy(_from.Inherited(src, k));
            if (_from == _to && dst["Contents"] != null && !(dst["Contents"] is CosRef)) dst["Contents"] = Copy(_from.Resolve(src["Contents"]));
            var annots = new CosArray();
            foreach (var a in _from.Array(src, "Annots")?.Items ?? new List<object>())
            {
                if (!(_from.Resolve(a) is CosDict ad)) continue;
                var c = a is CosRef ar ? CopyRef(ar) : _to.Add(CopyDict(ad));
                if (c != null) annots.Add(c);
            }
            if (annots.Count > 0) dst["Annots"] = annots;
            Drain();
            foreach (var a in annots.Items) if (_to.Resolve(a) is CosDict d) { d["P"] = _map[num]; d["StructParent"] = null; FixDestination(d); }
            _to.Touch(dst);
            return dst;
        }

        /// <summary>Named targets do not exist in the new document: store the place itself.</summary>
        private void FixDestination(CosDict d)
        {
            object Fix(object v)
            {
                var o = _to.Resolve(v);
                string name = (o as CosName)?.Value ?? (o is CosString s ? CosText.Latin1.GetString(s.Bytes) : null);
                if (name == null) return v;
                var dest = _from.Resolve(NamedDestination(name)); if (dest is CosDict dd) dest = _from.Get(dd, "D");
                var c = Copy(dest); Drain(); return c;
            }
            if (_from == _to) return;
            if (d["Dest"] != null) d["Dest"] = Fix(d["Dest"]);
            if (_to.Dict(d, "A") is CosDict a && _to.Name(a, "S") == "GoTo") { a["D"] = Fix(a["D"]); _to.Touch(a); }
            _to.Touch(d);
        }

        public object Import(object o) { var r = Copy(o); Drain(); return r; }
        private void Drain() { while (_todo.Count > 0) _todo.Dequeue()(); }

        private object Copy(object o)
        {
            switch (o)
            {
                case CosRef r: return CopyRef(r);
                case CosDict d: return CopyDict(d);
                case CosArray a: return new CosArray(a.Items.Select(Copy));
                default: return o;       // names, strings and numbers are immutable
            }
        }
        private CosDict CopyDict(CosDict d) { var c = new CosDict(); foreach (var kv in d.Items) c[kv.Key] = Copy(kv.Value); return c; }

        private CosRef CopyRef(CosRef r)
        {
            if (_map.TryGetValue(r.Num, out var m)) return m;
            var o = _from.Resolve(r);
            var d = o as CosDict; var type = _from.Name(d, "Type");
            if (o == null || type == "Page" || type == "Pages" || type == "Catalog" || type == "StructElem" || type == "StructTreeRoot") return null;
            if (_from == _to && !(d != null && (d.Has("Rect") && d.Has("Subtype") || d.Has("FT") || d.Has("T") && d.Has("Kids") || d.Has("Kids") && d.Has("Parent")))) return r;
            if (o is CosStream s)
            {
                var ns = new CosStream(new CosDict()); m = _to.Add(ns); _map[r.Num] = m;
                var from = _from; ns.Source = () => from.RawBytes(s);
                _todo.Enqueue(() => { foreach (var kv in s.Dict.Items) if (kv.Key != "Length") ns.Dict[kv.Key] = Copy(kv.Value); CosDocument.Own(ns, m.Num); });
            }
            else if (d != null)
            {
                var nd = new CosDict(); m = _to.Add(nd); _map[r.Num] = m;
                if (type == "OCG") Layers[r.Num] = m;
                _todo.Enqueue(() => { foreach (var kv in d.Items) nd[kv.Key] = Copy(kv.Value); CosDocument.Own(nd, m.Num); });
            }
            else if (o is CosArray a)
            {
                var na = new CosArray(); m = _to.Add(na); _map[r.Num] = m;
                _todo.Enqueue(() => { foreach (var x in a.Items) na.Add(Copy(x)); CosDocument.Own(na, m.Num); });
            }
            else { m = _to.Add(o); _map[r.Num] = m; }
            return m;
        }
    }
}
