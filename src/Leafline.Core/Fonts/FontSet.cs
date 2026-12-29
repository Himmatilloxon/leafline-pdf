using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Leafline.Core.Cos;

namespace Leafline.Core.Fonts
{
    internal struct FontFace
    {
        public string Family; public bool Bold, Italic;
        /// <summary>Accepts "Arial", "Arial Bold", "Arial,BoldItalic", "Helvetica-Oblique", "ABCDEF+Name-Bold"...</summary>
        public static FontFace Parse(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length > 7 && name[6] == '+') name = name.Substring(7);
            var s = new FontFace { Family = name.Length == 0 ? "Helvetica" : name };
            if (Standard(name) < 0 && SystemFont.Get(name, false, false) != null) return s;
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^(.*?)(?:[\s,\-]*(PSMT|PS|MT))?[\s,\-]+((?:bold|italic|oblique|regular|roman|normal|semi|demi|[\s,\-]|MT)+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            var tail = "";
            if (m.Success && m.Groups[1].Length > 0) { s.Family = m.Groups[1].Value.Trim(); tail = m.Groups[3].Value.ToLowerInvariant(); }
            else s.Family = System.Text.RegularExpressions.Regex.Replace(s.Family, "(PSMT|MT)$", "");
            s.Bold = tail.Contains("bold") || tail.Contains("demi"); s.Italic = tail.Contains("italic") || tail.Contains("oblique");
            if (Standard(s.Family) < 0 && SystemFont.Get(s.Family, false, false) == null)
            {
                // PostScript names have no spaces: "TimesNewRoman", "CourierNew", "SegoeUI"
                var spaced = System.Text.RegularExpressions.Regex.Replace(s.Family, "(?<=[a-z])(?=[A-Z])", " ");
                if (SystemFont.Get(spaced, false, false) != null) s.Family = spaced;
            }
            return s;
        }
        /// <summary>0 Helvetica, 1 Times, 2 Courier, otherwise -1.</summary>
        public static int Standard(string family)
        {
            switch ((family ?? "").ToLowerInvariant()) { case "helvetica": return 0; case "times": case "times-roman": return 1; case "courier": return 2; default: return -1; }
        }
        public static bool LooksSerif(string f) { f = (f ?? "").ToLowerInvariant(); return f.Contains("times") || f.Contains("serif") && !f.Contains("sans") || f.Contains("georgia") || f.Contains("garamond") || f.Contains("cambria") || f.Contains("roman"); }
        public static bool LooksMono(string f) { f = (f ?? "").ToLowerInvariant(); return f.Contains("courier") || f.Contains("mono") || f.Contains("consol"); }
    }

    /// <summary>Text in one font, ready to be shown.</summary>
    internal sealed class TextRun { public FontSet.Slot Font; public string Hex; public double Width; /* 1/1000 em */ public string Text; }
    internal sealed class TextLine { public readonly List<TextRun> Runs = new List<TextRun>(); public double Width; /* points */ }

    /// <summary>
    /// Fonts used by one edit. Latin text in the standard families is written without embedding; everything else uses subsets of
    /// installed fonts, chosen per character so that no script ends up as blanks.
    /// </summary>
    internal sealed class FontSet
    {
        internal sealed class Slot
        {
            public string Res; public CosRef Ref; public SystemFont Sys; public double[] Widths;    // Widths for standard fonts
            public readonly SortedDictionary<int, int> Glyphs = new SortedDictionary<int, int>();   // glyph -> code point
            public CosDict Dict;
        }
        private static readonly Encoding Ansi = Encoding.GetEncoding(1252, new EncoderExceptionFallback(), new DecoderReplacementFallback());
        private static readonly string[] Names =
        {
            "Helvetica", "Helvetica-Bold", "Helvetica-Oblique", "Helvetica-BoldOblique", "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic",
            "Courier", "Courier-Bold", "Courier-Oblique", "Courier-BoldOblique"
        };
        private readonly CosDocument _d; private readonly Dictionary<string, Slot> _slots = new Dictionary<string, Slot>();
        private readonly HashSet<Slot> _used = new HashSet<Slot>();
        private readonly string _prefix;
        // Object numbers grow with every edit, so names of different edits never clash on a page.
        /// <summary>Uses a single font for the whole text where one covers it, so that it stays one piece.</summary>
        public bool OneFont;
        public FontSet(CosDocument d) { _d = d; _prefix = "LF" + d.NextNumber.ToString("X") + "x"; }

