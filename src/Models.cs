using System;
using Microsoft.Win32;

namespace PeriphPower
{
    internal enum DeviceKind
    {
        Mouse,
        Keyboard,
        Headset,
        Gamepad,
        Pen,
        Laptop,
        Receiver,
        Other
    }

    internal enum DeviceBus
    {
        Bluetooth,
        UsbReceiver,
        System
    }

    internal sealed class PowerDevice
    {
        public string Id;
        public string Name;
        public string Vendor;
        public string Model;
        public string Protocol;
        public string Transport;
        public string Source;
        public string Note;
        public DeviceKind Kind;
        public DeviceBus Bus;
        public int Level;
        public bool LevelKnown;
        public bool Connected;
        public bool Charging;
        public string Vid;
        public string Pid;
        public bool ProtocolVerified;
        // Passive listen-only monitor state
        public bool Passive;
        public bool Candidate;
        public bool Frozen;
        public string FrameHex;
        public string PassiveKey;
        // Last time this device actually reported activity: passive frame for
        // 2.4G dongles, PnP battery timestamp for Bluetooth nodes. Used to pick
        // the single active connection mode for dual-mode keyboards.
        public DateTime LastActivityUtc;
    }

    internal sealed class AppSettings
    {
        private const string RegKey = @"Software\PeriphPower";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "PeriphPower";

        public bool AutoStart;
        public bool LowAlert;
        public int Threshold;
        public bool AutoRefresh;
        public int IntervalSec;

        // Panel placement. -1 means "use the default position near the tray".
        public int PanelX;
        public int PanelY;
        // 0 = 任务栏同排（优先）, 1 = 自由位置, 2 = 屏幕中央
        public int DisplayPosition;
        public bool ShowSettings;
        public bool ShowHiddenList;
        // Panel background tint: how many percent of WHITE is mixed into the
        // lowest-battery device's status colour. Confirmed value = 82.
        public int PanelTint;

        public AppSettings()
        {
            AutoStart = false;
            LowAlert = true;
            Threshold = 20;
            AutoRefresh = true;
            IntervalSec = 60;
            PanelX = -1;
            PanelY = -1;
            DisplayPosition = 0;
            ShowSettings = false; // settings collapsed by default; gear icon expands
            ShowHiddenList = false;
            PanelTint = 82;
        }

        public void Clamp()
        {
            if (Threshold < 5) Threshold = 5;
            if (Threshold > 50) Threshold = 50;
            if (IntervalSec < 15) IntervalSec = 15;
            if (IntervalSec > 600) IntervalSec = 600;
            if (DisplayPosition < 0 || DisplayPosition > 2) DisplayPosition = 0;
            if (PanelTint < 50 || PanelTint > 99) PanelTint = 82;
        }

        public static AppSettings Load()
        {
            AppSettings s = new AppSettings();
            try
            {
                RegistryKey k = Registry.CurrentUser.OpenSubKey(RegKey);
                if (k != null)
                {
                    s.LowAlert = GetInt(k, "LowAlert", 1) != 0;
                    s.Threshold = GetInt(k, "Threshold", 20);
                    s.AutoRefresh = GetInt(k, "AutoRefresh", 1) != 0;
                    s.IntervalSec = GetInt(k, "IntervalSec", 60);
                    s.PanelX = GetInt(k, "PanelX", -1);
                    s.PanelY = GetInt(k, "PanelY", -1);
                    s.DisplayPosition = GetInt(k, "DisplayPosition", 0);
                    s.ShowSettings = GetInt(k, "ShowSettings", 0) != 0;
                    s.ShowHiddenList = GetInt(k, "ShowHiddenList", 0) != 0;
                    s.PanelTint = GetInt(k, "PanelTint", 82);
                    k.Close();
                }
            }
            catch (Exception)
            {
            }
            s.AutoStart = IsAutoStartEnabled();
            s.Clamp();
            return s;
        }

        public void Save()
        {
            Clamp();
            try
            {
                RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey);
                if (k != null)
                {
                    k.SetValue("LowAlert", LowAlert ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("Threshold", Threshold, RegistryValueKind.DWord);
                    k.SetValue("AutoRefresh", AutoRefresh ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("IntervalSec", IntervalSec, RegistryValueKind.DWord);
                    k.SetValue("PanelX", PanelX, RegistryValueKind.DWord);
                    k.SetValue("PanelY", PanelY, RegistryValueKind.DWord);
                    k.SetValue("DisplayPosition", DisplayPosition, RegistryValueKind.DWord);
                    k.SetValue("ShowSettings", ShowSettings ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("ShowHiddenList", ShowHiddenList ? 1 : 0, RegistryValueKind.DWord);
                    k.SetValue("PanelTint", PanelTint, RegistryValueKind.DWord);
                    k.Close();
                }
            }
            catch (Exception)
            {
            }
            try
            {
                SetAutoStart(AutoStart);
            }
            catch (Exception)
            {
            }
        }

        private static int GetInt(RegistryKey k, string name, int fallback)
        {
            try
            {
                object o = k.GetValue(name);
                if (o is int) return (int)o;
                if (o != null)
                {
                    int v;
                    if (int.TryParse(o.ToString(), out v)) return v;
                }
            }
            catch (Exception)
            {
            }
            return fallback;
        }

        private static string ExePath()
        {
            return System.Windows.Forms.Application.ExecutablePath;
        }

        private static bool IsAutoStartEnabled()
        {
            try
            {
                RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey);
                if (k == null) return false;
                object v = k.GetValue(RunName);
                k.Close();
                if (v == null) return false;
                string p = v.ToString().Trim().Trim('"');
                return string.Equals(p, ExePath(), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void SetAutoStart(bool enabled)
        {
            RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (k == null) return;
            if (enabled)
            {
                k.SetValue(RunName, "\"" + ExePath() + "\"", RegistryValueKind.String);
            }
            else
            {
                if (k.GetValue(RunName) != null) k.DeleteValue(RunName, false);
            }
            k.Close();
        }
    }
}
