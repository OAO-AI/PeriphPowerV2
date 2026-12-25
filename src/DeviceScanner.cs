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
    internal static partial class DeviceScanner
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
    }
}