        public static double[] StandardWidth(int family, bool bold, bool italic)
        {
            if (family == 2) return Enumerable.Repeat(600.0, 256).ToArray();
            return StandardWidths.Decode(family == 0 ? (bold ? StandardWidths.HelveticaBold : StandardWidths.Helvetica)
                : bold ? (italic ? StandardWidths.TimesBoldItalic : StandardWidths.TimesBold) : italic ? StandardWidths.TimesItalic : StandardWidths.Times);
        }

        private Slot StandardSlot(int family, bool bold, bool italic)
        {
            int i = family * 4 + (bold ? 1 : 0) + (italic ? 2 : 0);
            if (_slots.TryGetValue(Names[i], out var s)) return s;
            s = new Slot { Res = _prefix + _slots.Count, Widths = StandardWidth(family, bold, italic) };
            s.Dict = new CosDict().SetName("Type", "Font").SetName("Subtype", "Type1").SetName("BaseFont", Names[i]).SetName("Encoding", "WinAnsiEncoding");
            s.Ref = _d.Add(s.Dict);
            return _slots[Names[i]] = s;
        }
        private Slot SystemSlot(SystemFont f)
        {
            var key = "*" + f.Family + f.Bold + f.Italic;
            if (_slots.TryGetValue(key, out var s)) return s;
            s = new Slot { Res = _prefix + _slots.Count, Sys = f, Dict = new CosDict() };
            s.Ref = _d.Add(s.Dict);
            return _slots[key] = s;
        }

        private static readonly string[] Fallbacks =
        {
            "Arial", "Segoe UI", "Tahoma", "Segoe UI Symbol", "Microsoft YaHei", "SimSun", "Yu Gothic", "MS Gothic", "Malgun Gothic", "Microsoft JhengHei", "Nirmala UI",
            "Leelawadee UI", "Ebrima", "Gadugi", "Segoe UI Historic", "Cambria Math", "Segoe UI Emoji"
        };

        private static IEnumerable<string> Candidates(FontFace st, int std)
        {
            if (std < 0) yield return st.Family;
            if (std == 1 || std < 0 && FontFace.LooksSerif(st.Family)) yield return "Times New Roman";
            if (std == 2 || std < 0 && FontFace.LooksMono(st.Family)) yield return "Courier New";
            foreach (var f in Fallbacks) yield return f;
        }
        private static SystemFont FindFor(int cp, FontFace st, int std)
        {
            foreach (var n in Candidates(st, std))
            {
                var f = SystemFont.Get(n, st.Bold, st.Italic) ?? SystemFont.Get(n, false, false);
                if (f != null && f.Glyph(cp) != 0) return f;
            }
            return null;
        }

        private static bool Invisible(int cp) => cp < 32 || cp == 0x200B || cp == 0x200C || cp == 0x200D || cp == 0x2060 || cp == 0xFEFF || cp >= 0xFE00 && cp <= 0xFE0F || cp == 0xAD;

