using System;
using System.Collections.Generic;
using System.Linq;
using Leafline.Core.Cos;
using Leafline.Core.Fonts;

namespace Leafline.Core
{
    /// <summary>One character code of a string. Widths are in 1/1000 text units.</summary>
    internal struct Glyph
    {
        public int Code, Bytes; public double Width, Wy, Vx, Vy; public string Text;
        public bool IsSpace => Bytes == 1 && Code == 32;
    }

    /// <summary>Metrics and character mapping of a font dictionary: enough to know where each glyph lies.</summary>
    internal sealed class PdfFont
    {
        public string BaseFont = ""; public bool Vertical, Type3, Composite, Embedded;
        /// <summary>False when the widths are guesses. Such text is only ever removed as a whole.</summary>
        public bool Exact = true;
        public double Ascent = 900, Descent = -220;
        /// <summary>Codes seen in use, which are therefore known to have a glyph.</summary>
        public readonly Dictionary<string, Glyph> Seen = new Dictionary<string, Glyph>();
        private readonly double[] _widths = new double[256]; private readonly string[] _text = new string[256]; private int _first, _last = 255; private bool _simpleMapped;
        private CMap _code, _uni; private readonly Dictionary<int, double> _w = new Dictionary<int, double>(); private readonly Dictionary<int, double[]> _w2 = new Dictionary<int, double[]>();
        private double _dw = 1000, _dv = 880, _dw1 = -1000; private string _predefined;

        public bool IsSubset => BaseFont.Length > 7 && BaseFont[6] == '+';
        public string Name => IsSubset ? BaseFont.Substring(7) : BaseFont;

        public static PdfFont Load(CosDocument d, CosDict f)
        {
            var r = new PdfFont { BaseFont = d.Name(f, "BaseFont") ?? "" };
            var uni = d.Stream(f, "ToUnicode"); if (uni != null) r._uni = CMap.Parse(d, uni, 0);
            var sub = d.Name(f, "Subtype");
            if (sub == "Type0") r.LoadComposite(d, f); else r.LoadSimple(d, f, sub);
            return r;
        }

        private void Descriptor(CosDocument d, CosDict desc)
        {
            if (desc == null) return;
            Embedded = desc.Has("FontFile") || desc.Has("FontFile2") || desc.Has("FontFile3");
            double a = d.Num(desc, "Ascent"), b = d.Num(desc, "Descent"); if (b > 0) b = -b;
            if (a >= 400 && a <= 1400) Ascent = a; if (b <= -50 && b >= -700) Descent = b;
        }

        private void LoadSimple(CosDocument d, CosDict f, string sub)
        {
            var desc = d.Dict(f, "FontDescriptor"); Descriptor(d, desc);
            double scale = 1;
            if (sub == "Type3")
            {
                Type3 = Embedded = true; var m = Mx.From(d.Nums(f, "FontMatrix")); scale = Math.Abs(m.A) > 0 ? m.A * 1000 : 1;
                var bb = Box.From(d.Nums(f, "FontBBox")); if (!bb.IsEmpty && bb.H > 0) { Ascent = Math.Max(200, bb.Y1 * Math.Abs(m.D) * 1000); Descent = Math.Min(0, bb.Y0 * Math.Abs(m.D) * 1000); }
            }
            var st = FontFace.Parse(Name); int std = FontFace.Standard(st.Family);
            var w = d.Nums(f, "Widths"); double missing = d.Num(desc, "MissingWidth");
            if (w != null)
            {
                _first = d.Int(f, "FirstChar"); _last = Math.Min(255, _first + w.Length - 1);
                for (int i = 0; i < 256; i++) _widths[i] = (i >= _first && i <= _last ? w[i - _first] : missing) * scale;
            }
            else
            {
                Array.Copy(FontSet.StandardWidth(std < 0 ? 0 : std, st.Bold, st.Italic), _widths, 256);
                if (Name == "Symbol") Array.Copy(StandardWidths.Decode(StandardWidths.Symbol), _widths, 256); else if (Name == "ZapfDingbats") Array.Copy(StandardWidths.Decode(StandardWidths.Dingbats), _widths, 256);
                else if (std < 0) Exact = false;
            }
            var enc = d.Get(f, "Encoding"); var ed = enc as CosDict; var bn = (enc as CosName)?.Value ?? d.Name(ed, "BaseEncoding");
            bool symbolic = (d.Int(desc, "Flags") & 4) != 0;
            string[] t = null;
            if (bn == "WinAnsiEncoding") t = Encodings.WinAnsi(); else if (bn == "MacRomanEncoding") t = Encodings.MacRoman();
            else if (Name != "Symbol" && Name != "ZapfDingbats" && !Type3 && !(symbolic && Embedded && _uni == null && ed == null)) t = sub == "TrueType" ? Encodings.WinAnsi() : Encodings.Standard();
            if (t != null) { Array.Copy(t, _text, 256); _simpleMapped = true; }
            if (d.Array(ed, "Differences") is CosArray diff)
            {
                int c = 0;
                foreach (var x in diff.Items) { var o = d.Resolve(x); if (o is CosName n) { if (c >= 0 && c < 256) _text[c] = Encodings.FromName(n.Value); c++; } else c = CosDocument.ToInt(o); }
            }
        }

