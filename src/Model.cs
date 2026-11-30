using System;
using System.Collections.Generic;

namespace BlueDevice
{
    public enum DeviceKind
    {
        Unknown,
        Headset,
        Speaker,
        Mouse,
        Keyboard,
        Gamepad,
        Phone,
        Watch,
        Computer,
        Microphone,
        Printer,
        Touchpad,
        Camera,
        Storage,            // U 盘 / 移动硬盘（外接存储，通常没有电量通道）
        Other
    }

    /// <summary>设备的物理连接方式。决定卡片上的角标、颜色与分组。</summary>
    public enum LinkKind
    {
        Unknown,
        BluetoothClassic,   // 经典蓝牙（音频、手柄、老键鼠）
        BluetoothLe,        // 低功耗蓝牙（BLE HID 外设）
        Receiver,           // 2.4G USB 接收器
        Usb,                // USB 外接（有线键鼠、U 盘、移动硬盘）
        Onboard             // 内置（ACPI / 板载总线）
    }

    /// <summary>一个蓝牙外设的运行时快照。</summary>
    public class BtDevice
    {
        public string Address;          // AA:BB:CC:DD:EE:FF（仅蓝牙设备；本地设备为空）
        public string Id;               // 本地设备（USB / 内置）的设备 ID，蓝牙设备为空
        public string Name;             // 系统里登记的名字
        public string Alias;            // 用户自定义别名
        public string InstanceId;       // PnP 实例 ID
        public LinkKind Link = LinkKind.Unknown;   // 连接方式
        public int? Battery;            // 0..100，未知为 null
        public int BatteryRaw = -1;
        public bool Connected;
        public bool Charging;           // 正在充电（设备上报或由电量上升推断）
        public bool ChargingKnown;      // 充电状态是否由设备自己上报
        public bool? PushCap;           // 电量推送（Notify）能力：true 支持 / false 不支持 / null 还没探测到电池特征
        public bool ChargeFull;         // 已充满
        public bool ChargeEstimate;     // 充电中，但设备不上报准确电量（显示的是插线前读数）
        public bool Remembered;
        public bool Authenticated;
        public bool HasRadioInfo;      // 是否从 bthprops 拿到过状态（经典蓝牙才可靠）
        public bool PresentInPnp;      // 是否存在于当前 PnP 设备树
        public bool IsBle;             // 是否 BLE（低功耗）外设
        public bool AepKnown;          // 连接态是否来自 AEP（Windows 设置页同源）
        public bool AepConn;           // AEP 原始连接值（诊断用；AepKnown=false 时无意义）
        public bool StackKnown;        // 协议栈链路查询是否成功过（BleLink）
        public bool StackOnline;       // 协议栈里存在 LE 链路（BLE 键鼠最可靠的在线证据）
        public bool Disabled;          // 设备节点被本程序 / 设备管理器禁用
        public bool HasPnpChildren;    // BTHLE 节点下挂有 HID 子设备 = 此刻真的在线
        public uint ClassOfDevice;
        public DateTime LastSeen = DateTime.MinValue;
        public DateTime LastUsed = DateTime.MinValue;
        public DateTime BatteryUpdated = DateTime.MinValue;
        public bool BatteryLive;        // 电量是否来自设备实时上报（GATT），否则是系统缓存
        public DeviceKind Kind = DeviceKind.Unknown;

        /// <summary>唯一标识：蓝牙用 MAC，本地设备用设备 ID。用于选中、别名、变化比对。</summary>
        public string Key
        {
            get
            {
                if (!string.IsNullOrEmpty(Address)) return Address.ToUpperInvariant();
                return "P#" + (Id ?? "");
            }
        }

        /// <summary>非蓝牙设备（USB / 2.4G 接收器 / 内置）。</summary>
        public bool IsLocal
        {
            get { return string.IsNullOrEmpty(Address); }
        }

        public string LinkLabel
        {
            get
            {
                switch (Link)
                {
                    case LinkKind.BluetoothClassic: return "蓝牙";
                    case LinkKind.BluetoothLe: return "低功耗蓝牙";
                    case LinkKind.Receiver: return "2.4G 接收器";
                    case LinkKind.Usb: return "USB 外接";
                    case LinkKind.Onboard: return "内置";
                    default: return "未知连接";
                }
            }
        }

