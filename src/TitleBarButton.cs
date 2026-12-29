using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace DotFloatChat
{
    internal enum IconKind
    {
        Back,
        Reload,
        Home,
        Url,
        Queue,
        Settings,
        Activity,
        Lock,
        Pin,
        Opacity,
        CollapseToDot,
        MinimizeTray,
        Close
    }

    internal sealed class TitleBarButton : Control
    {
        private bool _hovered;
        private bool _pressed;
        private bool _active;
        private int _badgeCount;

        public IconKind Kind { get; set; }
        public bool IsDanger { get; set; }

        public int BadgeCount
        {
            get { return _badgeCount; }
            set
            {
                int v = value < 0 ? 0 : value;
                if (_badgeCount != v)
                {
                    _badgeCount = v;
                    Invalidate();
                }
            }
        }

        public bool IsActive
        {
            get { return _active; }
            set
            {
                if (_active != value)
                {
                    _active = value;
                    Invalidate();
                }
            }
        }

        public TitleBarButton(IconKind kind)
        {
            Kind = kind;
            SetStyle(
                ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor,
                true);
            Size = new Size(28, 24);
            Cursor = Cursors.Hand;
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hovered = false;
            _pressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                _pressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _pressed = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // Hover / Active pill
            if (_hovered || _active)
            {
                Color bg;
                if (IsDanger && _hovered)
                {
                    bg = _pressed ? Color.FromArgb(190, 48, 56) : Color.FromArgb(224, 68, 76);
                }
                else if (_active)
                {
                    bg = _hovered ? Color.FromArgb(28, 78, 66) : Color.FromArgb(22, 58, 50);
                }
                else
                {
                    bg = _pressed ? Color.FromArgb(52, 59, 72) : Color.FromArgb(39, 44, 54);
                }

                using (GraphicsPath pill = CreateRoundedRect(new Rectangle(2, 2, Width - 4, Height - 4), 5))
                using (SolidBrush brush = new SolidBrush(bg))
                {
                    g.FillPath(brush, pill);
                }
            }

            Color fg;
            if (IsDanger && _hovered)
            {
                fg = Color.White;
            }
            else if (_active)
            {
                fg = Color.FromArgb(52, 211, 153);
            }
            else if (_hovered)
            {
                fg = Color.FromArgb(240, 244, 248);
            }
            else
            {
                fg = Color.FromArgb(156, 166, 182);
            }

            float cx = Width / 2f;
            float cy = Height / 2f;

            using (Pen pen = new Pen(fg, 1.5f))
            using (SolidBrush fill = new SolidBrush(fg))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                switch (Kind)
                {
                    case IconKind.Settings:
                        float radius=Width*0.21f;
                        g.DrawEllipse(pen,cx-radius,cy-radius,2*radius,2*radius);
                        g.DrawEllipse(pen,cx-radius*.35f,cy-radius*.35f,radius*.7f,radius*.7f);
                        for(int n=0;n<8;n++){
                            double a=n*System.Math.PI/4;
                            float dx=radius*(float)System.Math.Cos(a),dy=radius*(float)System.Math.Sin(a);
                            g.DrawLine(pen,cx+dx,cy+dy,cx+dx*1.34f,cy+dy*1.34f);
                        }
                        break;
                    case IconKind.Activity:
                        g.DrawLines(pen,new[]{new PointF(cx-7,cy),new PointF(cx-4,cy),new PointF(cx-2,cy-5),new PointF(cx+1,cy+5),new PointF(cx+4,cy-2),new PointF(cx+5,cy),new PointF(cx+7,cy)});
                        break;
                    case IconKind.Back:
                        g.DrawLine(pen, cx + 4f, cy, cx - 4f, cy);
                        g.DrawLine(pen, cx - 4f, cy, cx - 0.5f, cy - 3.5f);
                        g.DrawLine(pen, cx - 4f, cy, cx - 0.5f, cy + 3.5f);
                        break;

                    case IconKind.Reload:
                        g.DrawArc(pen, cx - 4.5f, cy - 4.5f, 9f, 9f, 35, 290);
                        g.DrawLine(pen, cx + 2.8f, cy - 4.8f, cx + 4.3f, cy - 1.5f);
                        g.DrawLine(pen, cx + 1.0f, cy - 2.0f, cx + 4.3f, cy - 1.5f);
                        break;

                    case IconKind.Home:
                        g.DrawLine(pen, cx - 5f, cy - 0.5f, cx, cy - 5f);
                        g.DrawLine(pen, cx, cy - 5f, cx + 5f, cy - 0.5f);
                        g.DrawLine(pen, cx - 3.6f, cy - 1.5f, cx - 3.6f, cy + 4.5f);
                        g.DrawLine(pen, cx + 3.6f, cy - 1.5f, cx + 3.6f, cy + 4.5f);
                        g.DrawLine(pen, cx - 3.6f, cy + 4.5f, cx + 3.6f, cy + 4.5f);
                        break;

                    case IconKind.Url:
                        g.DrawEllipse(pen, cx - 5f, cy - 5f, 10f, 10f);
                        g.DrawLine(pen, cx - 5f, cy, cx + 5f, cy);
                        g.DrawEllipse(pen, cx - 2.3f, cy - 5f, 4.6f, 10f);
                        break;

                    case IconKind.Queue:
                        // Stacked queue lines + small clock/play dot
                        g.DrawLine(pen, cx - 4.8f, cy - 3.6f, cx + 4.8f, cy - 3.6f);
                        g.DrawLine(pen, cx - 4.8f, cy, cx + 4.8f, cy);
                        g.DrawLine(pen, cx - 4.8f, cy + 3.6f, cx + 1.2f, cy + 3.6f);
                        g.FillEllipse(fill, cx + 2.6f, cy + 2.0f, 3.0f, 3.0f);
                        break;

                    case IconKind.Lock:
                        // Padlock body + shackle
                        g.DrawRectangle(pen, cx - 4f, cy - 0.5f, 8f, 5.5f);
                        if (_active)
                        {
                            g.DrawArc(pen, cx - 2.8f, cy - 5f, 5.6f, 6f, 180, 180);
                            g.DrawLine(pen, cx - 2.8f, cy - 2f, cx - 2.8f, cy - 0.5f);
                            g.DrawLine(pen, cx + 2.8f, cy - 2f, cx + 2.8f, cy - 0.5f);
                        }
                        else
                        {
                            // Open shackle when unlocked
                            g.DrawArc(pen, cx - 2.8f, cy - 5.2f, 5.6f, 5.8f, 180, 155);
                            g.DrawLine(pen, cx - 2.8f, cy - 2.3f, cx - 2.8f, cy - 0.5f);
                        }
                        break;

                    case IconKind.Pin:
                        // Pushpin silhouette
                        g.DrawLine(pen, cx - 3.2f, cy - 4.5f, cx + 3.2f, cy - 4.5f);
                        g.DrawLine(pen, cx - 2.2f, cy - 4.5f, cx - 2.2f, cy - 0.5f);
                        g.DrawLine(pen, cx + 2.2f, cy - 4.5f, cx + 2.2f, cy - 0.5f);
                        g.DrawLine(pen, cx - 4.2f, cy + 0.8f, cx + 4.2f, cy + 0.8f);
                        g.DrawLine(pen, cx - 2.2f, cy - 0.5f, cx - 4.2f, cy + 0.8f);
                        g.DrawLine(pen, cx + 2.2f, cy - 0.5f, cx + 4.2f, cy + 0.8f);
                        g.DrawLine(pen, cx, cy + 0.8f, cx, cy + 5.2f);
                        break;

                    case IconKind.Opacity:
                        // Half-filled droplet / contrast circle
                        g.DrawEllipse(pen, cx - 4.8f, cy - 4.8f, 9.6f, 9.6f);
                        g.FillPie(fill, cx - 4.8f, cy - 4.8f, 9.6f, 9.6f, -90, 180);
                        break;

                    case IconKind.CollapseToDot:
                        // Outer subtle ring + solid dot
                        g.DrawEllipse(pen, cx - 5.2f, cy - 5.2f, 10.4f, 10.4f);
                        g.FillEllipse(fill, cx - 2.4f, cy - 2.4f, 4.8f, 4.8f);
                        break;

                    case IconKind.MinimizeTray:
                        g.DrawLine(pen, cx - 4.5f, cy + 2f, cx + 4.5f, cy + 2f);
                        break;

                    case IconKind.Close:
                        g.DrawLine(pen, cx - 4f, cy - 4f, cx + 4f, cy + 4f);
                        g.DrawLine(pen, cx + 4f, cy - 4f, cx - 4f, cy + 4f);
                        break;
                }
            }

            if (_badgeCount > 0)
            {
                string txt = _badgeCount > 99 ? "99+" : _badgeCount.ToString();
                float bh = Math.Max(11f, Height * 0.44f);
                float bw = txt.Length >= 3 ? (bh * 1.65f) : (txt.Length == 2 ? (bh * 1.32f) : bh);
                RectangleF br = new RectangleF(Width - bw - 0.5f, 0.5f, bw, bh);
                using (GraphicsPath gp = CreateRoundedRect(Rectangle.Round(br), (int)(bh / 2f)))
                using (SolidBrush bgBrush = new SolidBrush(Color.FromArgb(16, 163, 127)))
                using (SolidBrush txtBrush = new SolidBrush(Color.White))
                using (Font f = new Font("Segoe UI", Math.Max(8f, bh * 0.72f), FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.FillPath(bgBrush, gp);
                    g.DrawString(txt, f, txtBrush, br, sf);
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(Rectangle r, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
