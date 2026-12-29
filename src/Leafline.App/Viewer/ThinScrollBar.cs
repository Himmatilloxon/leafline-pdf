using System;
using System.Drawing;
using System.Windows.Forms;

namespace Leafline.App
{
    /// <summary>Flat scroll bar with double precision range, so long documents at 6400 % keep working.</summary>
    internal sealed class ThinScrollBar : Control
    {
        public readonly bool Vertical;
        double max, page, value; bool hover; int grab = -1; Timer repeat; int repeatDir;
        public event Action<double> Scrolled; // user action only
        /// <summary>Text for assistive technology, e.g. "Page 3 of 10".</summary>
        public Func<string> Describe;

        public ThinScrollBar(bool vertical)
        {
            Vertical = vertical; TabStop = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            Name = AccessibleName = vertical ? "Vertical scroll bar" : "Horizontal scroll bar"; AccessibleRole = AccessibleRole.ScrollBar;
        }
        public double Value => value;
        /// <param name="total">content length</param><param name="view">visible length</param>
        public void Set(double total, double view, double v)
        {
            double m = total - view < 1 ? 0 : total - view; v = Math.Max(0, Math.Min(m, v));
            if (m == max && view == page && v == value) return;
            max = m; page = view; value = v; Enabled = m > 0; Invalidate();
        }
        int Length => Vertical ? Height : Width;
        int ThumbSize => max <= 0 ? Length : (int)Math.Max(this.Px(28), Length * page / (max + page));
        int ThumbPos => max <= 0 ? 0 : (int)((Length - ThumbSize) * value / max);
        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Theme.Current; e.Graphics.Clear(t.Window);
            if (max <= 0) return;
            int pad = this.Px(hover || grab >= 0 ? 3 : 4);
            var r = Vertical ? new Rectangle(pad, ThumbPos + 2, Width - 2 * pad, ThumbSize - 4) : new Rectangle(ThumbPos + 2, pad, ThumbSize - 4, Height - 2 * pad);
            using (var b = new SolidBrush(Color.FromArgb(grab >= 0 ? 220 : hover ? 170 : 120, t.SubtleText))) e.Graphics.FillRectangle(b, r);
        }
        void User(double v) { v = Math.Max(0, Math.Min(max, v)); if (v == value) return; value = v; Invalidate(); Scrolled?.Invoke(v); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || max <= 0) return;
            int p = Vertical ? e.Y : e.X;
            if (p >= ThumbPos && p < ThumbPos + ThumbSize) { grab = p - ThumbPos; Invalidate(); return; }
            repeatDir = p < ThumbPos ? -1 : 1; User(value + repeatDir * page * 0.9);
            if (repeat == null) { repeat = new Timer(); repeat.Tick += (s, a) => { repeat.Interval = 60; int q = Vertical ? PointToClient(MousePosition).Y : PointToClient(MousePosition).X; if ((repeatDir < 0 && q < ThumbPos) || (repeatDir > 0 && q > ThumbPos + ThumbSize)) User(value + repeatDir * page * 0.9); else repeat.Stop(); }; }
            repeat.Interval = 350; repeat.Start();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (grab >= 0 && Length > ThumbSize) User(((Vertical ? e.Y : e.X) - grab) * max / (Length - ThumbSize));
        }
        protected override void OnMouseUp(MouseEventArgs e) { grab = -1; repeat?.Stop(); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) repeat?.Dispose(); base.Dispose(disposing); }
        protected override AccessibleObject CreateAccessibilityInstance() => new Acc(this);
        sealed class Acc : ControlAccessibleObject
        {
            readonly ThinScrollBar o; public Acc(ThinScrollBar s) : base(s) { o = s; }
            public override string Value { get => o.max <= 0 ? "0" : (100 * o.value / o.max).ToString("0"); set { if (double.TryParse(value, out var v)) o.User(v * o.max / 100); } }
            public override string Description => o.Describe?.Invoke();
        }
    }
}