        /// <summary>短角标（卡片上那枚小胶囊）。</summary>
        public string LinkBadge
        {
            get
            {
                switch (Link)
                {
                    case LinkKind.BluetoothClassic: return "蓝牙";
                    case LinkKind.BluetoothLe: return "BLE";
                    case LinkKind.Receiver: return "2.4G";
                    case LinkKind.Usb: return "USB";
                    case LinkKind.Onboard: return "内置";
                    default: return "—";
                }
            }
        }

        /// <summary>
        /// 设备大类分组顺序：输入设备 → 输出设备 → 存储设备 → 显示设备 → 其它外设。
        /// </summary>
        public int GroupRank
        {
            get
            {
                switch (Kind)
                {
                    // 输入设备：鼠标、键盘、触摸板、手柄、麦克风、摄像头
                    case DeviceKind.Mouse:
                    case DeviceKind.Keyboard:
                    case DeviceKind.Touchpad:
                    case DeviceKind.Gamepad:
                    case DeviceKind.Microphone:
                    case DeviceKind.Camera:
                        return 0;
                    // 输出设备：耳机、音箱、打印机
                    case DeviceKind.Headset:
                    case DeviceKind.Speaker:
                    case DeviceKind.Printer:
                        return 1;
                    // 存储设备：U 盘、移动硬盘
                    case DeviceKind.Storage:
                        return 2;
                    // 显示设备：手表、手机、电脑（带屏设备）
                    case DeviceKind.Watch:
                    case DeviceKind.Phone:
                    case DeviceKind.Computer:
                        return 3;
                    // 其它外设：未识别、杂项
                    default:
                        return 4;
                }
            }
        }

