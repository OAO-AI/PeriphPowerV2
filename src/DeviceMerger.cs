using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PeriphPower
{
    internal static partial class DeviceScanner
    {
        /// <summary>
        /// Conservative dual-mode merge: only a Bluetooth entry and a 2.4G
        /// receiver entry of the SAME kind whose model names match are treated
        /// as one physical device; the one with the more recent activity wins.
        /// Two identical dongles are both UsbReceiver, so they are never merged
        /// and keep one card each.
        /// </summary>
        private static List<PowerDevice> MergeDualMode(List<PowerDevice> input)
        {
            List<PowerDevice> result = new List<PowerDevice>();
            foreach (PowerDevice d in input)
            {
                int hit = -1;
                for (int i = 0; i < result.Count; i++)
                {
                    if (CanMerge(result[i], d)) { hit = i; break; }
                }
                if (hit < 0) { result.Add(d); continue; }
                if (Prefer(d, result[hit]) == d) result[hit] = d;
            }
            return result;
        }

        private static bool CanMerge(PowerDevice a, PowerDevice b)
        {
            if (a.Bus == b.Bus) return false;
            if (a.Kind != b.Kind) return false;
            string na = NormalizeModel(a.Model ?? a.Name);
            string nb = NormalizeModel(b.Model ?? b.Name);
            if (na.Length < 5 || nb.Length < 5) return false;
            if (na == nb) return true;
            return na.IndexOf(nb, StringComparison.Ordinal) >= 0 ||
                   nb.IndexOf(na, StringComparison.Ordinal) >= 0;
        }

        // Allocated once: NormalizeModel runs for every device on every scan.
        private static readonly string[] ModelNoise = new string[]
        {
            "dongle", "receiver", "usb", "2.4g", "2.4ghz",
            "接收器", "无线", "蓝牙", "（已连接）", "(已连接)", " ", "-", "_", "/", "·"
        };

        private static string NormalizeModel(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.ToLowerInvariant();
            foreach (string n in ModelNoise) t = t.Replace(n, "");
            return t.Trim();
        }

        /// <summary>True when the first argument saw activity more recently.</summary>
        private static PowerDevice Prefer(PowerDevice a, PowerDevice b)
        {
            if (a.LastActivityUtc != b.LastActivityUtc)
                return a.LastActivityUtc > b.LastActivityUtc ? a : b;
            if (a.LevelKnown != b.LevelKnown) return a.LevelKnown ? a : b;
            return a;
        }

    }
}
