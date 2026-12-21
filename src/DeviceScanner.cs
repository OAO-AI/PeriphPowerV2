using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PeriphPower
{
    /// <summary>
    /// Reads only real, currently-connected devices:
    ///  1) Bluetooth PnP battery property {104EA319-...} pid 2 (Byte 0-100)
    ///  2) Built-in battery via GetSystemPowerStatus
    ///  3) USB 2.4G receivers enumerated by VID/PID, with an offline model/protocol
    ///     knowledge base and a strict whitelist of read-only battery queries.
    ///
    /// Connection state is verified with DIGCF_PRESENT + CM_Get_DevNode_Status
    /// (DN_STARTED and no problem code) plus battery timestamp freshness.
    /// NOTE: the community key {83DA6326-...} 15 reports False for every node on
    /// this machine, including devices with live battery readings, so it is
    /// deliberately NOT used as a connection criterion.
    ///
    /// No demo/fake devices are produced. No vendor SDK, no WinRT projection.
    /// </summary>
    internal static class DeviceScanner
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint DN_STARTED = 0x00000008;
        private const uint SPDRP_FRIENDLYNAME = 0x0000000C;
        private const uint SPDRP_DEVICEDESC = 0x00000000;

        private const uint DEVPROP_TYPE_BYTE = 0x00000003;
        private const uint DEVPROP_TYPE_UINT16 = 0x00000005;
        private const uint DEVPROP_TYPE_INT32 = 0x00000006;
        private const uint DEVPROP_TYPE_UINT32 = 0x00000007;
        private const uint DEVPROP_TYPE_STRING = 0x00000012;
        private const uint DEVPROP_TYPE_FILETIME = 0x00000010;

        // A Bluetooth battery reading older than this is treated as stale/offline.
        private const double StaleHours = 7 * 24;

        private static readonly DevPropKey BatteryKey = new DevPropKey(
            new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);
        private static readonly DevPropKey BatteryTimeKey = new DevPropKey(
            new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 7);
        private static readonly DevPropKey FriendlyNameKey = new DevPropKey(
            new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

        private const string BatteryFmtReg = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5}";

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDevInfoData
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DevPropKey
        {
            public Guid FmtId;
            public uint Pid;
            public DevPropKey(Guid f, uint p) { FmtId = f; Pid = p; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SystemPowerStatus
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte Reserved1;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SpDevInfoData data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SpDevInfoData data, StringBuilder id, uint size, out uint required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SpDevInfoData data, ref DevPropKey key,
            out uint propType, [Out] byte[] buffer, uint bufferSize, out uint requiredSize, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SpDevInfoData data, uint property,
            out uint regType, [Out] byte[] buffer, uint bufferSize, out uint requiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

        public static List<PowerDevice> Scan()
        {
            List<PowerDevice> unique = new List<PowerDevice>();

            Dictionary<string, bool> bluetoothConnected;
            bool bluetoothApiOk = TryGetBluetoothConnectedMap(out bluetoothConnected);

            try
            {
                foreach (PowerDevice d in ScanBluetoothApi(bluetoothConnected)) unique.Add(d);
            }
            catch (Exception) { }

            // Registry fallback is only a supplement, and every entry must pass
            // a live devnode check so previously paired / offline devices vanish.
            // When the Bluetooth API is available it is authoritative: an empty
            // result means every paired device is currently disconnected, so the
            // registry cache must not resurrect them.
            if (!bluetoothApiOk && CountBluetooth(unique) == 0)
            {
                try
                {
                    foreach (PowerDevice d in ScanBluetoothRegistry()) unique.Add(d);
                }
                catch (Exception) { }
            }

            try
            {
                foreach (PowerDevice d in ScanUsbReceivers()) unique.Add(d);
            }
            catch (Exception) { }

            PowerDevice laptop = ReadSystemBattery();
            if (laptop != null) unique.Add(laptop);

            // Dual-mode keyboard/mouse (BLE + 2.4G dongle) collapses to the one
            // connection that saw activity most recently. This runs AFTER every
            // source is merged: previously it ran before the USB receivers were
            // added, so a device present on both buses could never be collapsed.
            unique = MergeDualMode(unique);

            // Strict filter: disconnected devices are never returned, so they can
            // neither be drawn nor trigger a low-battery notification.
            List<PowerDevice> result = new List<PowerDevice>();
            foreach (PowerDevice d in unique)
            {
                if (d.Connected) result.Add(d);
            }

            result.Sort(delegate(PowerDevice a, PowerDevice b)
            {
                if (a.LevelKnown != b.LevelKnown) return a.LevelKnown ? -1 : 1;
                if (a.Bus != b.Bus)
                {
                    if (a.Bus == DeviceBus.Bluetooth) return -1;
                    if (b.Bus == DeviceBus.Bluetooth) return 1;
                }
                int byLevel = a.Level.CompareTo(b.Level);
                if (byLevel != 0) return byLevel;
                // Stable tiebreaker so paging never shuffles cards between refreshes.
                return string.Compare(a.Id ?? "", b.Id ?? "", StringComparison.Ordinal);
            });
            return result;
        }

        private static int CountBluetooth(List<PowerDevice> list)
        {
            int n = 0;
            foreach (PowerDevice d in list) if (d.Bus == DeviceBus.Bluetooth) n++;
            return n;
        }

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

        private static string NormalizeModel(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            string t = s.ToLowerInvariant();
            string[] noise = new string[] { "dongle", "receiver", "usb", "2.4g", "2.4ghz",
                "接收器", "无线", "蓝牙", "（已连接）", "(已连接)", " ", "-", "_", "/", "·" };
            foreach (string n in noise) t = t.Replace(n, "");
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

        // ------------------------------------------------------------------
        // USB 2.4G receivers
        // ------------------------------------------------------------------

        private static List<PowerDevice> ScanUsbReceivers()
        {
            List<PowerDevice> result = new List<PowerDevice>();
            List<UsbNode> nodes = UsbEnumerator.EnumerateNodes();
            foreach (UsbNode n in nodes)
            {
                UsbInfo info = UsbCatalog.Lookup(n.Vid, n.Pid, n.BusDesc);
                if (info.Exclude) continue;

                int level = 0;
                bool charging = false;
                bool known = false;

                // Listen-only spontaneous frames are the only source: the
                // read-only query path was removed, no report is ever written.
                string vidPid = n.Vid + ":" + n.Pid;
                PassiveReading passive = PassiveListener.Get(n.InstanceId, vidPid);
                if (passive != null && passive.Verified)
                {
                    level = passive.Level;
                    charging = passive.Charging;
                    known = true;
                }

                PowerDevice d = new PowerDevice();
                d.Id = n.InstanceId;
                d.Name = string.IsNullOrEmpty(info.Model) ? "USB 设备" : info.Model;
                d.Vendor = info.Vendor;
                d.Model = info.Model;
                d.Kind = info.Kind;
                d.Level = known ? level : 0;
                d.LevelKnown = known;
                d.Connected = true; // DIGCF_PRESENT guarantees the node is plugged in
                d.Charging = charging;
                d.Bus = DeviceBus.UsbReceiver;
                d.Vid = n.Vid;
                d.Pid = n.Pid;
                d.Protocol = info.Protocol;
                d.Transport = info.Transport;
                d.Source = "USB PnP + 被动监听";
                d.ProtocolVerified = passive != null && passive.Verified;
                d.Passive = passive != null;
                d.PassiveKey = n.InstanceId;
                d.Candidate = passive != null && passive.Candidate;
                // A silent receiver is treated as sleeping after a fixed
                // 2-minute gap. This is a display heuristic only; the
                // per-device "no-operation active duration" setting was
                // removed and no configuration is ever written to the device.
                const int frozenAfterSeconds = 120;
                d.Frozen = passive != null &&
                    (DateTime.UtcNow - passive.LastUtc).TotalSeconds > frozenAfterSeconds;
                if (passive != null) d.LastActivityUtc = passive.LastUtc;
                d.FrameHex = passive == null ? "" : passive.FrameHex;

                if (d.Candidate)
                    d.Note = "检测到候选读数 · 待你确认后采用";
                else if (known && d.Frozen)
                    d.Note = "读数暂停 · 恢复心跳后自动更新";
                else if (known)
                    d.Note = "被动监听自发帧（只收不发）";
                else
                    d.Note = "电量未提供 · " + info.Note;
                // Offline peripherals are hidden: a 2.4G receiver without any
                // passive reading, or one whose heartbeat stopped (Frozen), is
                // omitted from the panel. Once the peripheral is switched on
                // again and resumes sending frames, the card returns on the
                // next refresh. Manually hidden devices are tracked separately
                // in HiddenDevices and remain hidden.
                if (passive == null || d.Frozen) continue;
                result.Add(d);
            }
            return result;
        }

        // ------------------------------------------------------------------
        // System battery + presentation helpers
        // ------------------------------------------------------------------

        private static PowerDevice ReadSystemBattery()
        {
            try
            {
                SystemPowerStatus st;
                if (!GetSystemPowerStatus(out st)) return null;
                if (st.BatteryLifePercent > 100) return null;
                if ((st.BatteryFlag & 0x80) != 0) return null; // no system battery
                if (st.BatteryFlag == 0xFF) return null;

                PowerDevice d = new PowerDevice();
                d.Id = "SYSTEM_BATTERY";
                d.Name = "本机电池";
                d.Vendor = "本机";
                d.Model = "内置电池";
                d.Kind = DeviceKind.Laptop;
                d.Level = st.BatteryLifePercent;
                d.LevelKnown = true;
                d.Connected = true;
                d.Charging = (st.ACLineStatus == 1) && ((st.BatteryFlag & 0x08) != 0);
                d.Bus = DeviceBus.System;
                d.Vid = "";
                d.Pid = "";
                d.Protocol = "GetSystemPowerStatus";
                d.Transport = "系统";
                d.Source = "系统电源状态";
                d.Note = "Windows 电源管理";
                d.ProtocolVerified = true;
                return d;
            }
            catch (Exception)
            {
                return null;
            }
        }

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
