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
    }
}
