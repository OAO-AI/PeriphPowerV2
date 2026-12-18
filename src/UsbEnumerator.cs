using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace PeriphPower
{
    internal sealed class UsbNode
    {
        public string Vid;
        public string Pid;
        public string BusDesc;
        // Instance id of the physical USB device (composite node, no &MI_ suffix),
        // so two identical receivers stay two distinct nodes.
        public string InstanceId;
        public int InterfaceCount;
    }

    /// <summary>
    /// Enumerates USB/HID PnP nodes. Read-only: it only reads device instance
    /// ids, the bus-reported description and (via the standard HID API) the
    /// USB iProduct string. No report is ever written to any device.
    ///
    /// NOTE: this type used to contain a "read-only battery query" path
    /// (HID++ / Razer feature reports). It is removed: HidD_GetPreparsedData on
    /// protected keyboard/mouse collections faults with an AccessViolation
    /// (0xc0000005 in clr.dll) that cannot be caught and kills the process,
    /// observed 2026-12-05. All supported devices are listen-only, so the
    /// capability is gone rather than disabled behind a constant.
    /// </summary>
    internal static class UsbEnumerator
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint DIGCF_ALLCLASSES = 0x00000004;
        private const uint DEVPROP_TYPE_STRING = 0x00000012;
        private const uint FILE_SHARE_RW = 0x00000003;
        private const uint OPEN_EXISTING = 3;

        // DEVPKEY_Device_BusReportedDeviceDesc. The literal is the EXACT value
        // Windows reports for this key ({540b947e-8b40-45bc-a8a2-6a0b894cbda2}, 4).
        // An earlier 31-hex-digit typo made new Guid() throw FormatException
        // inside the static constructor, which silently disabled every USB
        // receiver in the panel.
        private static readonly DevPropKey BusReportedDescKey = new DevPropKey(
            new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"), 4);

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
        internal struct SpDeviceInterfaceData
        {
            public int cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevsByGuid(ref Guid classGuid, string enumerator, IntPtr hwndParent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref SpDevInfoData data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SpDevInfoData data, StringBuilder id, uint size, out uint required);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SpDevInfoData data, ref DevPropKey key,
            out uint propType, [Out] byte[] buffer, uint bufferSize, out uint requiredSize, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo,
            ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref SpDeviceInterfaceData data,
            IntPtr detail, uint detailSize, out uint requiredSize, IntPtr devInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_Parent(out uint parent, uint devInst, uint flags);

        [DllImport("cfgmgr32.dll")]
        private static extern uint CM_Get_Device_ID_Size(out int length, uint devInst, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern uint CM_Get_Device_IDW(uint devInst, StringBuilder buffer, int length, uint flags);

        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetProductString(IntPtr handle, [Out] byte[] buffer, uint length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string path, uint desiredAccess, uint shareMode,
            IntPtr security, uint creationDisposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        // ------------------------------------------------------------------
        // PnP node enumeration (read-only, no device I/O)
        // ------------------------------------------------------------------

        public static List<UsbNode> EnumerateNodes()
        {
            Dictionary<string, UsbNode> map = new Dictionary<string, UsbNode>(StringComparer.OrdinalIgnoreCase);
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return new List<UsbNode>();

            // Only devices that expose at least one HID collection can be a
            // keyboard/mouse receiver. Without this a USB webcam, a card reader
            // or any other composite USB device shows up as an empty "receiver"
            // card in the panel.
            HashSet<string> hidOwners = HidOwners();
            bool filterHid = hidOwners.Count > 0;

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
                        string id = InstanceIdOf(set, ref di);
                        if (id.Length == 0) continue;

                        string vid, pid;
                        if (!ParseVidPid(id, out vid, out pid)) continue;
                        if (UsbCatalog.IsExcluded(vid, pid, id)) continue;

                        // Group every interface of one physical device under the
                        // composite node id, so one receiver is one card even
                        // when it exposes several interfaces.
                        string owner = ResolveOwner(id, di.DevInst);
                        if (filterHid && !hidOwners.Contains(owner)) continue;
                        UsbNode node;
                        if (!map.TryGetValue(owner, out node))
                        {
                            node = new UsbNode();
                            node.Vid = vid;
                            node.Pid = pid;
                            node.InstanceId = owner;
                            node.BusDesc = "";
                            map.Add(owner, node);
                        }
                        if (node.BusDesc.Length == 0) node.BusDesc = ReadBusDesc(set, ref di);
                        node.InterfaceCount++;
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
            List<UsbNode> nodes = new List<UsbNode>(map.Values);
            foreach (UsbNode n in nodes)
            {
                if (n.BusDesc.Length == 0)
                {
                    try { n.BusDesc = ReadProductString(n.Vid, n.Pid); }
                    catch (Exception) { }
                }
            }
            return nodes;
        }

        /// <summary>Composite ids of every device that currently exposes a HID collection.</summary>
        private static HashSet<string> HidOwners()
        {
            HashSet<string> owners = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr set = SetupDiGetClassDevsByGuid(ref hidGuid, null, IntPtr.Zero,
                DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return owners;
            int diSize = Marshal.SizeOf(typeof(SpDevInfoData));
            try
            {
                for (uint i = 0; i < 512; i++)
                {
                    SpDeviceInterfaceData ifd = new SpDeviceInterfaceData();
                    ifd.cbSize = Marshal.SizeOf(typeof(SpDeviceInterfaceData));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref ifd)) break;

                    IntPtr di = Marshal.AllocHGlobal(diSize);
                    try
                    {
                        Marshal.WriteInt32(di, diSize);
                        string path = InterfacePath(set, ref ifd, di);
                        if (path.Length == 0) continue;
                        SpDevInfoData info = (SpDevInfoData)Marshal.PtrToStructure(di, typeof(SpDevInfoData));
                        string owner = ResolveOwner(DeviceIdOf(info.DevInst), info.DevInst);
                        if (IsCompositeId(owner)) owners.Add(owner);
                    }
                    catch (Exception) { }
                    finally { Marshal.FreeHGlobal(di); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return owners;
        }

        private static string InstanceIdOf(IntPtr set, ref SpDevInfoData di)
        {
            StringBuilder sb = new StringBuilder(512);
            uint needed;
            if (SetupDiGetDeviceInstanceIdW(set, ref di, sb, (uint)sb.Capacity, out needed)) return sb.ToString();
            return "";
        }

        /// <summary>
        /// Walks up the devnode tree until the composite USB device id is found
        /// (USB\VID_xxxx&amp;PID_yyyy\serial). Interface nodes carry &amp;MI_nn in
        /// place of the serial, so they are not usable as a stable identity.
        /// </summary>
        internal static string ResolveOwner(string instanceId, uint devInst)
        {
            if (IsCompositeId(instanceId)) return instanceId;
            uint current = devInst;
            for (int i = 0; i < 6; i++)
            {
                uint parent;
                if (CM_Get_Parent(out parent, current, 0) != 0) break;
                string pid = DeviceIdOf(parent);
                if (pid.Length == 0) break;
                if (IsCompositeId(pid)) return pid;
                current = parent;
            }
            return instanceId;
        }

        private static bool IsCompositeId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            if (id.IndexOf(@"USB\VID_", StringComparison.OrdinalIgnoreCase) != 0) return false;
            return id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0;
        }

        internal static string DeviceIdOf(uint devInst)
        {
            int len;
            if (CM_Get_Device_ID_Size(out len, devInst, 0) != 0 || len <= 0) return "";
            StringBuilder sb = new StringBuilder(len + 2);
            if (CM_Get_Device_IDW(devInst, sb, sb.Capacity, 0) != 0) return "";
            return sb.ToString();
        }

        /// <summary>
        /// Reads the USB iProduct string with the standard HID API. This is the
        /// hardware's own model name (e.g. "Rapoo Gaming Device") and needs no
        /// admin rights and no vendor protocol.
        /// </summary>
        public static string ReadProductString(string vid, string pid)
        {
            Guid hidGuid;
            HidD_GetHidGuid(out hidGuid);
            IntPtr set = SetupDiGetClassDevsByGuid(ref hidGuid, null, IntPtr.Zero,
                DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return "";
            try
            {
                for (uint i = 0; i < 512; i++)
                {
                    SpDeviceInterfaceData ifd = new SpDeviceInterfaceData();
                    ifd.cbSize = Marshal.SizeOf(typeof(SpDeviceInterfaceData));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref ifd)) break;

                    string path = InterfacePath(set, ref ifd, IntPtr.Zero);
                    if (path.Length == 0) continue;

                    string pv, pp;
                    if (!ParseVidPid(path, out pv, out pp)) continue;
                    if (pv != vid || pp != pid) continue;

                    IntPtr h = CreateFileW(path, 0, FILE_SHARE_RW, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (h == IntPtr.Zero || h == new IntPtr(-1)) continue;
                    try
                    {
                        byte[] buf = new byte[256];
                        if (!HidD_GetProductString(h, buf, (uint)buf.Length)) continue;
                        string s = Encoding.Unicode.GetString(buf).TrimEnd('\0')
                            .Replace("\r", " ").Replace("\n", " ").Trim();
                        if (s.Length > 0) return s;
                    }
                    finally { CloseHandle(h); }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(set);
            }
            return "";
        }

        /// <summary>Returns the device interface path and optionally the devnode.</summary>
        internal static string InterfacePath(IntPtr set, ref SpDeviceInterfaceData ifd, IntPtr devInfoData)
        {
            uint required;
            SetupDiGetDeviceInterfaceDetailW(set, ref ifd, IntPtr.Zero, 0, out required, IntPtr.Zero);
            if (required == 0 || required > 4096) return "";
            IntPtr detail = Marshal.AllocHGlobal((int)required);
            try
            {
                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(set, ref ifd, detail, required, out required, devInfoData))
                    return "";
                return Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4)) ?? "";
            }
            finally { Marshal.FreeHGlobal(detail); }
        }

        private static string ReadBusDesc(IntPtr set, ref SpDevInfoData di)
        {
            try
            {
                DevPropKey key = BusReportedDescKey; // local copy: readonly static fields cannot be passed by ref
                uint required, type;
                // The size query returns FALSE with ERROR_INSUFFICIENT_BUFFER on
                // success, so the return value must not be treated as failure.
                SetupDiGetDevicePropertyW(set, ref di, ref key, out type, null, 0, out required, 0);
                if (required < 4 || required > 4096) return "";
                byte[] buf = new byte[required];
                uint written;
                if (!SetupDiGetDevicePropertyW(set, ref di, ref key, out type,
                    buf, (uint)buf.Length, out written, 0)) return "";
                if (type != DEVPROP_TYPE_STRING) return "";
                int n = (int)Math.Min(written, (uint)buf.Length);
                return Encoding.Unicode.GetString(buf, 0, n)
                    .TrimEnd('\0').Replace("\r", " ").Replace("\n", " ").Trim();
            }
            catch (Exception)
            {
                return "";
            }
        }

        internal static bool ParseVidPid(string id, out string vid, out string pid)
        {
            vid = "";
            pid = "";
            int i = id.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
            int j = id.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
            if (i < 0 || j < 0) return false;
            if (i + 8 > id.Length || j + 8 > id.Length) return false;
            string v = id.Substring(i + 4, 4);
            string p = id.Substring(j + 4, 4);
            foreach (char c in v) if (!Uri.IsHexDigit(c)) return false;
            foreach (char c in p) if (!Uri.IsHexDigit(c)) return false;
            vid = v.ToLowerInvariant();
            pid = p.ToLowerInvariant();
            return true;
        }
    }
}
