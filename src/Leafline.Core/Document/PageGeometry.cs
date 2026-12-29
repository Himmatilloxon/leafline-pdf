using System;
using System.Drawing;
using Leafline.Core.Cos;

namespace Leafline.Core
{
    /// <summary>2D affine transform with PDF conventions: [x y 1] * M.</summary>
    internal struct Mx
    {
        public double A, B, C, D, E, F;
        public Mx(double a, double b, double c, double d, double e, double f) { A = a; B = b; C = c; D = d; E = e; F = f; }
        public static readonly Mx Identity = new Mx(1, 0, 0, 1, 0, 0);
        /// <summary>Applies x first, then y.</summary>
        public static Mx operator *(Mx x, Mx y) => new Mx(x.A * y.A + x.B * y.C, x.A * y.B + x.B * y.D, x.C * y.A + x.D * y.C, x.C * y.B + x.D * y.D,
            x.E * y.A + x.F * y.C + y.E, x.E * y.B + x.F * y.D + y.F);
        public double Det => A * D - B * C;
        public bool Invertible => Math.Abs(Det) > 1e-14;
        public Mx Inverse() { double d = Det; return new Mx(D / d, -B / d, -C / d, A / d, (C * F - D * E) / d, (B * E - A * F) / d); }
        public void Apply(double x, double y, out double ox, out double oy) { ox = x * A + y * C + E; oy = x * B + y * D + F; }
        public PointF Apply(PointF p) { Apply(p.X, p.Y, out var x, out var y); return new PointF((float)x, (float)y); }
        /// <summary>Bounding box of a transformed box.</summary>
        public Box Apply(Box b)
        {
            var r = Box.Empty;
            Apply(b.X0, b.Y0, out var x, out var y); r.Add(x, y); Apply(b.X1, b.Y0, out x, out y); r.Add(x, y);
            Apply(b.X0, b.Y1, out x, out y); r.Add(x, y); Apply(b.X1, b.Y1, out x, out y); r.Add(x, y);
            return r;
        }
        public double Scale => Math.Sqrt(Math.Abs(Det));
        public double MaxScale => Math.Max(Math.Sqrt(A * A + B * B), Math.Sqrt(C * C + D * D));
        public static Mx From(double[] v) => v != null && v.Length >= 6 ? new Mx(v[0], v[1], v[2], v[3], v[4], v[5]) : Identity;
        public CosArray ToCos() => CosArray.Of(A, B, C, D, E, F);
        public string Ops => N(A) + " " + N(B) + " " + N(C) + " " + N(D) + " " + N(E) + " " + N(F);
        public static string N(double v) => CosOutput.Number(v);
    }

    /// <summary>Axis-aligned box in PDF user space (y up).</summary>
    internal struct Box
    {
        public double X0, Y0, X1, Y1;
        public Box(double x0, double y0, double x1, double y1) { X0 = Math.Min(x0, x1); Y0 = Math.Min(y0, y1); X1 = Math.Max(x0, x1); Y1 = Math.Max(y0, y1); }
        public static Box Empty => new Box { X0 = double.MaxValue, Y0 = double.MaxValue, X1 = double.MinValue, Y1 = double.MinValue };
        public bool IsEmpty => X1 < X0 || Y1 < Y0;
        public double W => X1 - X0; public double H => Y1 - Y0;
        public void Add(double x, double y) { if (x < X0) X0 = x; if (y < Y0) Y0 = y; if (x > X1) X1 = x; if (y > Y1) Y1 = y; }
        public void Add(Box b) { if (!b.IsEmpty) { Add(b.X0, b.Y0); Add(b.X1, b.Y1); } }
        public Box Inflate(double d) => new Box { X0 = X0 - d, Y0 = Y0 - d, X1 = X1 + d, Y1 = Y1 + d };
        public bool Hits(Box o) => !IsEmpty && !o.IsEmpty && X0 < o.X1 && o.X0 < X1 && Y0 < o.Y1 && o.Y0 < Y1;
        public bool Contains(Box o) => X0 <= o.X0 && Y0 <= o.Y0 && X1 >= o.X1 && Y1 >= o.Y1;
        public Box Intersect(Box o) => new Box { X0 = Math.Max(X0, o.X0), Y0 = Math.Max(Y0, o.Y0), X1 = Math.Min(X1, o.X1), Y1 = Math.Min(Y1, o.Y1) };
        public static Box From(double[] v) => v != null && v.Length >= 4 ? new Box(v[0], v[1], v[2], v[3]) : Empty;
        public CosArray ToCos() => CosArray.Of(Math.Round(X0, 4), Math.Round(Y0, 4), Math.Round(X1, 4), Math.Round(Y1, 4));
    }

    /// <summary>Maps between user space and page space (top-left origin, as displayed).</summary>
    internal sealed class PageGeometry
    {
        public readonly Box Visible, Media; public readonly int Rotation;
        public readonly Mx ToPage, ToUser;
        public float Width => (float)(Rotation % 180 == 0 ? Visible.W : Visible.H);
        public float Height => (float)(Rotation % 180 == 0 ? Visible.H : Visible.W);

        public PageGeometry(Box media, Box crop, int rotate)
        {
            if (media.IsEmpty || media.W <= 0 || media.H <= 0) media = new Box(0, 0, 612, 792);
            Media = media;
            var v = crop.IsEmpty || crop.W <= 0 || crop.H <= 0 ? media : crop.Intersect(media);
            if (v.IsEmpty || v.W <= 0 || v.H <= 0) v = media;
            Visible = v;
            Rotation = ((rotate / 90 % 4) + 4) % 4 * 90;
            switch (Rotation)
            {
                case 90: ToPage = new Mx(0, 1, 1, 0, -v.Y0, -v.X0); break;
                case 180: ToPage = new Mx(-1, 0, 0, 1, v.X1, -v.Y0); break;
                case 270: ToPage = new Mx(0, -1, -1, 0, v.Y1, v.X1); break;
                default: ToPage = new Mx(1, 0, 0, -1, -v.X0, v.Y1); break;
            }
            ToUser = ToPage.Inverse();
        }

        public static PageGeometry Read(CosDocument d, CosDict page)
        {
            Box B(string k) => Box.From(d.Nums(d.Resolve(d.Inherited(page, k)) as CosArray));
            return new PageGeometry(B("MediaBox"), B("CropBox"), CosDocument.ToInt(d.Resolve(d.Inherited(page, "Rotate"))));
        }

        public PointF ToPagePoint(double x, double y) { ToPage.Apply(x, y, out var px, out var py); return new PointF((float)px, (float)py); }
        public RectangleF ToPageRect(Box b)
        {
            var r = ToPage.Apply(b);
            return RectangleF.FromLTRB((float)r.X0, (float)r.Y0, (float)r.X1, (float)r.Y1);
        }
        public Box ToUserBox(RectangleF r) => ToUser.Apply(new Box(r.Left, r.Top, r.Right, r.Bottom));
        /// <summary>
        /// User-space matrix for a frame whose origin is the lower-left corner of a page-space rectangle, with x to the right and
        /// y up as the reader sees them.
        /// </summary>
        public Mx UprightFrame(RectangleF r) => new Mx(1, 0, 0, -1, r.Left, r.Bottom) * ToUser;
        /// <summary>Rotation part only, for appearance streams.</summary>
        public Mx UprightRotation { get { var m = new Mx(1, 0, 0, -1, 0, 0) * ToUser; m.E = m.F = 0; return m; } }
    }
}
