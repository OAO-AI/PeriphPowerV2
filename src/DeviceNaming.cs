using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PeriphPower
{
    internal static partial class DeviceScanner
    {
        private static void SplitVendor(string name, out string vendor, out string model)
        {
            string lower = (name ?? "").ToLowerInvariant();
            if (lower.Contains("hecate") || lower.Contains("g5bt")) { vendor = "漫步者 HECATE"; model = "G5BT"; return; }
            if (lower.Contains("oppo") || lower.Contains("enco")) { vendor = "OPPO"; model = name; return; }
            if (lower.Contains("mini60") || lower.Contains("aula")) { vendor = "AULA"; model = name; return; }
            if (lower.Contains("airpod")) { vendor = "Apple"; model = name; return; }
            if (lower.Contains("sony") || lower.Contains("inzone") || lower.Contains("wh-") || lower.Contains("wf-")) { vendor = "Sony"; model = name; return; }
            if (lower.Contains("logitech") || lower.Contains("mx master") || lower.Contains("gpro")) { vendor = "Logitech"; model = name; return; }
            if (lower.Contains("razer") || lower.Contains("viper") || lower.Contains("deathadder")) { vendor = "Razer"; model = name; return; }
            vendor = "蓝牙设备";
            model = name;
        }

        private static DeviceKind GuessKind(string name, string id)
        {
            string s = (name + " " + id).ToLowerInvariant();
            if (s.Contains("mouse") || s.Contains("鼠标") || s.Contains("master") || s.Contains("mx any") ||
                s.Contains("trackball") || s.Contains("gpro") || s.Contains("gpw") || s.Contains("viper")) return DeviceKind.Mouse;
            if (s.Contains("keyboard") || s.Contains("键盘") || s.Contains("keypad") || s.Contains("60he") ||
                s.Contains("mini60") || s.Contains("keychron") || s.Contains("nuphy")) return DeviceKind.Keyboard;
            if (s.Contains("head") || s.Contains("ear") || s.Contains("buds") || s.Contains("airpod") ||
                s.Contains("speaker") || s.Contains("耳机") || s.Contains("音箱") || s.Contains("音响") ||
                s.Contains("audio") || s.Contains("handset") || s.Contains("enco") || s.Contains("tws") ||
                s.Contains("g5bt") || s.Contains("hecate") || s.Contains("freebuds") || s.Contains("soundcore") ||
                s.Contains("wh-") || s.Contains("wf-") || s.Contains("inzone")) return DeviceKind.Headset;
            if (s.Contains("gamepad") || s.Contains("controller") || s.Contains("xbox") ||
                s.Contains("手柄") || s.Contains("dualsense")) return DeviceKind.Gamepad;
            if (s.Contains("pen") || s.Contains("stylus") || s.Contains("触控笔") || s.Contains("手写笔")) return DeviceKind.Pen;
            return DeviceKind.Other;
        }
    }
}
