using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Leafline.Core.Cos
{
    internal sealed class XrefEntry
    {
        public int Gen;
        public long Offset;          // absolute position in the store
        public int Container = -1;   // object stream number when compressed
        public int LogLength;        // > 0 when the object lives in the edit log
    }

    /// <summary>Everything that one committed edit changed, for undo.</summary>
    internal sealed class CosRevision
    {
        public readonly Dictionary<int, KeyValuePair<XrefEntry, XrefEntry>> Changes = new Dictionary<int, KeyValuePair<XrefEntry, XrefEntry>>();
        public CosDict TrailerBefore, TrailerAfter;
        public int NextBefore, NextAfter;
        /// <summary>Adds a later revision to this one.</summary>
        public void Merge(CosRevision r)
        {
            foreach (var kv in r.Changes)
                Changes[kv.Key] = Changes.TryGetValue(kv.Key, out var old) ? new KeyValuePair<XrefEntry, XrefEntry>(old.Key, kv.Value.Value) : kv.Value;
            if (TrailerBefore == null) { TrailerBefore = r.TrailerBefore; NextBefore = r.NextBefore; }
            TrailerAfter = r.TrailerAfter; NextAfter = r.NextAfter;
        }
    }

    /// <summary>
    /// Object-level view of a PDF. Edits are appended to the store's log; the original bytes never change, which makes undo a
    /// matter of switching cross-reference entries. Not thread safe: callers hold the document lock.
    /// </summary>
    internal sealed class CosDocument
    {
        public readonly ByteStore Store;
        public CosDict Trailer { get; private set; }
        public CosCrypt Crypt { get; private set; }
        public bool UsesXrefStream { get; private set; }
        public int EncryptNum { get; private set; }
        private long _header, _startXref;
        private Dictionary<int, XrefEntry> _xref = new Dictionary<int, XrefEntry>();
        private readonly Dictionary<int, object> _cache = new Dictionary<int, object>();
        private readonly HashSet<int> _dirty = new HashSet<int>();
        private readonly HashSet<int> _loading = new HashSet<int>();
        private bool _trailerDirty; private CosDict _trailerSaved; private int _nextSaved;
        private int _next = 1;

        private CosDocument(ByteStore store) { Store = store; }

        public int NextNumber => _next;
        public int ObjectCount => _xref.Count;
        public bool HasLogChanges => _xref.Values.Any(e => e.LogLength > 0);

        // ------------------------------------------------------------ opening

        /// <summary>Throws CosDamagedException when the cross reference is unusable and PdfOpenException for password problems.</summary>
        public static CosDocument Open(ByteStore store, string password)
        {
            var d = new CosDocument(store);
            try
            {
                d.LoadXref();
                d.Finish(password);
                d.CheckSample();
                return d;
            }
            catch (Exception e) when (e is InvalidCastException || e is OverflowException || e is NullReferenceException || e is ArgumentException || e is IndexOutOfRangeException)
            {
                throw new CosDamagedException("The cross reference is damaged: " + e.Message);
            }
        }

        private void Finish(string password)
        {
            foreach (var n in _xref.Keys) if (n >= _next) _next = n + 1;
            if (_next > 10000000) throw new CosDamagedException("Too many objects.");
            if (Trailer["Encrypt"] != null)
            {
                var r = Trailer["Encrypt"] as CosRef;
                EncryptNum = r?.Num ?? 0;
                var enc = Resolve(Trailer["Encrypt"]) as CosDict;
                if (enc == null) throw new CosDamagedException("The protection dictionary is missing.");
                enc = (CosDict)Flat(enc, 0);
                var id = (Resolve((Resolve(Trailer["ID"]) as CosArray)?[0]) as CosString)?.Bytes ?? new byte[0];
                var c = CosCrypt.Open(enc, id, password, Resolve);
                if (c == null)
                    throw new PdfOpenException(string.IsNullOrEmpty(password) ? PdfOpenError.PasswordRequired : PdfOpenError.WrongPassword,
                        string.IsNullOrEmpty(password) ? "This document is protected with a password." : "The password is not correct.");
                Crypt = c;
                _cache.Clear();
                if (EncryptNum > 0) _cache[EncryptNum] = enc;
            }
            if (!(Catalog["Pages"] != null)) throw new CosDamagedException("The document has no pages.");
        }

        /// <summary>Copy without references.</summary>
        private object Flat(object o, int depth)
        {
            o = Resolve(o);
            if (depth > 8) return null;
            if (o is CosDict d) { var c = new CosDict(); foreach (var kv in d.Items) c[kv.Key] = Flat(kv.Value, depth + 1); return c; }
            if (o is CosArray a) { var c = new CosArray(); foreach (var v in a.Items) c.Add(Flat(v, depth + 1)); return c; }
            return o;
        }

        public CosDict Catalog
        {
            get
            {
                var c = Resolve(Trailer["Root"]) as CosDict;
                if (c == null) throw new CosDamagedException("The document catalog is missing.");
                return c;
            }
        }

        private void LoadXref()
        {
            var head = Store.ReadBytes(0, 1024);
            _header = Math.Max(0, IndexOf(head, "%PDF-", 0));
            int tailLen = (int)Math.Min(Store.BaseLength, 4096);
            var tail = Store.ReadBytes(Store.BaseLength - tailLen, tailLen);
            int sx = LastIndexOf(tail, "startxref");
            if (sx < 0) throw new CosDamagedException("No startxref.");
            if (!(new CosLexer(tail, sx + 9, tail.Length, false).Read() is long pos)) throw new CosDamagedException("Bad startxref.");
            _startXref = pos;
            var seen = new HashSet<long>();
            var queue = new Queue<long>(); queue.Enqueue(pos);
            bool first = true;
            while (queue.Count > 0)
            {
                pos = queue.Dequeue();
                if (!seen.Add(pos)) continue;
                if (seen.Count > 5000) throw new CosDamagedException("Too many cross-reference sections.");
                long abs = pos + _header;
                if (pos < 0 || abs >= Store.BaseLength) throw new CosDamagedException("Cross reference outside the file.");
                CosDict t = ReadSection(abs, out bool isStream);
                if (first) { Trailer = CleanTrailer(t); UsesXrefStream = isStream; first = false; }
                if (t["XRefStm"] is long xs) queue.Enqueue(xs);
                if (t["Prev"] is long pv) queue.Enqueue(pv);
                else if (t["Prev"] is double pd) queue.Enqueue((long)pd);
            }
            if (Trailer["Root"] == null) throw new CosDamagedException("No catalog.");
        }

        private static CosDict CleanTrailer(CosDict t)
        {
            var c = new CosDict();
            foreach (var k in new[] { "Root", "Info", "ID", "Encrypt" }) c[k] = t[k];
            return c;
        }

        private CosDict ReadSection(long abs, out bool isStream)
        {
            for (int size = 65536; ; size *= 4)
            {
                if (size > 1 << 28) throw new CosDamagedException("The cross-reference table is too large.");
                var b = Store.ReadBytes(abs, (int)Math.Min(size, Store.BaseLength - abs));
                bool all = b.Length < size;
                var lx = new CosLexer(b, 0, b.Length, true);
                var o = lx.Read();
                if (!(o is CosKeyword k && k.Value == "xref"))
                {
                    isStream = true;
                    return ReadXrefStream(abs);
                }
                isStream = false;
                var entries = new List<KeyValuePair<int, XrefEntry>>();
                CosDict trailer = null;
                while (true)
                {
                    var a = lx.Read();
                    if (a is CosKeyword tk && tk.Value == "trailer") { trailer = lx.Read() as CosDict; break; }
                    if (!(a is long start) || !(lx.Read() is long count)) break;
                    if (count < 0 || count > 10000000) throw new CosDamagedException("Bad cross-reference table.");
                    bool ok = true;
                    for (long i = 0; i < count; i++)
                    {
                        // "1 0 obj"-like triples would be read as references, so read digits by hand
                        if (!ReadInt(b, lx, out long off) || !ReadInt(b, lx, out long gen)) { ok = false; break; }
                        lx.SkipWhite();
                        if (lx.Pos >= b.Length) { ok = false; break; }
                        int c = b[lx.Pos++];
                        if (c != 'n' && c != 'f') throw new CosDamagedException("Bad cross-reference entry.");
                        if (start + i > 0 && start + i < 10000000)
                            entries.Add(new KeyValuePair<int, XrefEntry>((int)(start + i), c == 'n' && off > 0 ? new XrefEntry { Offset = off + _header, Gen = (int)gen } : null));
                    }
                    if (!ok) break;
                }
                if (trailer == null || (lx.HitEnd && !all))
                {
                    if (all) throw new CosDamagedException("Incomplete cross-reference table.");
                    continue;
                }
                foreach (var e in entries) if (!_xref.ContainsKey(e.Key)) _xref[e.Key] = e.Value;
                return trailer;
            }
        }
        private static bool ReadInt(byte[] b, CosLexer lx, out long v)
        {
            lx.SkipWhite(); v = 0; int s = lx.Pos;
            while (lx.Pos < b.Length && b[lx.Pos] >= '0' && b[lx.Pos] <= '9' && lx.Pos - s < 12) v = v * 10 + b[lx.Pos++] - '0';
            return lx.Pos > s;
        }

        private CosDict ReadXrefStream(long abs)
        {
            var s = ParseIndirect(abs, -1, out _, out _) as CosStream;
            if (s == null || (s.Dict["Type"] as CosName)?.Value != "XRef") throw new CosDamagedException("Bad cross-reference stream.");
            s.Encrypted = false;
            var w = s.Dict["W"] as CosArray;
            if (w == null || w.Count < 3) throw new CosDamagedException("Bad cross-reference stream.");
            int w0 = (int)(long)w[0], w1 = (int)(long)w[1], w2 = (int)(long)w[2], row = w0 + w1 + w2;
            if (w0 < 0 || w1 < 0 || w2 < 0 || row <= 0 || row > 32) throw new CosDamagedException("Bad cross-reference stream.");
            var data = Decode(s);
            var idx = s.Dict["Index"] as CosArray ?? new CosArray(new object[] { 0L, s.Dict["Size"] });
            int p = 0;
            for (int i = 0; i + 1 < idx.Count; i += 2)
            {
                long start = (long)idx[i], count = (long)idx[i + 1];
                for (long k = 0; k < count && p + row <= data.Length; k++, p += row)
                {
                    long F(int at, int n) { long v = 0; for (int q = 0; q < n; q++) v = v << 8 | data[at + q]; return v; }
                    long type = w0 == 0 ? 1 : F(p, w0), a = F(p + w0, w1), b = F(p + w0 + w1, w2);
                    int num = checked((int)(start + k));
                    if (num == 0 || _xref.ContainsKey(num)) continue;
                    _xref[num] = type == 1 ? new XrefEntry { Offset = a + _header, Gen = (int)b } : type == 2 ? new XrefEntry { Container = (int)a, Offset = b } : null;
                }
            }
            return s.Dict;
        }

        /// <summary>Verifies a spread of entries so that shifted offsets are noticed before anything is edited.</summary>
        private void CheckSample()
        {
            int step = Math.Max(1, _xref.Count / 64), i = 0;
            foreach (var kv in _xref)
            {
                if (i++ % step != 0 || kv.Value == null || kv.Value.Container >= 0) continue;
                var b = Store.ReadBytes(kv.Value.Offset, 40);
                var lx = new CosLexer(b, 0, b.Length, false);
                if (!(lx.Read() is long n) || n != kv.Key) throw new CosDamagedException("Object " + kv.Key + " is not where it should be.");
            }
        }

        // ------------------------------------------------------------ rebuilding damaged files

        /// <summary>Finds objects by scanning the bytes. Throws CosDamagedException when nothing usable is found.</summary>
        public static CosDocument Rebuild(ByteStore store, string password)
        {
            var d = new CosDocument(store);
            long len = store.BaseLength; const int Chunk = 1 << 20;
            var trailers = new List<CosDict>(); var streams = new List<int>();
            var buf = new byte[Chunk + 64];
            for (long at = 0; at < len; at += Chunk)
            {
                int n = store.Read(at, buf, 0, (int)Math.Min(buf.Length, len - at));
                for (int i = 0; i < Math.Min(n, Chunk); i++)
                {
                    if (buf[i] == 'o' && i + 2 < n && buf[i + 1] == 'b' && buf[i + 2] == 'j' && (i == 0 || buf[i - 1] != 'd'))
                    {
                        var back = i >= 24 ? null : store.ReadBytes(Math.Max(0, at + i - 24), (int)Math.Min(24, at + i));
                        var src = back ?? buf; int e = back?.Length ?? i;
                        if (!BackInt(src, ref e, out int gen) || !BackInt(src, ref e, out int num) || num <= 0 || num >= 10000000) continue;
                        d._xref[num] = new XrefEntry { Offset = at + i - ((back?.Length ?? i) - e), Gen = gen & 0xFFFF };
                    }
                    else if (buf[i] == 't' && i + 7 <= n && Match(buf, i, "trailer"))
                    {
                        var tb = store.ReadBytes(at + i + 7, 65536);
                        try { if (new CosLexer(tb, 0, tb.Length, true).Read() is CosDict t) trailers.Add(t); } catch (CosDamagedException) { }
                    }
                }
            }
            if (d._xref.Count == 0) throw new CosDamagedException("No objects found.");
            foreach (var kv in d._xref.ToArray())
            {
                object o;
                try { o = d.ParseIndirect(kv.Value.Offset, kv.Key, out _, out _); } catch (CosDamagedException) { d._xref.Remove(kv.Key); continue; }
                var type = ((o as CosStream)?.Dict["Type"] as CosName)?.Value;
                if (type == "XRef") trailers.Add(((CosStream)o).Dict);
                if (type == "ObjStm") streams.Add(kv.Key);
            }
            d.Trailer = new CosDict();
            foreach (var t in trailers)
                foreach (var k in new[] { "Root", "Info", "ID", "Encrypt" }) if (t[k] != null) d.Trailer[k] = t[k];
            if (d.Trailer["Encrypt"] is CosRef er && !(d.Resolve(er) is CosDict)) d.Trailer["Encrypt"] = null;
            var real = d.Trailer["Root"];
            if (d.Trailer["Encrypt"] != null)
            {
                // The key is needed before object streams can be opened.
                try { d.Finish(password); } catch (CosDamagedException) { }
            }
            d._cache.Clear();
            foreach (var s in streams)
            {
                if (!(d.LoadObject(s) is CosStream st)) continue;
                try { foreach (var kv in d.ParseObjStm(st, s)) if (!d._xref.ContainsKey(kv.Key)) d._xref[kv.Key] = new XrefEntry { Container = s, Offset = kv.Value.Key }; }
                catch (CosDamagedException) { }
            }
            foreach (var n in d._xref.Keys) if (n >= d._next) d._next = n + 1;

            var root = d.Resolve(real) as CosDict;
            var pages = new List<CosRef>(); CosRef catalog = null;
            foreach (var n in d._xref.Keys.OrderBy(x => x).ToArray())
            {
                CosDict o;
                try { o = d.Resolve(new CosRef(n)) as CosDict; } catch (CosDamagedException) { continue; }
                var type = d.Name(o, "Type");
                if (type == "Catalog") catalog = new CosRef(n);
                else if (type == "Page") pages.Add(new CosRef(n));
            }
            if (d.Dict(root, "Pages") == null && catalog != null) { d.Trailer["Root"] = catalog; root = d.Resolve(catalog) as CosDict; }
            var tree = root == null ? new List<int>() : d.WalkPages(out _);
            if (tree.Count == 0)
            {
                if (pages.Count == 0) throw new CosDamagedException("No pages found.");
                if (root == null) { root = new CosDict().SetName("Type", "Catalog"); d.Trailer["Root"] = d.Add(root); }
                d.SetPageTree(root, pages);
            }
            d.Finish(password);
            return d;
        }

        /// <summary>Replaces the page tree by a flat one.</summary>
        public void SetPageTree(CosDict root, IList<CosRef> pages)
        {
            var kids = new CosArray(pages);
            var node = new CosDict().SetName("Type", "Pages").Set("Kids", kids).Set("Count", (long)pages.Count);
            var r = Add(node);
            foreach (var p in pages) { var pd = (CosDict)Resolve(p); foreach (var k in Inheritable) if (pd[k] == null) pd[k] = Inherited(pd, k); }
            foreach (var p in pages) { var pd = (CosDict)Resolve(p); pd["Parent"] = r; Touch(pd); }
            root["Pages"] = r; Touch(root);
        }

        private static bool BackInt(byte[] b, ref int e, out int v)
        {
            v = 0;
            while (e > 0 && CosLexer.IsWhite(b[e - 1])) e--;
            int end = e; long x = 0, m = 1;
            while (e > 0 && b[e - 1] >= '0' && b[e - 1] <= '9' && end - e < 10) { x += (b[--e] - '0') * m; m *= 10; }
            if (e == end || x > int.MaxValue) return false;
            v = (int)x; return true;
        }
        private static bool Match(byte[] b, int at, string s) { if (at + s.Length > b.Length) return false; for (int i = 0; i < s.Length; i++) if (b[at + i] != s[i]) return false; return true; }
        internal static int IndexOf(byte[] b, string s, int from) { for (int i = from; i + s.Length <= b.Length; i++) if (b[i] == s[0] && Match(b, i, s)) return i; return -1; }
        private static int LastIndexOf(byte[] b, string s) { for (int i = b.Length - s.Length; i >= 0; i--) if (b[i] == s[0] && Match(b, i, s)) return i; return -1; }

        // ------------------------------------------------------------ objects

        private object ParseIndirect(long abs, int expect, out int num, out int gen)
        {
            for (int size = 2048; ; size *= 4)
            {
                var b = Store.ReadBytes(abs, size);
                bool all = b.Length < size;
                var lx = new CosLexer(b, 0, b.Length, false);
                num = gen = 0;
                if (!(lx.Read() is long n) || !(lx.Read() is long g) || !(lx.Read() is CosKeyword k) || !k.Value.StartsWith("obj", StringComparison.Ordinal))
                {
                    if (lx.HitEnd && !all) continue;
                    throw new CosDamagedException("Object " + expect + " is not where it should be.");
                }
                if (k.Value.Length > 3) lx.Pos -= k.Value.Length - 3;
                num = (int)n; gen = (int)g;
                if (expect >= 0 && num != expect) throw new CosDamagedException("Object " + expect + " is not where it should be.");
                int on = num, og = gen;
                Func<byte[], byte[]> dec = null;
                if (Crypt != null && num != EncryptNum) dec = x => Crypt.Decrypt(x, on, og, Crypt.Strings);
                var body = new CosLexer(b, lx.Pos, b.Length, true, dec);
                var o = body.Read();
                if (o is CosDict d)
                {
                    int save = body.Pos;
                    var next = body.Read();
                    if (body.HitEnd && !all) { if (size > 1 << 28) throw new CosDamagedException("Object too large."); continue; }
                    if (next is CosKeyword sk && sk.Value.StartsWith("stream", StringComparison.Ordinal))
                    {
                        int p = body.Pos - sk.Value.Length + 6;
                        if (p < b.Length && b[p] == 13) p++;
                        if (p < b.Length && b[p] == 10) p++;
                        return MakeStream(d, abs + p, num, gen);
                    }
                    body.Pos = save;
                    Own(d, num);
                    return d;
                }
                if (body.HitEnd && !all) { if (size > 1 << 28) throw new CosDamagedException("Object too large."); continue; }
                if (o is CosKeyword || o == CosLexer.EndArray || o == CosLexer.EndDict || o == CosLexer.Eof) o = null;
                Own(o, num);
                return o;
            }
        }

        private CosStream MakeStream(CosDict d, long at, int num, int gen)
        {
            var s = new CosStream(d) { Offset = at, CryptNum = num, CryptGen = gen };
            long len = Resolve(d["Length"]) is long l ? l : -1;
            long limit = Store.LogEnd;
            if (len < 0 || at + len > limit || !EndsWell(at + len))
            {
                // Wrong length: look for the keyword.
                long p = at; len = -1;
                var b = new byte[65536 + 16];
                while (p < limit)
                {
                    int n = Store.Read(p, b, 0, b.Length);
                    int i = -1;
                    for (int q = 0; q + 9 <= n; q++) if (b[q] == 'e' && Match(b, q, "endstream")) { i = q; break; }
                    if (i >= 0) { len = p + i - at; break; }
                    if (n < b.Length) break;
                    p += 65536;
                }
                if (len < 0) len = limit - at;
                var t = Store.ReadBytes(at + Math.Max(0, len - 2), (int)Math.Min(2, len));
                if (t.Length > 0 && t[t.Length - 1] == 10) { len--; if (t.Length > 1 && t[0] == 13) len--; }
                else if (t.Length > 0 && t[t.Length - 1] == 13) len--;
            }
            s.Length = (int)len;
            s.Encrypted = Crypt != null && (d["Type"] as CosName)?.Value != "XRef" && num != 0;
            Own(s, num);
            return s;
        }
        private bool EndsWell(long at)
        {
            var b = Store.ReadBytes(at, 16);
            int i = 0; while (i < b.Length && CosLexer.IsWhite(b[i])) i++;
            return Match(b, i, "endst");
        }

        public static void Own(object o, int num)
        {
            if (o is CosDict d) { d.Owner = num; foreach (var v in d.Items.Values) if (v is CosContainer) Own(v, num); }
            else if (o is CosArray a) { a.Owner = num; foreach (var v in a.Items) if (v is CosContainer) Own(v, num); }
            else if (o is CosStream s) { s.Owner = num; Own(s.Dict, num); }
        }

        private Dictionary<int, KeyValuePair<int, object>> ParseObjStm(CosStream s, int num)
        {
            var data = Decode(s);
            int n = Int(s.Dict, "N"), first = Int(s.Dict, "First");
            var r = new Dictionary<int, KeyValuePair<int, object>>();
            var lx = new CosLexer(data, 0, data.Length, false);
            for (int i = 0; i < n; i++)
            {
                if (!(lx.Read() is long on) || !(lx.Read() is long off)) break;
                if (off < 0 || first + off > data.Length || on <= 0 || on > int.MaxValue) continue;
                var o = new CosLexer(data, (int)(first + off), data.Length, true).Read();
                if (o is CosKeyword || o == CosLexer.EndArray || o == CosLexer.EndDict || o == CosLexer.Eof) o = null;
                Own(o, (int)on);
                r[(int)on] = new KeyValuePair<int, object>(i, o);
            }
            return r;
        }

        /// <summary>Loads an object without following references. The result is shared: call Touch before changing it.</summary>
        public object LoadObject(int num)
        {
            if (_cache.TryGetValue(num, out var o)) return o;
            if (!_xref.TryGetValue(num, out var e) || e == null) return null;
            if (!_loading.Add(num)) return null;   // reference loop while loading
            try
            {
                if (e.Container < 0) { o = ParseIndirect(e.Offset, num, out _, out _); _cache[num] = o; return o; }
                if (!(LoadObject(e.Container) is CosStream s)) throw new CosDamagedException("Object stream " + e.Container + " is missing.");
                foreach (var kv in ParseObjStm(s, e.Container))
                    if (!_cache.ContainsKey(kv.Key) && _xref.TryGetValue(kv.Key, out var ke) && ke != null && ke.Container == e.Container) _cache[kv.Key] = kv.Value.Value;
                return _cache.TryGetValue(num, out o) ? o : null;
            }
            finally { _loading.Remove(num); }
        }

        /// <summary>Drops cached objects between operations when there are many of them.</summary>
        public void TrimCache(int limit = 30000)
        {
            if (_cache.Count <= limit || _dirty.Count > 0) return;
            _cache.Clear();
            if (EncryptNum > 0) _cache[EncryptNum] = Crypt.Dict;
        }

        public object Resolve(object o)
        {
            for (int i = 0; o is CosRef r; i++) { if (i > 32) return null; o = LoadObject(r.Num); }
            return o;
        }
        public object Get(CosDict d, string key) => d == null ? null : Resolve(d[key]);
        public CosDict Dict(CosDict d, string key) { var o = Get(d, key); return o as CosDict ?? (o as CosStream)?.Dict; }
        public CosArray Array(CosDict d, string key) => Get(d, key) as CosArray;
        public CosStream Stream(CosDict d, string key) => Get(d, key) as CosStream;
        public string Name(CosDict d, string key) => (Get(d, key) as CosName)?.Value;
        public string Text(CosDict d, string key) => (Get(d, key) as CosString)?.Text;
        public int Int(CosDict d, string key, int def = 0) => ToInt(Get(d, key), def);
        public double Num(CosDict d, string key, double def = 0) => ToNum(Get(d, key), def);
        public bool Bool(CosDict d, string key, bool def = false) => Get(d, key) is bool b ? b : def;
        public static int ToInt(object o, int def = 0) => o is long l ? (l > int.MaxValue ? int.MaxValue : l < int.MinValue ? int.MinValue : (int)l) : o is double x && Math.Abs(x) < int.MaxValue ? (int)x : def;
        public static double ToNum(object o, double def = 0) => o is long l ? l : o is double x ? x : def;
        /// <summary>Array of numbers with references resolved, or null.</summary>
        public double[] Nums(CosDict d, string key) => Nums(Array(d, key));
        public double[] Nums(CosArray a)
        {
            if (a == null) return null;
            var r = new double[a.Count];
            for (int i = 0; i < r.Length; i++) { r[i] = ToNum(Resolve(a[i])); if (Math.Abs(r[i]) > 1e9) r[i] = 0; }
            return r;
        }

        // ------------------------------------------------------------ streams

        /// <summary>Stored bytes after decryption, filters still applied.</summary>
        public byte[] RawBytes(CosStream s)
        {
            var b = s.Raw ?? Store.ReadBytes(s.Offset, s.Length);
            if (s.Raw != null || !s.Encrypted) return b;
            return Crypt.Decrypt(b, s.CryptNum, s.CryptGen, StreamMethod(s));
        }
        public CosCrypt.Method StreamMethod(CosStream s) => MethodFor(Crypt, s, this);
        public static CosCrypt.Method MethodFor(CosCrypt c, CosStream s, CosDocument owner)
        {
            if (c == null) return CosCrypt.Method.None;
            var type = (s.Dict["Type"] as CosName)?.Value;
            if (type == "XRef" || type == "Metadata" && !c.EncryptMetadata) return CosCrypt.Method.None;
            var f = owner.Resolve(s.Dict["Filter"]);
            if (((f as CosArray)?[0] as CosName ?? f as CosName)?.Value == "Crypt") return CosCrypt.Method.None;   // Identity is the only named filter in practice
            return c.Streams;
        }

        /// <summary>Names of the filters in order.</summary>
        public List<string> Filters(CosStream s)
        {
            var r = new List<string>();
            var f = Resolve(s.Dict["Filter"] ?? s.Dict["F"]);
            if (f is CosName n) r.Add(n.Value);
            else if (f is CosArray a) foreach (var x in a.Items) if (Resolve(x) is CosName xn) r.Add(xn.Value);
            return r;
        }

        /// <summary>Fully decoded data; stops in front of an image codec, whose name is returned.</summary>
        public byte[] Decode(CosStream s, out string codec)
        {
            codec = null;
            var data = RawBytes(s);
            var filters = Filters(s);
            var parms = Resolve(s.Dict["DecodeParms"] ?? s.Dict["DP"]);
            for (int i = 0; i < filters.Count; i++)
            {
                var p = (parms is CosArray pa ? Resolve(pa[i]) : i == 0 ? parms : null) as CosDict;
                var o = CosFilters.Decode(filters[i], data, (k, def) => Int(p, k, def));
                if (o == null) { codec = filters[i]; return data; }
                data = o;
            }
            return data;
        }
        public byte[] Decode(CosStream s) => Decode(s, out _);

        // ------------------------------------------------------------ editing

        public CosRef Add(object o)
        {
            SaveTrailer();
            int n = _next++;
            _cache[n] = o; _dirty.Add(n);
            Own(o, n);
            return new CosRef(n);
        }

        /// <summary>Marks the indirect object that contains c as changed.</summary>
        public void Touch(CosContainer c)
        {
            if (c == Trailer) { SaveTrailer(); _trailerDirty = true; return; }
            if (c.Owner <= 0) return;    // new, not attached yet: its parent is touched instead
            _dirty.Add(c.Owner);
        }
        private void SaveTrailer()
        {
            if (_trailerSaved != null) return;
            _trailerSaved = new CosDict(); _nextSaved = _next;
            foreach (var kv in Trailer.Items) _trailerSaved.Items[kv.Key] = kv.Value;
        }

        /// <summary>Replaces the whole object behind a reference.</summary>
        public void Replace(int num, object o) { SaveTrailer(); _cache[num] = o; _dirty.Add(num); Own(o, num); }

        public bool HasPending => _dirty.Count > 0 || _trailerDirty;

        /// <summary>Discards uncommitted changes.</summary>
        public void Rollback()
        {
            foreach (var n in _dirty) _cache.Remove(n);
            _cache.Clear();
            if (EncryptNum > 0 && Crypt != null) _cache[EncryptNum] = Crypt.Dict;
            _dirty.Clear();
            if (_trailerSaved != null) { Trailer = _trailerSaved; _next = _nextSaved; }
            _trailerSaved = null; _trailerDirty = false;
        }

        /// <summary>Writes pending changes to the log.</summary>
        public CosRevision Commit()
        {
            SaveTrailer();
            var rev = new CosRevision { TrailerBefore = _trailerSaved, NextBefore = _nextSaved };
            var ms = new MemoryStream();
            foreach (var n in _dirty.OrderBy(x => x))
            {
                var o = _cache[n];
                Own(o, n);
                _xref.TryGetValue(n, out var old);
                ms.SetLength(0);
                var w = new CosOutput(ms);
                int bodyAt = WriteIndirect(w, n, 0, o, this, Crypt, null, EncryptNum);
                w.Flush();
                int len = (int)ms.Length;
                long at = Store.Append(ms.GetBuffer(), len);
                var e = new XrefEntry { Offset = at, LogLength = len };
                _xref[n] = e;
                rev.Changes[n] = new KeyValuePair<XrefEntry, XrefEntry>(old, e);
                if (o is CosStream s && s.Raw != null)
                {
                    // Release the memory: the data is in the log now.
                    int stored = CosCryptLength(s, n);
                    if (stored >= 0) { s.Offset = at + bodyAt; s.Length = stored; s.Raw = null; s.Encrypted = Crypt != null; s.CryptNum = n; s.CryptGen = 0; }
                    else { s.Raw = null; _cache.Remove(n); }
                }
                else if (o is CosStream) _cache.Remove(n);
            }
            _dirty.Clear();
            rev.TrailerAfter = new CosDict(); rev.NextAfter = _next;
            foreach (var kv in Trailer.Items) rev.TrailerAfter.Items[kv.Key] = kv.Value;
            _trailerSaved = null; _trailerDirty = false;
            return rev;
        }
        private int CosCryptLength(CosStream s, int n) => Crypt == null ? s.Raw.Length : -1;

        /// <summary>Switches to the state before or after a revision.</summary>
        public void Apply(CosRevision r, bool undo)
        {
            foreach (var kv in r.Changes) _xref[kv.Key] = undo ? kv.Value.Key : kv.Value.Value;
            var t = undo ? r.TrailerBefore : r.TrailerAfter;
            Trailer = new CosDict();
            foreach (var kv in t.Items) Trailer.Items[kv.Key] = kv.Value;
            // Numbers are never handed out twice, so entries of undone edits cannot be confused.
            _cache.Clear();
            if (EncryptNum > 0 && Crypt != null) _cache[EncryptNum] = Crypt.Dict;
        }

        // ------------------------------------------------------------ writing

        /// <summary>Writes "n g obj ... endobj" and returns where the stream data starts relative to the object.</summary>
        internal static int WriteIndirect(CosOutput w, int num, int gen, object o, CosDocument src, CosCrypt crypt, Func<CosRef, object> map, int plainNum)
        {
            long start = w.Position; int body = 0;
            w.Raw(num + " " + gen + " obj\n");
            Func<byte[], byte[]> enc = null;
            if (crypt != null && num != plainNum && crypt.Strings != CosCrypt.Method.None) enc = b => crypt.Encrypt(b, num, gen, crypt.Strings);
            if (o is CosStream s)
            {
                var data = src.RawBytes(s);
                var m = MethodFor(crypt, s, src);
                if (m != CosCrypt.Method.None) data = crypt.Encrypt(data, num, gen, m);
                var d = new CosDict();
                foreach (var kv in s.Dict.Items) d.Items[kv.Key] = kv.Value;
                d["Length"] = (long)data.Length;
                w.Object(d, map, enc);
                w.Raw("\nstream\n");
                body = (int)(w.Position - start);
                w.Bytes(data, 0, data.Length);
                w.Raw("\nendstream");
            }
            else w.Object(o, map, enc);
            w.Raw("\nendobj\n");
            return body;
        }

        /// <summary>
        /// Cross reference for the changed objects, to be placed at the end of the store so that PDFium sees the current state.
        /// overlay holds extra objects that are visible to the renderer only.
        /// </summary>
        public byte[] BuildTail(IDictionary<int, object> overlay)
        {
            var ms = new MemoryStream();
            var over = new Dictionary<int, long>();
            if (overlay != null)
                foreach (var kv in overlay)
                {
                    // Kept in the log, not the tail: a renderer that is still using the previous state must not see its bytes move.
                    var os = new MemoryStream(); var ow = new CosOutput(os);
                    WriteIndirect(ow, kv.Key, 0, kv.Value, this, Crypt, null, EncryptNum); ow.Flush();
                    over[kv.Key] = Store.Append(os.GetBuffer(), (int)os.Length);
                }
            var w = new CosOutput(ms) { Base = Store.LogEnd };
            var entries = new SortedDictionary<int, long>();
            foreach (var kv in _xref) if (kv.Value != null && kv.Value.LogLength > 0) entries[kv.Key] = kv.Value.Offset;
            foreach (var kv in over) entries[kv.Key] = kv.Value;
            if (entries.Count == 0) return null;
            w.Raw("\n");
            WriteXref(w, entries, Trailer, _next, _startXref, UsesXrefStream, _header);
            w.Flush();
            return ms.ToArray();
        }

        internal static void WriteXref(CosOutput w, SortedDictionary<int, long> entries, CosDict trailer, int size, long prev, bool stream, long header,
            Dictionary<int, KeyValuePair<int, int>> compressed = null)
        {
            var t = new CosDict();
            foreach (var kv in trailer.Items) t.Items[kv.Key] = kv.Value;
            if (prev >= 0) t["Prev"] = prev;
            long at = w.Position;
            if (!stream)
            {
                t["Size"] = (long)size;
                w.Raw("xref\n");
                if (prev < 0) w.Raw("0 1\n0000000000 65535 f \n");
                foreach (var run in Runs(entries.Keys))
                {
                    w.Raw(run.Key + " " + run.Value + "\n");
                    for (int i = 0; i < run.Value; i++) w.Raw((entries[run.Key + i] - header).ToString("D10") + " 00000 n \n");
                }
                w.Raw("trailer\n");
                w.Object(t, null, null);
            }
            else
            {
                int self = size;
                entries[self] = at;
                t["Size"] = (long)size + 1;
                var all = new SortedSet<int>(entries.Keys);
                if (compressed != null) all.UnionWith(compressed.Keys);
                if (prev < 0) all.Add(0);
                var index = new CosArray(); var data = new MemoryStream();
                foreach (var run in Runs(all))
                {
                    index.Add((long)run.Key); index.Add((long)run.Value);
                    for (int i = 0; i < run.Value; i++)
                    {
                        int n = run.Key + i; int type = 1; long a = 0; int b = 0;
                        if (entries.TryGetValue(n, out a)) a -= header;
                        else if (compressed != null && compressed.TryGetValue(n, out var c)) { type = 2; a = c.Key; b = c.Value; }
                        else { type = 0; b = 65535; }
                        data.WriteByte((byte)type);
                        for (int s = 24; s >= 0; s -= 8) data.WriteByte((byte)(a >> s));
                        data.WriteByte((byte)(b >> 8)); data.WriteByte((byte)b);
                    }
                }
                t.SetName("Type", "XRef").Set("W", new CosArray(new object[] { 1L, 4L, 2L })).Set("Index", index);
                var body = CosFilters.Deflate(data.ToArray());
                t.SetName("Filter", "FlateDecode").Set("Length", (long)body.Length);
                w.Raw(self + " 0 obj\n"); w.Object(t, null, null); w.Raw("\nstream\n"); w.Bytes(body, 0, body.Length); w.Raw("\nendstream\nendobj");
            }
            w.Raw("\nstartxref\n" + (at - header) + "\n%%EOF\n");
        }
        private static IEnumerable<KeyValuePair<int, int>> Runs(IEnumerable<int> sorted)
        {
            int start = -1, n = 0;
            foreach (var k in sorted)
            {
                if (start >= 0 && k == start + n) { n++; continue; }
                if (start >= 0) yield return new KeyValuePair<int, int>(start, n);
                start = k; n = 1;
            }
            if (start >= 0) yield return new KeyValuePair<int, int>(start, n);
        }

        /// <summary>Original bytes untouched, followed by one section with the current version of every changed object.</summary>
        public void WriteIncremental(Stream dest)
        {
            Store.CopyTo(0, Store.BaseLength, dest);
            var w = new CosOutput(dest) { Base = Store.BaseLength };
            var entries = new SortedDictionary<int, long>();
            foreach (var kv in _xref.Where(k => k.Value != null && k.Value.LogLength > 0).OrderBy(k => k.Key).ToArray())
            {
                if (entries.Count == 0) w.Raw("\n");
                entries[kv.Key] = w.Position;
                var b = Store.ReadBytes(kv.Value.Offset, kv.Value.LogLength);
                w.Bytes(b, 0, b.Length);
            }
            if (entries.Count > 0) WriteXref(w, entries, Trailer, _next, _startXref, UsesXrefStream, _header);
            w.Flush();
        }

        public string HeaderVersion
        {
            get
            {
                var b = Store.ReadBytes(_header, 16);
                var v = Match(b, 0, "%PDF-") && b.Length >= 8 ? CosText.Latin1.GetString(b, 5, 3) : "1.7";
                var c = Name(Catalog, "Version");
                return c != null && string.CompareOrdinal(c, v) > 0 ? c : v;
            }
        }

        // ------------------------------------------------------------ page tree

        public static readonly string[] Inheritable = { "Resources", "MediaBox", "CropBox", "Rotate" };

        /// <summary>Object numbers of all pages in order. sound is false when the tree needs repair (loops, direct kids, wrong counts).</summary>
        public List<int> WalkPages(out bool sound)
        {
            var list = new List<int>(); var seen = new HashSet<int>(); bool ok = true;
            int Walk(CosRef r, int depth)
            {
                if (r == null || depth > 60 || !seen.Add(r.Num)) { ok = false; return 0; }
                if (!(Resolve(r) is CosDict d)) { ok = false; return 0; }
                var kids = Array(d, "Kids");
                if (kids == null) { list.Add(r.Num); return 1; }
                int n = 0;
                foreach (var k in kids.Items) n += Walk(k as CosRef, depth + 1);
                if (Int(d, "Count", -1) != n) ok = false;
                return n;
            }
            Walk(Catalog["Pages"] as CosRef, 0);
            sound = ok;
            return list;
        }

        public object Inherited(CosDict page, string key)
        {
            for (int i = 0; page != null && i < 60; i++) { var v = Get(page, key); if (v != null) return page[key]; page = Dict(page, "Parent"); }
            return null;
        }
    }

    /// <summary>Buffered PDF syntax writer.</summary>
    internal sealed class CosOutput
    {
        private readonly Stream _s; private readonly byte[] _b = new byte[32768]; private int _n; private long _written;
        /// <summary>Position of the first byte written, for offsets.</summary>
        public long Base;
        public CosOutput(Stream s) { _s = s; }
        public long Position => Base + _written + _n;
        public void Flush() { if (_n > 0) { _s.Write(_b, 0, _n); _written += _n; _n = 0; } }
        public void Byte(int c) { if (_n == _b.Length) Flush(); _b[_n++] = (byte)c; }
        public void Raw(string s) { foreach (var c in s) Byte(c); }
        public void Bytes(byte[] d, int off, int count)
        {
            if (count > _b.Length / 2) { Flush(); _s.Write(d, off, count); _written += count; return; }
            for (int i = 0; i < count; i++) Byte(d[off + i]);
        }

        public static string Number(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return "0";
            var s = v.ToString(Math.Abs(v) < 1e-3 ? "0.##########" : "0.######", System.Globalization.CultureInfo.InvariantCulture);
            return s == "-0" ? "0" : s;
        }

        public void Object(object o, Func<CosRef, object> map, Func<byte[], byte[]> enc)
        {
            switch (o)
            {
                case null: Raw("null"); break;
                case bool b: Raw(b ? "true" : "false"); break;
                case long l: Raw(l.ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
                case int i: Raw(i.ToString(System.Globalization.CultureInfo.InvariantCulture)); break;
                case double d: Raw(Number(d)); break;
                case float f: Raw(Number(f)); break;
                case CosName n: Name(n.Value); break;
                case CosString s: String(enc == null ? s.Bytes : enc(s.Bytes)); break;
                case CosRef r:
                    var m = map == null ? r : map(r);
                    if (m is CosRef mr) Raw(mr.Num + " " + mr.Gen + " R"); else Raw("null");
                    break;
                case CosArray a:
                    Byte('[');
                    for (int i = 0; i < a.Items.Count; i++) { if (i > 0) Byte(' '); Object(a.Items[i], map, enc); }
                    Byte(']');
                    break;
                case CosDict d:
                    Raw("<<");
                    foreach (var kv in d.Items) { Name(kv.Key); Byte(' '); Object(kv.Value, map, enc); }
                    Raw(">>");
                    break;
                case CosStream _: throw new InvalidOperationException("Streams must be indirect.");
                case CosKeyword k: Raw(k.Value); break;
                default: throw new InvalidOperationException("Not a PDF object: " + o.GetType().Name);
            }
        }
        private void Name(string n)
        {
            Byte('/');
            foreach (var c in n)
                if (c <= 32 || c >= 127 || c == '#' || CosLexer.IsDelim(c)) { Raw("#" + ((int)c).ToString("X2")); } else Byte(c);
        }
        private void String(byte[] b)
        {
            int odd = 0;
            foreach (var c in b) if (c < 32 || c > 126) odd++;
            if (odd * 4 > b.Length)
            {
                Byte('<'); const string H = "0123456789ABCDEF";
                foreach (var c in b) { Byte(H[c >> 4]); Byte(H[c & 15]); }
                Byte('>'); return;
            }
            Byte('(');
            foreach (var c in b)
            {
                if (c == '(' || c == ')' || c == '\\') { Byte('\\'); Byte(c); }
                else if (c == 13) Raw("\\r");
                else if (c == 10) Raw("\\n");
                else Byte(c);
            }
            Byte(')');
        }
    }
}
