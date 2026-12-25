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
    /// <summary>
    /// Tray host + local API. Device collection, hidden list, alerts and the
    /// dynamic tray icon are unchanged from the WinForms build; only the
    /// window is different: the panel is now an embedded page rendered by an
    /// Edge app window (see AppWindow), fed by the JSON state below.
    /// </summary>

        private const string Version = "2.0.0";
        private const int DefaultPort = 17896;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        private readonly EventWaitHandle showSignal;
        private readonly AppSettings settings;
        private readonly TrayMenu trayMenu;
        private readonly NotifyIcon tray;
        private readonly System.Windows.Forms.Timer timer;
        private readonly System.Windows.Forms.Timer uiTimer;
        private readonly HashSet<string> alerted = new HashSet<string>();
        private readonly Control anchor;
        private readonly HttpServer server;
        private readonly AppWindow window;
        private readonly string dataDir;
        private List<PowerDevice> devices = new List<PowerDevice>();
        private List<PowerDevice> visibleDevices = new List<PowerDevice>();
        private DateTime updated = DateTime.Now;
        private DateTime lastPositionSave = DateTime.MinValue;
        private Thread signalThread;
        private bool sleepNotified;
        private Icon previousTrayIcon;
        private string lastTrayKey;
        private string statusMessage = "";
        private DateTime statusUntil = DateTime.MinValue;
        private volatile string stateJson = "{\"app\":\"periphpower\"}";
        // Background scan: DeviceScanner enumerates every PnP node, so it runs on
        // a worker thread (single-flight, coalescing duplicate requests) and only
        // the result is applied on the UI thread.
        private readonly object scanLock = new object();
        private bool scanRunning;
        private bool scanPending;
        private bool scanNotifyPending;
        private int lastSeenRevision = -1;
        private DateTime lastFullScan = DateTime.MinValue;

        private static readonly StringFormat TrayLabelFormat = MakeTrayLabelFormat();

        private static StringFormat MakeTrayLabelFormat()
        {
            StringFormat sf = new StringFormat();
            sf.Alignment = StringAlignment.Center;
            sf.LineAlignment = StringAlignment.Center;
            return sf;
        }

        public TrayApp(EventWaitHandle signal, bool startMinimized, int preferredPort)
        {
            showSignal = signal;
            settings = AppSettings.Load();
            dataDir = ComputeDataDir();

            anchor = new Control();
            anchor.CreateControl();

            trayMenu = new TrayMenu();
            trayMenu.AddHeading("外设电量");
            trayMenu.AddStatus("正在读取设备…");
            trayMenu.AddSeparator();
            trayMenu.AddItem("显示电量面板", delegate { ShowWindow(); });
            trayMenu.AddItem("立即刷新", delegate { RefreshData(false); });
            trayMenu.AddSeparator();
            trayMenu.AddCheck("开机自启", settings.AutoStart, delegate
            {
                settings.AutoStart = !settings.AutoStart;
                settings.Save();
                trayMenu.SetChecked("开机自启", settings.AutoStart);
                RebuildState();
            });
            trayMenu.AddCheck("低电量提醒", settings.LowAlert, delegate
            {
                settings.LowAlert = !settings.LowAlert;
                settings.Save();
                trayMenu.SetChecked("低电量提醒", settings.LowAlert);
                RebuildState();
            });
            trayMenu.AddItem("恢复默认窗口位置", delegate
            {
                settings.PanelX = -1;
                settings.PanelY = -1;
                settings.DisplayPosition = 2;
                settings.Save();
                RebuildState();
                window.Reposition();
                ShowWindow();
            });
            trayMenu.AddSeparator();
            trayMenu.AddItem("退出", delegate { ExitApp(); });

            tray = new NotifyIcon();
            tray.Text = "外设电量";
            tray.Visible = true;
            tray.MouseClick += OnTrayClick;
            tray.BalloonTipClicked += delegate { ShowWindow(); };

            timer = new System.Windows.Forms.Timer();
            timer.Tick += delegate { RefreshData(true); };

            // Light 1 s tick: only checks the passive-frame revision and a 3 s cadence
            // before queueing a background scan, so the UI thread stays free.
            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 1000;
            uiTimer.Tick += delegate { LightTick(); };
            uiTimer.Start();

            server = new HttpServer(preferredPort <= 0 ? DefaultPort : preferredPort, HandleRequest);
            server.Start();

            window = new AppWindow(server.Port, dataDir, settings);
            AppendDiag("start " + window.Diag());

            PassiveListener.Start();
            RefreshData(false);
            ApplyTimer();
            if (!startMinimized) window.Show();
            StartSignalThread();
        }

        private static string ComputeDataDir()
        {
            string exeDir = "";
            try { exeDir = Path.GetDirectoryName(Application.ExecutablePath); }
            catch (Exception) { }

            if (!string.IsNullOrEmpty(exeDir))
            {
                string preferred = Path.Combine(exeDir, "PeriphPower-data");
                try
                {
                    Directory.CreateDirectory(preferred);
                    string probe = Path.Combine(preferred, ".write-test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    return preferred;
                }
                catch (Exception) { }
            }

            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PeriphPower");
            try { Directory.CreateDirectory(fallback); } catch (Exception) { }
            return fallback;
        }

        private void RunOnUi(Action action)
        {
            try
            {
                if (anchor != null && anchor.IsHandleCreated) anchor.BeginInvoke(action);
                else action();
            }
            catch (Exception) { }
        }

        private void ShowWindow()
        {
            window.Show();
        }

        private void StartSignalThread()
        {
            signalThread = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        if (!showSignal.WaitOne()) break;
                        // Never touch the window objects from this worker: ask
                        // the UI thread to show it instead.
                        try
                        {
                            anchor.BeginInvoke(new Action(delegate { ShowWindow(); }));
                        }
                        catch (Exception) { break; }
                    }
                    catch (Exception) { break; }
                }
            });
            signalThread.IsBackground = true;
            signalThread.Start();
        }

        private void OnTrayClick(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                trayMenu.SetStatus(BuildStatusText());
                trayMenu.Popup(Cursor.Position);
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            // Left click only opens (or brings to front) the window; it never
            // hides or closes it. Closing is done from the window itself.
            ShowWindow();
        }

        // ------------------------------------------------------------------
        // State document + devices
        // ------------------------------------------------------------------

        private void LightTick()
{
    int rev = PassiveListener.Revision;
    DateTime now = DateTime.Now;
    // Passive frame revisions arrive sooner; otherwise a full scan every 3 s
    // keeps offline/reconnect detection prompt.
    double gap = rev != lastSeenRevision ? 0.4 : 3.0;
    if ((now - lastFullScan).TotalSeconds < gap) return;
    lastSeenRevision = rev;
    lastFullScan = now;
    RefreshData(false);
}

