using System;
using System.Collections.Generic;
using System.Globalization;

namespace Leafline.Core.Cos
{
    /// <summary>Tokeniser and object parser for files, object streams and content streams.</summary>
    internal sealed class CosLexer
    {
        public static readonly object EndArray = new object(), EndDict = new object(), Eof = new object();
        private readonly byte[] _b; private readonly int _end;
        public int Pos;
        /// <summary>Set when parsing touched the end of the buffer, so the result may be incomplete.</summary>
        public bool HitEnd;
        private readonly bool _refs;
        private readonly Func<byte[], byte[]> _decrypt;
        private int _depth;

        public CosLexer(byte[] b, int pos, int end, bool refs, Func<byte[], byte[]> decrypt = null)
        {
            _b = b; Pos = pos; _end = Math.Min(end, b.Length); _refs = refs; _decrypt = decrypt;
        }

        public static bool IsWhite(int c) => c == 32 || c == 10 || c == 13 || c == 9 || c == 12 || c == 0;
        public static bool IsDelim(int c) => c == '(' || c == ')' || c == '<' || c == '>' || c == '[' || c == ']' || c == '{' || c == '}' || c == '/' || c == '%';
        public int End => _end;

        public void SkipWhite()
        {
            while (Pos < _end)
            {
                int c = _b[Pos];
                if (IsWhite(c)) Pos++;
                else if (c == '%') { while (Pos < _end && _b[Pos] != 10 && _b[Pos] != 13) Pos++; }
                else return;
            }
            HitEnd = true;
        }

        /// <summary>Next object, a CosKeyword, or one of the markers.</summary>
        public object Read()
        {
            SkipWhite();
            if (Pos >= _end) return Eof;
            int c = _b[Pos];
            switch (c)
            {
                case '/': return ReadName();
                case '(': return Str(ReadLiteral());
                case '[': Pos++; return ReadArray();
                case ']': Pos++; return EndArray;
                case '<':
                    if (Pos + 1 < _end && _b[Pos + 1] == '<') { Pos += 2; return ReadDict(); }
                    return Str(ReadHex());
                case '>':
                    if (Pos + 1 < _end && _b[Pos + 1] == '>') { Pos += 2; return EndDict; }
                    Pos++; return Read();
                case '{': case '}': case ')': Pos++; return new CosKeyword(((char)c).ToString());
            }
            if (c >= '0' && c <= '9' || c == '+' || c == '-' || c == '.') return ReadNumber();
            int s = Pos;
            while (Pos < _end && !IsWhite(_b[Pos]) && !IsDelim(_b[Pos])) Pos++;
            if (Pos >= _end) HitEnd = true;
            var w = CosText.Latin1.GetString(_b, s, Pos - s);
            if (w == "true") return true;
            if (w == "false") return false;
            if (w == "null") return null;
            return new CosKeyword(w);
        }

        private object Str(byte[] b) => new CosString(_decrypt == null ? b : _decrypt(b));

        private object ReadNumber()
        {
            int s = Pos;
            bool neg = false, real = false; long i = 0; double f = 0, scale = 1; int digits = 0;
            while (Pos < _end && (_b[Pos] == '+' || _b[Pos] == '-')) { if (_b[Pos] == '-') neg = true; Pos++; }
            for (; Pos < _end; Pos++)
            {
                int c = _b[Pos];
                if (c >= '0' && c <= '9')
                {
                    digits++;
                    if (real) { scale /= 10; f += (c - '0') * scale; }
                    else if (i < long.MaxValue / 20) i = i * 10 + (c - '0');
                    else { real = true; f = double.MaxValue; }
                }
                else if (c == '.' && !real) real = true;
                else if (c == '-') { while (Pos < _end && !IsWhite(_b[Pos]) && !IsDelim(_b[Pos])) Pos++; break; }   // "12-34" garbage
                else break;
            }
            if (Pos >= _end) HitEnd = true;
            if (Pos == s) { Pos++; return 0L; }
            if (Pos < _end && !IsWhite(_b[Pos]) && !IsDelim(_b[Pos]))
            {
                if (digits == 0)
                {
                    while (Pos < _end && !IsWhite(_b[Pos]) && !IsDelim(_b[Pos])) Pos++;
                    return new CosKeyword(CosText.Latin1.GetString(_b, s, Pos - s));
                }
                if ((_b[Pos] | 32) == 'e')   // not legal PDF, but written by some producers
                {
                    int e = Pos;
                    while (e < _end && !IsWhite(_b[e]) && !IsDelim(_b[e])) e++;
                    if (double.TryParse(CosText.Latin1.GetString(_b, s, e - s), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) { Pos = e; return x; }
                }
            }
            if (real)
            {
                if (f == double.MaxValue) return neg ? -1e30 : 1e30;
                double v;
                if (Pos - s < 28 && double.TryParse(CosText.Latin1.GetString(_b, s, Pos - s), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
                v = i + f; return neg ? -v : v;
            }
            if (_refs && !neg && i > 0 && i <= int.MaxValue && digits <= 10)
            {
                int save = Pos;
                int p = Pos;
                while (p < _end && IsWhite(_b[p])) p++;
                int g = 0, gd = 0;
                while (p < _end && _b[p] >= '0' && _b[p] <= '9' && gd < 6) { g = g * 10 + _b[p] - '0'; p++; gd++; }
                if (gd > 0)
                {
                    int q = p;
                    while (p < _end && IsWhite(_b[p])) p++;
                    if (p > q && p < _end && _b[p] == 'R' && (p + 1 >= _end || IsWhite(_b[p + 1]) || IsDelim(_b[p + 1]))) { Pos = p + 1; return new CosRef((int)i, g); }
                }
                if (p >= _end) HitEnd = true;
                Pos = save;
            }
            return neg ? -i : i;
        }

        private CosName ReadName()
        {
            Pos++;
            int s = Pos; bool esc = false;
            while (Pos < _end && !IsWhite(_b[Pos]) && !IsDelim(_b[Pos])) { if (_b[Pos] == '#') esc = true; Pos++; }
            if (Pos >= _end) HitEnd = true;
            var n = CosText.Latin1.GetString(_b, s, Pos - s);
            if (esc)
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < n.Length; i++)
                {
                    int h, l;
                    if (n[i] == '#' && i + 2 < n.Length + 0 && (h = Hex(n[i + 1])) >= 0 && (l = Hex(n[i + 2])) >= 0) { sb.Append((char)(h * 16 + l)); i += 2; }
                    else sb.Append(n[i]);
                }
                n = sb.ToString();
            }
            return new CosName(n);
        }
        private static int Hex(int c) => c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