        /// <summary>设备大类分组标题（列表按这个分组，连接方式与具体类型标注在每张卡片上）。</summary>
        public string GroupTitle
        {
            get
            {
                switch (GroupRank)
                {
                    case 0: return "输入设备";
                    case 1: return "输出设备";
                    case 2: return "存储设备";
                    case 3: return "显示设备";
                    default: return "其它外设";
                }
            }
        }

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(Alias)) return Alias;
                if (!string.IsNullOrEmpty(Name)) return Name;
                return Address;
            }
        }

        public string ShortName(int maxChars)
        {
            string n = DisplayName;
            if (maxChars <= 3 || n.Length <= maxChars) return n;
            return n.Substring(0, maxChars - 1) + "…";
        }

        /// <summary>充电状态文案（空串表示没有该状态）。未连接时不显示——断开后充电标志可能残留到下一轮采样。</summary>
        public string ChargeLabel
        {
            get
            {
                if (!Connected) return "";
                if (ChargeFull) return "已充满";
                if (Charging) return "充电中";
                return "";
            }
        }

        public string KindLabel
        {
            get
            {
                switch (Kind)
                {
                    case DeviceKind.Headset: return "耳机";
                    case DeviceKind.Speaker: return "音箱";
                    case DeviceKind.Mouse: return "鼠标";
                    case DeviceKind.Keyboard: return "键盘";
                    case DeviceKind.Gamepad: return "手柄";
                    case DeviceKind.Phone: return "手机";
                    case DeviceKind.Watch: return "手表";
                    case DeviceKind.Computer: return "电脑";
                    case DeviceKind.Microphone: return "麦克风";
                    case DeviceKind.Printer: return "打印机";
                    case DeviceKind.Touchpad: return "触摸板";
                    case DeviceKind.Camera: return "摄像头";
                    case DeviceKind.Storage: return "移动存储";
                    case DeviceKind.Other: return "外设";
                    default: return "设备";
                }
            }
        }

        /// <summary>把类设备码（Class of Device）或设备名解析成图标类型。</summary>
        public static DeviceKind GuessKind(string name, uint cod)
        {
            DeviceKind byCod = GuessByCod(cod);
            if (byCod != DeviceKind.Unknown && byCod != DeviceKind.Other) return byCod;
            DeviceKind byName = GuessByName(name);
            if (byName != DeviceKind.Unknown) return byName;
            return byCod;
        }

        private static DeviceKind GuessByCod(uint cod)
        {
            if (cod != 0)
            {
                int major = (int)((cod >> 8) & 0x1F);
                int minor = (int)((cod >> 2) & 0x3F);
                switch (major)
                {
                    case 0x01: return DeviceKind.Computer;
                    case 0x02: return DeviceKind.Phone;
                    case 0x03:
                        return minor == 0x02 ? DeviceKind.Phone : DeviceKind.Other;   // LAN / 网络接入
                    case 0x04: // 音频 / 视频
                        if (minor == 0x01 || minor == 0x02) return DeviceKind.Headset;  // 可穿戴耳机
                        if (minor == 0x06 || minor == 0x07) return DeviceKind.Headset;
                        if (minor == 0x05) return DeviceKind.Speaker;
                        return DeviceKind.Headset;
                    case 0x05: // 外设
                        if (minor == 0x10 || minor == 0x30) return DeviceKind.Keyboard;  // 键盘 / 键鼠套装
                        if (minor == 0x20) return DeviceKind.Mouse;
                        if (minor == 0x28) return DeviceKind.Gamepad;
                        return DeviceKind.Other;
                    case 0x06:
                        if (minor == 0x80 || minor == 0x84 || minor == 0x88) return DeviceKind.Mouse;
                        if (minor == 0x40 || minor == 0xC0) return DeviceKind.Keyboard;
                        if (minor == 0x08) return DeviceKind.Gamepad;
                        return DeviceKind.Other;
                    case 0x07: return DeviceKind.Watch;
                }
            }
            return DeviceKind.Unknown;
        }

        private static DeviceKind GuessByName(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (Contains(n, "touch pad", "touchpad", "触摸板", "触控板", "trackpad",
                    "synaptics", "tpfhid", "precision touchpad", "elan", "alps", "触摸"))
                return DeviceKind.Touchpad;
            if (Contains(n, "camera", "webcam", "摄像头", "相机", "摄像"))
                return DeviceKind.Camera;
            if (Contains(n, "headphone", "headset", "buds", "airpods", "earbud", "freeclip", "耳機", "耳机",
                    "wh-", "wf-", "nc60", "soundcore", "speaker", "音箱", "音响", "beats"))
                return Contains(n, "speaker", "音箱", "音响") ? DeviceKind.Speaker : DeviceKind.Headset;
            if (Contains(n, "mouse", "鼠标", "mx master", "m720", "g502"))
                return DeviceKind.Mouse;
            if (Contains(n, "keyboard", "键盘", "k380", "k860", "bt5", "air60", "nut"))
                return DeviceKind.Keyboard;
            if (Contains(n, "controller", "手柄", "gamepad", "xbox", "dualshock", "dualsense", "joy-con"))
                return DeviceKind.Gamepad;
            if (Contains(n, "iphone", "phone", "手机", "galaxy s", "pixel"))
                return DeviceKind.Phone;
            if (Contains(n, "watch", "手表", "band"))
                return DeviceKind.Watch;
            if (Contains(n, "microphone", "麦克风"))
                return DeviceKind.Microphone;
            if (Contains(n, "printer", "打印机"))
                return DeviceKind.Printer;
            if (Contains(n, "laptop", "desktop computer", "台式机", "一体机"))
                return DeviceKind.Computer;
            if (Contains(n, "u 盘", "u盘", "udisk", "flash disk", "datatraveler", "cruzer",
                    "大容量存储", "mass storage", "移动硬盘", "移动存储"))
                return DeviceKind.Storage;
            return DeviceKind.Unknown;
        }

        private static bool Contains(string src, params string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
                if (src.IndexOf(keys[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        public BtDevice Clone()
        {
            return (BtDevice)this.MemberwiseClone();
        }

        public static BtDevice FindByAddress(List<BtDevice> list, string address)
        {
            if (list == null || address == null) return null;
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Address, address, StringComparison.OrdinalIgnoreCase))
                    return list[i];
            return null;
        }

        /// <summary>按唯一标识查找（蓝牙 MAC 或本地设备 ID 都适用）。</summary>
        public static BtDevice FindByKey(List<BtDevice> list, string key)
        {
            if (list == null || string.IsNullOrEmpty(key)) return null;
            for (int i = 0; i < list.Count; i++)
                if (string.Equals(list[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return list[i];
            return null;
        }
    }
}
