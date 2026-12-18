using System;
using System.Collections.Generic;

namespace PeriphPower
{
    /// <summary>
    /// Offline USB device knowledge base. Only facts are embedded: vendor names,
    /// model strings and whether a read-only / listen-only protocol is confirmed.
    /// Sources: research/usb.ids (Linux USB ID Repository), research/*.md,
    /// vendor official spec pages and this machine's own verified HID capture.
    /// See research/SECURITY_REVIEW.md. No third-party code is copied.
    /// </summary>
    internal sealed class UsbInfo
    {
        public string Vendor;
        public string Model;
        public string Protocol;
        public string Transport;
        public string Note;
        public DeviceKind Kind;
        public bool Verified;
        public bool Exclude;
        public bool ListenOnly;
    }

    internal static class UsbCatalog
    {
        private static readonly Dictionary<string, string> Vendors = new Dictionary<string, string>();
        private static readonly Dictionary<string, UsbInfo> Known = new Dictionary<string, UsbInfo>();
        private static readonly HashSet<string> ExcludedVids = new HashSet<string>();

        static UsbCatalog()
        {
            Vendors.Add("046d", "罗技 Logitech");
            Vendors.Add("1532", "雷蛇 Razer");
            Vendors.Add("24ae", "雷柏 Rapoo");
            Vendors.Add("0c45", "狼蛛 AULA / 松翰 Sonix");
            Vendors.Add("048d", "ITE 联阳");
            Vendors.Add("05e3", "Genesys Logic 创惟");
            Vendors.Add("8087", "英特尔 Intel");
            Vendors.Add("0483", "意法半导体 ST");
            Vendors.Add("0bda", "瑞昱 Realtek");
            Vendors.Add("045e", "微软 Microsoft");
            Vendors.Add("04f2", "群光 Chicony");
            Vendors.Add("04ca", "光宝 Lite-On");
            Vendors.Add("093a", "原相 PixArt");
            Vendors.Add("1bcf", "凌阳 Sunplus");
            Vendors.Add("0b05", "华硕 ASUS");
            Vendors.Add("054c", "索尼 Sony");
            Vendors.Add("04e8", "三星 Samsung");
            Vendors.Add("0a5c", "博通 Broadcom");
            Vendors.Add("04d9", "盛群 Holtek");
            Vendors.Add("05ac", "苹果 Apple");
            Vendors.Add("18d1", "谷歌 Google");

            ExcludedVids.Add("05e3"); // USB hubs
            ExcludedVids.Add("8087"); // Intel Bluetooth HCI adapter

            Known.Add("048d:c102", Make("ITE 联阳", "ITE Device(8910) 内置键盘控制器",
                "不适用", "内置", "笔记本内置 EC/键盘节点，本身无电池，已排除",
                DeviceKind.Keyboard, false, true, false));

            // Verified on THIS machine by listen-only capture:
            // FF00:0002 7-byte heartbeat BB B0 42 80 0C 01 1E => 30%.
            Known.Add("24ae:185a", Make("雷柏 Rapoo", "VT9 PRO 2.4G 接收器",
                "被动监听 · 7B 心跳（已验证）", "2.4 GHz",
                "本机抓帧 BB B0 42 … 末字节=电量、byte5 bit1=充电；只收不发",
                DeviceKind.Mouse, false, false, true));

            Known.Add("24ae:1200", Make("雷柏 Rapoo", "VT9 Air 接收器",
                "被动监听 · BB B0 帧族", "2.4 GHz",
                "同族 7B 自发帧；充电位属社区推测，需用户确认后采信",
                DeviceKind.Mouse, false, false, true));

            foreach (string p in new string[] { "1215", "1233", "1244", "1235" })
            {
                Known.Add("24ae:" + p, Make("雷柏 Rapoo", "VT 系列接收器 " + p,
                    "被动监听 · BB B0 帧族", "2.4 GHz",
                    "开源项目 USBPcap 抓帧确认自发心跳；中间字节随型号变化",
                    DeviceKind.Mouse, false, false, true));
            }

            Known.Add("0c45:80a1", Make("狼蛛 AULA / 松翰 Sonix", "MINI60HE MAX",
                "2.4G 无公开电量协议", "USB",
                "官网说明书仅 FN+B 绿灯档位；2.4G 模式 Windows 不显示百分比",
                DeviceKind.Keyboard, false, false, false));

            // 2.4G receiver: user-confirmed by FN+B (93%) matching byte26 of
            // the wake-up status frame 00 55 10 ... 0C 11 02 <level>.
            Known.Add("0c45:fefc", Make("狼蛛 AULA / 松翰 Sonix", "MINI60HE MAX Dongle",
                "被动监听 · 33B 状态帧（已验证）", "2.4 GHz",
                "唤醒后自发上报，byte26 = 电量百分比；无需向设备写命令",
                DeviceKind.Keyboard, false, false, true));
        }