        private void LoadComposite(CosDocument d, CosDict f)
        {
            Composite = true;
            var enc = d.Get(f, "Encoding");
            if (enc is CosStream es) { _code = CMap.Parse(d, es, 0); Vertical = _code.Vertical; }
            else
            {
                var n = (enc as CosName)?.Value ?? "Identity-H";
                Vertical = n.EndsWith("-V", StringComparison.Ordinal) || n == "V";
                if (!n.StartsWith("Identity", StringComparison.Ordinal)) { _predefined = n; Exact = false; }
            }
            var c = d.Resolve(d.Array(f, "DescendantFonts")?[0]) as CosDict; if (c == null) { Exact = false; return; }
            if (BaseFont.Length == 0) BaseFont = d.Name(c, "BaseFont") ?? "";
            Descriptor(d, d.Dict(c, "FontDescriptor"));
            _dw = d.Num(c, "DW", 1000);
            var a = d.Array(c, "W");
            for (int i = 0; a != null && i + 1 < a.Count;)
            {
                int first = CosDocument.ToInt(d.Resolve(a[i])); var second = d.Resolve(a[i + 1]);
                if (second is CosArray l) { var v = d.Nums(l); for (int k = 0; k < v.Length; k++) _w[first + k] = v[k]; i += 2; }
                else { double w = CosDocument.ToNum(d.Resolve(a[i + 2])); for (int k = first, e = Math.Min(CosDocument.ToInt(second), first + 70000); k <= e; k++) _w[k] = w; i += 3; }
            }
            var dw2 = d.Nums(c, "DW2"); if (dw2 != null && dw2.Length >= 2) { _dv = dw2[0]; _dw1 = dw2[1]; }
            a = Vertical ? d.Array(c, "W2") : null;
            for (int i = 0; a != null && i + 1 < a.Count;)
            {
                int first = CosDocument.ToInt(d.Resolve(a[i])); var second = d.Resolve(a[i + 1]);
                if (second is CosArray l) { var v = d.Nums(l); for (int k = 0; k + 2 < v.Length; k += 3) _w2[first + k / 3] = new[] { v[k], v[k + 1], v[k + 2] }; i += 2; }
                else { var v = new[] { CosDocument.ToNum(d.Resolve(a[i + 2])), CosDocument.ToNum(d.Resolve(a[i + 3])), CosDocument.ToNum(d.Resolve(a[i + 4])) }; for (int k = first, e = Math.Min(CosDocument.ToInt(second), first + 70000); k <= e; k++) _w2[k] = v; i += 5; }
            }
        }

