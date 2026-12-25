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
                        visibleDevices.RemoveAll(delegate(PowerDevice d) { return HiddenDevices.IsHidden(d.Id); });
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

    }
}
