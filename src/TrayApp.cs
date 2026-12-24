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
    /// <summary>
    /// Tray host + local API. Device collection, hidden list, alerts and the
    /// dynamic tray icon are unchanged from the WinForms build; only the
    /// window is different: the panel is now an embedded page rendered by an
    /// Edge app window (see AppWindow), fed by the JSON state below.
    /// </summary>
    internal sealed class TrayApp : ApplicationContext
    {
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

            // Poll connection/readout state every 3 s so devices that go offline are
            // hidden promptly and reconnect cards come back without waiting for
            // the longer battery refresh interval. Passive frame revisions still
            // trigger the same refresh, and manual HiddenDevices stay hidden.
            uiTimer = new System.Windows.Forms.Timer();
            uiTimer.Interval = 3000;
            uiTimer.Tick += delegate { RefreshData(false); };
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
        // Local HTTP API
        // ------------------------------------------------------------------

        private HttpResult HandleRequest(HttpRequestInfo req)
        {
            string path = (req.Path ?? "").ToLowerInvariant();

            if (path == "/" || path == "/index.html") return WebUi.Index(server.Token);
            if (path == "/styles.css") return WebUi.Styles();
            if (path == "/app.js") return WebUi.Script();
            if (path == "/favicon.ico") return WebUi.Favicon();

            if (!path.StartsWith("/api/")) return HttpResult.Error(404, "not found");

            if (path == "/api/health")
                return HttpResult.Json("{\"app\":\"periphpower\",\"version\":\"" + Version + "\"}");

            if (path == "/api/state")
            {
                if (req.Method != "GET") return HttpResult.Error(405, "method not allowed");
                return HttpResult.Json(stateJson);
            }

            if (path == "/api/window")
                return HttpResult.Json(window.Diag());

            if (path == "/api/diag")
            {
                AppendDiag(req.QueryValue("line"));
                return HttpResult.Ok();
            }

            if (req.Method != "POST") return HttpResult.Error(405, "method not allowed");

            switch (path)
            {
                case "/api/refresh":
                    RunOnUi(delegate { RefreshData(false); });
                    return HttpResult.Ok();

                case "/api/approve":
                {
                    string key = req.QueryValue("key");
                    if (key.Length == 0) return HttpResult.Error(400, "missing key");
                    RunOnUi(delegate
                    {
                        PassiveListener.Approve(key);
                        RefreshData(false);
                        ShowStatus("已采用该设备的自发帧，后续直接显示电量");
                    });
                    return HttpResult.Ok();
                }

                case "/api/hide":
                {
                    string id = req.QueryValue("id");
                    string name = req.QueryValue("name");
                    if (id.Length == 0) return HttpResult.Error(400, "missing id");
                    RunOnUi(delegate
                    {
                        HiddenDevices.Hide(id, name);
                        RefreshData(false);
                        ShowStatus("已隐藏 " + (name.Length > 0 ? name : "该设备") + " · 设置中可取消隐藏");
                    });
                    return HttpResult.Ok();
                }

                case "/api/unhide":
                {
                    string id = req.QueryValue("id");
                    if (id.Length == 0) return HttpResult.Error(400, "missing id");
                    RunOnUi(delegate
                    {
                        HiddenDevices.Unhide(id);
                        RefreshData(false);
                    });
                    return HttpResult.Ok();
                }

                case "/api/settings":
                {
                    string key = req.QueryValue("key");
                    string value = req.QueryValue("value");
                    if (key.Length == 0) return HttpResult.Error(400, "missing key");
                    RunOnUi(delegate { ApplySetting(key, value); });
                    return HttpResult.Ok();
                }

                case "/api/open-driver":
                {
                    string id = req.QueryValue("id");
                    PowerDevice target = null;
                    foreach (PowerDevice d in visibleDevices)
                        if (string.Equals(d.Id, id, StringComparison.Ordinal)) { target = d; break; }
                    if (target == null) return HttpResult.Error(404, "device not found");
                    string label;
                    string url = OfficialDriver(target, out label);
                    if (url == null) return HttpResult.Error(400, "no official driver page");
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo(url);
                        psi.UseShellExecute = true;
                        Process.Start(psi);
                    }
                    catch (Exception)
                    {
                        return HttpResult.Error(500, "cannot open browser");
                    }
                    RunOnUi(delegate { ShowStatus("已打开官方驱动 · 修改后请在页面保存到设备"); });
                    return HttpResult.Ok();
                }

                case "/api/position":
                {
                    int x, y;
                    if (!int.TryParse(req.QueryValue("x"), out x)) return HttpResult.Error(400, "bad x");
                    if (!int.TryParse(req.QueryValue("y"), out y)) return HttpResult.Error(400, "bad y");
                    RunOnUi(delegate
                    {
                        if (settings.DisplayPosition != 1) return;
                        if (settings.PanelX == x && settings.PanelY == y) return;
                        settings.PanelX = x;
                        settings.PanelY = y;
                        if ((DateTime.Now - lastPositionSave).TotalSeconds >= 3)
                        {
                            settings.Save();
                            lastPositionSave = DateTime.Now;
                        }
                    });
                    return HttpResult.Ok();
                }

                case "/api/window/show":
                    RunOnUi(ShowWindow);
                    return HttpResult.Ok();

                case "/api/quit":
                    RunOnUi(ExitApp);
                    return HttpResult.Ok();
            }

            return HttpResult.Error(404, "not found");
        }

        private void ApplySetting(string key, string value)
        {
            int number;
            bool flag = value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

            switch (key)
            {
                case "autoStart":
                    settings.AutoStart = flag;
                    break;
                case "lowAlert":
                    settings.LowAlert = flag;
                    break;
                case "threshold":
                    if (!int.TryParse(value, out number)) return;
                    settings.Threshold = number;
                    break;
                case "interval":
                    if (!int.TryParse(value, out number)) return;
                    settings.IntervalSec = number;
                    settings.AutoRefresh = true;
                    break;
                case "display":
                    if (!int.TryParse(value, out number)) return;
                    settings.DisplayPosition = number;
                    if (number != 1) { settings.PanelX = -1; settings.PanelY = -1; }
                    break;
                default:
                    return;
            }

            settings.Save();
            ApplyTimer();
            trayMenu.SetChecked("开机自启", settings.AutoStart);
            trayMenu.SetChecked("低电量提醒", settings.LowAlert);
            RebuildState();
            if (key == "display") window.Reposition();
        }

        // ------------------------------------------------------------------
        // State document + devices
        // ------------------------------------------------------------------

        private void RefreshData(bool allowNotification)
        {
            try { devices = DeviceScanner.Scan(); }
            catch (Exception) { devices = new List<PowerDevice>(); }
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
                File.AppendAllText(Path.Combine(dataDir, "web-diag.log"),
                    DateTime.Now.ToString("MM-dd HH:mm:ss") + " " + line + Environment.NewLine);
            }
            catch (Exception) { }
        }

        private static long EpochMs(DateTime local)
        {
            DateTime utc = local.ToUniversalTime();
            return (long)(utc - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        private string StateName(PowerDevice d)
        {
            if (!d.Connected) return "off";
            if (!d.LevelKnown) return "unknown";
            if (d.Charging) return "charge";
            int low = settings.Threshold;
            if (low < 5) low = 20;
            if (low > 50) low = 50;
            if (d.Level < low) return "low";
            if (d.Level < 60) return "mid";
            return "high";
        }

        private void RebuildState()
        {
            JsonWriter j = new JsonWriter();
            j.BeginObject();
            j.Name("app").String("periphpower");
            j.Name("version").String(Version);
            j.Name("port").Number(server != null ? server.Port : 0);
            j.Name("dataDir").String(dataDir ?? "");
            j.Name("updated").String(updated.ToString("HH:mm"));
            j.Name("updatedAt").Number(EpochMs(updated));

            bool statusActive = statusMessage.Length > 0 && DateTime.Now < statusUntil;
            j.Name("status").String(statusActive ? statusMessage : "");
            j.Name("statusLeft").Number(statusActive ? (int)Math.Max(0, (statusUntil - DateTime.Now).TotalSeconds) : 0);

            j.Name("settings").BeginObject();
            j.Name("autoStart").Bool(settings.AutoStart);
            j.Name("lowAlert").Bool(settings.LowAlert);
            j.Name("threshold").Number(settings.Threshold);
            j.Name("autoRefresh").Bool(settings.AutoRefresh);
            j.Name("intervalSec").Number(settings.IntervalSec);
            j.Name("displayPosition").Number(settings.DisplayPosition);
            j.EndObject();

            int connected = 0, known = 0, charging = 0, candidates = 0;
            bool anyKnown = false;
            int minLevel = 100;
            string minState = "unknown";
            foreach (PowerDevice d in visibleDevices)
            {
                if (d.Connected) connected++;
                if (d.Candidate) candidates++;
                if (!d.Connected || !d.LevelKnown) continue;
                known++;
                if (d.Charging) charging++;
                if (d.Candidate) continue;
                if (!anyKnown || d.Level < minLevel)
                {
                    anyKnown = true;
                    minLevel = d.Level;
                    minState = StateName(d);
                }
            }
            if (!anyKnown) minLevel = -1;

            j.Name("summary").BeginObject();
            j.Name("devices").Number(visibleDevices.Count);
            j.Name("connected").Number(connected);
            j.Name("known").Number(known);
            j.Name("charging").Number(charging);
            j.Name("candidates").Number(candidates);
            j.Name("minLevel").Number(minLevel);
            j.Name("minState").String(minState);
            j.Name("hidden").Number(HiddenDevices.GetAll().Count);
            j.EndObject();

            j.Name("devices").BeginArray();
            foreach (PowerDevice d in visibleDevices)
            {
                string driverLabel = "";
                string driverUrl = OfficialDriver(d, out driverLabel);
                j.BeginObject();
                j.Name("id").String(d.Id ?? "");
                j.Name("passiveKey").String(d.PassiveKey ?? "");
                j.Name("name").String(d.Name ?? "");
                j.Name("vendor").String(d.Vendor ?? "");
                j.Name("model").String(d.Model ?? "");
                j.Name("kind").String(KindName(d.Kind));
                j.Name("bus").String(BusName(d.Bus));
                j.Name("level").Number(d.Level);
                j.Name("levelKnown").Bool(d.LevelKnown);
                j.Name("connected").Bool(d.Connected);
                j.Name("charging").Bool(d.Charging);
                j.Name("candidate").Bool(d.Candidate);
                j.Name("frozen").Bool(d.Frozen);
                j.Name("passive").Bool(d.Passive);
                j.Name("transport").String(d.Transport ?? "");
                j.Name("protocol").String(d.Protocol ?? "");
                j.Name("source").String(d.Source ?? "");
                j.Name("note").String(d.Note ?? "");
                j.Name("state").String(StateName(d));
                j.Name("driverLabel").String(driverLabel);
                j.Name("hasDriver").Bool(driverUrl != null);
                DateTime stamp = d.LastActivityUtc == DateTime.MinValue
                    ? updated : d.LastActivityUtc.ToLocalTime();
                j.Name("time").String(stamp.ToString("HH:mm"));
                j.Name("timeAt").Number(EpochMs(stamp));
                j.EndObject();
            }
            j.EndArray();

            j.Name("hidden").BeginArray();
            foreach (HiddenEntry e in HiddenDevices.GetAll())
            {
                j.BeginObject();
                j.Name("id").String(e.Id ?? "");
                j.Name("name").String(e.Name ?? "");
                j.EndObject();
            }
            j.EndArray();

            j.EndObject();
            stateJson = j.ToString();
        }

        private static string KindName(DeviceKind kind)
        {
            switch (kind)
            {
                case DeviceKind.Mouse: return "mouse";
                case DeviceKind.Keyboard: return "keyboard";
                case DeviceKind.Headset: return "headset";
                case DeviceKind.Gamepad: return "gamepad";
                case DeviceKind.Pen: return "pen";
                case DeviceKind.Laptop: return "laptop";
                case DeviceKind.Receiver: return "receiver";
                default: return "other";
            }
        }

        private static string BusName(DeviceBus bus)
        {
            if (bus == DeviceBus.Bluetooth) return "bluetooth";
            if (bus == DeviceBus.System) return "system";
            return "usb";
        }

        private string BuildStatusText()
        {
            int connected = 0;
            int min = 101;
            foreach (PowerDevice d in visibleDevices)
            {
                if (!d.Connected) continue;
                connected++;
                if (d.LevelKnown && !d.Candidate && !d.Frozen && d.Level < min) min = d.Level;
            }
            string s = connected + " 台设备 · ";
            s += min <= 100 ? ("最低 " + min + "%") : "电量待上报";
            return s;
        }

        /// <summary>
        /// Official Web-driver page for this device, if one is known. Only the
        /// two vendor hubs that were reviewed and confirmed by the user are
        /// listed; unknown devices get no shortcut rather than a guessed URL.
        /// </summary>
        private static string OfficialDriver(PowerDevice d, out string label)
        {
            label = "打开官方驱动设置";
            string vid = (d.Vid ?? "").Trim().ToLowerInvariant();
            string text = ((d.Vendor ?? "") + " " + (d.Name ?? "") + " " +
                           (d.Model ?? "")).ToUpperInvariant();

            if (vid == "24ae" || text.Contains("RAPOO") || text.Contains("雷柏"))
            {
                label = "打开雷柏官方驱动设置";
                return "https://hub.rapoo.cn/";
            }
            if (vid == "0c45" || text.Contains("AULA") || text.Contains("狼蛛") ||
                text.Contains("MINI60"))
            {
                label = "打开狼蛛官方驱动设置";
                return "https://hub.aulacn.com/keyboard/lightSet";
            }
            return null;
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

        private void CheckLowBattery()
        {
            if (!settings.LowAlert) return;
            foreach (PowerDevice d in visibleDevices)
            {
                // No alerts for disconnected, candidate or frozen readings.
                if (!d.Connected || !d.LevelKnown || d.Charging || d.Candidate || d.Frozen)
                {
                    alerted.Remove(d.Id);
                    continue;
                }
                // Manual: the alert fires when the level is BELOW the threshold.
                if (d.Level < settings.Threshold)
                {
                    if (!alerted.Contains(d.Id))
                    {
                        alerted.Add(d.Id);
                        try
                        {
                            tray.ShowBalloonTip(5000, "外设电量偏低",
                                d.Name + " 剩余 " + d.Level + "%，建议及时充电。", ToolTipIcon.Warning);
                        }
                        catch (Exception) { }
                    }
                }
                else if (d.Level > settings.Threshold + 5)
                {
                    alerted.Remove(d.Id);
                }
            }
            // Drop any pending alert state for devices that are now hidden.
            HashSet<string> live = new HashSet<string>();
            foreach (PowerDevice d in visibleDevices) live.Add(d.Id);
            List<string> stale = new List<string>();
            foreach (string id in alerted) if (!live.Contains(id)) stale.Add(id);
            foreach (string id in stale) alerted.Remove(id);
        }

        /// <summary>
        /// A receiver that is present but silent most likely has a sleeping
        /// peripheral. Ask the user once to wake it so the passive listener
        /// can capture the heartbeat frame.
        /// </summary>
        private void CheckSleepPrompt()
        {
            bool anySleeping = false;
            string name = "";
            foreach (PowerDevice d in visibleDevices)
            {
                if (d.Bus != DeviceBus.UsbReceiver || d.Candidate) continue;
                if (!d.LevelKnown || d.Frozen)
                {
                    anySleeping = true;
                    name = d.Name;
                    break;
                }
            }
            if (!anySleeping) { sleepNotified = false; return; }
            if (sleepNotified) return;
            sleepNotified = true;
            try
            {
                tray.ShowBalloonTip(6000, "等待设备上报",
                    "已检测到 " + name + " 的接收器，但还没收到电量心跳。请唤醒设备后点击「立即刷新」。",
                    ToolTipIcon.Info);
            }
            catch (Exception) { }
        }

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