        private static UsbInfo Make(string vendor, string model, string protocol, string transport,
            string note, DeviceKind kind, bool verified, bool exclude, bool listen)
        {
            UsbInfo i = new UsbInfo();
            i.Vendor = vendor;
            i.Model = model;
            i.Protocol = protocol;
            i.Transport = transport;
            i.Note = note;
            i.Kind = kind;
            i.Verified = verified;
            i.Exclude = exclude;
            i.ListenOnly = listen;
            return i;
        }

        public static string VendorName(string vid)
        {
            string s;
            if (!string.IsNullOrEmpty(vid) && Vendors.TryGetValue(vid, out s)) return s;
            return "未知厂商";
        }

        public static bool IsExcluded(string vid, string pid, string instanceId)
        {
            string id = instanceId ?? "";
            if (id.IndexOf(@"USB\VID_", StringComparison.OrdinalIgnoreCase) != 0 &&
                id.IndexOf(@"HID\VID_", StringComparison.OrdinalIgnoreCase) != 0) return true;
            if (string.IsNullOrEmpty(vid) || string.IsNullOrEmpty(pid)) return true;
            if (ExcludedVids.Contains(vid)) return true;

            string key = vid + ":" + pid;
            UsbInfo known;
            if (Known.TryGetValue(key, out known) && known.Exclude) return true;

            if (id.IndexOf("ROOT_HUB", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (id.IndexOf("HID_DEVICE_SYSTEM_VHF", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public static UsbInfo Lookup(string vid, string pid, string busReportedDesc)
        {
            string key = (vid ?? "") + ":" + (pid ?? "");
            UsbInfo known;
            if (Known.TryGetValue(key, out known))
            {
                // The catalog model is curated and verified; the bus description
                // is only a generic USB product string ("Rapoo Gaming Device"),
                // so it must never replace a known model.
                return Copy(known);
            }

            // Vendor-level entry, still listen-only: the read-only query path
            // was removed after it faulted on protected HID collections.
            if (vid == "046d")
            {
                return Make(VendorName(vid), "LIGHTSPEED / Unifying 接收器",
                    "仅被动监听 · 只读查询已禁用", "2.4 GHz",
                    "未在本机验证帧格式；只观察设备自发上报，不向设备写命令",
                    DeviceKind.Mouse, false, false, true);
            }
            if (vid == "1532")
            {
                return Make(VendorName(vid), "HyperSpeed 接收器",
                    "仅被动监听 · 只读查询已禁用", "2.4 GHz",
                    "未在本机验证帧格式；只观察设备自发上报，不向设备写命令",
                    DeviceKind.Mouse, false, false, true);
            }

            return Make(VendorName(vid),
                string.IsNullOrEmpty(busReportedDesc) ? "USB 2.4G 设备" : busReportedDesc,
                "协议未公开 · 仅被动监听", "2.4 GHz",
                "未知型号：仅观察自发帧，需用户确认后才显示电量",
                DeviceKind.Receiver, false, false, true);
        }

        private static UsbInfo Copy(UsbInfo s)
        {
            return Make(s.Vendor, s.Model, s.Protocol, s.Transport, s.Note,
                s.Kind, s.Verified, s.Exclude, s.ListenOnly);
        }
    }
}