        private byte[] ReadLiteral()
        {
            var o = new List<byte>(); int depth = 1;
            Pos++;
            while (Pos < _end)
            {
                int c = _b[Pos++];
                if (c == '(') { depth++; o.Add((byte)c); }
                else if (c == ')') { if (--depth == 0) return o.ToArray(); o.Add((byte)c); }
                else if (c == '\\')
                {
                    if (Pos >= _end) break;
                    c = _b[Pos++];
                    switch (c)
                    {
                        case 'n': o.Add(10); break; case 'r': o.Add(13); break; case 't': o.Add(9); break;
                        case 'b': o.Add(8); break; case 'f': o.Add(12); break;
                        case 13: if (Pos < _end && _b[Pos] == 10) Pos++; break;
                        case 10: break;
                        default:
                            if (c >= '0' && c <= '7')
                            {
                                int v = c - '0';
                                for (int i = 0; i < 2 && Pos < _end && _b[Pos] >= '0' && _b[Pos] <= '7'; i++) v = v * 8 + _b[Pos++] - '0';
                                o.Add((byte)v);
                            }
                            else o.Add((byte)c);
                            break;
                    }
                }
                else o.Add((byte)c);    // raw line ends are kept: they are often sloppy binary data
            }
            HitEnd = true;
            return o.ToArray();
        }

        private byte[] ReadHex()
        {
            var o = new List<byte>(); int hi = -1;
            Pos++;
            while (Pos < _end)
            {
                int c = _b[Pos++];
                if (c == '>') { if (hi >= 0) o.Add((byte)(hi * 16)); return o.ToArray(); }
                int h = Hex(c);
                if (h < 0) continue;
                if (hi < 0) hi = h; else { o.Add((byte)(hi * 16 + h)); hi = -1; }
            }
            HitEnd = true;
            return o.ToArray();
        }

        private CosArray ReadArray()
        {
            if (++_depth > 200) throw new CosDamagedException("Objects are nested too deeply.");
            var a = new CosArray();
            while (true)
            {
                var o = Read();
                if (o == EndArray || o == Eof) break;
                if (o == EndDict) { Pos -= 2; break; }
                if (o is CosKeyword k) { if (k.Value == "endobj" || k.Value == "endstream") { Pos -= k.Value.Length; break; } continue; }
                a.Items.Add(o);
            }
            _depth--;
            return a;
        }

        private CosDict ReadDict()
        {
            if (++_depth > 200) throw new CosDamagedException("Objects are nested too deeply.");
            var d = new CosDict();
            while (true)
            {
                var k = Read();
                if (k == EndDict || k == Eof) break;
                if (k is CosKeyword kw && (kw.Value == "endobj" || kw.Value == "stream" || kw.Value == "ID")) { Pos -= kw.Value.Length; break; }
                if (!(k is CosName name)) continue;
                var v = Read();
                if (v == EndDict || v == Eof) break;
                if (v == EndArray || v is CosKeyword) continue;
                if (v != null) d.Items[name.Value] = v;
            }
            _depth--;
            return d;
        }
    }
}
