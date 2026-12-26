using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DotFloatChat
{
    internal static class IconHelper
    {
        public static Bitmap RenderDotBitmap(int size, bool hovered, bool pinned, double pulse)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                float pad = size * 0.14f;
                float d = size - pad * 2f;
                double p = Math.Max(0.0, Math.Min(1.0, pulse));

                // Soft feathered outer radial gradient (breathes emerald on unread pulse)
                float outerPad = size * 0.03f;
                float outerD = size - outerPad * 2f;
                using (GraphicsPath outerPath = new GraphicsPath())
                {
                    outerPath.AddEllipse(outerPad, outerPad, outerD, outerD);
                    using (PathGradientBrush pgb = new PathGradientBrush(outerPath))
                    {
                        if (hovered || p > 0.02)
                        {
                            int glowAlpha = hovered ? 145 : (int)(55 + p * 125);
                            pgb.CenterColor = Color.FromArgb(glowAlpha, 36, 200, 152);
                        }
                        else
                        {
                            pgb.CenterColor = Color.FromArgb(70, 10, 14, 22);
                        }
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, 0, 0, 0) };
                        g.FillPath(pgb, outerPath);
                    }
                }

                // Translucent smoked-glass gradient body
                RectangleF bodyRect = new RectangleF(pad, pad, d, d);
                using (LinearGradientBrush bodyBrush = new LinearGradientBrush(
                    bodyRect,
                    hovered ? Color.FromArgb(238, 30, 38, 48) : Color.FromArgb(198, 22, 26, 34),
                    hovered ? Color.FromArgb(238, 14, 18, 24) : Color.FromArgb(182, 12, 15, 20),
                    LinearGradientMode.ForwardDiagonal))
                {
                    g.FillEllipse(bodyBrush, bodyRect);
                }

                // Ultra-subtle gradient sheen ring
                int rimAlpha = hovered ? 190 : (p > 0.02 ? (int)(90 + p * 145) : (pinned ? 82 : 52));
                Color rimTop = (hovered || p > 0.02 || pinned)
                    ? Color.FromArgb(rimAlpha, 74, 222, 170)
                    : Color.FromArgb(rimAlpha, 140, 155, 175);
                Color rimBottom = (hovered || p > 0.02)
                    ? Color.FromArgb(Math.Max(40, rimAlpha / 2), 16, 163, 127)
                    : Color.FromArgb(18, 255, 255, 255);
                using (LinearGradientBrush rimBrush = new LinearGradientBrush(bodyRect, rimTop, rimBottom, LinearGradientMode.Vertical))
                using (Pen rimPen = new Pen(rimBrush, Math.Max(1.0f, size * 0.03f)))
                {
                    g.DrawEllipse(rimPen, bodyRect);
                }

                // Soft inner glow
                float haloSize = d * (hovered ? 0.62f : (float)(0.46 + p * 0.20));
                float haloPos = pad + (d - haloSize) / 2f;
                using (GraphicsPath haloPath = new GraphicsPath())
                {
                    haloPath.AddEllipse(haloPos, haloPos, haloSize, haloSize);
                    using (PathGradientBrush haloBrush = new PathGradientBrush(haloPath))
                    {
                        int hAlpha = hovered ? 145 : (int)(68 + p * 110);
                        haloBrush.CenterColor = Color.FromArgb(hAlpha, 52, 211, 153);
                        haloBrush.SurroundColors = new Color[] { Color.FromArgb(0, 16, 163, 127) };
                        g.FillPath(haloBrush, haloPath);
                    }
                }

                // Discreet center dot core
                float coreSize = d * (hovered ? 0.30f : (float)(0.24 + p * 0.08));
                float corePos = pad + (d - coreSize) / 2f;
                RectangleF coreRect = new RectangleF(corePos, corePos, coreSize, coreSize);
                using (LinearGradientBrush coreBrush = new LinearGradientBrush(
                    coreRect,
                    (hovered || p > 0.2) ? Color.FromArgb(250, 110, 231, 183) : Color.FromArgb(200, 82, 200, 158),
                    (hovered || p > 0.2) ? Color.FromArgb(250, 16, 163, 127) : Color.FromArgb(185, 16, 145, 115),
                    LinearGradientMode.ForwardDiagonal))
                {
                    g.FillEllipse(coreBrush, coreRect);
                }
            }
            return bmp;
        }

        public static Bitmap RenderDotBitmap(int size, bool hovered, bool pinned)
        {
            return RenderDotBitmap(size, hovered, pinned, 0.0);
        }

        public static Bitmap RenderEdgePillBitmap(int width, int height, bool onLeftEdge, bool hovered, bool pinned, double pulse)
        {
            Bitmap bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                double p = Math.Max(0.0, Math.Min(1.0, pulse));
                float pillW = hovered ? Math.Max(6f, width * 0.54f) : Math.Max(4.5f, width * 0.42f);
                float pillH = height * 0.78f;
                float py = (height - pillH) / 2f;
                float px = onLeftEdge ? 1.5f : (width - pillW - 1.5f);

                // Soft glow bleed around the edge pill
                RectangleF glowRect = new RectangleF(
                    Math.Max(0f, px - 3f),
                    Math.Max(0f, py - 4f),
                    Math.Min(width, pillW + 6f),
                    Math.Min(height, pillH + 8f));
                using (GraphicsPath glowPath = CreateCapsule(glowRect))
                using (PathGradientBrush pgb = new PathGradientBrush(glowPath))
                {
                    if (hovered || p > 0.02)
                    {
                        int a = hovered ? 150 : (int)(50 + p * 145);
                        pgb.CenterColor = Color.FromArgb(a, 45, 212, 160);
                    }
                    else
                    {
                        pgb.CenterColor = Color.FromArgb(60, 12, 18, 26);
                    }
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, 0, 0, 0) };
                    g.FillPath(pgb, glowPath);
                }

                // Translucent sleek vertical glass bar
                RectangleF bodyRect = new RectangleF(px, py, pillW, pillH);
                using (GraphicsPath bodyPath = CreateCapsule(bodyRect))
                {
                    Color cTop = (hovered || p > 0.1)
                        ? Color.FromArgb(235, 36, 98, 82)
                        : Color.FromArgb(195, 28, 36, 46);
                    Color cBot = (hovered || p > 0.1)
                        ? Color.FromArgb(235, 18, 56, 48)
                        : Color.FromArgb(185, 16, 20, 28);
                    using (LinearGradientBrush bodyBrush = new LinearGradientBrush(bodyRect, cTop, cBot, LinearGradientMode.Vertical))
                    {
                        g.FillPath(bodyBrush, bodyPath);
                    }

                    // Delicate inner luminous filament
                    float filW = Math.Max(2f, pillW * 0.42f);
                    float filH = pillH * (hovered ? 0.62f : (float)(0.42 + p * 0.25));
                    float fx = px + (pillW - filW) / 2f;
                    float fy = py + (pillH - filH) / 2f;
                    RectangleF filRect = new RectangleF(fx, fy, filW, filH);
                    using (GraphicsPath filPath = CreateCapsule(filRect))
                    {
                        int fa = hovered ? 245 : (int)(135 + p * 115);
                        Color fTop = Color.FromArgb(fa, 110, 231, 183);
                        Color fBot = Color.FromArgb(fa, 16, 163, 127);
                        using (LinearGradientBrush filBrush = new LinearGradientBrush(filRect, fTop, fBot, LinearGradientMode.Vertical))
                        {
                            g.FillPath(filBrush, filPath);
                        }
                    }

                    // Hairline edge highlight
                    int edgeA = hovered ? 175 : (pinned ? 75 : 48);
                    using (Pen pen = new Pen(Color.FromArgb(edgeA, 82, 215, 170), 0.9f))
                    {
                        g.DrawPath(pen, bodyPath);
                    }
                }
            }
            return bmp;
        }

        private static GraphicsPath CreateCapsule(RectangleF rect)
        {
            GraphicsPath path = new GraphicsPath();
            float r = Math.Min(rect.Width, rect.Height);
            if (r <= 0.5f)
            {
                path.AddRectangle(rect);
                return path;
            }
            if (rect.Width < rect.Height)
            {
                path.AddArc(rect.X, rect.Y, rect.Width, rect.Width, 180, 180);
                path.AddArc(rect.X, rect.Bottom - rect.Width, rect.Width, rect.Width, 0, 180);
            }
            else
            {
                path.AddArc(rect.X, rect.Y, rect.Height, rect.Height, 90, 180);
                path.AddArc(rect.Right - rect.Height, rect.Y, rect.Height, rect.Height, 270, 180);
            }
            path.CloseFigure();
            return path;
        }

        public static Icon CreateIcon(int size)
        {
            using (Bitmap bmp = RenderDotBitmap(size, true, true, 0.0))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }
    }
}
