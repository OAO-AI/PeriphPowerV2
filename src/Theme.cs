using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace PeriphPower
{
    /// <summary>
    /// Win11-widget style palette. Every visual is vector-drawn with GDI+;
    /// no image resources, so the exe stays tiny.
    /// </summary>
    internal static class Theme
    {
        public static readonly Color TextMain = Color.FromArgb(24, 38, 34);
        public static readonly Color TextSub = Color.FromArgb(116, 134, 130);
        public static readonly Color TextFaint = Color.FromArgb(158, 174, 170);
        public static readonly Color GreenDeep = Color.FromArgb(10, 105, 66);
        public static readonly Color PanelBg = Color.FromArgb(250, 253, 252);
        public static readonly Color CardBg = Color.FromArgb(255, 255, 255);
        public static readonly Color CardBorder = Color.FromArgb(231, 240, 236);
        public static readonly Color Track = Color.FromArgb(230, 238, 235);
        public static readonly Color Divider = Color.FromArgb(233, 241, 238);
        public static readonly Color HintBg = Color.FromArgb(236, 248, 242);
        public static readonly Color HintText = Color.FromArgb(36, 122, 84);
        public static readonly Color DropdownBg = Color.FromArgb(247, 250, 249);
        public static readonly Color DropdownBorder = Color.FromArgb(222, 233, 228);

        // Header gradient: mint green -> sky blue (reference image 1).
        public static readonly Color HeaderA = Color.FromArgb(203, 242, 220);
        public static readonly Color HeaderB = Color.FromArgb(214, 235, 250);
        public static readonly Color HeaderText = Color.FromArgb(18, 62, 44);

        public static readonly Color BrandA = Color.FromArgb(16, 156, 106);
        public static readonly Color BrandB = Color.FromArgb(56, 174, 214);
        public static readonly Color BrandC = Color.FromArgb(108, 132, 240);

        public static readonly Color HighA = Color.FromArgb(11, 140, 88);
        public static readonly Color HighB = Color.FromArgb(64, 199, 152);
        public static readonly Color MidA = Color.FromArgb(232, 150, 20);
        public static readonly Color MidB = Color.FromArgb(250, 205, 80);
        public static readonly Color LowA = Color.FromArgb(226, 62, 84);
        public static readonly Color LowB = Color.FromArgb(250, 150, 168);
        public static readonly Color ChargeA = Color.FromArgb(44, 122, 232);
        public static readonly Color ChargeB = Color.FromArgb(130, 190, 250);
        public static readonly Color OffA = Color.FromArgb(148, 163, 160);
        public static readonly Color OffB = Color.FromArgb(203, 213, 210);
        public static readonly Color UnknownA = Color.FromArgb(108, 140, 150);
        public static readonly Color UnknownB = Color.FromArgb(166, 192, 198);

        private static readonly string FontName = PickFont();
        public static readonly Font FTitle = new Font(FontName, 17f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font FSection = new Font(FontName, 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font FSetting = new Font(FontName, 11.5f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font FModel = new Font(FontName, 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font FVendor = new Font(FontName, 10f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font FBody = new Font(FontName, 11f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font FSmall = new Font(FontName, 10f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font FTiny = new Font(FontName, 9f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font FPct = new Font(FontName, 36f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font FPctSmall = new Font(FontName, 26f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font FPctUnit = new Font(FontName, 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        public static readonly Font FIconDigit = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);

        // StringFormat has no finalizer; a GDI+ native handle is released only
        // on Dispose. These were allocated per paint and leaked until GDI+
        // exhausted. Cache the fixed combinations for the whole process.
        private static readonly StringFormat SfCenter = MakeSf(StringAlignment.Center, StringAlignment.Center, false);
        private static readonly StringFormat SfNearEllipsis = MakeSf(StringAlignment.Near, StringAlignment.Center, true);

        private static StringFormat MakeSf(StringAlignment align, StringAlignment line, bool ellipsis)
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = align;
            sf.LineAlignment = line;
            if (ellipsis)
            {
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
            }
            return sf;
        }

        private static string PickFont()
        {
            try
            {
                FontFamily ff = new FontFamily("Microsoft YaHei UI");
                string n = ff.Name;
                ff.Dispose();
                return n;
            }
            catch (Exception)
            {
                return "Segoe UI";
            }
        }

        public struct Gradient
        {
            public Color A;
            public Color B;
            public Gradient(Color a, Color b) { A = a; B = b; }
        }

        /// <summary>
        /// Status colour for a device. The low-battery threshold comes from the
        /// user setting (10..30%): below it the level turns red, which is what
        /// the "低电量变色" setting is supposed to control. The old build used a
        /// hard-coded 30%, so changing the setting had no visible effect.
        /// </summary>
        public static Gradient State(PowerDevice d, int lowThreshold)
        {
            if (!d.Connected) return new Gradient(OffA, OffB);
            if (!d.LevelKnown) return new Gradient(UnknownA, UnknownB);
            if (d.Charging) return new Gradient(ChargeA, ChargeB);
            int low = lowThreshold;
            if (low < 5) low = 20;
            if (low > 50) low = 50;
            if (d.Level < low) return new Gradient(LowA, LowB);
            if (d.Level < 60) return new Gradient(MidA, MidB);
            return new Gradient(HighA, HighB);
        }

        public static Color Mix(Color a, Color b, double t)
        {
            if (t < 0) t = 0;
            if (t > 1) t = 1;
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        /// <summary>Mix a status colour with white by the given percentage.</summary>
        public static Color Tint(Color c, int percent)
        {
            return Mix(c, Color.White, percent / 100.0);
        }

        public static GraphicsPath Rounded(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static LinearGradientBrush Linear(Rectangle r, Gradient g)
        {
            return new LinearGradientBrush(r, g.A, g.B, LinearGradientMode.Horizontal);
        }

        public static LinearGradientBrush Brand(Rectangle r)
        {
            LinearGradientBrush b = new LinearGradientBrush(r, BrandA, BrandC, LinearGradientMode.Horizontal);
            ColorBlend cb = new ColorBlend();
            cb.Colors = new Color[] { BrandA, BrandB, BrandC };
            cb.Positions = new float[] { 0f, 0.52f, 1f };
            b.InterpolationColors = cb;
            return b;
        }

        public static LinearGradientBrush Header(Rectangle r)
        {
            return new LinearGradientBrush(r, HeaderA, HeaderB, LinearGradientMode.Horizontal);
        }

        public static void FillRounded(Graphics g, Rectangle r, int radius, Color color)
        {
            using (GraphicsPath p = Rounded(r, radius))
            using (SolidBrush b = new SolidBrush(color)) g.FillPath(b, p);
        }

        public static void FillRoundedGradient(Graphics g, Rectangle r, int radius, Gradient grad)
        {
            using (GraphicsPath p = Rounded(r, radius))
            using (LinearGradientBrush b = Linear(r, grad)) g.FillPath(b, p);
        }

        public static void OutlineRounded(Graphics g, Rectangle r, int radius, Color color, float width)
        {
            using (GraphicsPath p = Rounded(r, radius))
            using (Pen pen = new Pen(color, width)) g.DrawPath(pen, p);
        }

        public static void GradientText(Graphics g, string text, Font font, Rectangle r, Gradient grad, StringFormat sf)
        {
            Rectangle safe = new Rectangle(r.X, r.Y, Math.Max(1, r.Width), Math.Max(1, r.Height));
            using (LinearGradientBrush b = Linear(safe, grad)) g.DrawString(text, font, b, safe, sf);
        }

        public static void DrawStatusDot(Graphics g, Point center, Gradient grad)
        {
            Rectangle r = new Rectangle(center.X - 4, center.Y - 4, 8, 8);
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(r);
                using (PathGradientBrush b = new PathGradientBrush(p))
                {
                    b.CenterColor = Mix(grad.A, Color.White, 0.25);
                    b.SurroundColors = new Color[] { grad.A };
                    g.FillPath(b, p);
                }
            }
        }

        public static void DrawToggle(Graphics g, Rectangle r, bool on)
        {
            if (on) FillRoundedGradient(g, r, r.Height / 2, new Gradient(BrandA, BrandB));
            else FillRounded(g, r, r.Height / 2, Color.FromArgb(216, 226, 222));
            int d = r.Height - 6;
            Rectangle knob = new Rectangle(on ? r.Right - d - 3 : r.X + 3, r.Y + 3, d, d);
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddEllipse(knob);
                using (SolidBrush b = new SolidBrush(Color.White)) g.FillPath(b, p);
            }
        }

        public static void DrawChip(Graphics g, Rectangle r, string text, bool active)
        {
            FillRounded(g, r, 8, active ? Color.FromArgb(229, 246, 237) : Color.FromArgb(242, 246, 245));
            using (SolidBrush b = new SolidBrush(active ? GreenDeep : TextSub))
            {
                g.DrawString(text, FSmall, b, r, SfCenter);
            }
        }

        // ---- Reference-image 1 controls -----------------------------------

        public static void DrawPillButton(Graphics g, Rectangle r, string text, bool hovered, bool primary)
        {
            Color bg = primary ? Color.White : (hovered ? Color.FromArgb(255, 255, 255) : Color.FromArgb(248, 253, 251));
            FillRounded(g, r, 9, bg);
            OutlineRounded(g, r, 9, hovered ? BrandA : Color.FromArgb(214, 230, 223), 1f);
            using (SolidBrush b = new SolidBrush(hovered ? BrandA : TextMain))
            {
                g.DrawString(text, FSetting, b, r, SfCenter);
            }
        }

        public static void DrawDropdown(Graphics g, Rectangle r, string text, bool hovered, bool enabled)
        {
            Color bg = enabled ? (hovered ? Color.FromArgb(238, 248, 243) : DropdownBg) : Color.FromArgb(246, 248, 247);
            FillRounded(g, r, 7, bg);
            OutlineRounded(g, r, 7, DropdownBorder, 1f);
            using (SolidBrush b = new SolidBrush(enabled ? TextMain : TextFaint))
            {
                g.DrawString(text, FSetting, b, new Rectangle(r.X + 9, r.Y, r.Width - 26, r.Height), SfNearEllipsis);
            }
            using (Pen p = new Pen(enabled ? TextSub : TextFaint, 1.3f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                int cx = r.Right - 12;
                int cy = r.Y + r.Height / 2;
                g.DrawLine(p, cx - 4, cy - 2, cx, cy + 2);
                g.DrawLine(p, cx, cy + 2, cx + 4, cy - 2);
            }
        }

        public static void DrawCheckbox(Graphics g, Rectangle r, bool checkedState)
        {
            Rectangle box = new Rectangle(r.X, r.Y + 3, 15, 15);
            if (checkedState)
            {
                FillRoundedGradient(g, box, 4, new Gradient(BrandA, BrandB));
                using (Pen p = new Pen(Color.White, 1.8f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawLine(p, box.X + 3, box.Y + 8, box.X + 6, box.Y + 11);
                    g.DrawLine(p, box.X + 6, box.Y + 11, box.X + 12, box.Y + 4);
                }
            }
            else
            {
                FillRounded(g, box, 4, Color.White);
                OutlineRounded(g, box, 4, Color.FromArgb(198, 214, 208), 1.2f);
            }
        }

        public static void DrawArrow(Graphics g, Rectangle r, bool left, bool enabled)
        {
            FillRounded(g, r, 7, Color.FromArgb(248, 251, 250));
            OutlineRounded(g, r, 7, CardBorder, 1f);
            using (Pen p = new Pen(enabled ? TextSub : TextFaint, 1.5f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                int cx = r.X + r.Width / 2;
                int cy = r.Y + r.Height / 2;
                if (left)
                {
                    g.DrawLine(p, cx + 2, cy - 4, cx - 2, cy);
                    g.DrawLine(p, cx - 2, cy, cx + 2, cy + 4);
                }
                else
                {
                    g.DrawLine(p, cx - 2, cy - 4, cx + 2, cy);
                    g.DrawLine(p, cx + 2, cy, cx - 2, cy + 4);
                }
            }
        }

        public static void DrawCloseGlyph(Graphics g, Rectangle r, Color c)
        {
            using (Pen p = new Pen(c, 1.7f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                int d = 5;
                int cx = r.X + r.Width / 2;
                int cy = r.Y + r.Height / 2;
                g.DrawLine(p, cx - d, cy - d, cx + d, cy + d);
                g.DrawLine(p, cx + d, cy - d, cx - d, cy + d);
            }
        }

        public static void DrawBatteryGlyph(Graphics g, Rectangle r, Color c)
        {
            float x = r.X + r.Width * 0.18f;
            float y = r.Y + r.Height * 0.30f;
            float w = r.Width * 0.60f;
            float h = r.Height * 0.40f;
            using (Pen p = new Pen(c, 1.9f))
            using (SolidBrush fill = new SolidBrush(c))
            {
                p.LineJoin = LineJoin.Round;
                using (GraphicsPath path = Rounded(new Rectangle((int)x, (int)y, (int)w, (int)h), 3))
                    g.DrawPath(p, path);
                g.FillRectangle(fill, x + w + 1.5f, y + h * 0.30f, 2.2f, h * 0.40f);
            }
            using (SolidBrush b = new SolidBrush(c))
            {
                GraphicsPath bolt = new GraphicsPath();
                float cx = x + w * 0.52f;
                bolt.AddPolygon(new PointF[] {
                    new PointF(cx + 1.5f, y + 2f), new PointF(cx - 3.5f, y + h * 0.55f),
                    new PointF(cx - 0.2f, y + h * 0.55f), new PointF(cx - 1.8f, y + h - 2f),
                    new PointF(cx + 3.4f, y + h * 0.45f), new PointF(cx + 0.2f, y + h * 0.45f) });
                g.FillPath(b, bolt);
            }
        }

        public static void DrawRefreshGlyph(Graphics g, Rectangle r, Color c)
        {
            Rectangle arc = new Rectangle(r.X + 6, r.Y + 6, r.Width - 12, r.Height - 12);
            using (Pen p = new Pen(c, 1.8f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawArc(p, arc, 35, 290);
            }
            using (SolidBrush b = new SolidBrush(c))
            {
                PointF tip = new PointF(arc.Right - 0.5f, arc.Y + arc.Height * 0.18f);
                g.FillPolygon(b, new PointF[] { tip,
                    new PointF(tip.X - 5.5f, tip.Y - 0.5f), new PointF(tip.X - 1.5f, tip.Y + 4.5f) });
            }
        }

        // ---- Reference-image 2 controls -----------------------------------
        public static readonly Color MenuBg = Color.FromArgb(255, 255, 255);
        public static readonly Color MenuHover = Color.FromArgb(240, 244, 250);
        public static readonly Color MenuDivider = Color.FromArgb(229, 236, 244);
        public static readonly Color MenuTitle = Color.FromArgb(126, 140, 158);
        public static readonly Font FMenu = new Font(FontName, 14f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font FMenuTitle = new Font(FontName, 11f, FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font FBigPct = new Font(FontName, 42f, FontStyle.Bold, GraphicsUnit.Pixel);

        /// <summary>Vertical battery glyph with a green(top)->blue(bottom) gradient fill.</summary>
        public static void DrawVerticalBattery(Graphics g, Rectangle r, int level, bool known, Gradient grad)
        {
            Rectangle cap = new Rectangle(r.X + r.Width / 3, r.Y - 3, r.Width / 3, 3);
            FillRounded(g, cap, 1, Color.FromArgb(186, 200, 198));
            using (GraphicsPath p = Rounded(r, 5))
            using (Pen pen = new Pen(Color.FromArgb(206, 218, 216), 1.4f))
            {
                g.DrawPath(pen, p);
            }
            Rectangle inner = new Rectangle(r.X + 3, r.Y + 3, r.Width - 6, r.Height - 6);
            FillRounded(g, inner, 3, Color.FromArgb(240, 246, 245));
            if (!known) return;
            int fillH = (int)(inner.Height * level / 100.0);
            if (fillH <= 0) return;
            Rectangle fill = new Rectangle(inner.X, inner.Bottom - fillH, inner.Width, fillH);
            using (GraphicsPath fp = Rounded(fill, 3))
            using (LinearGradientBrush b = new LinearGradientBrush(fill, grad.A, grad.B, LinearGradientMode.Vertical))
            {
                ColorBlend cb = new ColorBlend();
                cb.Colors = new Color[] { grad.A, grad.B }; // green on top, blue at bottom
                cb.Positions = new float[] { 0f, 1f };
                b.InterpolationColors = cb;
                g.FillPath(b, fp);
            }
        }

        public static void DrawGearGlyph(Graphics g, Rectangle r, Color c)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            float outer = Math.Min(r.Width, r.Height) * 0.40f;
            float inner = outer * 0.60f;
            using (Pen p = new Pen(c, 1.6f))
            {
                p.LineJoin = LineJoin.Round;
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4.0;
                    g.DrawLine(p,
                        cx + (float)(Math.Cos(a) * inner), cy + (float)(Math.Sin(a) * inner),
                        cx + (float)(Math.Cos(a) * outer), cy + (float)(Math.Sin(a) * outer));
                }
                g.DrawEllipse(p, cx - inner, cy - inner, inner * 2, inner * 2);
                g.DrawEllipse(p, cx - inner * 0.34f, cy - inner * 0.34f, inner * 0.68f, inner * 0.68f);
            }
        }

        public static void DrawDeviceIcon(Graphics g, Rectangle r, DeviceKind kind, Color c)
        {
            using (Pen p = new Pen(c, 1.6f))
            using (SolidBrush fill = new SolidBrush(c))
            {
                p.LineJoin = LineJoin.Round;
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                float cx = r.X + r.Width / 2f;
                float cy = r.Y + r.Height / 2f;
                float w = r.Width * 0.50f;
                float h = r.Height * 0.58f;

                switch (kind)
                {
                    case DeviceKind.Mouse:
                        using (GraphicsPath mp = Rounded(new Rectangle((int)(cx - w / 2), (int)(cy - h / 2), (int)w, (int)h), (int)(w / 2.2)))
                            g.DrawPath(p, mp);
                        g.DrawLine(p, cx, cy - h / 2, cx, cy - h / 2 + h * 0.32f);
                        g.DrawLine(p, cx - w / 2, cy - h / 2 + h * 0.32f, cx + w / 2, cy - h / 2 + h * 0.32f);
                        break;

                    case DeviceKind.Keyboard:
                        using (GraphicsPath kp = Rounded(new Rectangle((int)(cx - w * 0.72f), (int)(cy - h * 0.34f), (int)(w * 1.44f), (int)(h * 0.68f)), 3))
                            g.DrawPath(p, kp);
                        for (int row = 0; row < 3; row++)
                        {
                            float yy = cy - h * 0.20f + row * h * 0.20f;
                            for (int col = 0; col < 4; col++)
                            {
                                float xx = cx - w * 0.55f + col * w * 0.34f;
                                g.FillRectangle(fill, xx, yy, 2.2f, 2.2f);
                            }
                        }
                        break;

                    case DeviceKind.Headset:
                        g.DrawArc(p, cx - w * 0.60f, cy - h * 0.72f, w * 1.20f, h * 1.25f, 180, 180);
                        FillRounded(g, new Rectangle((int)(cx - w * 0.66f), (int)(cy + h * 0.10f), (int)(w * 0.32f), (int)(h * 0.44f)), 3, c);
                        FillRounded(g, new Rectangle((int)(cx + w * 0.34f), (int)(cy + h * 0.10f), (int)(w * 0.32f), (int)(h * 0.44f)), 3, c);
                        break;

                    case DeviceKind.Gamepad:
                        using (GraphicsPath gp = Rounded(new Rectangle((int)(cx - w * 0.78f), (int)(cy - h * 0.40f), (int)(w * 1.56f), (int)(h * 0.82f)), (int)(h * 0.38f)))
                            g.DrawPath(p, gp);
                        g.DrawLine(p, cx - w * 0.44f, cy, cx - w * 0.10f, cy);
                        g.DrawLine(p, cx - w * 0.27f, cy - h * 0.17f, cx - w * 0.27f, cy + h * 0.17f);
                        g.FillEllipse(fill, cx + w * 0.26f, cy - 2.2f, 4.4f, 4.4f);
                        g.FillEllipse(fill, cx + w * 0.52f, cy - h * 0.16f, 4.4f, 4.4f);
                        break;

                    case DeviceKind.Receiver:
                        using (GraphicsPath rp = Rounded(new Rectangle((int)(cx - w * 0.30f), (int)(cy - h * 0.18f), (int)(w * 0.60f), (int)(h * 0.66f)), 2))
                            g.DrawPath(p, rp);
                        g.DrawArc(p, cx - w * 0.38f, cy - h * 0.62f, w * 0.76f, h * 0.52f, 200, 140);
                        g.DrawArc(p, cx - w * 0.62f, cy - h * 0.86f, w * 1.24f, h * 0.92f, 200, 140);
                        break;

                    case DeviceKind.Pen:
                        g.DrawLine(p, cx - w * 0.42f, cy + h * 0.46f, cx + w * 0.20f, cy - h * 0.46f);
                        g.DrawLine(p, cx - w * 0.14f, cy + h * 0.46f, cx + w * 0.48f, cy - h * 0.46f);
                        g.DrawLine(p, cx - w * 0.42f, cy + h * 0.46f, cx - w * 0.28f, cy + h * 0.66f);
                        break;

                    case DeviceKind.Laptop:
                        using (GraphicsPath lp = Rounded(new Rectangle((int)(cx - w * 0.52f), (int)(cy - h * 0.52f), (int)(w * 1.04f), (int)(h * 0.78f)), 2))
                            g.DrawPath(p, lp);
                        g.DrawLine(p, cx - w * 0.72f, cy + h * 0.40f, cx + w * 0.72f, cy + h * 0.40f);
                        break;

                    default:
                        using (GraphicsPath bp = Rounded(new Rectangle((int)(cx - w * 0.55f), (int)(cy - h * 0.36f), (int)(w * 1.10f), (int)(h * 0.72f)), 3))
                            g.DrawPath(p, bp);
                        g.FillRectangle(fill, cx + w * 0.55f, cy - h * 0.12f, 3f, h * 0.24f);
                        g.FillRectangle(fill, cx - w * 0.38f, cy - 2f, w * 0.42f, 4f);
                        break;
                }
            }
        }
    }
}