/// <summary>
/// Queues a device scan (single-flight). Safe to call from the UI or HTTP threads.
/// </summary>
private void RefreshData(bool allowNotification)
{
    lastFullScan = DateTime.Now;
    lock (scanLock)
    {
        if (allowNotification) scanNotifyPending = true;
        if (scanRunning)
        {
            scanPending = true;
            return;
        }
        scanRunning = true;
    }
    ThreadPool.QueueUserWorkItem(delegate { ScanWorker(); });
}

private void ScanWorker()
{
    while (true)
    {
        bool notify;
        lock (scanLock)
        {
            scanPending = false;
            notify = scanNotifyPending;
            scanNotifyPending = false;
        }
        List<PowerDevice> scanned;
        try { scanned = DeviceScanner.Scan(); }
        catch (Exception) { scanned = new List<PowerDevice>(); }
        RunOnUi(delegate { ApplyScan(scanned, notify); });
        lock (scanLock)
        {
            if (!scanPending) { scanRunning = false; break; }
        }
    }
}

private void ApplyScan(List<PowerDevice> scanned, bool allowNotification)
{
    devices = scanned;
    updated = DateTime.Now;
    // Confirmed rule: hidden devices are excluded from the panel,
    // its background tint, the tray icon/tooltip and all alerts.
    visibleDevices = new List<PowerDevice>();
    foreach (PowerDevice d in devices)
        if (!HiddenDevices.IsHidden(d.Id)) visibleDevices.Add(d);
    RebuildState();
    UpdateTrayIcon();
    if (allowNotification)
    {
        CheckLowBattery();
        CheckSleepPrompt();
    }
}

        private void ShowStatus(string message)
        {
            statusMessage = message ?? "";
            statusUntil = DateTime.Now.AddSeconds(30);
            RebuildState();
        }

        private void AppendDiag(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            try
            {
                string path = Path.Combine(dataDir, "web-diag.log");
                // Keep the diagnostics file bounded: rotate to .old past 256 KB.
                try
                {
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 256 * 1024)
                    {
                        string old = path + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                }
                catch (Exception) { }
                File.AppendAllText(path,
                    DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + line + Environment.NewLine);
            }
            catch (Exception) { }
        }

        private void ApplyTimer()
        {
            timer.Stop();
            if (settings.AutoRefresh)
            {
                timer.Interval = settings.IntervalSec * 1000;
                timer.Start();
            }
        }

        private void ExitApp()
        {
            try { PassiveListener.Stop(); } catch (Exception) { }
            try { timer.Stop(); uiTimer.Stop(); } catch (Exception) { }
            try { server.Stop(); } catch (Exception) { }
            try { window.Dispose(); } catch (Exception) { }
            try { Thread.Sleep(500); UiCache.Clean(Path.Combine(dataDir, "ui-profile"), 4); } catch (Exception) { }
            tray.Visible = false;
            tray.Dispose();
            try { trayMenu.Hide(); trayMenu.Dispose(); } catch (Exception) { }
            if (anchor != null && !anchor.IsDisposed) anchor.Dispose();
            ExitThread();
        }
    }
}
