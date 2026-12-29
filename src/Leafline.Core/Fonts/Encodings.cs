using System;
using System.Collections.Generic;
using System.Text;

namespace Leafline.Core.Fonts
{
    /// <summary>Character sets of simple fonts and the usual glyph names.</summary>
    internal static class Encodings
    {
        // code point (hex) : names
        private const string Names =
            "20:space 21:exclam 22:quotedbl 23:numbersign 24:dollar 25:percent 26:ampersand 27:quotesingle 28:parenleft 29:parenright 2A:asterisk 2B:plus 2C:comma 2D:hyphen 2E:period " +
            "2F:slash 30:zero 31:one 32:two 33:three 34:four 35:five 36:six 37:seven 38:eight 39:nine 3A:colon 3B:semicolon 3C:less 3D:equal 3E:greater 3F:question 40:at 41:A 42:B 43:" +
            "C 44:D 45:E 46:F 47:G 48:H 49:I 4A:J 4B:K 4C:L 4D:M 4E:N 4F:O 50:P 51:Q 52:R 53:S 54:T 55:U 56:V 57:W 58:X 59:Y 5A:Z 5B:bracketleft 5C:backslash 5D:bracketright 5E:asciic" +
            "ircum 5F:underscore 60:grave 61:a 62:b 63:c 64:d 65:e 66:f 67:g 68:h 69:i 6A:j 6B:k 6C:l 6D:m 6E:n 6F:o 70:p 71:q 72:r 73:s 74:t 75:u 76:v 77:w 78:x 79:y 7A:z 7B:bracelef" +
            "t 7C:bar 7D:braceright 7E:asciitilde A1:exclamdown A2:cent A3:sterling A4:currency A5:yen A6:brokenbar A7:section A8:dieresis A9:copyright AA:ordfeminine AB:guillemotleft" +
            " AC:logicalnot AE:registered AF:macron B0:degree B1:plusminus B4:acute B5:mu B6:paragraph B7:periodcentered B8:cedilla BA:ordmasculine BB:guillemotright BC:onequarter BD:" +
            "onehalf BE:threequarters BF:questiondown C0:Agrave C1:Aacute C2:Acircumflex C3:Atilde C4:Adieresis C5:Aring C6:AE C7:Ccedilla C8:Egrave C9:Eacute CA:Ecircumflex CB:Ediere" +
            "sis CC:Igrave CD:Iacute CE:Icircumflex CF:Idieresis D0:Eth D1:Ntilde D2:Ograve D3:Oacute D4:Ocircumflex D5:Otilde D6:Odieresis D7:multiply D8:Oslash D9:Ugrave DA:Uacute D" +
            "B:Ucircumflex DC:Udieresis DD:Yacute DE:Thorn DF:germandbls E0:agrave E1:aacute E2:acircumflex E3:atilde E4:adieresis E5:aring E6:ae E7:ccedilla E8:egrave E9:eacute EA:ec" +
            "ircumflex EB:edieresis EC:igrave ED:iacute EE:icircumflex EF:idieresis F0:eth F1:ntilde F2:ograve F3:oacute F4:ocircumflex F5:otilde F6:odieresis F7:divide F8:oslash F9:u" +
            "grave FA:uacute FB:ucircumflex FC:udieresis FD:yacute FE:thorn FF:ydieresis 100:Amacron 101:amacron 102:Abreve 103:abreve 104:Aogonek 105:aogonek 106:Cacute 107:cacute 10" +
            "8:Ccircumflex 109:ccircumflex 10A:Cdotaccent 10B:cdotaccent 10C:Ccaron 10D:ccaron 10E:Dcaron 10F:dcaron 110:Dcroat 111:dcroat 112:Emacron 113:emacron 114:Ebreve 115:ebrev" +
            "e 116:Edotaccent 117:edotaccent 118:Eogonek 119:eogonek 11A:Ecaron 11B:ecaron 11C:Gcircumflex 11D:gcircumflex 11E:Gbreve 11F:gbreve 120:Gdotaccent 121:gdotaccent 124:Hcir" +
            "cumflex 125:hcircumflex 126:Hbar 127:hbar 128:Itilde 129:itilde 12A:Imacron 12B:imacron 12C:Ibreve 12D:ibreve 12E:Iogonek 12F:iogonek 130:Idotaccent 131:dotlessi 132:IJ 1" +
            "33:ij 134:Jcircumflex 135:jcircumflex 138:kgreenlandic 139:Lacute 13A:lacute 13D:Lcaron 13E:lcaron 13F:Ldot 140:ldot 141:Lslash 142:lslash 143:Nacute 144:nacute 147:Ncaro" +
            "n 148:ncaron 149:napostrophe 14A:Eng 14B:eng 14C:Omacron 14D:omacron 14E:Obreve 14F:obreve 150:Ohungarumlaut 151:ohungarumlaut 152:OE 153:oe 154:Racute 155:racute 158:Rca" +
            "ron 159:rcaron 15A:Sacute 15B:sacute 15C:Scircumflex 15D:scircumflex 15E:Scedilla 15F:scedilla 160:Scaron 161:scaron 164:Tcaron 165:tcaron 166:Tbar 167:tbar 168:Utilde 16" +
            "9:utilde 16A:Umacron 16B:umacron 16C:Ubreve 16D:ubreve 16E:Uring 16F:uring 170:Uhungarumlaut 171:uhungarumlaut 172:Uogonek 173:uogonek 174:Wcircumflex 175:wcircumflex 176" +
            ":Ycircumflex 177:ycircumflex 178:Ydieresis 179:Zacute 17A:zacute 17B:Zdotaccent 17C:zdotaccent 17D:Zcaron 17E:zcaron 17F:longs 192:florin 1A0:Ohorn 1A1:ohorn 1AF:Uhorn 1B" +
            "0:uhorn 1E6:Gcaron 1E7:gcaron 1FA:Aringacute 1FB:aringacute 1FC:AEacute 1FD:aeacute 1FE:Oslashacute 1FF:oslashacute 2C6:circumflex 2C7:caron 2D8:breve 2D9:dotaccent 2DA:r" +
            "ing 2DB:ogonek 2DC:tilde 2DD:hungarumlaut 300:gravecomb 301:acutecomb 303:tildecomb 309:hookabovecomb 323:dotbelowcomb 384:tonos 385:dieresistonos 386:Alphatonos 387:anot" +
            "eleia 388:Epsilontonos 389:Etatonos 38A:Iotatonos 38C:Omicrontonos 38E:Upsilontonos 38F:Omegatonos 390:iotadieresistonos 391:Alpha 392:Beta 393:Gamma 395:Epsilon 396:Zeta" +
            " 397:Eta 398:Theta 399:Iota 39A:Kappa 39B:Lambda 39C:Mu 39D:Nu 39E:Xi 39F:Omicron 3A0:Pi 3A1:Rho 3A3:Sigma 3A4:Tau 3A5:Upsilon 3A6:Phi 3A7:Chi 3A8:Psi 3AA:Iotadieresis 3A" +
            "B:Upsilondieresis 3AC:alphatonos 3AD:epsilontonos 3AE:etatonos 3AF:iotatonos 3B0:upsilondieresistonos 3B1:alpha 3B2:beta 3B3:gamma 3B4:delta 3B5:epsilon 3B6:zeta 3B7:eta " +
            "3B8:theta 3B9:iota 3BA:kappa 3BB:lambda 3BD:nu 3BE:xi 3BF:omicron 3C0:pi 3C1:rho 3C2:sigma1 3C3:sigma 3C4:tau 3C5:upsilon 3C6:phi 3C7:chi 3C8:psi 3C9:omega 3CA:iotadieres" +
            "is 3CB:upsilondieresis 3CC:omicrontonos 3CD:upsilontonos 3CE:omegatonos 3D1:theta1 3D2:Upsilon1 3D5:phi1 3D6:omega1 1E80:Wgrave 1E81:wgrave 1E82:Wacute 1E83:wacute 1E84:W" +
            "dieresis 1E85:wdieresis 1EF2:Ygrave 1EF3:ygrave 2012:figuredash 2013:endash 2014:emdash 2017:underscoredbl 2018:quoteleft 2019:quoteright 201A:quotesinglbase 201B:quotere" +
            "versed 201C:quotedblleft 201D:quotedblright 201E:quotedblbase 2020:dagger 2021:daggerdbl 2022:bullet 2024:onedotenleader 2025:twodotenleader 2026:ellipsis 2030:perthousan" +
            "d 2032:minute 2033:second 2039:guilsinglleft 203A:guilsinglright 203C:exclamdbl 2044:fraction 20A1:colonmonetary 20A3:franc 20A4:lira 20A7:peseta 20AB:dong 20AC:Euro 2111" +
            ":Ifraktur 2118:weierstrass 211C:Rfraktur 211E:prescription 2122:trademark 2126:Omega 212E:estimated 2135:aleph 2153:onethird 2154:twothirds 215B:oneeighth 215C:threeeight" +
            "hs 215D:fiveeighths 215E:seveneighths 2190:arrowleft 2191:arrowup 2192:arrowright 2193:arrowdown 2194:arrowboth 2195:arrowupdn 21A8:arrowupdnbse 21B5:carriagereturn 21D0:" +
            "arrowdblleft 21D1:arrowdblup 21D2:arrowdblright 21D3:arrowdbldown 21D4:arrowdblboth 2202:partialdiff 2203:existential 2205:emptyset 2206:Delta 2207:gradient 2208:element " +
            "2209:notelement 220B:suchthat 220F:product 2211:summation 2212:minus 2217:asteriskmath 221A:radical 221D:proportional 221E:infinity 221F:orthogonal 2220:angle 2227:logica" +
            "land 2228:logicalor 2229:intersection 222B:integral 2234:therefore 223C:similar 2245:congruent 2248:approxequal 2260:notequal 2261:equivalence 2264:lessequal 2265:greater" +
            "equal 2282:propersubset 2283:propersuperset 2284:notsubset 2286:reflexsubset 2287:reflexsuperset 2295:circleplus 2297:circlemultiply 22A5:perpendicular 22C5:dotmath 25A0:" +
            "filledbox 25A1:H22073 25AA:H18543 25AB:H18551 25AC:filledrect 25B2:triagup 25BA:triagrt 25BC:triagdn 25C4:triaglf 25CA:lozenge 25CB:circle 25CF:H18533 25D8:invbullet 25D9" +
            ":invcircle 25E6:openbullet 263A:smileface 263B:invsmileface 263C:sun 2640:female 2642:male 2660:spade 2663:club 2665:heart 2666:diamond 266A:musicalnote 266B:musicalnoted" +
            "bl";
        private const string StandardNames =
            ". . . . . . . . . . . . . . . . . . . . . . . . . . . . . . . . space exclam quotedbl numbersign dollar percent ampersand quoteright parenleft parenright asterisk plus co" +
            "mma hyphen period slash zero one two three four five six seven eight nine colon semicolon less equal greater question at A B C D E F G H I J K L M N O P Q R S T U V W X Y" +
            " Z bracketleft backslash bracketright asciicircum underscore quoteleft a b c d e f g h i j k l m n o p q r s t u v w x y z braceleft bar braceright asciitilde . . . . . ." +
            " . . . . . . . . . . . . . . . . . . . . . . . . . . . . exclamdown cent sterling fraction yen florin section currency quotesingle quotedblleft guillemotleft guilsingllef" +
            "t guilsinglright fi fl . endash dagger daggerdbl periodcentered . paragraph bullet quotesinglbase quotedblbase quotedblright guillemotright ellipsis perthousand . questio" +
            "ndown . grave acute circumflex tilde macron breve dotaccent dieresis . ring cedilla . hungarumlaut ogonek caron emdash . . . . . . . . . . . . . . . . AE . ordfeminine . " +
            ". . . Lslash Oslash OE ordmasculine . . . . . ae . . . dotlessi . . lslash oslash oe germandbls . . . .";

