using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace PeriphPower
{
    /// <summary>
    /// Hosts the user interface the way Chord / Hush / Luma do: the exe serves
    /// a local page and Microsoft Edge renders it in an --app window with its
    /// own profile. This replaces the GDI+ drawn panel; device collection is
    /// untouched.
    ///
    /// The window is found by class + page title instead of Process.MainWindowHandle,
    /// because msedge.exe hands the URL to another browser process and the
    /// launcher exits immediately. A short guard timer re-applies the window
    /// bounds and the exact-size taskbar icon whenever Chromium recreates or
    /// repaints the window.
    /// </summary>
    internal sealed class AppWindow : IDisposable
    {
        private const int WM_SETICON = 0x0080;
        private const int WM_GETICON = 0x007F;
        private const int WM_CLOSE = 0x0010;
        private const int ICON_SMALL = 0;
        private const int ICON_BIG = 1;
        private const int SW_HIDE = 0;
        private const int SW_RESTORE = 9;
        private const int SM_CXSMICON = 49;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const string WindowClass = "Chrome_WidgetWin_1";
        private const string WindowTitle = "外设电量";
        private const int DefaultWidth = 1100;
        private const int DefaultHeight = 760;
        private const int GuardActiveMs = 1200;
        private const int GuardIdleMs = 2500;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint IconQueryTimeoutMs = 150;
        private const uint IconSetTimeoutMs = 200;

        private readonly int port;
        private readonly string dataDir;
        private readonly AppSettings settings;
        private readonly Timer guard;
        private Process launched;
        private IntPtr hwnd = IntPtr.Zero;
        private IntPtr bigIcon = IntPtr.Zero;
        private IntPtr smallIcon = IntPtr.Zero;
        private int iconSize = -1;
        private bool disposed;
        private Rectangle lastBounds = Rectangle.Empty;
        private string lastArgs = "";
        private string lastEdge = "";
        // Single-window guard: once Edge has been launched we keep waiting for
        // its window (the guard timer picks it up) instead of launching again,
        // so repeated tray clicks can never produce a second window.
        private bool launching;
        private DateTime launchStarted = DateTime.MinValue;
        private const int LaunchWaitMs = 10000;

        public AppWindow(int port, string dataDir, AppSettings settings)
        {
            this.port = port;
            this.dataDir = dataDir;
            this.settings = settings;
            guard = new Timer();
            guard.Interval = GuardActiveMs;
            guard.Tick += delegate { Guard(); };
            guard.Start();
        }

        public bool HasWindow
        {
            get { return hwnd != IntPtr.Zero && IsWindow(hwnd); }
        }

        public bool IsWindowVisibleNow
        {
            get { return hwnd != IntPtr.Zero && IsWindow(hwnd) && IsWindowVisible(hwnd); }
        }

        public void Show()
        {
            IntPtr h = FindWindow();
            if (h != IntPtr.Zero)
            {
                hwnd = h;
                launching = false;
                ShowWindow(h, SW_RESTORE);
                SetForeground(h);
                ApplyBounds(h);
                ApplyIcon(h, true);
                return;
            }
            // A launch is already on its way: the window will show up shortly
            // and the guard timer will pick it up. Do not start a second one.
            if (launching && (DateTime.Now - launchStarted).TotalMilliseconds < LaunchWaitMs) return;
            launching = false;
            Launch();
        }

        public void Hide()
        {
            IntPtr h = FindWindow();
            if (h != IntPtr.Zero) ShowWindow(h, SW_HIDE);
        }

        public void Toggle()
        {
            if (IsWindowVisibleNow) Hide();
            else Show();
        }

        public void Reposition()
        {
            IntPtr h = FindWindow();
            if (h != IntPtr.Zero)
            {
                ApplyBounds(h);
                ApplyIcon(h, true);
            }
        }

        /// <summary>Closes the page window; the process keeps running in the tray.</summary>
        public void CloseWindow()
        {
            IntPtr h = FindWindow();
            if (h != IntPtr.Zero) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            hwnd = IntPtr.Zero;
        }

        private void Guard()
        {
            if (disposed) return;
            IntPtr h = FindWindow();
            if (h == IntPtr.Zero)
            {
                hwnd = IntPtr.Zero;
                // Edge never produced a window (crash / killed): allow a retry.
                if (launching && (DateTime.Now - launchStarted).TotalMilliseconds >= LaunchWaitMs) launching = false;
                if (guard.Interval != GuardIdleMs) guard.Interval = GuardIdleMs;
                return;
            }
            launching = false;
            if (guard.Interval != GuardActiveMs) guard.Interval = GuardActiveMs;
            if (h != hwnd)
            {
                hwnd = h;
                // Edge may restore its own remembered bounds from ui-profile;
                // the saved "display position" wins on every (re)appearance.
                ApplyBounds(h);
            }
            ApplyIcon(h, false);
        }

        private void Launch()
        {
            string edge = FindEdge();
            if (edge == null)
            {
                // Same graceful fallback as the reference apps: the page is
                // still perfectly usable in a normal browser tab.
                OpenInDefaultBrowser();
                return;
            }
            launching = true;
            launchStarted = DateTime.Now;

            int x, y, w, h;
            ComputeBounds(out x, out y, out w, out h);
            string profile = Path.Combine(dataDir, "ui-profile");
            try { Directory.CreateDirectory(profile); } catch (Exception) { }
            try { UiCache.Clean(profile, 1); } catch (Exception) { }

            string args = "--app=http://127.0.0.1:" + port + "/" +
                " --user-data-dir=\"" + profile + "\"" +
                " --window-size=" + w + "," + h +
                " --window-position=" + x + "," + y +
                " --no-first-run --no-default-browser-check" +
                " --disable-sync --disable-background-mode" +
                " --disable-component-update --disable-background-networking" +
                " --disable-domain-reliability --no-pings" +
                " --disable-client-side-phishing-detection --disable-extensions" +
                " --disk-cache-size=20971520 --media-cache-size=10485760" +
                " --disable-features=TranslateUI,OptimizationHints";
            lastArgs = args;
            lastEdge = edge;

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(edge, args);
                psi.UseShellExecute = false;
                launched = Process.Start(psi);
            }
            catch (Exception)
            {
                launching = false;
                OpenInDefaultBrowser();
                return;
            }

            // The launcher process usually exits at once, so poll for the real
            // window instead of waiting on the process handle. This short wait
            // covers the common case without blocking the UI for long; the
            // guard timer picks the window up if it appears later.
            for (int i = 0; i < 8 && !disposed; i++)
            {
                IntPtr found = FindWindow();
                if (found != IntPtr.Zero)
                {
                    hwnd = found;
                    launching = false;
                    ApplyBounds(found);
                    ApplyIcon(found, true);
                    return;
                }
                System.Threading.Thread.Sleep(100);
            }
        }

        /// <summary>Diagnostics for /api/window: what the host thinks it set vs. reality.</summary>
        public string Diag()
        {
            JsonWriter j = new JsonWriter();
            j.BeginObject();
            IntPtr h = hwnd != IntPtr.Zero && IsWindow(hwnd) ? hwnd : FindWindow();
            j.Name("hwnd").String(h == IntPtr.Zero ? "" : "0x" + h.ToInt64().ToString("X"));
            j.Name("found").Bool(h != IntPtr.Zero);
            if (h != IntPtr.Zero)
            {
                RECT r;
                if (GetWindowRect(h, out r))
                {
                    j.Name("rect").BeginObject();
                    j.Name("x").Number(r.Left);
                    j.Name("y").Number(r.Top);
                    j.Name("w").Number(r.Right - r.Left);
                    j.Name("h").Number(r.Bottom - r.Top);
                    j.EndObject();
                }
                j.Name("dpi").Number((int)GetDpiForWindow(h));
                j.Name("visible").Bool(IsWindowVisible(h));
            }
            RECT work;
            uint dpi;
            GetPrimaryWorkArea(out work, out dpi);
            j.Name("work").BeginObject();
            j.Name("x").Number(work.Left);
            j.Name("y").Number(work.Top);
            j.Name("w").Number(work.Right - work.Left);
            j.Name("h").Number(work.Bottom - work.Top);
            j.Name("dpi").Number((int)dpi);
            j.EndObject();
            j.Name("bounds").BeginObject();
            j.Name("x").Number(lastBounds.X);
            j.Name("y").Number(lastBounds.Y);
            j.Name("w").Number(lastBounds.Width);
            j.Name("h").Number(lastBounds.Height);
            j.EndObject();
            j.Name("edge").String(lastEdge ?? "");
            j.Name("args").String(lastArgs ?? "");
            j.EndObject();
            return j.ToString();
        }

        private void OpenInDefaultBrowser()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("http://127.0.0.1:" + port + "/");
                psi.UseShellExecute = true;
                Process.Start(psi);
            }
            catch (Exception) { }
        }

        private void ComputeBounds(out int x, out int y, out int w, out int h)
        {
            // Work in CSS pixels and scale by the monitor DPI. Doing the math
            // straight in physical pixels would shrink the window on a 150%
            // display, and mixing the two is what makes Edge look oversized.
            RECT work;
            uint dpi;
            GetPrimaryWorkArea(out work, out dpi);
            float scale = dpi / 96f;
            if (scale <= 0f) scale = 1f;

            int workW = (int)Math.Round((work.Right - work.Left) / scale);
            int workH = (int)Math.Round((work.Bottom - work.Top) / scale);
            int left = (int)Math.Round(work.Left / scale);
            int top = (int)Math.Round(work.Top / scale);

            int wDip = Math.Min(DefaultWidth, Math.Max(680, workW - 80));
            int hDip = Math.Min(DefaultHeight, Math.Max(500, workH - 100));
            int xDip = left + workW - wDip - 16;
            int yDip = top + workH - hDip - 16;

            if (settings.DisplayPosition == 2)
            {
                xDip = left + (workW - wDip) / 2;
                yDip = top + (workH - hDip) / 2;
            }
            else if (settings.DisplayPosition == 1 && settings.PanelX >= 0 && settings.PanelY >= 0)
            {
                xDip = settings.PanelX;
                yDip = settings.PanelY;
            }

            if (xDip + wDip > left + workW) xDip = left + workW - wDip;
            if (yDip + hDip > top + workH) yDip = top + workH - hDip;
            if (xDip < left) xDip = left;
            if (yDip < top) yDip = top;

            x = (int)Math.Round(xDip * scale);
            y = (int)Math.Round(yDip * scale);
            w = (int)Math.Round(wDip * scale);
            h = (int)Math.Round(hDip * scale);
            lastBounds = new Rectangle(x, y, w, h);
        }

        private static void GetPrimaryWorkArea(out RECT work, out uint dpi)
        {
            work = new RECT();
            dpi = 96;
            try
            {
                POINT origin = new POINT();
                IntPtr monitor = MonitorFromPoint(origin, MONITOR_DEFAULTTOPRIMARY);
                if (monitor != IntPtr.Zero)
                {
                    MONITORINFO info = new MONITORINFO();
                    info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        work = info.rcWork;
                        uint dx, dy;
                        if (GetDpiForMonitor(monitor, 0, out dx, out dy) == 0 && dx > 0) dpi = dx;
                        if (dpi == 96) dpi = GetDpiForSystem();
                        if (dpi == 0) dpi = 96;
                        return;
                    }
                }
            }
            catch (Exception) { }

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            work.Left = wa.Left; work.Top = wa.Top; work.Right = wa.Right; work.Bottom = wa.Bottom;
            try { dpi = GetDpiForSystem(); } catch (Exception) { dpi = 96; }
            if (dpi == 0) dpi = 96;
        }

        private void ApplyBounds(IntPtr h)
        {
            int x, y, w, hh;
            ComputeBounds(out x, out y, out w, out hh);
            try
            {
                SetWindowPos(h, IntPtr.Zero, x, y, w, hh, SWP_NOZORDER | SWP_NOACTIVATE);
            }
            catch (Exception) { }
        }

        private void ApplyIcon(IntPtr h, bool force)
        {
            try
            {
                int dpi = 96;
                try { dpi = (int)GetDpiForWindow(h); } catch (Exception) { }
                if (dpi <= 0) dpi = 96;
                int big = (int)Math.Round(24.0 * dpi / 96.0);
                if (big < 16) big = 16;
                if (!force && big == iconSize && bigIcon != IntPtr.Zero)
                {
                    // Chromium may overwrite the icon when the page repaints. Query
                    // with a timeout so a busy renderer can never hang this thread.
                    IntPtr current;
                    if (!TryGetIcon(h, ICON_BIG, out current) || current == bigIcon) return;
                }

                IntPtr newBig = IconFactory.AppIcon(big);
                IntPtr newSmall = IconFactory.AppIcon(GetSystemMetrics(SM_CXSMICON));
                if (newBig == IntPtr.Zero) return;

                TrySetIcon(h, ICON_BIG, newBig);
                if (newSmall != IntPtr.Zero) TrySetIcon(h, ICON_SMALL, newSmall);

                if (bigIcon != IntPtr.Zero && bigIcon != newBig) IconFactory.DestroyIcon(bigIcon);
                if (smallIcon != IntPtr.Zero && smallIcon != newSmall) IconFactory.DestroyIcon(smallIcon);
                bigIcon = newBig;
                smallIcon = newSmall;
                iconSize = big;
                RefreshTaskbar(h);
            }
            catch (Exception) { }
        }

        private static void RefreshTaskbar(IntPtr h)
        {
            try
            {
                ITaskbarList list = (ITaskbarList)new CTaskbarList();
                list.HrInit();
                list.DeleteTab(h);
                list.AddTab(h);
            }
            catch (Exception) { }
        }

        [ComImport]
        [Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
        [ClassInterface(ClassInterfaceType.None)]
        private class CTaskbarList
        {
        }

        [ComImport]
        [Guid("56FDF342-FD6D-11d0-958A-006097C9A090")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITaskbarList
        {
            void HrInit();
            void AddTab(IntPtr hwnd);
            void DeleteTab(IntPtr hwnd);
            void ActivateTab(IntPtr hwnd);
            void SetActiveAlt(IntPtr hwnd);
        }

        private static string FindEdge()
        {
            string[] keys = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe"
            };
            foreach (RegistryKey root in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                foreach (string key in keys)
                {
                    try
                    {
                        using (RegistryKey k = root.OpenSubKey(key))
                        {
                            if (k == null) continue;
                            string path = k.GetValue("") as string;
                            if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
                        }
                    }
                    catch (Exception) { }
                }
            }

            string[] candidates = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe")
            };
            foreach (string c in candidates)
            {
                try { if (File.Exists(c)) return c; } catch (Exception) { }
            }
            return null;
        }

        private static bool TryGetIcon(IntPtr h, int which, out IntPtr icon)
        {
            icon = IntPtr.Zero;
            try
            {
                IntPtr result;
                IntPtr ok = SendMessageTimeout(h, WM_GETICON, (IntPtr)which, IntPtr.Zero,
                    SMTO_ABORTIFHUNG, IconQueryTimeoutMs, out result);
                if (ok == IntPtr.Zero) return false;
                icon = result;
                return true;
            }
            catch (Exception) { return false; }
        }

        private static void TrySetIcon(IntPtr h, int which, IntPtr icon)
        {
            try
            {
                IntPtr result;
                SendMessageTimeout(h, WM_SETICON, (IntPtr)which, icon,
                    SMTO_ABORTIFHUNG, IconSetTimeoutMs, out result);
            }
            catch (Exception) { }
        }

        [ThreadStatic]
        private static StringBuilder tlsClsBuf;
        [ThreadStatic]
        private static StringBuilder tlsTitleBuf;

        private static bool FindCallback(IntPtr h, IntPtr lparam)
        {
            if (!IsWindow(h)) return true;
            StringBuilder cls = tlsClsBuf ?? (tlsClsBuf = new StringBuilder(96));
            cls.Length = 0;
            int n = GetClassNameW(h, cls, cls.Capacity);
            if (n != WindowClass.Length) return true;
            if (cls.ToString() != WindowClass) return true;
            StringBuilder title = tlsTitleBuf ?? (tlsTitleBuf = new StringBuilder(128));
            title.Length = 0;
            if (GetWindowTextW(h, title, title.Capacity) == 0) return true;
            if (title.ToString() != WindowTitle) return true;
            found = h;
            return false;
        }

        [ThreadStatic]
        private static IntPtr found;

        private static IntPtr FindWindow()
        {
            found = IntPtr.Zero;
            try { EnumWindows(FindCallback, IntPtr.Zero); }
            catch (Exception) { }
            return found;
        }

        private static void SetForeground(IntPtr h)
        {
            try
            {
                if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
                uint pid;
                uint target = GetWindowThreadProcessId(h, out pid);
                uint current = GetCurrentThreadId();
                bool attached = false;
                if (target != 0 && target != current)
                    attached = AttachThreadInput(current, target, true);
                BringWindowToTop(h);
                if (!SetForegroundWindow(h)) SwitchToThisWindow(h, true);
                if (attached) AttachThreadInput(current, target, false);
            }
            catch (Exception) { }
        }

        public void Dispose()
        {
            disposed = true;
            try { guard.Stop(); guard.Dispose(); } catch (Exception) { }
            try { CloseWindow(); } catch (Exception) { }
            if (bigIcon != IntPtr.Zero) { try { IconFactory.DestroyIcon(bigIcon); } catch (Exception) { } bigIcon = IntPtr.Zero; }
            if (smallIcon != IntPtr.Zero) { try { IconFactory.DestroyIcon(smallIcon); } catch (Exception) { } smallIcon = IntPtr.Zero; }
            if (launched != null) { try { launched.Dispose(); } catch (Exception) { } launched = null; }
        }

        // ---- Win32 -------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        private const uint MONITOR_DEFAULTTOPRIMARY = 1;

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

        [DllImport("shcore.dll")]
        private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForSystem();

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lparam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lparam);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hwnd, StringBuilder name, int count);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder text, int count);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern void SwitchToThisWindow(IntPtr hwnd, bool altTab);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint attach, uint attachTo, bool join);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wparam, IntPtr lparam);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);
    }
}