        public List<Glyph> Decode(byte[] s)
        {
            var r = new List<Glyph>(s.Length);
            if (!Composite) { foreach (var c in s) r.Add(new Glyph { Code = c, Bytes = 1, Width = _widths[c], Text = _uni?.Text(c) ?? _text[c] }); return r; }
            for (int i = 0; i < s.Length;)
            {
                int n = Math.Min(s.Length - i, _code != null ? _code.Length(s, i) : _predefined != null ? PredefinedLength(s, i) : 2), code = 0;
                for (int k = 0; k < n; k++) code = code << 8 | s[i + k];
                int cid = _code != null ? _code.Cid(code) : code; if (cid < 0) cid = 0;
                var g = new Glyph { Code = code, Bytes = n, Text = _uni?.Text(code) };
                if (g.Text == null && _predefined != null && n == 2 && (_predefined.Contains("UCS2") || _predefined.Contains("UTF16")) && (code < 0xD800 || code > 0xDFFF)) g.Text = ((char)code).ToString();
                g.Width = _predefined != null ? n == 1 ? _dw / 2 : _dw : _w.TryGetValue(cid, out var w) ? w : _dw;
                if (Vertical) { if (_w2.TryGetValue(cid, out var v)) { g.Wy = v[0]; g.Vx = v[1]; g.Vy = v[2]; } else { g.Wy = _dw1; g.Vx = g.Width / 2; g.Vy = _dv; } }
                r.Add(g); i += n;
            }
            return r;
        }
        private int PredefinedLength(byte[] s, int i)
        {
            var n = _predefined; int c = s[i];
            if (n.Contains("UTF32")) return 4; if (n.Contains("UCS2") || n.Contains("UTF16") || n == "H" || n == "V" || n.StartsWith("GB-", StringComparison.Ordinal) || n.StartsWith("Ext-", StringComparison.Ordinal) || n.StartsWith("Add-", StringComparison.Ordinal)) return 2;
            if (n.Contains("RKSJ")) return c >= 0x81 && c <= 0x9F || c >= 0xE0 && c <= 0xFC ? 2 : 1;
            return c >= 0x81 && c <= 0xFE ? 2 : 1;
        }

        /// <summary>Codes for a text, or null when a character is not known to exist in the font. A missing space becomes a gap (null entry).</summary>
        public List<Glyph?> Encode(string text)
        {
            var map = new Dictionary<string, Glyph>(Seen);
            void Put(string t, Glyph g) { if (!string.IsNullOrEmpty(t) && !map.ContainsKey(t)) map[t] = g; }
            if (!Composite)
            {
                if (!IsSubset && !Type3 && (_simpleMapped || _uni != null)) for (int c = _first; c <= _last; c++) if (_widths[c] > 0) Put(_uni?.Text(c) ?? _text[c], new Glyph { Code = c, Bytes = 1, Width = _widths[c] });
            }
            else if (_predefined == null && _uni != null && !_uni.Wide)
                foreach (var kv in _uni.Entries) { int cid = _code?.Cid(kv.Key) ?? kv.Key; Put(kv.Value, new Glyph { Code = kv.Key, Bytes = _code == null ? 2 : _code.ByteLength(kv.Key), Width = _w.TryGetValue(cid, out var w) ? w : _dw }); }
            var r = new List<Glyph?>();
            for (int i = 0; i < text.Length; i++)
            {
                var ch = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? text.Substring(i++, 2) : text.Substring(i, 1);
                if (map.TryGetValue(ch, out var g)) r.Add(g); else if (ch == " ") r.Add(null); else return null;
            }
            return r;
        }
    }

    /// <summary>Embedded character map: code lengths, CIDs and Unicode values.</summary>
    internal sealed class CMap
    {
        private struct Span { public int Bytes; public uint Lo, Hi; }
        private struct Range { public int Lo, Hi, Cid; }
        private readonly List<Span> _spaces = new List<Span>(); private readonly Dictionary<int, int> _cid = new Dictionary<int, int>(); private readonly List<Range> _ranges = new List<Range>();
        public readonly Dictionary<int, string> Entries = new Dictionary<int, string>(); public bool Vertical, Wide; private bool _identity;

        public string Text(int code) => Entries.TryGetValue(code, out var t) ? t : null;
        public int Cid(int code)
        {
            if (_cid.TryGetValue(code, out int c)) return c;
            foreach (var r in _ranges) if (code >= r.Lo && code <= r.Hi) return r.Cid + code - r.Lo;
            return _identity ? code : 0;
        }
        public int ByteLength(int code) { foreach (var s in _spaces) if ((uint)code >= s.Lo && (uint)code <= s.Hi) return s.Bytes; return 2; }
        public int Length(byte[] b, int at)
        {
            foreach (var s in _spaces)
            {
                if (at + s.Bytes > b.Length) continue;
                bool ok = true;
                for (int k = 0; k < s.Bytes && ok; k++) { int sh = 8 * (s.Bytes - 1 - k), v = b[at + k]; ok = v >= (int)(s.Lo >> sh & 255) && v <= (int)(s.Hi >> sh & 255); }
                if (ok) return s.Bytes;
            }
            return _spaces.Count == 0 ? 2 : _spaces.Min(s => s.Bytes);
        }

