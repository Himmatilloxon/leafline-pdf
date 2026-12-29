using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Leafline.App
{
    /// <summary>Document tabs: click, close box, middle click, drag to reorder, wheel to scroll. Index -1 is the Home tab.</summary>
    internal sealed class TabStrip : Control
    {
        public readonly List<DocumentTab> Tabs = new List<DocumentTab>();
        public event Action<int> Selected, CloseClicked; public event Action<int, Point> MenuRequested; public event Action Reordered;
        int active = -1, hover = -2, scroll, dragging = -1; bool hoverClose; Point down; readonly ToolTip tip = new ToolTip();
        public TabStrip()
        {
            AllowDrop = true; Name = "DocumentTabs"; AccessibleName = "Document tabs"; AccessibleRole = AccessibleRole.PageTabList; TabStop = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); SetStyle(ControlStyles.Selectable, false);
        }
        public int Active { get => active; set { active = value; EnsureVisible(); Invalidate(); } }
        int HomeW => this.Px(44);
        int TabW => Math.Max(this.Px(90), Math.Min(this.Px(220), Tabs.Count == 0 ? this.Px(220) : (Width - HomeW - this.Px(4)) / Tabs.Count));
        Rectangle Bounds1(int i) => i < 0 ? new Rectangle(this.Px(2), this.Px(3), HomeW - this.Px(4), Height - this.Px(3)) : new Rectangle(HomeW + i * TabW - scroll, this.Px(3), TabW - this.Px(2), Height - this.Px(3));
        Rectangle CloseBox(int i) { var r = Bounds1(i); int s = this.Px(16); return new Rectangle(r.Right - s - this.Px(6), r.Y + (r.Height - s) / 2, s, s); }
        void EnsureVisible()
        {
            int max = Math.Max(0, HomeW + Tabs.Count * TabW - Width); if (active >= 0) { int x = active * TabW; if (x < scroll) scroll = x; if (x + TabW > scroll + Width - HomeW) scroll = x + TabW - (Width - HomeW); }
            scroll = Math.Max(0, Math.Min(max, scroll));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); EnsureVisible(); }
        int HitTab(Point p) { if (Bounds1(-1).Contains(p)) return -1; if (p.X > HomeW) for (int i = 0; i < Tabs.Count; i++) if (Bounds1(i).Contains(p)) return i; return -2; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var t = Theme.Current; g.Clear(t.Window); g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var line = new Pen(t.Border)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
            DrawTab(g, t, -1); g.SetClip(new Rectangle(HomeW, 0, Width - HomeW, Height)); for (int i = 0; i < Tabs.Count; i++) DrawTab(g, t, i);
        }
        void DrawTab(Graphics g, Theme t, int i)
        {
            var r = Bounds1(i); if (r.Right < 0 || r.X > Width) return; bool on = i == active;
            if (on || i == hover)
                using (var b = new SolidBrush(on ? t.Surface : t.Hover)) using (var p = new GraphicsPath())
                {
                    int d = this.Px(8); p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddLine(r.Right, r.Bottom, r.X, r.Bottom); g.FillPath(b, p);
                    if (on) using (var a = new SolidBrush(t.Accent)) g.FillRectangle(a, r.X + d / 2, r.Y, r.Width - d, this.Px(2));
                }
            int s = this.Px(18);
            if (i < 0) { g.DrawImage(Icons.Get("home", s, t), r.X + (r.Width - s) / 2, r.Y + (r.Height - s) / 2); return; }
            var c = CloseBox(i); var text = Rectangle.FromLTRB(r.X + this.Px(10), r.Y, c.X - this.Px(4), r.Bottom);
            TextRenderer.DrawText(g, Tabs[i].Caption, Font, text, on ? t.Text : t.SubtleText, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            if (i == hover && hoverClose) using (var b = new SolidBrush(t.Pressed)) g.FillRectangle(b, c);
            if (on || i == hover) { int x = this.Px(14); g.DrawImage(Icons.Get("close", x, t), c.X + (c.Width - x) / 2, c.Y + (c.Height - x) / 2); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && dragging >= 0 && Math.Abs(e.X - down.X) > this.Px(8))
            {
                int to = Math.Max(0, Math.Min(Tabs.Count - 1, (e.X - HomeW + scroll) / Math.Max(1, TabW)));
                if (to != dragging) { var t = Tabs[dragging]; Tabs.RemoveAt(dragging); Tabs.Insert(to, t); if (active == dragging) active = to; dragging = to; down.X = Bounds1(to).X + TabW / 2; Reordered?.Invoke(); Invalidate(); }
                return;
            }
            int h = HitTab(e.Location); bool c = h >= 0 && CloseBox(h).Contains(e.Location);
            if (h != hover || c != hoverClose) { if (h != hover) tip.SetToolTip(this, h == -1 ? "Home" : h >= 0 ? Tabs[h].Document.FilePath ?? Tabs[h].Caption : null); hover = h; hoverClose = c; Invalidate(); }
        }
        // Pages or files held over a tab: the document comes to the front after a moment, so the pages can be dropped among its thumbnails.
        int dragTab = -2, dragSince; public event Action<int> PagesHeld;
        protected override void OnDragEnter(DragEventArgs e) { dragTab = -2; OnDragOver(e); }
        protected override void OnDragOver(DragEventArgs e)
        {
            e.Effect = MainForm.Dropped(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None; if (ThumbnailPane.DraggedPages(e) == null) return;
            int h = HitTab(PointToClient(new Point(e.X, e.Y))); if (h != dragTab) { dragTab = h; dragSince = Environment.TickCount; hover = h; Invalidate(); return; }
            if (h >= 0 && h != active && unchecked(Environment.TickCount - dragSince) > 450) PagesHeld?.Invoke(h);
        }
        protected override void OnDragLeave(EventArgs e) { base.OnDragLeave(e); hover = dragTab = -2; Invalidate(); }
        protected override void OnDragDrop(DragEventArgs e) => (FindForm() as MainForm)?.OpenDropped(e);
        protected override void OnMouseLeave(EventArgs e) { hover = -2; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            int h = HitTab(e.Location); down = e.Location; dragging = -1; if (h == -2) return;
            if (e.Button == MouseButtons.Middle) { if (h >= 0) CloseClicked?.Invoke(h); return; }
            if (h >= 0 && e.Button == MouseButtons.Left && CloseBox(h).Contains(e.Location)) { CloseClicked?.Invoke(h); return; }
            Selected?.Invoke(h); dragging = h;
        }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = -1; if (e.Button == MouseButtons.Right) { int h = HitTab(e.Location); if (h >= 0) MenuRequested?.Invoke(h, e.Location); } }
        protected override void OnMouseWheel(MouseEventArgs e) { scroll -= Math.Sign(e.Delta) * this.Px(80); scroll = Math.Max(0, Math.Min(Math.Max(0, HomeW + Tabs.Count * TabW - Width), scroll)); Invalidate(); }
        protected override void Dispose(bool d) { if (d) tip.Dispose(); base.Dispose(d); }

        protected override AccessibleObject CreateAccessibilityInstance() => new Acc(this);
        sealed class Acc : ControlAccessibleObject
        {
            readonly TabStrip o; public Acc(TabStrip t) : base(t) { o = t; }
            public override int GetChildCount() => o.Tabs.Count + 1;
            public override AccessibleObject GetChild(int i) => i < 0 || i > o.Tabs.Count ? null : new Item(o, i - 1);
            public override AccessibleObject HitTest(int x, int y) { int h = o.HitTab(o.PointToClient(new Point(x, y))); return h == -2 ? this : (AccessibleObject)new Item(o, h); }
        }
        sealed class Item : AccessibleObject
        {
            readonly TabStrip o; readonly int i; public Item(TabStrip t, int index) { o = t; i = index; }
            public override string Name { get => i < 0 ? "Home" : i < o.Tabs.Count ? o.Tabs[i].Caption : ""; set { } }
            public override AccessibleRole Role => AccessibleRole.PageTab;
            public override AccessibleObject Parent => o.AccessibilityObject;
            public override Rectangle Bounds => o.RectangleToScreen(o.Bounds1(i));
            public override AccessibleStates State => AccessibleStates.Selectable | (i == o.active ? AccessibleStates.Selected : 0);
            public override string DefaultAction => "Select";
            public override void DoDefaultAction() => o.Selected?.Invoke(i);
        }
    }
}
