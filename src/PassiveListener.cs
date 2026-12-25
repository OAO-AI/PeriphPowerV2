using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace PeriphPower
{
    internal sealed class PassiveReading
    {
        public string Key;
        public int Level;
        public bool Charging;
        public bool Verified;
        public bool Candidate;
        public DateTime LastUtc;
        public DateTime LastSavedUtc;
        public string Signature;
        public string FrameHex;
        public int FrameCount;
    }

    /// <summary>
    /// Listen-only monitor for spontaneous vendor HID INPUT reports.
    /// It NEVER issues WriteFile / HidD_SetFeature / HidD_SetOutputReport:
    /// the device is only opened with GENERIC_READ and read with overlapped
    /// ReadFile. Known frame families are decoded immediately; unknown devices
    /// produce a CANDIDATE that the user must approve in the panel before any
    /// percentage is ever shown.
    ///
    /// Frame verification (confirmed by the user): magic BB B0 42 + 7-byte
    /// length + status bit + 0..100 level + >=2 consecutive consistent frames.
    ///
    /// Readings are keyed by the physical device (composite USB instance id),
    /// while frame trackers are keyed by the HID collection path. A receiver
    /// exposes several collections and each one emits a different frame family;
    /// sharing one tracker between them reset the "two consecutive equal
    /// frames" counter every time another collection spoke, so the reading
    /// could stay frozen while the mouse was in use.
    /// </summary>
    internal static class PassiveListener
    {
        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
        private const uint GENERIC_READ = 0x80000000;
        private const uint FILE_SHARE_RW = 0x00000003;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_OVERLAPPED = 0x40000000;
        private const uint ERROR_IO_PENDING = 997;
        private const int HEARTBEAT_MS = 3500;
        private const int SAVE_EVERY_SECONDS = 60;
        private const int LIVE_SECONDS = 12;
        private const string RegKey = @"Software\PeriphPower\PassiveApproved";
        private const string CacheKey = @"Software\PeriphPower\PassiveCache";

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, PassiveReading> Readings = new Dictionary<string, PassiveReading>();
        // Keyed by HID collection path: one tracker per collection, never shared.
        private static readonly Dictionary<string, FrameTracker> Trackers = new Dictionary<string, FrameTracker>();
        private static readonly HashSet<string> Approved = new HashSet<string>();
        private static readonly List<Worker> Workers = new List<Worker>();
        private static Thread supervisor;
        private static volatile bool running;
        private static int revision;

        /// <summary>Increments whenever a verified/candidate reading changes.</summary>
        public static int Revision { get { return revision; } }

        // Models whose listen-only frame family was verified on real hardware.
        private static readonly HashSet<string> BuiltinVerified = new HashSet<string>(new string[] {
            "24ae:185a", "24ae:1200", "24ae:1215", "24ae:1233", "24ae:1244", "24ae:1235"
        });

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDevInfoData
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HiddAttributes
        {
            public int Size;
            public ushort VendorID;
            public ushort ProductID;
            public ushort VersionNumber;
        }

        private sealed class ChannelInfo
        {
            public string Path;
            public string DeviceKey;   // composite instance id, or vid:pid fallback
            public string VidPid;
            public IntPtr Handle;
        }

        private sealed class Worker
        {
            public string Path;
            public string DeviceKey;
            public string VidPid;
            public IntPtr Handle;
            public IntPtr Event;
            public volatile bool Stop;
            public Thread Thread;
            // OVERLAPPED and its data buffer live in UNMANAGED memory for the
            // whole I/O lifetime. The kernel writes into both asynchronously;
            // keeping either one on the managed heap corrupts the GC heap when
            // a collection moves the object while an I/O is still in flight.
            public IntPtr Ov;
            public IntPtr Buffer;
        }

        private sealed class FrameTracker
        {
            public int Length;
            public int MagicCode = -1;
            public string Magic = "";
            public int Frames;
            public int Stable;
            public int LastLevel = -1;
            // Reused ring of frame copies; each slot grows only if a longer frame arrives.
            public byte[][] Recent = new byte[][] { new byte[BufferLen], new byte[BufferLen], new byte[BufferLen] };
            public int RecentCount;
            public string CandidateSignature = "";
            public int CandidateOffset = -1;
        }

        [DllImport("hid.dll")]
        private static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SetupDiGetClassDevsW")]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string enumerator, IntPtr parent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo,
            ref Guid guid, uint index, ref UsbEnumerator.SpDeviceInterfaceData data);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref UsbEnumerator.SpDeviceInterfaceData data,
            IntPtr detail, uint size, out uint required, IntPtr devInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [DllImport("hid.dll", SetLastError = true)]
        private static extern bool HidD_GetAttributes(IntPtr h, ref HiddAttributes a);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string path, uint access, uint share,
            IntPtr security, uint disposition, uint flags, IntPtr template);

        // Both the data buffer AND the OVERLAPPED structure are passed as raw
        // pointers. The kernel keeps writing to BOTH after ReadFile returns
        // ERROR_IO_PENDING; a managed byte[] or a managed struct passed by ref
        // is only pinned for the duration of the P/Invoke call, so a later GC
        // can relocate it and the kernel write lands in freed managed heap.
        // That heap corruption is what surfaces as clr.dll failfast 0x80131506.
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(IntPtr h, IntPtr buffer, uint length,
            out uint read, IntPtr ov);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(IntPtr h, IntPtr ov,
            out uint transferred, bool wait);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateEventW(IntPtr attr, bool manual, bool initial, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ResetEvent(IntPtr h);

        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr h, uint ms);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIo(IntPtr h);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr h);

        // ------------------------------------------------------------------

        public static void Start()
        {
            if (running) return;
            LoadApproved();
            LoadCache();
            running = true;
            supervisor = new Thread(delegate()
            {
                while (running)
                {
                    try { EnsureWorkers(); }
                    catch (Exception) { }
                    for (int i = 0; i < 30 && running; i++) Thread.Sleep(500);
                }
                StopWorkers();
            });
            supervisor.IsBackground = true;
            supervisor.Start();
        }

        public static void Stop()
        {
            running = false;
            StopWorkers();
        }

        /// <summary>
        /// Looks the reading up by physical device first, then by VID:PID (older
        /// cache entries and single-receiver setups use the VID:PID key).
        /// </summary>
        public static PassiveReading Get(string deviceKey, string vidPid)
        {
            lock (Gate)
            {
                PassiveReading r;
                if (!string.IsNullOrEmpty(deviceKey) && Readings.TryGetValue(deviceKey, out r)) return Clone(r);
                if (!string.IsNullOrEmpty(vidPid) && Readings.TryGetValue(vidPid, out r)) return Clone(r);
                return null;
            }
        }

        public static void Approve(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (Gate)
            {
                Approved.Add(key);
                PassiveReading r;
                if (Readings.TryGetValue(key, out r))
                {
                    r.Verified = true;
                    r.Candidate = false;
                }
                SaveApproved();
                Interlocked.Increment(ref revision);
            }
        }

        public static int CandidateCount()
        {
            lock (Gate)
            {
                int n = 0;
                foreach (PassiveReading r in Readings.Values) if (r.Candidate) n++;
                return n;
            }
        }

        private static bool IsApproved(string deviceKey, string vidPid)
        {
            if (!string.IsNullOrEmpty(deviceKey) && Approved.Contains(deviceKey)) return true;
            if (!string.IsNullOrEmpty(vidPid))
            {
                if (Approved.Contains(vidPid)) return true;
                if (BuiltinVerified.Contains(vidPid)) return true;
            }
            return false;
        }

        private static PassiveReading Clone(PassiveReading s)
        {
            PassiveReading r = new PassiveReading();
            r.Key = s.Key;
            r.Level = s.Level;
            r.Charging = s.Charging;
            r.Verified = s.Verified;
            r.Candidate = s.Candidate;
            r.LastUtc = s.LastUtc;
            r.LastSavedUtc = s.LastSavedUtc;
            r.Signature = s.Signature;
            r.FrameHex = s.FrameHex;
            r.FrameCount = s.FrameCount;
            return r;
        }

        /// <summary>
        /// Last confirmed reading survives restarts / device sleep. The panel
        /// shows it as "读数暂停" while no fresh frame arrives, then updates
        /// automatically as soon as the device wakes (user-confirmed policy).
        /// </summary>
        private static void LoadCache()
        {
            try
            {
                RegistryKey k = Registry.CurrentUser.OpenSubKey(CacheKey);
                if (k == null) return;
                foreach (string name in k.GetValueNames())
                {
                    string v = k.GetValue(name) as string;
                    if (string.IsNullOrEmpty(v)) continue;
                    string[] p = v.Split('|');
                    if (p.Length < 3) continue;
                    int level;
                    long ticks;
                    if (!int.TryParse(p[0], out level) || level < 0 || level > 100) continue;
                    if (!long.TryParse(p[2], out ticks)) continue;
                    PassiveReading r = new PassiveReading();
                    r.Key = name;
                    r.Level = level;
                    r.Charging = p[1] == "1";
                    r.Verified = true;
                    r.Candidate = false;
                    try { r.LastUtc = new DateTime(ticks, DateTimeKind.Utc); }
                    catch (Exception) { continue; }
                    r.LastSavedUtc = r.LastUtc;
                    r.Signature = "";
                    r.FrameHex = "";
                    r.FrameCount = 0;
                    Readings[name] = r;
                }
                k.Close();
            }
            catch (Exception) { }
        }

        private static void SaveCache(string key, PassiveReading r)
        {
            try
            {
                RegistryKey k = Registry.CurrentUser.CreateSubKey(CacheKey);
                if (k == null) return;
                string value = r.Level + "|" + (r.Charging ? "1" : "0") + "|" + r.LastUtc.Ticks;
                k.SetValue(key, value, RegistryValueKind.String);
                k.Close();
            }
            catch (Exception) { }
        }

        private static void LoadApproved()
        {
            try
            {
                RegistryKey k = Registry.CurrentUser.OpenSubKey(RegKey);
                if (k == null) return;
                foreach (string name in k.GetValueNames()) Approved.Add(name);
                k.Close();
            }
            catch (Exception) { }
        }

        private static void SaveApproved()
        {
            try
            {
                RegistryKey k = Registry.CurrentUser.CreateSubKey(RegKey);
                if (k == null) return;
                foreach (string key in Approved)
                {
                    PassiveReading r;
                    string sig = Readings.TryGetValue(key, out r) ? (r.Signature ?? "") : "";
                    k.SetValue(key, sig, RegistryValueKind.String);
                }
                k.Close();
            }
            catch (Exception) { }
        }

        // ------------------------------------------------------------------
        // Channel enumeration: every readable HID collection
        // ------------------------------------------------------------------

        private static List<ChannelInfo> EnumerateChannels()
        {
            List<ChannelInfo> result = new List<ChannelInfo>();
            Guid guid;
            HidD_GetHidGuid(out guid);
            IntPtr set = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return result;
            int diSize = Marshal.SizeOf(typeof(SpDevInfoData));
            try
            {
                for (uint i = 0; i < 512; i++)
                {
                    UsbEnumerator.SpDeviceInterfaceData data = new UsbEnumerator.SpDeviceInterfaceData();
                    data.cbSize = Marshal.SizeOf(typeof(UsbEnumerator.SpDeviceInterfaceData));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data)) break;

                    IntPtr di = Marshal.AllocHGlobal(diSize);
                    string path = "";
                    try
                    {
                        Marshal.WriteInt32(di, diSize); // SP_DEVINFO_DATA.cbSize
                        path = UsbEnumerator.InterfacePath(set, ref data, di);
                        if (path.Length > 0)
                        {
                            string vid, pid;
                            if (UsbEnumerator.ParseVidPid(path, out vid, out pid))
                            {
                                string vidPid = vid + ":" + pid;
                                if (UsbCatalog.IsExcluded(vid, pid, @"HID\VID_" + vid + "&PID_" + pid)) continue;

                                IntPtr h = CreateFileW(path, GENERIC_READ, FILE_SHARE_RW, IntPtr.Zero,
                                    OPEN_EXISTING, FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                                if (h == IntPtr.Zero || h == new IntPtr(-1)) continue;

                                HiddAttributes a = new HiddAttributes();
                                a.Size = Marshal.SizeOf(typeof(HiddAttributes));
                                if (!HidD_GetAttributes(h, ref a) || a.VendorID.ToString("x4") != vid)
                                {
                                    CloseHandle(h);
                                    continue;
                                }
                                // Deliberately skip HidD_GetPreparsedData / HidP_GetCaps /
                                // HidD_FreePreparsedData: that chain faults with an
                                // AccessViolation on some system-protected collections when
                                // called from a background thread. System-owned mouse/keyboard
                                // collections already fail CreateFile with ERROR_ACCESS_DENIED,
                                // and the frame verifier rejects all non-vendor traffic.
                                // Resolve the owning composite device only for readable
                                // collections: the PnP lookups below are the expensive part
                                // and are pointless for the system collections just skipped.
                                SpDevInfoData info = (SpDevInfoData)Marshal.PtrToStructure(di, typeof(SpDevInfoData));
                                string instance = UsbEnumerator.DeviceIdOf(info.DevInst);
                                string owner = UsbEnumerator.ResolveOwner(instance, info.DevInst);
                                ChannelInfo info2 = new ChannelInfo();
                                info2.Path = path;
                                info2.VidPid = vidPid;
                                info2.DeviceKey = string.IsNullOrEmpty(owner) ? vidPid : owner;
                                info2.Handle = h;
                                result.Add(info2);
                            }
                        }
                    }
                    finally { Marshal.FreeHGlobal(di); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return result;
        }

        private static void EnsureWorkers()
        {
            List<ChannelInfo> channels = EnumerateChannels();
            lock (Gate)
            {
                HashSet<string> live = new HashSet<string>();
                foreach (ChannelInfo c in channels) live.Add(c.Path);

                for (int i = Workers.Count - 1; i >= 0; i--)
                {
                    Worker w = Workers[i];
                    if (!live.Contains(w.Path))
                    {
                        w.Stop = true;
                        Workers.RemoveAt(i);
                    }
                }
                HashSet<string> active = new HashSet<string>();
                foreach (Worker w in Workers) active.Add(w.Path);

                foreach (ChannelInfo c in channels)
                {
                    if (active.Contains(c.Path)) { CloseHandle(c.Handle); continue; }
                    Worker w = new Worker();
                    w.Path = c.Path;
                    w.DeviceKey = c.DeviceKey;
                    w.VidPid = c.VidPid;
                    w.Handle = c.Handle;
                    w.Event = CreateEventW(IntPtr.Zero, true, false, null);
                    if (w.Event == IntPtr.Zero) { CloseHandle(c.Handle); continue; }
                    w.Thread = new Thread(delegate() { RunWorker(w); });
                    w.Thread.IsBackground = true;
                    Workers.Add(w);
                    w.Thread.Start();
                }
            }
        }

        private static void StopWorkers()
        {
            lock (Gate)
            {
                foreach (Worker w in Workers) w.Stop = true;
                Workers.Clear();
            }
        }

        // ------------------------------------------------------------------
        // Frame decoding (read-only observations)
        // ------------------------------------------------------------------

        private static readonly char[] HexUpper = "0123456789ABCDEF".ToCharArray();

        // Uppercase hex separated by spaces, identical to BitConverter.ToString(...).Replace("-", " "),
        // but without the intermediate string arrays. Only built when a frame is actually recorded.
        private static string ToHex(byte[] data, int length)
        {
            if (length <= 0) return "";
            char[] chars = new char[length * 3 - 1];
            int p = 0;
            for (int i = 0; i < length; i++)
            {
                byte b = data[i];
                chars[p++] = HexUpper[b >> 4];
                chars[p++] = HexUpper[b & 0x0F];
                if (i + 1 < length) chars[p++] = ' ';
            }
            return new string(chars);
        }

        private static void ProcessFrame(string path, string deviceKey, string vidPid, byte[] data, int length)
        {
            if (length < 4) return;
            // Classify the frame family before taking the lock; only known
            // fields are read, so this is allocation-free.
            bool bbFamily = length >= 7 && data[0] == 0xBB && data[1] == 0xB0 && data[2] == 0x42;
            bool aulaFamily = length >= 27 && data[1] == 0x55 && data[2] == 0x10 &&
                data[23] == 0x0C && data[24] == 0x11 && data[25] == 0x02;
            int magic = (data[0] << 16) | (data[1] << 8) | data[2];

            lock (Gate)
            {
                FrameTracker t;
                if (!Trackers.TryGetValue(path, out t))
                {
                    t = new FrameTracker();
                    Trackers.Add(path, t);
                }
                t.Frames++;
                if (t.Length != length)
                {
                    t.Length = length;
                    t.MagicCode = -1;
                    t.Magic = "";
                    t.Stable = 0;
                    t.LastLevel = -1;
                    t.RecentCount = 0;
                }
                if (magic != t.MagicCode)
                {
                    t.MagicCode = magic;
                    t.Magic = ToHex(data, 3);
                    t.Stable = 0;
                    t.RecentCount = 0;
                }
                int slot = t.RecentCount % 3;
                byte[] buf = t.Recent[slot];
                if (buf.Length < length)
                {
                    buf = new byte[length];
                    t.Recent[slot] = buf;
                }
                Array.Copy(data, 0, buf, 0, length);
                t.RecentCount++;
                bool approved = IsApproved(deviceKey, vidPid);

                // Known listen-only family: BB B0 42 .. .. status level
                if (bbFamily)
                {
                    int level = data[6];
                    if (level <= 100)
                    {
                        if (level == t.LastLevel) t.Stable++;
                        else { t.Stable = 1; t.LastLevel = level; }
                        bool stableEnough = approved ? t.Stable >= 2 : t.Stable >= 3;
                        if (stableEnough)
                        {
                            string hex = ToHex(data, length);
                            bool charging = (data[5] & 0x02) != 0;
                            if (approved) SetVerified(deviceKey, vidPid, level, charging, "BBB042|7|6|5", hex, t.Frames);
                            else SetCandidate(deviceKey, vidPid, level, "BBB042|7|6|5", hex, t.Frames);
                        }
                        return;
                    }
                }

                // AULA MINI60HE MAX (0C45:FEFC) wake-up status frame.
                // User confirmed the level by FN+B showing 93% while byte26
                // was 0x5D (93). Fixed marker 0C 11 02 at bytes 23..25 keeps
                // this distinct from other 00 55 frames (e.g. device info).
                if (aulaFamily)
                {
                    int aulaLevel = data[26];
                    if (aulaLevel <= 100)
                    {
                        if (aulaLevel == t.LastLevel) t.Stable++;
                        else { t.Stable = 1; t.LastLevel = aulaLevel; }
                        bool stableEnough = approved ? t.Stable >= 2 : t.Stable >= 3;
                        if (stableEnough)
                        {
                            string hex = ToHex(data, length);
                            if (approved) SetVerified(deviceKey, vidPid, aulaLevel, false, "AULA|33|26", hex, t.Frames);
                            else SetCandidate(deviceKey, vidPid, aulaLevel, "AULA|33|26", hex, t.Frames);
                        }
                        return;
                    }
                }

                // Unknown family: require >=3 frames with a stable magic and
                // exactly one slowly-changing byte in 1..100 => candidate only.
                if (!approved && t.RecentCount >= 3 && t.Recent[0] != null &&
                    t.Recent[1] != null && t.Recent[2] != null)
                {
                    int offset = FindSlowByte(t.Recent[0], t.Recent[1], t.Recent[2], length);
                    if (offset >= 0)
                    {
                        t.CandidateOffset = offset;
                        t.CandidateSignature = t.Magic + "|" + length + "|" + offset + "|?";
                        int level = data[offset];
                        SetCandidate(deviceKey, vidPid, level, t.CandidateSignature, ToHex(data, length), t.Frames);
                    }
                }
            }
        }

        private static int FindSlowByte(byte[] a, byte[] b, byte[] c, int len)
        {
            for (int o = len - 1; o >= 3; o--)
            {
                int x = a[o], y = b[o], z = c[o];
                if (x < 1 || x > 100 || y < 1 || y > 100 || z < 1 || z > 100) continue;
                if (Math.Abs(x - y) > 2 || Math.Abs(y - z) > 2) continue;
                // Other bytes must be stable (a fixed frame header/body).
                bool stable = true;
                for (int k = 0; k < len; k++)
                {
                    if (k == o) continue;
                    if (a[k] != b[k] || b[k] != c[k]) { stable = false; break; }
                }
                if (stable) return o;
            }
            return -1;
        }

        private static PassiveReading Entry(string key)
        {
            PassiveReading r;
            if (!Readings.TryGetValue(key, out r))
            {
                r = new PassiveReading();
                r.Key = key;
                r.LastUtc = DateTime.MinValue;
                r.LastSavedUtc = DateTime.MinValue;
                Readings.Add(key, r);
            }
            return r;
        }

        private static void SetVerified(string key, string vidPid, int level, bool charging,
            string sig, string hex, int frames)
        {
            PassiveReading r = Entry(key);
            DateTime now = DateTime.UtcNow;
            bool wasLive = r.Verified && (now - r.LastUtc).TotalSeconds <= LIVE_SECONDS;
            bool changed = !wasLive || r.Level != level || r.Charging != charging;
            r.Level = level;
            r.Charging = charging;
            r.Verified = true;
            r.Candidate = false;
            r.LastUtc = now;
            r.Signature = sig;
            r.FrameHex = hex;
            r.FrameCount = frames;

            // Registry writes used to happen on every heartbeat (~every 2.5s).
            // Persist only on a real change, with a slow safety refresh.
            if (changed || (now - r.LastSavedUtc).TotalSeconds >= SAVE_EVERY_SECONDS)
            {
                SaveCache(key, r);
                r.LastSavedUtc = now;
            }
            if (changed) Interlocked.Increment(ref revision);
        }

        private static void SetCandidate(string key, string vidPid, int level, string sig, string hex, int frames)
        {
            PassiveReading r = Entry(key);
            if (r.Verified) return;
            bool changed = !r.Candidate || r.Level != level;
            r.Level = level;
            r.Candidate = true;
            r.Verified = false;
            r.LastUtc = DateTime.UtcNow;
            r.Signature = sig;
            r.FrameHex = hex;
            r.FrameCount = frames;
            if (changed) Interlocked.Increment(ref revision);
        }

        private const int BufferLen = 65;

        private static void RunWorker(object state)
        {
            Worker w = (Worker)state;
            int ovSize = Marshal.SizeOf(typeof(NativeOverlapped));
            int eventOffset = (int)Marshal.OffsetOf(typeof(NativeOverlapped), "EventHandle");
            w.Buffer = Marshal.AllocHGlobal(BufferLen);
            w.Ov = Marshal.AllocHGlobal(ovSize);

            try
            {
                while (!w.Stop && running)
                {
                    // Fresh OVERLAPPED for every read. InternalLow/InternalHigh
                    // are written by the kernel, so stale values from the
                    // previous I/O must be cleared before it is reused.
                    for (int i = 0; i < ovSize; i++) Marshal.WriteByte(w.Ov, i, 0);
                    Marshal.WriteIntPtr(w.Ov, eventOffset, w.Event);
                    ResetEvent(w.Event);

                    uint read;
                    bool ok = ReadFile(w.Handle, w.Buffer, BufferLen, out read, w.Ov);
                    bool pending;
                    if (ok)
                    {
                        pending = false; // completed synchronously
                    }
                    else if (Marshal.GetLastWin32Error() == ERROR_IO_PENDING)
                    {
                        pending = true;
                    }
                    else
                    {
                        Thread.Sleep(200);
                        continue;
                    }

                    if (pending && WaitForSingleObject(w.Event, (uint)HEARTBEAT_MS) != 0)
                    {
                        CancelIo(w.Handle);
                        uint unused;
                        GetOverlappedResult(w.Handle, w.Ov, out unused, true);
                        Thread.Sleep(20);
                        continue;
                    }
                    if (!GetOverlappedResult(w.Handle, w.Ov, out read, pending))
                    {
                        // Signalled but not completed for us: drain fully
                        // before this OVERLAPPED can be issued again.
                        CancelIo(w.Handle);
                        uint unused;
                        GetOverlappedResult(w.Handle, w.Ov, out unused, true);
                        Thread.Sleep(20);
                        continue;
                    }
                    if (read > 0)
                    {
                        int n = read > BufferLen ? BufferLen : (int)read;
                        byte[] frame = new byte[n];
                        Marshal.Copy(w.Buffer, frame, 0, n);
                        ProcessFrame(w.Path, w.DeviceKey, w.VidPid, frame, n);
                    }
                }
            }
            catch (Exception) { }
            finally
            {
                // Drain the in-flight read BEFORE closing the handle and
                // freeing the unmanaged memory: no kernel write may outlive
                // the buffers it writes into.
                try { CancelIo(w.Handle); } catch (Exception) { }
                uint unused;
                try { GetOverlappedResult(w.Handle, w.Ov, out unused, true); }
                catch (Exception) { }
                try { CloseHandle(w.Handle); } catch (Exception) { }
                try { CloseHandle(w.Event); } catch (Exception) { }
                if (w.Ov != IntPtr.Zero) { Marshal.FreeHGlobal(w.Ov); w.Ov = IntPtr.Zero; }
                if (w.Buffer != IntPtr.Zero) { Marshal.FreeHGlobal(w.Buffer); w.Buffer = IntPtr.Zero; }
                // A worker that dies (error path, device reset) must leave the
                // list, otherwise EnsureWorkers keeps believing this path is
                // already served and never reopens it.
                lock (Gate)
                {
                    Workers.Remove(w);
                }
            }
        }
    }
}