        public static CMap Parse(CosDocument d, CosStream s, int depth)
        {
            var m = new CMap();
            if (d.Int(s.Dict, "WMode") == 1) m.Vertical = true;
            var use = d.Get(s.Dict, "UseCMap");
            if (use is CosStream us && depth < 5) { var b = Parse(d, us, depth + 1); m._spaces.AddRange(b._spaces); m._ranges.AddRange(b._ranges); foreach (var kv in b._cid) m._cid[kv.Key] = kv.Value; m._identity = b._identity; }
            else if (use is CosName un && un.Value.StartsWith("Identity", StringComparison.Ordinal)) { m._identity = true; m._spaces.Add(new Span { Bytes = 2, Lo = 0, Hi = 0xFFFF }); }
            var data = d.Decode(s); var lx = new CosLexer(data, 0, data.Length, false); var args = new List<object>();
            int N(object o) { int v = 0; if (o is CosString x) foreach (var c in x.Bytes.Take(4)) v = v << 8 | c; return v; }
            string U(object o)
            {
                if (!(o is CosString x) || x.Bytes.Length == 0) return null;
                var t = x.Bytes.Length == 1 ? ((char)x.Bytes[0]).ToString() : System.Text.Encoding.BigEndianUnicode.GetString(x.Bytes, 0, x.Bytes.Length & ~1);
                return t == "\0" ? null : t;
            }
            string Next(string t, int by)
            {
                if (string.IsNullOrEmpty(t)) return null;
                if (t.Length >= 2 && char.IsLowSurrogate(t[t.Length - 1]) && char.IsHighSurrogate(t[t.Length - 2])) { int cp = char.ConvertToUtf32(t[t.Length - 2], t[t.Length - 1]) + by; return cp < 0x110000 ? t.Substring(0, t.Length - 2) + char.ConvertFromUtf32(cp) : null; }
                return t.Substring(0, t.Length - 1) + (char)(t[t.Length - 1] + by);
            }
            for (object o; (o = lx.Read()) != CosLexer.Eof;)
            {
                if (!(o is CosKeyword k)) { args.Add(o); continue; }
                switch (k.Value)
                {
                    case "endcodespacerange": for (int i = 0; i + 1 < args.Count; i += 2) if (args[i] is CosString a && a.Bytes.Length >= 1 && a.Bytes.Length <= 4) m._spaces.Add(new Span { Bytes = a.Bytes.Length, Lo = (uint)N(a), Hi = (uint)N(args[i + 1]) }); break;
                    case "endcidchar": for (int i = 0; i + 1 < args.Count; i += 2) m._cid[N(args[i])] = CosDocument.ToInt(args[i + 1]); break;
                    case "endcidrange": for (int i = 0; i + 2 < args.Count; i += 3) m._ranges.Add(new Range { Lo = N(args[i]), Hi = N(args[i + 1]), Cid = CosDocument.ToInt(args[i + 2]) }); break;
                    case "endbfchar": for (int i = 0; i + 1 < args.Count; i += 2) if (U(args[i + 1]) is string t) m.Entries[N(args[i])] = t; break;
                    case "endbfrange":
                        for (int i = 0; i + 2 < args.Count; i += 3)
                        {
                            int lo = N(args[i]), hi = N(args[i + 1]); if (hi - lo > 1024) m.Wide = true;
                            if (args[i + 2] is CosArray l) { for (int c = lo; c <= hi && c - lo < l.Count; c++) if (U(l[c - lo]) is string t) m.Entries[c] = t; }
                            else { var b = U(args[i + 2]); for (int c = lo; c <= hi && c - lo < 65536 && m.Entries.Count < 200000; c++) if (Next(b, c - lo) is string t) m.Entries[c] = t; }
                        }
                        break;
                    case "def": if (args.Count >= 2 && (args[args.Count - 2] as CosName)?.Value == "WMode") m.Vertical = CosDocument.ToInt(args[args.Count - 1]) == 1; break;
                }
                args.Clear();
            }
            return m;
        }
    }
}