        private static readonly Lazy<Dictionary<string, int>> Map = new Lazy<Dictionary<string, int>>(() =>
        {
            var d = new Dictionary<string, int>();
            foreach (var e in Names.Split(' ')) { int c = e.IndexOf(':'); foreach (var n in e.Substring(c + 1).Split(',')) d[n] = Convert.ToInt32(e.Substring(0, c), 16); }
            return d;
        });

        /// <summary>Text of a glyph name such as "eacute", "uni0416", "u1F600" or "f_i", or null.</summary>
        public static string FromName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            int dot = name.IndexOf('.');
            if (dot == 0) return null;
            if (dot > 0) name = name.Substring(0, dot);
            if (name.IndexOf('_') > 0) { var sb = new StringBuilder(); foreach (var p in name.Split('_')) { var t = FromName(p); if (t == null) return null; sb.Append(t); } return sb.ToString(); }
            if (Map.Value.TryGetValue(name, out int u)) return char.ConvertFromUtf32(u);
            string hex = name.StartsWith("uni", StringComparison.Ordinal) && name.Length == 7 ? name.Substring(3) : name.Length >= 5 && name.Length <= 7 && name[0] == 'u' ? name.Substring(1) : null;
            if (hex != null && int.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out u) && u > 0 && u < 0x110000 && (u < 0xD800 || u > 0xDFFF)) return char.ConvertFromUtf32(u);
            return null;
        }

        public static string[] WinAnsi() => Table(1252);
        public static string[] MacRoman() => Table(10000);
        private static string[] Table(int codePage)
        {
            var e = Encoding.GetEncoding(codePage); var r = new string[256];
            for (int i = 32; i < 256; i++) { var s = e.GetString(new[] { (byte)i }); r[i] = s[0] < 32 || s[0] >= 0x7F && s[0] < 0xA0 ? null : s; }
            return r;
        }
        public static string[] Standard()
        {
            var r = new string[256]; var n = StandardNames.Split(' ');
            for (int i = 0; i < 256; i++) r[i] = n[i] == "." ? null : FromName(n[i]);
            return r;
        }
    }
}