        /// <summary>Splits text into runs. Line breaks must already be removed.</summary>
        public List<TextRun> Shape(string text, string fontName) => Shape(text, FontFace.Parse(fontName));
        public List<TextRun> Shape(string text, FontFace st)
        {
            var r = new List<TextRun>();
            text = (text ?? "").Replace('\t', ' ');
            int std = FontFace.Standard(st.Family);
            if (std < 0 && SystemFont.Get(st.Family, false, false) == null) std = FontFace.LooksMono(st.Family) ? 2 : FontFace.LooksSerif(st.Family) ? 1 : 0;
            SystemFont one = null;
            if (OneFont)
            {
                var all = new List<int>(); for (int i = 0; i < text.Length; i++) { int c = char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? char.ConvertToUtf32(text[i], text[++i]) : text[i]; if (!Invisible(c)) all.Add(c); }
                bool Plain(int c) { try { return c < 0x10000 && Ansi.GetBytes(new[] { (char)c })[0] >= 32; } catch (EncoderFallbackException) { return false; } }
                if (std < 0 || !all.All(Plain)) one = Candidates(st, std).Select(n => SystemFont.Get(n, st.Bold, st.Italic) ?? SystemFont.Get(n, false, false)).FirstOrDefault(f => f != null && all.All(c => f.Glyph(c) != 0));
            }
            Slot cur = null; var hex = new StringBuilder(); var src = new StringBuilder(); double w = 0; SystemFont last = null;
            void Flush() { if (cur != null && hex.Length > 0) { r.Add(new TextRun { Font = cur, Hex = hex.ToString(), Width = w, Text = src.ToString() }); _used.Add(cur); } hex.Clear(); src.Clear(); w = 0; }
            for (int i = 0; i < text.Length; i++)
            {
                int cp = text[i];
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) cp = char.ConvertToUtf32(text[i], text[++i]);
                else if (char.IsSurrogate(text[i])) cp = 0xFFFD;
                if (Invisible(cp)) continue;
                int code = -1;
                if (std >= 0 && cp < 0x10000) { try { code = Ansi.GetBytes(new[] { (char)cp })[0]; } catch (EncoderFallbackException) { } }
                Slot s; int glyph = 0;
                if (one != null) { s = SystemSlot(one); glyph = one.Glyph(cp); }
                else if (code >= 32 && !(cp == ' ' && cur?.Sys != null)) s = StandardSlot(std, st.Bold, st.Italic);
                else
                {
                    // Stay in the previous font while it has the glyph; spaces never switch fonts.
                    var f = last != null && std >= 0 && last.Glyph(cp) != 0 ? last : FindFor(cp, st, std);
                    if (f == null && std >= 0) { s = StandardSlot(std, st.Bold, st.Italic); code = '?'; }
                    else
                    {
                        f = f ?? SystemFont.Get(st.Family, st.Bold, st.Italic) ?? SystemFont.Get(st.Family, false, false);
                        s = SystemSlot(f); glyph = f.Glyph(cp); last = f;
                    }
                }
                if (s != cur) { Flush(); cur = s; }
                if (s.Sys == null) { hex.Append(code.ToString("X2")); w += s.Widths[code]; }
                else { hex.Append(glyph.ToString("X4")); w += s.Sys.Width(glyph); if (!s.Glyphs.ContainsKey(glyph)) s.Glyphs[glyph] = cp; }
                src.Append(char.ConvertFromUtf32(cp));
            }
            Flush();
            return r;
        }

        public double Measure(string text, string fontName, double size) => Shape(text, fontName).Sum(x => x.Width) * size / 1000;

