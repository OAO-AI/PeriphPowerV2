using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace PeriphPower
{
    internal sealed partial class TrayApp : ApplicationContext
    {
        private void UpdateTrayIcon()
        {
            int min = 100;
            Theme.Gradient grad = new Theme.Gradient(Theme.BrandA, Theme.BrandB);
            bool any = false;
            int connected = 0;
            int known = 0;
            foreach (PowerDevice d in visibleDevices)
            {
                if (d.Connected) connected++;
                if (!d.Connected || !d.LevelKnown || d.Candidate || d.Frozen) continue;
                known++;
                if (!any || d.Level < min)
                {
                    any = true;
                    min = d.Level;
                    grad = Theme.State(d, settings.Threshold);
                }
            }
            if (!any) grad = new Theme.Gradient(Theme.BrandA, Theme.BrandB);

            string tip = "外设电量 · " + connected + " 台已连接 · " + known + " 台有电量";
            if (!any) tip += " · 等待上报";
            else tip += " · 最低 " + min + "%";
            if (tip.Length > 60) tip = tip.Substring(0, 60);
            tray.Text = tip;

            string label = any ? min.ToString() : "–";
            string trayKey = label + "|" + grad.A.ToArgb().ToString("X8") + "|" + grad.B.ToArgb().ToString("X8");
            if (trayKey == lastTrayKey) return;
            lastTrayKey = trayKey;

            Bitmap bmp = new Bitmap(32, 32);
            try
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                    g.Clear(Color.Transparent);
                    Rectangle r = new Rectangle(1, 1, 30, 30);
                    using (GraphicsPath path = Theme.Rounded(r, 9))
                    using (LinearGradientBrush b = new LinearGradientBrush(r, grad.A, grad.B, LinearGradientMode.ForwardDiagonal))
                    {
                        g.FillPath(b, path);
                    }
                    using (Pen pen = new Pen(Color.FromArgb(190, Color.White), 1.1f))
                    using (GraphicsPath path = Theme.Rounded(r, 9))
                    {
                        g.DrawPath(pen, path);
                    }
                    using (Font f = new Font("Segoe UI", any && min >= 100 ? 11f : 13f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush white = new SolidBrush(Color.White))
                    {
                        g.DrawString(label, f, white, r, TrayLabelFormat);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                Icon temp = Icon.FromHandle(hIcon);
                Icon final = (Icon)temp.Clone();
                temp.Dispose();
                DestroyIcon(hIcon);

                // Retire the previous icon instead of freeing it inline. It is
                // released on the NEXT swap, by which time Explorer has let go.
                Icon old = previousTrayIcon;
                tray.Icon = final;
                previousTrayIcon = final;
                if (old != null)
                {
                    try { old.Dispose(); } catch (Exception) { }
                }
            }
            catch (Exception) { }
            finally { bmp.Dispose(); }
        }
    }
}
