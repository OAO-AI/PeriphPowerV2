using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PeriphPower
{
    /// <summary>
    /// Custom Win11-style tray context menu: large rounded white frame,
    /// bigger text, group headings, hairline separators and rounded hover
    /// highlight. Replaces the flat system ContextMenuStrip.
    /// </summary>
    internal sealed class TrayMenu : Form
    {
        private const int MenuW = 252;
        private const int ItemH = 40;
        private const int HeadingH = 26;
        private const int SeparatorH = 9;
        private const int OuterPad = 8;

        private const int KindHeading = 0;
        private const int KindItem = 1;
        private const int KindSeparator = 2;
        private const int KindCheck = 3;

        private sealed class Entry
        {
            public string Text;
            public int Kind;
            public bool Checked;
            public Action Click;
            public Rectangle Bounds;
        }

        private readonly List<Entry> entries = new List<Entry>();
        private readonly float scale;
        private int hover = -1;
        private Region shape;
        private Entry statusEntry;

        // StringFormat has no finalizer; caching avoids a GDI+ handle leak per
        // menu repaint. Heading and normal items use identical alignment flags.
        private static readonly StringFormat MenuTextFormat = MakeMenuTextFormat();

        private static StringFormat MakeMenuTextFormat()
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = StringAlignment.Near;
            sf.LineAlignment = StringAlignment.Center;
            sf.Trimming = StringTrimming.EllipsisCharacter;
            sf.FormatFlags = StringFormatFlags.NoWrap;
            return sf;
        }

        /// <summary>Raised when the menu closes (item click or focus loss).</summary>
        public event Action MenuClosed;

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        public TrayMenu()
        {
            try { scale = GetDpiForSystem() / 96f; } catch (Exception) { scale = 1f; }
            if (scale < 1f) scale = 1f;
            if (scale > 3f) scale = 3f;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = Theme.MenuBg;
            Deactivate += delegate(object s, EventArgs e)
            {
                Hide();
                if (MenuClosed != null) MenuClosed();
            };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Hide(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public void Clear()
        {
            entries.Clear();
            statusEntry = null;
            hover = -1;
        }

        public void AddHeading(string text)
        {
            Add(text, KindHeading, false, null);
        }

        public void AddStatus(string text)
        {
            Entry e = Add(text, KindHeading, false, null);
            statusEntry = e;
        }

        public void AddItem(string text, Action click)
        {
            Add(text, KindItem, false, click);
        }

        public void AddCheck(string text, bool checkedState, Action click)
        {
            Add(text, KindCheck, checkedState, click);
        }

        public void AddSeparator()
        {
            Add("", KindSeparator, false, null);
        }

        private Entry Add(string text, int kind, bool checkedState, Action click)
        {
            Entry e = new Entry();
            e.Text = text;
            e.Kind = kind;
            e.Checked = checkedState;
            e.Click = click;
            entries.Add(e);
            return e;
        }

        public void SetStatus(string text)
        {
            if (statusEntry != null) statusEntry.Text = text;
            Invalidate();
        }

        public void SetChecked(string text, bool value)
        {
            foreach (Entry e in entries)
                if (e.Kind == KindCheck && e.Text == text) e.Checked = value;
            Invalidate();
        }

        private int MeasureHeight()
        {
            int h = OuterPad * 2;
            foreach (Entry e in entries)
            {
                if (e.Kind == KindSeparator) h += SeparatorH;
                else if (e.Kind == KindHeading) h += HeadingH;
                else h += ItemH;
            }
            return h;
        }

        public void Popup(Point screenPoint)
        {
            int h = MeasureHeight();
            Size = new Size((int)(MenuW * scale), (int)(h * scale));
            Region old = shape;
            using (GraphicsPath path = Theme.Rounded(new Rectangle(0, 0, Width, Height), (int)(14 * scale)))
                shape = new Region(path);
            Region = shape;
            if (old != null) old.Dispose();

            Rectangle wa = Screen.FromPoint(screenPoint).WorkingArea;
            int x = screenPoint.X - Width + 20;
            int y = screenPoint.Y - Height - 8;
            if (x < wa.Left + 4) x = wa.Left + 4;
            if (x + Width > wa.Right - 4) x = wa.Right - Width - 4;
            if (y < wa.Top + 4) y = screenPoint.Y + 8;
            if (y + Height > wa.Bottom - 4) y = wa.Bottom - Height - 4;
            Location = new Point(x, y);
            hover = -1;
            Show();
            Activate();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Theme.MenuBg);
            g.ScaleTransform(scale, scale);

            int y = OuterPad;
            for (int i = 0; i < entries.Count; i++)
            {
                Entry en = entries[i];
                int h = en.Kind == KindSeparator ? SeparatorH
                    : (en.Kind == KindHeading ? HeadingH : ItemH);
                en.Bounds = new Rectangle(0, y, MenuW, h);

                if (en.Kind == KindSeparator)
                {
                    using (Pen p = new Pen(Theme.MenuDivider, 1f))
                        g.DrawLine(p, 16, y + h / 2, MenuW - 16, y + h / 2);
                }
                else if (en.Kind == KindHeading)
                {
                    using (SolidBrush b = new SolidBrush(Theme.MenuTitle))
                    {
                        Font f = (en == statusEntry) ? Theme.FMenu : Theme.FMenuTitle;
                        Color c = (en == statusEntry) ? Theme.TextMain : Theme.MenuTitle;
                        b.Color = c;
                        g.DrawString(en.Text, f, b, new Rectangle(20, y, MenuW - 40, h), MenuTextFormat);
                    }
                }
                else
                {
                    if (hover == i)
                        Theme.FillRounded(g, new Rectangle(6, y + 2, MenuW - 12, h - 4), 8, Theme.MenuHover);
                    using (SolidBrush b = new SolidBrush(Theme.TextMain))
                    {
                        g.DrawString(en.Text, Theme.FMenu, b, new Rectangle(20, y, MenuW - 56, h), MenuTextFormat);
                    }
                    if (en.Kind == KindCheck && en.Checked)
                    {
                        using (Pen p = new Pen(Theme.HighA, 2f))
                        {
                            p.StartCap = LineCap.Round;
                            p.EndCap = LineCap.Round;
                            int cx = MenuW - 30;
                            int cy = y + h / 2;
                            g.DrawLine(p, cx - 6, cy, cx - 1, cy + 5);
                            g.DrawLine(p, cx - 1, cy + 5, cx + 7, cy - 6);
                        }
                    }
                }
                y += h;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hover != -1) { hover = -1; Invalidate(); }
            base.OnMouseLeave(e);
        }

        private int HitTest(Point p)
        {
            Point logical = new Point((int)(p.X / scale), (int)(p.Y / scale));
            for (int i = 0; i < entries.Count; i++)
            {
                Entry en = entries[i];
                if ((en.Kind == KindItem || en.Kind == KindCheck) && en.Bounds.Contains(logical)) return i;
            }
            return -1;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int i = HitTest(e.Location);
                if (i >= 0 && entries[i].Click != null)
                {
                    Action click = entries[i].Click;
                    Hide();
                    if (MenuClosed != null) MenuClosed();
                    click();
                }
            }
            base.OnMouseClick(e);
        }
    }
}
