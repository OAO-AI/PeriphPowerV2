using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PeriphPower
{
    internal static partial class DeviceScanner
    {
        // ------------------------------------------------------------------
        // Bluetooth connection state (classic API, read-only query)
        // ------------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct BtAddress
        {
            public ulong ullLong;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BtSystemTime
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct BtDeviceInfo
        {
            public int dwSize;
            public BtAddress Address;
            public uint ulClassofDevice;
            public int fConnected;
            public int fRemembered;
            public int fAuthenticated;
            public BtSystemTime stLastSeen;
            public BtSystemTime stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BtSearchParams
        {
            public int dwSize;
            public int fReturnAuthenticated;
            public int fReturnRemembered;
            public int fReturnUnknown;
            public int fReturnConnected;
            public int fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;
        }

        [DllImport("bthprops.cpl", SetLastError = true)]
        private static extern IntPtr BluetoothFindFirstDevice(ref BtSearchParams p, ref BtDeviceInfo info);

        [DllImport("bthprops.cpl", SetLastError = true)]
        private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BtDeviceInfo info);

        [DllImport("bthprops.cpl", SetLastError = true)]
        private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        /// <summary>
        /// Queries the real connection flag (fConnected) of every remembered
        /// Bluetooth device. A paired device can stay present in PnP with a
        /// cached battery property long after it was switched off; this map is
        /// what lets the panel hide those offline devices. Returns false when
        /// the API is unavailable, in which case callers fall back to PnP.
        /// </summary>
        private static bool TryGetBluetoothConnectedMap(out Dictionary<string, bool> map)
        {
            map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                BtSearchParams sp = new BtSearchParams();
                sp.dwSize = Marshal.SizeOf(typeof(BtSearchParams));
                sp.fReturnAuthenticated = 1;
                sp.fReturnRemembered = 1;
                sp.fReturnUnknown = 1;
                sp.fReturnConnected = 1;
                sp.fIssueInquiry = 0;
                sp.hRadio = IntPtr.Zero;
                BtDeviceInfo info = new BtDeviceInfo();
                info.dwSize = Marshal.SizeOf(typeof(BtDeviceInfo));
                IntPtr h = BluetoothFindFirstDevice(ref sp, ref info);
                if (h == IntPtr.Zero)
                {
                    // ERROR_NO_MORE_ITEMS means the API works and no paired
                    // device exists; any other failure -> fallback to PnP.
                    return Marshal.GetLastWin32Error() == 259;
                }
                try
                {
                    int guard = 0;
                    do
                    {
                        string addr = info.Address.ullLong.ToString("X12");
                        map[addr] = info.fConnected != 0;
                        guard++;
                    } while (guard < 256 && BluetoothFindNextDevice(h, ref info));
                }
                finally
                {
                    BluetoothFindDeviceClose(h);
                }
                return true;
            }
            catch (Exception)
            {
                map = null;
                return false;
            }
        }

        private static bool IsHexChar(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        // Pulls the 12-hex-digit Bluetooth address out of a PnP instance id
        // such as "...&0&8892CCE86A0B_C00000000" or "BTHLE\DEV_C81AF7015D1F\...".
        // The address is the LAST 12-hex run; earlier runs are GUID segments
        // (e.g. 00805F9B34FB in the Bluetooth service GUID).
        private static string ExtractBluetoothAddress(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return "";
            string last = "";
            int i = 0;
            while (i < instanceId.Length)
            {
                if (!IsHexChar(instanceId[i])) { i++; continue; }
                int start = i;
                while (i < instanceId.Length && IsHexChar(instanceId[i])) i++;
                if (i - start == 12) last = instanceId.Substring(start, 12).ToUpperInvariant();
            }
            return last;
        }

        // ------------------------------------------------------------------
        // Bluetooth: SetupAPI, present devices only
        // ------------------------------------------------------------------

        private static List<PowerDevice> ScanBluetoothApi(Dictionary<string, bool> bluetoothConnected)
        {
            List<PowerDevice> result = new List<PowerDevice>();
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
            try
            {
                SpDevInfoData di = new SpDevInfoData();
                di.cbSize = Marshal.SizeOf(typeof(SpDevInfoData));
                uint index = 0;
                while (index < 4000 && SetupDiEnumDeviceInfo(set, index, ref di))
                {
                    index++;
                    try
                    {
                        byte[] raw;
                        uint type;
                        if (!TryGetProperty(set, ref di, BatteryKey, out raw, out type)) continue;
                        int level = ParseLevel(raw, type);
                        if (level < 0) continue;

                        StringBuilder sb = new StringBuilder(512);
                        uint needed;
                        string instanceId = "";
                        if (SetupDiGetDeviceInstanceIdW(set, ref di, sb, (uint)sb.Capacity, out needed))
                            instanceId = sb.ToString();

                        // Hard connection check on the exact devnode.
                        if (!IsLiveDevNode(di.DevInst)) continue;

                        // For classic Bluetooth the PnP node and cached battery
                        // value can stay alive after the device is switched off;
                        // the Bluetooth API fConnected flag is authoritative.
                        if (bluetoothConnected != null)
                        {
                            string address = ExtractBluetoothAddress(instanceId);
                            bool connected;
                            if (address.Length == 12 &&
                                bluetoothConnected.TryGetValue(address, out connected) &&
                                !connected)
                            {
                                continue;
                            }
                        }

                        // Old cached readings must not masquerade as live devices.
                        if (IsStaleReading(set, ref di)) continue;

                        string name = ReadName(set, ref di, instanceId);
                        PowerDevice d = new PowerDevice();
                        d.Id = instanceId;
                        d.Name = name;
                        d.Kind = GuessKind(name, instanceId);
                        d.Level = level;
                        d.LevelKnown = true;
                        DateTime batteryTime;
                        if (TryReadBatteryTime(set, ref di, out batteryTime))
                            d.LastActivityUtc = batteryTime;
                        d.Connected = true;
                        d.Charging = false;
                        d.Bus = DeviceBus.Bluetooth;
                        d.Vid = "";
                        d.Pid = "";
                        SplitVendor(name, out d.Vendor, out d.Model);
                        d.Protocol = instanceId.IndexOf("BTHLE", StringComparison.OrdinalIgnoreCase) >= 0
                            ? "BLE / Windows 电量属性" : "Windows 蓝牙电量属性";
                        d.Transport = instanceId.IndexOf("BTHLE", StringComparison.OrdinalIgnoreCase) >= 0
                            ? "蓝牙 LE" : "蓝牙";
                        d.Source = "Windows PnP 电量属性";
                        d.Note = "由 Windows 维护的实时读数";
                        d.ProtocolVerified = true;
                        result.Add(d);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
            return result;
        }

        private static bool IsLiveDevNode(uint devInst)
        {
            try
            {
                uint status, problem;
                if (CM_Get_DevNode_Status(out status, out problem, devInst, 0) != 0) return false;
                if ((status & DN_STARTED) == 0) return false;
                if (problem != 0) return false;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsLiveInstance(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return false;
            try
            {
                uint inst;
                if (CM_Locate_DevNodeW(out inst, instanceId, 0) != 0) return false;
                return IsLiveDevNode(inst);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsStaleReading(IntPtr set, ref SpDevInfoData di)
        {
            DateTime t;
            if (!TryReadBatteryTime(set, ref di, out t)) return false;
            return (DateTime.UtcNow - t).TotalHours > StaleHours;
        }

        /// <summary>Reads the PnP battery timestamp, also used to tell which
        /// connection mode of a dual-mode keyboard is the active one.</summary>
        private static bool TryReadBatteryTime(IntPtr set, ref SpDevInfoData di, out DateTime value)
        {
            value = DateTime.MinValue;
            try
            {
                byte[] raw;
                uint type;
                if (!TryGetProperty(set, ref di, BatteryTimeKey, out raw, out type)) return false;
                if (raw == null || raw.Length < 8) return false;
                long ft = BitConverter.ToInt64(raw, 0);
                if (ft <= 0) return false;
                DateTime t;
                try { t = DateTime.FromFileTimeUtc(ft); }
                catch (Exception) { return false; }
                if (t.Year < 2000 || t > DateTime.UtcNow.AddDays(1)) return false;
                value = t;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryGetProperty(IntPtr set, ref SpDevInfoData di, DevPropKey key, out byte[] data, out uint type)
        {
            data = null;
            type = 0;
            uint required, ptype;
            SetupDiGetDevicePropertyW(set, ref di, ref key, out ptype, null, 0, out required, 0);
            if (required == 0 || required > 8192) return false;
            byte[] buf = new byte[required];
            uint written;
            if (!SetupDiGetDevicePropertyW(set, ref di, ref key, out ptype, buf, (uint)buf.Length, out written, 0))
                return false;
            if (written > 0 && written < buf.Length)
            {
                byte[] trimmed = new byte[written];
                Array.Copy(buf, trimmed, (int)written);
                buf = trimmed;
            }
            data = buf;
            type = ptype;
            return true;
        }

        private static int ParseLevel(byte[] data, uint type)
        {
            if (data == null || data.Length == 0) return -1;
            int level = -1;
            if (type == DEVPROP_TYPE_STRING)
            {
                string s = Encoding.Unicode.GetString(data).TrimEnd('\0').Trim();
                int.TryParse(s, out level);
            }
            else if (type == DEVPROP_TYPE_UINT32 || type == DEVPROP_TYPE_INT32)
            {
                if (data.Length >= 4) level = BitConverter.ToInt32(data, 0);
            }
            else if (type == DEVPROP_TYPE_UINT16)
            {
                if (data.Length >= 2) level = BitConverter.ToUInt16(data, 0);
            }
            else
            {
                level = data[0];
            }
            if (level < 0 || level > 100) return -1;
            return level;
        }

        private static string ReadName(IntPtr set, ref SpDevInfoData di, string instanceId)
        {
            byte[] raw;
            uint type;
            if (TryGetProperty(set, ref di, FriendlyNameKey, out raw, out type) && raw != null && raw.Length > 2)
            {
                string s = Encoding.Unicode.GetString(raw).TrimEnd('\0').Trim();
                if (s.Length > 0) return CleanName(s);
            }
            string regName = ReadRegistryStringProperty(set, ref di, SPDRP_FRIENDLYNAME);
            if (string.IsNullOrEmpty(regName))
                regName = ReadRegistryStringProperty(set, ref di, SPDRP_DEVICEDESC);
            if (!string.IsNullOrEmpty(regName)) return CleanName(regName);
            if (!string.IsNullOrEmpty(instanceId))
            {
                int p = instanceId.LastIndexOf('\\');
                if (p >= 0 && p + 1 < instanceId.Length) return CleanName(instanceId.Substring(p + 1));
                return CleanName(instanceId);
            }
            return "蓝牙设备";
        }

        private static string ReadRegistryStringProperty(IntPtr set, ref SpDevInfoData di, uint property)
        {
            uint required, regType;
            SetupDiGetDeviceRegistryPropertyW(set, ref di, property, out regType, null, 0, out required);
            if (required == 0 || required > 4096) return "";
            byte[] buf = new byte[required];
            uint written;
            if (!SetupDiGetDeviceRegistryPropertyW(set, ref di, property, out regType, buf, (uint)buf.Length, out written))
                return "";
            return Encoding.Unicode.GetString(buf, 0, (int)Math.Min(written, buf.Length)).TrimEnd('\0').Trim();
        }

        private static string CleanName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "蓝牙设备";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            int semi = s.IndexOf(';');
            if (semi >= 0 && semi < s.Length - 1) s = s.Substring(semi + 1).Trim();
            if (s.Length > 30) s = s.Substring(0, 29) + "…";
            return s;
        }

        // ------------------------------------------------------------------
        // Bluetooth: registry supplement (every entry must be live)
        // ------------------------------------------------------------------

        private static List<PowerDevice> ScanBluetoothRegistry()
        {
            List<PowerDevice> result = new List<PowerDevice>();
            string[] enumerators = new string[] { "BTHENUM", "BTHLE" };
            RegistryKey enumRoot = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum");
            if (enumRoot == null) return result;
            try
            {
                foreach (string en in enumerators)
                {
                    RegistryKey enKey = enumRoot.OpenSubKey(en);
                    if (enKey == null) continue;
                    try
                    {
                        foreach (string sub in enKey.GetSubKeyNames())
                        {
                            if (sub.Length > 300) continue;
                            RegistryKey devKey = enKey.OpenSubKey(sub);
                            if (devKey == null) continue;
                            try
                            {
                                foreach (string inst in devKey.GetSubKeyNames())
                                {
                                    string instanceId = en + "\\" + sub + "\\" + inst;
                                    if (!IsLiveInstance(instanceId)) continue;
                                    RegistryKey ik = devKey.OpenSubKey(inst);
                                    if (ik == null) continue;
                                    try
                                    {
                                        RegistryKey props = ik.OpenSubKey(@"Properties\" + BatteryFmtReg);
                                        if (props == null) continue;
                                        object v = props.GetValue("0002");
                                        object batteryTimeValue = props.GetValue("0007");
                                        props.Close();
                                        if (v == null) continue;
                                        int level = -1;
                                        if (v is byte[]) { byte[] b = (byte[])v; if (b.Length > 0) level = b[0]; }
                                        else if (v is int) level = (int)v;
                                        if (level < 0 || level > 100) continue;

                                        object nameObj = ik.GetValue("FriendlyName");
                                        string name = nameObj == null ? "" : nameObj.ToString();
                                        if (string.IsNullOrEmpty(name))
                                        {
                                            object descObj = ik.GetValue("DeviceDesc");
                                            name = descObj == null ? sub : descObj.ToString();
                                        }
                                        int semi = name.IndexOf(';');
                                        if (semi > 0) name = name.Substring(semi + 1);
                                        name = CleanName(name);

                                        PowerDevice d = new PowerDevice();
                                        d.Id = instanceId;
                                        d.Name = name;
                                        d.Kind = GuessKind(name, instanceId);
                                        d.Level = level;
                                        d.LevelKnown = true;
                                        if (batteryTimeValue is byte[] &&
                                            ((byte[])batteryTimeValue).Length >= 8)
                                        {
                                            try
                                            {
                                                d.LastActivityUtc = DateTime.FromFileTimeUtc(
                                                    BitConverter.ToInt64((byte[])batteryTimeValue, 0));
                                            }
                                            catch (Exception) { }
                                        }
                                        d.Connected = true;
                                        d.Charging = false;
                                        d.Bus = DeviceBus.Bluetooth;
                                        d.Vid = "";
                                        d.Pid = "";
                                        SplitVendor(name, out d.Vendor, out d.Model);
                                        d.Protocol = "Windows 蓝牙电量属性";
                                        d.Transport = "蓝牙";
                                        d.Source = "注册表电量属性（已校验在线）";
                                        d.Note = "由 Windows 维护的实时读数";
                                        d.ProtocolVerified = true;
                                        result.Add(d);
                                    }
                                    catch (Exception) { }
                                    finally { ik.Close(); }
                                }
                            }
                            catch (Exception) { }
                            finally { devKey.Close(); }
                        }
                    }
                    finally { enKey.Close(); }
                }
            }
            finally { enumRoot.Close(); }
            return result;
        }
    }
}
