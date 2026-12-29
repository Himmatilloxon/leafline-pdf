using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Leafline.Core.Cos
{
    /// <summary>The file structure cannot be trusted; the document must be rebuilt before it is edited.</summary>
    internal sealed class CosDamagedException : Exception { public CosDamagedException(string m) : base(m) { } }

    // PDF objects are represented as: null, bool, long, double, CosName, CosString, CosRef, CosArray, CosDict, CosStream.
    internal sealed class CosName : IEquatable<CosName>
    {
        public readonly string Value;
        public CosName(string v) { Value = v; }
        public bool Equals(CosName o) => o != null && o.Value == Value;
        public override bool Equals(object o) => Equals(o as CosName);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => "/" + Value;
    }
    internal sealed class CosString
    {
        public readonly byte[] Bytes;
        public CosString(byte[] b) { Bytes = b; }
        public CosString(string text) { Bytes = CosText.Encode(text); }
        public string Text => CosText.Decode(Bytes);
    }
    internal sealed class CosRef : IEquatable<CosRef>
    {
        public readonly int Num, Gen;
        public CosRef(int n, int g = 0) { Num = n; Gen = g; }
        public bool Equals(CosRef o) => o != null && o.Num == Num;
        public override bool Equals(object o) => Equals(o as CosRef);
        public override int GetHashCode() => Num;
    }
    internal sealed class CosKeyword { public readonly string Value; public CosKeyword(string v) { Value = v; } }

    internal abstract class CosContainer { /// <summary>Number of the indirect object this belongs to; 0 when not stored yet.</summary>
        public int Owner; }

    internal sealed class CosArray : CosContainer
    {
        public readonly List<object> Items;
        public CosArray() { Items = new List<object>(); }
        public CosArray(IEnumerable<object> items) { Items = new List<object>(items); }
        public static CosArray Of(params double[] v) { var a = new CosArray(); foreach (var d in v) a.Items.Add(d); return a; }
        public static CosArray Of(System.Drawing.RectangleF r) => Of(r.Left, r.Top, r.Right, r.Bottom);
        public int Count => Items.Count;
        public object this[int i] { get => i >= 0 && i < Items.Count ? Items[i] : null; set => Items[i] = value; }
        public void Add(object o) => Items.Add(o);
    }

    internal sealed class CosDict : CosContainer
    {
        public readonly Dictionary<string, object> Items = new Dictionary<string, object>(8);
        public object this[string key]
        {
            get => Items.TryGetValue(key, out var v) ? v : null;
            set { if (value == null) Items.Remove(key); else Items[key] = value; }
        }
        public bool Has(string key) => Items.ContainsKey(key);
        /// <summary>Adds all entries of another dictionary.</summary>
        public CosDict With(CosDict o) { if (o != null) foreach (var kv in o.Items) Items[kv.Key] = kv.Value; return this; }
        public CosDict Set(string key, object value) { this[key] = value; return this; }
        public CosDict SetName(string key, string name) { this[key] = name == null ? null : new CosName(name); return this; }
        public CosDict SetText(string key, string text) { this[key] = text == null ? null : new CosString(text); return this; }
    }

    internal sealed class CosStream : CosContainer
    {
        public readonly CosDict Dict;
        /// <summary>Encoded bytes held in memory, or null when they live in the store at Offset.</summary>
        public byte[] Raw;
        /// <summary>Delivers the encoded bytes on demand, for streams copied from another document.</summary>
        public System.Func<byte[]> Source;
        public long Offset; public int Length;
        public bool Encrypted; public int CryptNum, CryptGen;     // how the stored bytes are protected
        public CosStream(CosDict d) { Dict = d; }
        public static CosStream Flate(CosDict d, byte[] data)
        {
            d = d ?? new CosDict();
            d["Filter"] = new CosName("FlateDecode"); d["DecodeParms"] = null;
            return new CosStream(d) { Raw = CosFilters.Deflate(data) };
        }
    }

    internal static class CosText
    {
        public static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        // PDFDocEncoding differs from Latin-1 in 0x18-0x1F and 0x80-0x9F.
        private const string Low = "\u02D8\u02C7\u02C6\u02D9\u02DD\u02DB\u02DA\u02DC";
        private const string High = "\u2022\u2020\u2021\u2026\u2014\u2013\u0192\u2044\u2039\u203A\u2212\u2030\u201E\u201C\u201D\u2018\u2019\u201A\u2122\uFB01\uFB02\u0141\u0152\u0160\u0178\u017D\u0131\u0142\u0153\u0161\u017E\uFFFD\u20AC";

        public static string Decode(byte[] b)
        {
            if (b == null) return "";
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return StripLang(Encoding.BigEndianUnicode.GetString(b, 2, (b.Length - 2) & ~1));
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return StripLang(Encoding.Unicode.GetString(b, 2, (b.Length - 2) & ~1));
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            var sb = new StringBuilder(b.Length);
            foreach (var c in b)
                sb.Append(c >= 0x18 && c < 0x20 ? Low[c - 0x18] : c >= 0x80 && c <= 0xA0 ? High[c - 0x80] : (char)c);
            return sb.ToString();
        }
        private static string StripLang(string s)
        {
            int i;
            while ((i = s.IndexOf('\u001b')) >= 0)
            {
                int j = s.IndexOf('\u001b', i + 1);
                s = j < 0 ? s.Remove(i, 1) : s.Remove(i, j - i + 1);
            }
            return s;
        }
        public static byte[] Encode(string s)
        {
            s = s ?? "";
            bool simple = true;
            foreach (var c in s) if (!(c >= 0x20 && c < 0x7F || c >= 0xA1 && c <= 0xFF && c != 0xAD || c == '\n' || c == '\r' || c == '\t')) { simple = false; break; }
            if (simple && !(s.Length > 1 && (s[0] == 0xFE || s[0] == 0xFF || s[0] == 0xEF))) return Latin1.GetBytes(s);
            var b = new byte[2 + s.Length * 2];
            b[0] = 0xFE; b[1] = 0xFF;
            Encoding.BigEndianUnicode.GetBytes(s, 0, s.Length, b, 2);
            return b;
        }

        public static string Date(DateTime t)
        {
            var o = TimeZoneInfo.Local.GetUtcOffset(t);
            return "D:" + t.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + (o < TimeSpan.Zero ? "-" : "+") + o.ToString("hh\\'mm\\'", CultureInfo.InvariantCulture);
        }
        /// <summary>PDF date to local time, or null.</summary>
        public static DateTime? ParseDate(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            if (s.StartsWith("D:", StringComparison.Ordinal)) s = s.Substring(2);
            int n = 0;
            while (n < s.Length && n < 14 && s[n] >= '0' && s[n] <= '9') n++;
            if (n < 4) return null;
            int P(int at, int len, int def) => at + len <= n ? int.Parse(s.Substring(at, len), CultureInfo.InvariantCulture) : def;
            try
            {
                var t = new DateTime(P(0, 4, 1), P(4, 2, 1), P(6, 2, 1), P(8, 2, 0), P(10, 2, 0), Math.Min(59, P(12, 2, 0)), DateTimeKind.Unspecified);
                var rest = s.Substring(n);
                if (rest.Length == 0) return DateTime.SpecifyKind(t, DateTimeKind.Local);
                if (rest[0] == 'Z') return DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
                if (rest[0] != '+' && rest[0] != '-') return DateTime.SpecifyKind(t, DateTimeKind.Local);
                var z = rest.Substring(1).Replace("'", "").Replace(":", "");
                int hh = z.Length >= 2 ? int.Parse(z.Substring(0, 2), CultureInfo.InvariantCulture) : 0;
                int mm = z.Length >= 4 ? int.Parse(z.Substring(2, 2), CultureInfo.InvariantCulture) : 0;
                var off = new TimeSpan(hh, mm, 0);
                return DateTime.SpecifyKind(rest[0] == '+' ? t - off : t + off, DateTimeKind.Utc).ToLocalTime();
            }
            catch (Exception) { return null; }
        }
    }
}
