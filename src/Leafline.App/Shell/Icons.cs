using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace Leafline.App
{
    /// <summary>
    /// Original line icons, drawn from short path descriptions on a 24 x 24 grid.
    /// Shapes are separated by ';'. First letter: M/L/C/Z path, o circle (cx cy r), e ellipse (x y w h), r round rectangle (x y w h radius), t text.
    /// Prefixes: '*' filled, '+' accent colour stroke, '#' accent fill, '~' soft accent fill, 'w' white fill.
    /// </summary>
    public static class Icons
    {
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>();
        const string Page = "M 6 3 L 14 3 L 19 8 L 19 21 L 6 21 Z;M 14 3 L 14 8 L 19 8";
        const string Bubble = "M 4 5 L 20 5 L 20 16 L 11 16 L 7 20 L 7 16 L 4 16 Z";
        static readonly Dictionary<string, string> shapes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["app"] = "~r 3 2 18 20 4;*M 12 5 C 18 9 18 15 12 19 C 6 15 6 9 12 5 Z",
            ["open"] = "M 3 19 L 3 6 L 9 6 L 11 8 L 19 8 L 19 11;~M 3 19 L 6 11 L 22 11 L 19 19 Z;M 3 19 L 6 11 L 22 11 L 19 19 Z",
            ["save"] = "r 4 4 16 16 2;M 8 4 L 8 9 L 15 9 L 15 4;+r 7 13 10 7 0",
            ["saveas"] = "M 12 20 L 4 20 L 4 4 L 17 4 L 20 7 L 20 11;M 8 4 L 8 8 L 15 8 L 15 4;+M 14 20 L 15 17 L 20 12 L 22 14 L 17 19 Z",
            ["createpdf"] = Page + ";+M 9 13 L 16 13;+M 12.5 9.5 L 12.5 16.5", ["clipboard"] = "M 8 5 L 5 5 L 5 21 L 19 21 L 19 5 L 16 5;+r 8 3 8 4 1",
            ["exporttext"] = Page + ";+M 9 12 L 16 12;+M 12.5 12 L 12.5 18", ["exportimage"] = Page + ";+o 10 12 1.2;+M 8 18 L 12 14.5 L 17 18", ["exportword"] = Page + ";+M 8.5 12 L 10.5 18 L 12.5 13 L 14.5 18 L 16.5 12",
            ["images"] = "r 6 6 15 13 1.5;M 3 16 L 3 3 L 18 3;+o 11 10.5 1.4;M 7 18 L 12 13 L 15 15.5 L 17.5 13 L 21 16", ["ocr"] = "M 3 8 L 3 4 L 7 4;M 17 4 L 21 4 L 21 8;M 21 16 L 21 20 L 17 20;M 7 20 L 3 20 L 3 16;+M 8 8 L 16 8;+M 12 8 L 12 16",
            ["redactarea"] = "M 3 7 L 3 4 L 6 4;M 18 4 L 21 4 L 21 7;M 21 17 L 21 20 L 18 20;M 6 20 L 3 20 L 3 17;*r 6 9 12 6 0.5", ["redactsearch"] = "*r 3 4 13 5 0.5;M 3 13 L 8 13;M 3 17 L 7 17;+o 14.5 14.5 4;+M 17.5 17.5 L 21 21", ["redactapply"] = "*r 3 4 18 5 0.5;M 3 13 L 9 13;M 3 17 L 7 17;+M 11 16 L 14.5 19.5 L 21 12.5",
            ["edittext"] = "M 4 7 L 4 4 L 14 4 L 14 7;M 9 4 L 9 18;M 7 18 L 11 18;+M 13 20 L 14 16.5 L 19 11 L 21.5 13.5 L 16.5 19 Z", ["insertfile"] = Page + ";+M 2 14.5 L 13 14.5;+M 10 11.5 L 13 14.5 L 10 17.5", ["move"] = "M 12 3 L 12 21;M 3 12 L 21 12;+M 9 6 L 12 3 L 15 6;+M 9 18 L 12 21 L 15 18;+M 6 9 L 3 12 L 6 15;+M 18 9 L 21 12 L 18 15",
            ["print"] = "M 7 9 L 7 3 L 17 3 L 17 9;r 3 9 18 8 2;~r 7 14 10 7 0;r 7 14 10 7 0;*o 17.5 12 0.8",
            ["find"] = "o 10.5 10.5 6.5;+M 15.5 15.5 L 21 21", ["search"] = "o 10.5 10.5 6.5;+M 15.5 15.5 L 21 21",
            ["undo"] = "M 8 5 L 4 9 L 8 13;M 4 9 L 14 9 C 21 9 21 19 14 19 L 9 19", ["redo"] = "M 16 5 L 20 9 L 16 13;M 20 9 L 10 9 C 3 9 3 19 10 19 L 15 19",
            ["prev"] = "M 6 15 L 12 9 L 18 15", ["next"] = "M 6 9 L 12 15 L 18 9", ["first"] = "M 6 17 L 12 11 L 18 17;M 6 7 L 18 7", ["last"] = "M 6 7 L 12 13 L 18 7;M 6 17 L 18 17",
            ["back"] = "M 11 6 L 5 12 L 11 18;M 5 12 L 20 12", ["forward"] = "M 13 6 L 19 12 L 13 18;M 19 12 L 4 12",
            ["select"] = "M 6 3 L 6 18 L 10 14.5 L 13 21 L 15.5 20 L 12.5 13.5 L 18 13 Z", ["selecttext"] = "M 9 4 L 15 4;M 12 4 L 12 20;M 9 20 L 15 20",
            ["handcursor"] = "wM 7 13 L 7 7 C 7 5 9.5 5 9.5 7 L 9.5 5 C 9.5 3 12 3 12 5 L 12 5.5 C 12 3.5 14.5 3.5 14.5 5.5 L 14.5 8 C 14.5 6 17 6 17 8 L 17 14 C 17 19 15 21 12 21 C 9 21 8 19 4.5 14 C 3.5 12 5.5 11 7 13 Z;M 7 13 L 7 7 C 7 5 9.5 5 9.5 7 L 9.5 11;M 9.5 11 L 9.5 5 C 9.5 3 12 3 12 5 L 12 11;M 12 11 L 12 5.5 C 12 3.5 14.5 3.5 14.5 5.5 L 14.5 11.5;M 14.5 8 C 14.5 6 17 6 17 8 L 17 14 C 17 19 15 21 12 21 C 9 21 8 19 4.5 14 C 3.5 12 5.5 11 7 13", ["speak"] = "~M 3 9 L 7 9 L 12 5 L 12 19 L 7 15 L 3 15 Z;M 3 9 L 7 9 L 12 5 L 12 19 L 7 15 L 3 15 Z;+M 15.5 9 C 17.5 11 17.5 13 15.5 15;+M 18 6 C 22 10 22 14 18 18", ["pause"] = "+M 8 5 L 8 19;+M 16 5 L 16 19", ["stop"] = "+r 6 6 12 12 1.5",
            ["hand"] = "M 7 13 L 7 7 C 7 5 9.5 5 9.5 7 L 9.5 11;M 9.5 11 L 9.5 5 C 9.5 3 12 3 12 5 L 12 11;M 12 11 L 12 5.5 C 12 3.5 14.5 3.5 14.5 5.5 L 14.5 11.5;M 14.5 8 C 14.5 6 17 6 17 8 L 17 14 C 17 19 15 21 12 21 C 9 21 8 19 4.5 14 C 3.5 12 5.5 11 7 13",
            ["zoomin"] = "o 10.5 10.5 6.5;M 15.5 15.5 L 21 21;+M 7.5 10.5 L 13.5 10.5;+M 10.5 7.5 L 10.5 13.5", ["zoomout"] = "o 10.5 10.5 6.5;M 15.5 15.5 L 21 21;+M 7.5 10.5 L 13.5 10.5",
            ["marquee"] = "M 4 8 L 4 4 L 8 4;M 12 4 L 16 4 L 16 6;M 4 12 L 4 16 L 6 16;+o 14 14 4.5;+M 17.5 17.5 L 21 21",
            ["fitwidth"] = "r 5 3 14 18 1.5;+M 8 12 L 16 12;+M 10 10 L 8 12 L 10 14;+M 14 10 L 16 12 L 14 14", ["fitpage"] = "r 5 3 14 18 1.5;+M 12 6.5 L 12 17.5;+M 10 8.5 L 12 6.5 L 14 8.5;+M 10 15.5 L 12 17.5 L 14 15.5",
            ["fitvisible"] = "r 5 3 14 18 1.5;~r 8 7 8 10 0;+r 8 7 8 10 0", ["actualsize"] = "r 3 5 18 14 2;+M 7 10 L 8.5 9 L 8.5 15;+M 14.5 10 L 16 9 L 16 15;*o 12 11 0.6;*o 12 14 0.6",
            ["singlepage"] = "r 6 3 12 18 1.5;+M 9 8 L 15 8;+M 9 12 L 15 12", ["continuous"] = "M 6 2 L 6 9 L 18 9 L 18 2;M 6 22 L 6 13 L 18 13 L 18 22;+M 9 5.5 L 15 5.5;+M 9 16.5 L 15 16.5",
            ["twopage"] = "r 3 5 8 14 1;r 13 5 8 14 1;+M 5 9 L 9 9;+M 15 9 L 19 9", ["twocontinuous"] = "M 3 2 L 3 9 L 11 9 L 11 2;M 13 2 L 13 9 L 21 9 L 21 2;M 3 22 L 3 13 L 11 13 L 11 22;M 13 22 L 13 13 L 21 13 L 21 22", ["cover"] = "r 13 3 8 8 1;r 3 13 8 8 1;r 13 13 8 8 1",
            ["rotateright"] = "M 19 5 L 19 10 L 14 10;M 19 10 C 16 4 5 5 5 13 C 5 21 16 22 19 16", ["rotateleft"] = "M 5 5 L 5 10 L 10 10;M 5 10 C 8 4 19 5 19 13 C 19 21 8 22 5 16", ["rotate"] = "M 19 5 L 19 10 L 14 10;M 19 10 C 16 4 5 5 5 13 C 5 21 16 22 19 16",
            ["fullscreen"] = "M 4 9 L 4 4 L 9 4;M 15 4 L 20 4 L 20 9;M 20 15 L 20 20 L 15 20;M 9 20 L 4 20 L 4 15", ["readmode"] = "M 12 7 C 9 4 5 4 3 5 L 3 18 C 5 17 9 17 12 20 C 15 17 19 17 21 18 L 21 5 C 19 4 15 4 12 7 Z;+M 12 7 L 12 20",
            ["snapshot"] = "r 3 7 18 13 2;M 8 7 L 9.5 4 L 14.5 4 L 16 7;+o 12 13.5 3.8", ["night"] = "~M 19 15 C 12 17 7 11 10 4 C 2 7 3 20 12 20.5 C 15.5 20.5 18 18 19 15 Z;M 19 15 C 12 17 7 11 10 4 C 2 7 3 20 12 20.5 C 15.5 20.5 18 18 19 15 Z",
            ["thumbnails"] = "r 3 4 7 7 1;r 3 14 7 7 1;+M 13 6 L 21 6;+M 13 9 L 18 9;+M 13 16 L 21 16;+M 13 19 L 18 19", ["bookmarks"] = "~M 7 3 L 17 3 L 17 21 L 12 16.5 L 7 21 Z;M 7 3 L 17 3 L 17 21 L 12 16.5 L 7 21 Z", ["bookmark"] = "~M 7 3 L 17 3 L 17 21 L 12 16.5 L 7 21 Z;M 7 3 L 17 3 L 17 21 L 12 16.5 L 7 21 Z", ["bookmarkadd"] = "M 14 3 L 5 3 L 5 20 L 10 16 L 15 20 L 15 12;+M 19 3 L 19 9;+M 16 6 L 22 6",
            ["attachments"] = "M 18 8 L 10.5 15.5 C 8.5 17.5 6 15 8 13 L 15.5 5.5 C 19 2 23 6.5 19.5 10 L 11 18.5 C 6 23 0 17 5 12 L 11 6", ["attach"] = "M 18 8 L 10.5 15.5 C 8.5 17.5 6 15 8 13 L 15.5 5.5 C 19 2 23 6.5 19.5 10 L 11 18.5 C 6 23 0 17 5 12 L 11 6",
            ["layers"] = "~M 12 3 L 21 8 L 12 13 L 3 8 Z;M 12 3 L 21 8 L 12 13 L 3 8 Z;M 3 12 L 12 17 L 21 12;M 3 16 L 12 21 L 21 16", ["signatures"] = "M 3 17 C 7 6 10 5 9 10 C 8 15 5 19 9 16 C 12 13 13 12 13 15 C 13 17 16 16 20 14;+M 3 21 L 21 21", ["signature"] = "M 3 17 C 7 6 10 5 9 10 C 8 15 5 19 9 16 C 12 13 13 12 13 15 C 13 17 16 16 20 14;+M 3 21 L 21 21", ["sign"] = "M 3 17 C 7 6 10 5 9 10 C 8 15 5 19 9 16 C 12 13 13 12 13 15 C 13 17 16 16 20 14;+M 3 21 L 21 21",
            ["certificate"] = "r 3 4 18 12 2;M 7 8 L 14 8;+o 16.5 14.5 3.5;+M 14.5 17.5 L 14 22 L 16.5 20.5 L 19 22 L 18.5 17.5", ["results"] = "M 4 6 L 20 6;M 4 11 L 11 11;M 4 16 L 9 16;+o 15.5 14.5 3.5;+M 18 17 L 21 20",
            ["comments"] = Bubble + ";+M 8 9 L 16 9;+M 8 12 L 13 12", ["comment"] = Bubble + ";+M 8 9 L 16 9;+M 8 12 L 13 12", ["note"] = "~" + Bubble + ";" + Bubble,
            ["highlight"] = "~M 9 13 L 16 4 L 20 7 L 13 16 Z;M 9 13 L 16 4 L 20 7 L 13 16 Z;M 9 13 L 8 17 L 13 16;+M 4 21 L 20 21", ["underline"] = "M 7 4 L 7 11 C 7 18 17 18 17 11 L 17 4;+M 5 21 L 19 21", ["strikeout"] = "M 17 7 C 15 3 7 3 7 8 C 7 13 17 11 17 16 C 17 21 8 21 6.5 17;+M 4 12 L 20 12", ["strikethrough"] = "M 17 7 C 15 3 7 3 7 8 C 7 13 17 11 17 16 C 17 21 8 21 6.5 17;+M 4 12 L 20 12",
            ["squiggly"] = "M 7 4 L 7 10 C 7 16 17 16 17 10 L 17 4;+M 4 20 C 6 17 7 17 9 20 C 11 22 12 22 14 19.5 C 16 17 18 18 20 20", ["text"] = "M 5 7 L 5 4 L 19 4 L 19 7;M 12 4 L 12 20;M 9 20 L 15 20", ["textbox"] = "r 3 5 18 14 1.5;+M 8 9 L 16 9;+M 12 9 L 12 16", ["freetext"] = "r 3 5 18 14 1.5;+M 8 9 L 16 9;+M 12 9 L 12 16", ["addtext"] = "M 4 7 L 4 4 L 16 4 L 16 7;M 10 4 L 10 19;M 7 19 L 13 19;+M 18 14 L 18 21;+M 14.5 17.5 L 21.5 17.5",
            ["callout"] = "r 9 4 12 9 1.5;+M 9 10 L 3 20;+M 3 15.5 L 3 20 L 7 18.5", ["ink"] = "M 4 20 L 5 15 L 16 4 L 20 8 L 9 19 Z;+M 14 6 L 18 10", ["pen"] = "M 4 20 L 5 15 L 16 4 L 20 8 L 9 19 Z;+M 14 6 L 18 10", ["pencil"] = "M 4 20 L 5 15 L 16 4 L 20 8 L 9 19 Z;+M 14 6 L 18 10", ["edit"] = "M 4 20 L 5 15 L 16 4 L 20 8 L 9 19 Z;+M 14 6 L 18 10", ["draw"] = "M 4 20 L 5 15 L 16 4 L 20 8 L 9 19 Z;+M 14 6 L 18 10",
            ["eraser"] = "~M 4 15 L 13 5 L 20 11 L 12 20 L 8 20 Z;M 4 15 L 13 5 L 20 11 L 12 20 L 8 20 Z;M 9 10 L 16 16;M 12 20 L 21 20", ["rectangle"] = "+r 4 6 16 12 0", ["ellipse"] = "+e 3 6 18 12", ["line"] = "+M 4 20 L 20 4", ["arrow"] = "+M 4 20 L 20 4;+M 12 4 L 20 4 L 20 12", ["polygon"] = "+M 12 3 L 21 10 L 17 20 L 7 20 L 3 10 Z", ["polyline"] = "+M 3 18 L 9 7 L 14 15 L 21 5", ["shapes"] = "r 3 3 10 10 1;+o 15 15 6",
            ["stamp"] = "M 9 13 C 11 9 7 7 9 4 C 10 2.5 14 2.5 15 4 C 17 7 13 9 15 13 L 19 13 L 19 17 L 5 17 L 5 13 Z;+M 5 21 L 19 21", ["link"] = "M 10 14 L 14 10;M 11 7 L 13.5 4.5 C 17 1 23 7 19.5 10.5 L 17 13;M 13 17 L 10.5 19.5 C 7 23 1 17 4.5 13.5 L 7 11", ["measure"] = "M 3 15 L 15 3 L 21 9 L 9 21 Z;+M 8 10 L 10 12;+M 11 7 L 14 10;+M 14 4 L 16 6",
            ["delete"] = "M 4 7 L 20 7;M 9 7 L 9 4 L 15 4 L 15 7;M 6 7 L 7 21 L 17 21 L 18 7;+M 10 11 L 10 17;+M 14 11 L 14 17", ["close"] = "M 6 6 L 18 18;M 18 6 L 6 18", ["add"] = "+M 12 5 L 12 19;+M 5 12 L 19 12", ["remove"] = "+M 5 12 L 19 12", ["check"] = "+M 5 12.5 L 10 17.5 L 19 6.5", ["cross"] = "+M 6 6 L 18 18;+M 18 6 L 6 18", ["dot"] = "#o 12 12 4", ["copy"] = "r 8 8 12 13 1.5;M 5 16 L 4 16 L 4 3 L 16 3 L 16 5",
            ["cut"] = "o 6 18 3;o 18 18 3;M 8 16 L 17 3;M 16 16 L 7 3", ["paste"] = "M 8 5 L 5 5 L 5 21 L 19 21 L 19 5 L 16 5;+r 8 3 8 4 1;M 9 12 L 15 12;M 9 16 L 15 16", ["rename"] = "r 3 8 13 8 1;+M 17 5 L 21 5;+M 19 5 L 19 19;+M 17 19 L 21 19", ["properties"] = Page + ";+M 9 13 L 16 13;+M 9 17 L 13 17", ["info"] = "o 12 12 9;+M 12 11 L 12 17;#o 12 7.5 1.1", ["help"] = "o 12 12 9;+M 9 9.5 C 9 5.5 15.5 6 15 9.5 C 14.7 11.5 12 12 12 14;#o 12 17 1.1", ["warning"] = "M 12 3 L 22 20 L 2 20 Z;+M 12 9 L 12 14;#o 12 17 1",
            ["settings"] = "M 4 7 L 20 7;M 4 12 L 20 12;M 4 17 L 20 17;#o 9 7 2.4;#o 15 12 2.4;#o 7 17 2.4", ["home"] = "M 3 12 L 12 4 L 21 12;M 6 10 L 6 20 L 18 20 L 18 10;+M 10 20 L 10 14 L 14 14 L 14 20", ["menu"] = "M 4 7 L 20 7;M 4 12 L 20 12;M 4 17 L 20 17", ["pin"] = "M 9 3 L 15 3;M 10 3 L 10 10 L 7 14 L 17 14 L 14 10 L 14 3;+M 12 14 L 12 21", ["file"] = Page, ["pdf"] = "~" + Page + ";" + Page, ["new"] = Page + ";+M 12.5 11 L 12.5 18;+M 9 14.5 L 16 14.5", ["folder"] = "~M 3 19 L 3 6 L 9 6 L 11 8 L 21 8 L 21 19 Z;M 3 19 L 3 6 L 9 6 L 11 8 L 21 8 L 21 19 Z",
            ["pages"] = "r 8 3 12 15 1.5;M 16 21 L 4 21 L 4 7;+M 11 8 L 17 8;+M 11 12 L 17 12", ["organize"] = "r 3 3 8 8 1;r 13 3 8 8 1;r 3 13 8 8 1;+r 13 13 8 8 1", ["insert"] = Page + ";+M 12.5 11 L 12.5 18;+M 9 14.5 L 16 14.5", ["insertpage"] = Page + ";+M 12.5 11 L 12.5 18;+M 9 14.5 L 16 14.5", ["insertblank"] = Page + ";+M 12.5 11 L 12.5 18;+M 9 14.5 L 16 14.5", ["deletepage"] = Page + ";+M 9.5 12 L 15.5 18;+M 15.5 12 L 9.5 18", ["extract"] = "M 12 21 L 5 21 L 5 3 L 13 3 L 18 8 L 18 10;+M 11 15.5 L 21 15.5;+M 17.5 12 L 21 15.5 L 17.5 19", ["duplicate"] = "r 8 8 12 13 1.5;M 5 16 L 4 16 L 4 3 L 16 3 L 16 5;+M 14 11 L 14 18;+M 10.5 14.5 L 17.5 14.5", ["replace"] = "r 3 3 9 11 1;r 12 10 9 11 1;+M 15 3 C 19 3 19 4 19 7;+M 9 21 C 5 21 5 20 5 17",
            ["crop"] = "M 7 2 L 7 17 L 22 17;+M 2 7 L 17 7 L 17 22", ["split"] = "M 4 3 L 20 3 L 20 9;M 4 3 L 4 9;M 4 15 L 4 21 L 20 21 L 20 15;+M 2 12 L 6 12;+M 10 12 L 14 12;+M 18 12 L 22 12", ["combine"] = "r 3 3 8 10 1;r 13 3 8 10 1;+M 7 16 L 12 21 L 17 16;+M 12 13 L 12 21", ["merge"] = "r 3 3 8 10 1;r 13 3 8 10 1;+M 7 16 L 12 21 L 17 16;+M 12 13 L 12 21", ["compare"] = "r 3 4 8 16 1;r 13 4 8 16 1;+M 5.5 9 L 8.5 9;+M 15.5 14 L 18.5 14", ["export"] = "M 12 21 L 5 21 L 5 3 L 13 3 L 18 8 L 18 10;+M 11 15.5 L 21 15.5;+M 17.5 12 L 21 15.5 L 17.5 19", ["import"] = "M 12 21 L 5 21 L 5 3 L 13 3 L 18 8 L 18 10;+M 11 15.5 L 21 15.5;+M 14.5 12 L 11 15.5 L 14.5 19", ["compress"] = "M 9 3 L 9 9 L 3 9;M 15 3 L 15 9 L 21 9;M 9 21 L 9 15 L 3 15;M 15 21 L 15 15 L 21 15", ["reduce"] = "M 9 3 L 9 9 L 3 9;M 15 3 L 15 9 L 21 9;M 9 21 L 9 15 L 3 15;M 15 21 L 15 15 L 21 15",
            ["image"] = "r 3 4 18 16 2;+o 8.5 9.5 1.8;M 3 17 L 9 13 L 12 15 L 16 10 L 21 15", ["addimage"] = "r 3 4 18 16 2;+o 8.5 9.5 1.8;M 3 17 L 9 13 L 12 15 L 16 10 L 21 15", ["watermark"] = Page + ";+M 9 18 L 16 11", ["headerfooter"] = "r 5 3 14 18 1.5;+M 8 6.5 L 16 6.5;+M 8 17.5 L 16 17.5", ["background"] = "~r 5 3 14 18 1.5;r 5 3 14 18 1.5", ["bates"] = Page + ";+M 9 17 L 16 17;+M 11 13 L 10 19;+M 15 13 L 14 19", ["pagelabels"] = Page + ";+M 11 12 L 12.5 11 L 12.5 18", ["labels"] = Page + ";+M 11 12 L 12.5 11 L 12.5 18",
            ["lock"] = "~r 5 11 14 10 2;r 5 11 14 10 2;M 8 11 L 8 7 C 8 2 16 2 16 7 L 16 11;*o 12 16 1.3", ["protect"] = "~r 5 11 14 10 2;r 5 11 14 10 2;M 8 11 L 8 7 C 8 2 16 2 16 7 L 16 11;*o 12 16 1.3", ["security"] = "M 12 3 L 20 6 C 20 14 17 18 12 21 C 7 18 4 14 4 6 Z;+M 8.5 12 L 11 14.5 L 15.5 9.5", ["unlock"] = "r 5 11 14 10 2;M 8 11 L 8 7 C 8 2 16 2 16 6;*o 12 16 1.3", ["redact"] = Page + ";*r 8.5 11 8 3 0;*r 8.5 16 5 2.5 0", ["sanitize"] = "M 12 3 L 20 6 C 20 14 17 18 12 21 C 7 18 4 14 4 6 Z;+M 9 9 L 15 15;+M 15 9 L 9 15", ["flatten"] = "+M 12 3 L 12 11;+M 8.5 8 L 12 11.5 L 15.5 8;M 3 15 L 21 15;M 3 19 L 21 19",
            ["form"] = "r 3 4 18 16 2;+r 6 8 4 4 0.5;M 13 10 L 18 10;+r 6 14 4 3 0.5;M 13 15.5 L 18 15.5", ["forms"] = "r 3 4 18 16 2;+r 6 8 4 4 0.5;M 13 10 L 18 10;+r 6 14 4 3 0.5;M 13 15.5 L 18 15.5", ["checkbox"] = "r 4 4 16 16 2;+M 8 12 L 11 15 L 16.5 8.5", ["reset"] = "M 5 5 L 5 10 L 10 10;M 5 10 C 8 4 19 5 19 13 C 19 21 8 22 5 16", ["initials"] = "M 6 5 L 6 19;+M 12 19 L 15.5 5 L 19 19;+M 13 15 L 18 15", ["date"] = "r 3 5 18 16 2;M 3 10 L 21 10;M 8 2.5 L 8 6;M 16 2.5 L 16 6;+r 7 13 4 4 0", ["reply"] = "M 9 6 L 4 11 L 9 16;M 4 11 L 13 11 C 19 11 20 15 20 19", ["autoscroll"] = "r 6 3 12 13 1.5;+M 12 7 L 12 21;+M 8.5 17.5 L 12 21 L 15.5 17.5", ["speech"] = "~M 3 9 L 7 9 L 12 5 L 12 19 L 7 15 L 3 15 Z;M 3 9 L 7 9 L 12 5 L 12 19 L 7 15 L 3 15 Z;+M 15.5 9 C 17.5 11 17.5 13 15.5 15;+M 18 6 C 22 10 22 14 18 18", ["list"] = "M 9 6 L 20 6;M 9 12 L 20 12;M 9 18 L 20 18;#o 5 6 1.3;#o 5 12 1.3;#o 5 18 1.3",
            ["moveup"] = "+M 12 20 L 12 4;+M 6 10 L 12 4 L 18 10", ["movedown"] = "+M 12 4 L 12 20;+M 6 14 L 12 20 L 18 14", ["filter"] = "M 3 5 L 21 5 L 14 13 L 14 20 L 10 18 L 10 13 Z", ["color"] = "M 12 3 C 20 11 19 21 12 21 C 5 21 4 11 12 3 Z",
        };

        /// <summary>Returns a shared bitmap (do not dispose). Unknown names give a plain tile with the first letter.</summary>
        public static Bitmap Get(string name, int size, Theme theme)
        {
            name = name ?? ""; size = Math.Max(8, size); theme = theme ?? Theme.Current;
            string key = name + "/" + size + (theme.Dark ? "d" : "l");
            lock (cache)
            {
                if (cache.TryGetValue(key, out var hit)) return hit;
                var bmp = new Bitmap(size, size);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.ScaleTransform(size / 24f, size / 24f);
                    if (Find(name, out var shape)) Draw(g, shape, theme.Dark ? Color.FromArgb(214, 220, 224) : Color.FromArgb(58, 66, 73), theme.Accent);
                    else Fallback(g, name, theme);
                }
                return cache[key] = bmp;
            }
        }
        public static bool Exists(string name) => Find(name ?? "", out _);

        static bool Find(string name, out string shape)
        {
            if (shapes.TryGetValue(name, out shape)) return true;
            var flat = name.Replace("-", "").Replace("_", "").Replace(" ", "").Replace(".", "");
            if (shapes.TryGetValue(flat, out shape)) return true;
            // "comment.highlight", "page-delete": use the last known word
            var words = name.Split('.', '-', '_', ' ', '/');
            for (int i = words.Length - 1; i >= 0 && words.Length > 1; i--) if (shapes.TryGetValue(words[i], out shape)) return true;
            return false;
        }
        static void Fallback(Graphics g, string name, Theme t)
        {
            using (var p = new Pen(t.SubtleText, 1.6f)) using (var path = Round(4, 4, 16, 16, 3)) g.DrawPath(p, path);
            string letter = name.Length > 0 ? name.Substring(0, 1).ToUpperInvariant() : "";
            using (var f = new Font("Segoe UI", 9f, FontStyle.Bold, GraphicsUnit.Pixel)) using (var b = new SolidBrush(t.Accent))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) g.DrawString(letter, f, b, new RectangleF(4, 4, 16, 17), sf);
        }
        static GraphicsPath Round(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            if (r <= 0) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
            float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90); p.AddArc(x + w - d, y, d, d, 270, 90); p.AddArc(x + w - d, y + h - d, d, d, 0, 90); p.AddArc(x, y + h - d, d, d, 90, 90); p.CloseFigure();
            return p;
        }
        internal static void Draw(Graphics g, string description, Color ink, Color accent)
        {
            // "~" in front of a multi-shape constant applies to its first shape only
            foreach (var part in description.Split(';'))
            {
                char mode = part[0]; bool prefixed = mode == '*' || mode == '+' || mode == '#' || mode == '~' || mode == 'w';
                var t = (prefixed ? part.Substring(1) : part).Split(' ');
                using (var path = Parse(t))
                {
                    if (mode == '*' || mode == '#' || mode == '~' || mode == 'w')
                        using (var b = new SolidBrush(mode == 'w' ? Color.White : mode == '*' ? ink : mode == '#' ? accent : Color.FromArgb(70, accent))) g.FillPath(b, path);
                    else
                        using (var p = new Pen(mode == '+' ? accent : ink, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawPath(p, path);
                }
            }
        }
        static GraphicsPath Parse(string[] t)
        {
            float N(int i) => float.Parse(t[i], CultureInfo.InvariantCulture);
            switch (t[0])
            {
                case "o": { var c = new GraphicsPath(); c.AddEllipse(N(1) - N(3), N(2) - N(3), 2 * N(3), 2 * N(3)); return c; }
                case "e": { var c = new GraphicsPath(); c.AddEllipse(N(1), N(2), N(3), N(4)); return c; }
                case "r": return Round(N(1), N(2), N(3), N(4), N(5));
            }
            var p = new GraphicsPath(); var at = PointF.Empty;
            for (int i = 0; i < t.Length;)
                switch (t[i])
                {
                    case "M": p.StartFigure(); at = new PointF(N(i + 1), N(i + 2)); i += 3; break;
                    case "L": { var to = new PointF(N(i + 1), N(i + 2)); p.AddLine(at, to); at = to; i += 3; break; }
                    case "C": { var to = new PointF(N(i + 5), N(i + 6)); p.AddBezier(at, new PointF(N(i + 1), N(i + 2)), new PointF(N(i + 3), N(i + 4)), to); at = to; i += 7; break; }
                    case "Z": p.CloseFigure(); i++; break;
                    default: throw new FormatException("Icon path: " + t[i]);
                }
            return p;
        }

        static Icon appIcon;
        public static Icon App
        {
            get
            {
                if (appIcon == null)
                    try { using (var s = typeof(Icons).Assembly.GetManifestResourceStream("app.ico")) appIcon = new Icon(s); } catch { appIcon = SystemIcons.Application; }
                return appIcon;
            }
        }
        /// <summary>The application mark: a page with a leaf whose midrib is the fold line.</summary>
        internal static Bitmap DrawAppMark(int size)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.ScaleTransform(size / 24f, size / 24f);
                using (var tile = Round(0.5f, 0.5f, 23, 23, 5.5f)) using (var b = new LinearGradientBrush(new RectangleF(0, 0, 24, 24), Color.FromArgb(24, 146, 108), Color.FromArgb(8, 84, 72), 60f)) g.FillPath(b, tile);
                using (var page = Parse("M 6 4 L 14.5 4 L 18.5 8 L 18.5 20 L 6 20 Z".Split(' '))) g.FillPath(Brushes.White, page);
                using (var fold = Parse("M 14.5 4 L 14.5 8 L 18.5 8 Z".Split(' '))) using (var b = new SolidBrush(Color.FromArgb(178, 222, 205))) g.FillPath(b, fold);
                using (var leaf = Parse("M 8.5 17.5 C 7.5 11.5 11 9.5 16.3 9.8 C 16.6 15 14 18.5 8.5 17.5 Z".Split(' '))) using (var b = new SolidBrush(Color.FromArgb(24, 146, 108))) g.FillPath(b, leaf);
                using (var p = new Pen(Color.White, size < 24 ? 1.3f : 0.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(p, 8.7f, 17.3f, 14, 12);
            }
            return bmp;
        }
        /// <summary>Writes app.ico; run with the hidden switch --make-icon after changing DrawAppMark.</summary>
        internal static void WriteAppIcon(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            var images = new List<byte[]>();
            foreach (var s in sizes) using (var b = DrawAppMark(s)) using (var m = new System.IO.MemoryStream()) { b.Save(m, System.Drawing.Imaging.ImageFormat.Png); images.Add(m.ToArray()); }
            using (var w = new System.IO.BinaryWriter(System.IO.File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(images[i].Length); w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (var i in images) w.Write(i);
            }
        }
    }
}
