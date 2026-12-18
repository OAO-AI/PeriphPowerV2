using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.Win32;

namespace PeriphPower
{
    internal sealed class HiddenEntry
    {
        public string Id;
        public string Name;
    }

    /// <summary>
    /// Per-user list of devices hidden from the panel. Registry value names are
    /// normalised (device instance ids contain backslashes / ampersands), and
    /// the value stores the original id + display name so the list can be shown
    /// and un-hidden even when the device is currently offline.
    /// </summary>
    internal static class HiddenDevices
    {
        private const string RegKey = @"Software\PeriphPower\HiddenDevices";
        private static readonly Dictionary<string, string> Cache = new Dictionary<string, string>();
        private static bool loaded;

        private static string KeyOf(string id)
        {
            string s = id ?? "";
            StringBuilder sb = new StringBuilder();
            int hash = 0;
            unchecked
            {
                foreach (char c in s)
                {
                    hash = hash * 31 + c;
                    sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' ? c : '_');
                }
            }
            string norm = sb.ToString();
            if (norm.Length > 110) norm = norm.Substring(0, 110);
            return norm + "_" + hash.ToString("X8");
        }

        private static void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                RegistryKey k = Registry.CurrentUser.OpenSubKey(RegKey);
                if (k == null) return;
                foreach (string name in k.GetValueNames())
                {
                    object v = k.GetValue(name);
                    if (v != null) Cache[name] = v.ToString();
                }
                k.Close();
            }
            catch (Exception) { }
        }

        public static bool IsHidden(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            EnsureLoaded();
            return Cache.ContainsKey(KeyOf(id));
        }

        public static List<HiddenEntry> GetAll()
        {
            EnsureLoaded();
            List<HiddenEntry> list = new List<HiddenEntry>();
            foreach (string value in Cache.Values)
            {
                string[] parts = value.Split(new char[] { '\t' }, 2);
                HiddenEntry e = new HiddenEntry();
                e.Id = parts[0];
                e.Name = parts.Length > 1 ? parts[1] : parts[0];
                list.Add(e);
            }
            list.Sort(delegate(HiddenEntry a, HiddenEntry b)
            {
                return string.Compare(a.Name ?? "", b.Name ?? "", StringComparison.Ordinal);
            });
            return list;
        }

        public static void Hide(string id, string name)
        {
            if (string.IsNullOrEmpty(id)) return;
            EnsureLoaded();
            string key = KeyOf(id);
            string value = id + "\t" + (string.IsNullOrEmpty(name) ? id : name);
            Cache[key] = value;
            try
            {
                RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey);
                if (k == null) return;
                k.SetValue(key, value, RegistryValueKind.String);
                k.Close();
            }
            catch (Exception) { }
        }

        public static void Unhide(string id)
        {
            if (string.IsNullOrEmpty(id)) return;
            EnsureLoaded();
            string key = KeyOf(id);
            Cache.Remove(key);
            try
            {
                RegistryKey k = Registry.CurrentUser.OpenSubKey(RegKey, true);
                if (k == null) return;
                if (k.GetValue(key) != null) k.DeleteValue(key, false);
                k.Close();
            }
            catch (Exception) { }
        }
    }
}
