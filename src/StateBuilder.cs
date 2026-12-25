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
            j.Name("statusUntil").Number(statusActive ? EpochMs(statusUntil) : 0);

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
            // Read the hidden list once: it opens and parses hidden.json.
            List<HiddenEntry> hiddenEntries = HiddenDevices.GetAll();

            j.Name("summary").BeginObject();
            j.Name("devices").Number(visibleDevices.Count);
            j.Name("connected").Number(connected);
            j.Name("known").Number(known);
            j.Name("charging").Number(charging);
            j.Name("candidates").Number(candidates);
            j.Name("minLevel").Number(minLevel);
            j.Name("minState").String(minState);
            j.Name("hidden").Number(hiddenEntries.Count);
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
            foreach (HiddenEntry e in hiddenEntries)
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
    }
}