        /// <summary>Breaks text into lines that fit. width &lt;= 0 only breaks at line ends.</summary>
        public List<TextLine> Layout(string text, string fontName, double size, double width)
        {
            var st = FontFace.Parse(fontName); var lines = new List<TextLine>();
            double W(string s) => Shape(s, st).Sum(x => x.Width) * size / 1000;
            foreach (var para in (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (width <= 0) { lines.Add(Line(para, st, size)); continue; }
                var line = ""; double lw = 0;
                foreach (var word in Words(para))
                {
                    double ww = W(word), trimmed = word.EndsWith(" ") ? W(word.TrimEnd(' ')) : ww;
                    if (lw + trimmed <= width + .01) { line += word; lw += ww; continue; }
                    if (line.Length > 0) { lines.Add(Line(line.TrimEnd(' '), st, size)); line = ""; lw = 0; }
                    if (trimmed <= width) { line = word; lw = ww; continue; }
                    for (int i = 0; i < word.Length; i++)      // a word wider than the box
                    {
                        var ch = char.IsHighSurrogate(word[i]) && i + 1 < word.Length ? word.Substring(i++, 2) : word.Substring(i, 1);
                        double cw = W(ch);
                        if (lw + cw > width && line.Length > 0) { lines.Add(Line(line, st, size)); line = ""; lw = 0; }
                        line += ch; lw += cw;
                    }
                }
                lines.Add(Line(line.TrimEnd(' '), st, size));
            }
            return lines;
        }
        private TextLine Line(string s, FontFace st, double size) { var l = new TextLine(); l.Runs.AddRange(Shape(s, st)); l.Width = l.Runs.Sum(x => x.Width) * size / 1000; return l; }
        private static IEnumerable<string> Words(string p)
        {
            int s = 0;
            for (int i = 0; i < p.Length; i++)
            {
                bool cjk = p[i] >= 0x2E80 && p[i] < 0xAC00 || p[i] >= 0xFF00 && p[i] < 0xFFEF;
                if (p[i] == ' ' && (i + 1 >= p.Length || p[i + 1] != ' ') || cjk || p[i] == '-' && i > s) { yield return p.Substring(s, i + 1 - s); s = i + 1; }
            }
            if (s < p.Length) yield return p.Substring(s);
        }

        public const double LineHeight = 1.16, Ascent = 0.905;

        /// <summary>Text-showing operators for one line at a baseline position. Colour must be set by the caller.</summary>
        public static void Show(StringBuilder o, TextLine line, double size, double x, double y)
        {
            if (line.Runs.Count == 0) return;
            o.Append("BT ").Append(Mx.N(x)).Append(' ').Append(Mx.N(y)).Append(" Td ");
            Slot f = null;
            foreach (var r in line.Runs)
            {
                if (r.Font != f) { o.Append('/').Append(r.Font.Res).Append(' ').Append(Mx.N(size)).Append(" Tf "); f = r.Font; }
                o.Append('<').Append(r.Hex).Append("> Tj ");
            }
            o.Append("ET\n");
        }

        /// <summary>Font resources used since the last call.</summary>
        public CosDict TakeResources()
        {
            var d = new CosDict();
            foreach (var s in _used) d[s.Res] = s.Ref;
            _used.Clear();
            return d.Items.Count == 0 ? null : d;
        }

        /// <summary>Writes the font programs. Call once, after the last Shape.</summary>
        public void Finish()
        {
            foreach (var s in _slots.Values.Where(x => x.Sys != null && x.Dict.Items.Count == 0))
            {
                var f = s.Sys; double k = 1000.0 / f.UnitsPerEm;
                var tag = new StringBuilder(); int seed = s.Glyphs.Keys.Aggregate(17, (a, g) => unchecked(a * 31 + g));
                for (int i = 0; i < 6; i++) { tag.Append((char)('A' + Math.Abs(seed % 26))); seed = seed / 26 + i * 7919; }
                var name = tag + "+" + f.Family.Replace(" ", "") + (f.Bold || f.Italic ? "," + (f.Bold ? "Bold" : "") + (f.Italic ? "Italic" : "") : "");
                var prog = f.Subset(s.Glyphs.Keys);
                var file = CosStream.Flate(new CosDict().Set("Length1", (long)prog.Length), prog);
                var desc = new CosDict().SetName("Type", "FontDescriptor").SetName("FontName", name).Set("Flags", (long)(f.Italic ? 4 | 64 : 4))
                    .Set("FontBBox", CosArray.Of(f.BBox.Select(v => Math.Round(v * k)).ToArray())).Set("ItalicAngle", f.ItalicAngle).Set("Ascent", Math.Round(f.Ascent * k))
                    .Set("Descent", Math.Round(f.Descent * k)).Set("CapHeight", Math.Round(f.CapHeight * k)).Set("StemV", f.Bold ? 140L : 80L).Set("FontFile2", _d.Add(file));
                var w = new CosArray();
                foreach (var g in s.Glyphs.Keys) { w.Add((long)g); w.Add(CosArray.Of(Math.Round(f.Width(g), 2))); }
                var cid = new CosDict().SetName("Type", "Font").SetName("Subtype", "CIDFontType2").SetName("BaseFont", name).SetName("CIDToGIDMap", "Identity")
                    .Set("CIDSystemInfo", new CosDict().SetText("Registry", "Adobe").SetText("Ordering", "Identity").Set("Supplement", 0L))
                    .Set("FontDescriptor", _d.Add(desc)).Set("DW", 1000L).Set("W", w);
                s.Dict.SetName("Type", "Font").SetName("Subtype", "Type0").SetName("BaseFont", name).SetName("Encoding", "Identity-H")
                    .Set("DescendantFonts", new CosArray(new object[] { _d.Add(cid) })).Set("ToUnicode", _d.Add(CosStream.Flate(null, ToUnicode(s.Glyphs))));
                _d.Touch(s.Dict);
            }
        }

        internal static byte[] ToUnicode(IDictionary<int, int> glyphs)
        {
            var o = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n/CIDSystemInfo <</Registry (Adobe) /Ordering (UCS) /Supplement 0>> def\n" +
                "/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");
            var all = glyphs.ToArray();
            for (int i = 0; i < all.Length; i += 100)
            {
                int n = Math.Min(100, all.Length - i);
                o.Append(n).Append(" beginbfchar\n");
                for (int k = i; k < i + n; k++)
                {
                    o.Append('<').Append(all[k].Key.ToString("X4")).Append("> <");
                    foreach (var c in char.ConvertFromUtf32(all[k].Value)) o.Append(((int)c).ToString("X4"));
                    o.Append(">\n");
                }
                o.Append("endbfchar\n");
            }
            return CosText.Latin1.GetBytes(o.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n").ToString());
        }
    }
}
