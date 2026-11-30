using System;
using System.Collections.Generic;
using System.Text;

namespace BlueDevice
{
    /// <summary>
    /// 「外接设备」枚举：只收通过 USB 总线后插上来的设备（有线键鼠、2.4G 接收器、
    /// U 盘 / 移动硬盘等）。笔记本板载的东西一律不进列表。
    ///
    /// 一个物理设备在 PnP 树里会拆成好几层节点
    /// （USB\VID_xxx 设备 → HID\VID_xxx&amp;COL01 用法集合 → 鼠标 / 键盘），
    /// 这里顺着 DEVPKEY_Device_Parent 上溯到最顶层作为归并依据，每个物理设备只出一张卡片。
    ///
    /// 判定「外接」的关键：归并后的顶层节点必须是 USB\VID_xxxx&amp;PID_xxxx。
    /// 板载设备走的是 ACPI\ / I2C HID / PS-2 转换 / BUTTONCONVERTER\ / PCI\ / SCSI\，
    /// 这些顶层一律不是 USB\VID_，自然被排除；
    /// 而笔记本内置的 USB 集成设备（摄像头、指纹）虽然也挂在 USB\VID_ 上，
    /// 再用名字里的集成特征 + CM_DEVCAP_REMOVABLE 可移除能力把它们剔掉。
    ///
    /// 蓝牙设备的 HID 节点也在这棵树里（BTHLEDEVICE\ / BTHENUM\），
    /// 组内只要出现过蓝牙节点就整体跳过——那部分由 BtService 负责。
    /// </summary>
    internal static class LocalDevices
    {
        private const int MaxNodes = 400;
        private const int MaxDepth = 8;

        /// <summary>诊断开关：为 true 时把每个分组的判定过程记进 Trace（--local 用）。</summary>
        public static bool Verbose;
        public static readonly StringBuilder Trace = new StringBuilder();

        private class Node
        {
            public string Inst;
            public string Parent;
            public string BusDesc;
            public string Friendly;
            public string Desc;
            public int Battery = -1;
            public uint Capabilities;        // SPDRP_CAPABILITIES，含 CM_DEVCAP_REMOVABLE
            public bool Storage;             // USBSTOR\ 磁盘节点（U 盘 / 移动硬盘）
            public DeviceKind ClassHint = DeviceKind.Unknown;   // 来自鼠标 / 键盘设备类
            public string Group;                                // 归并后的顶层节点
        }

        private static List<BtDevice> _cache;                 // 上次扫描结果
        private static DateTime _cacheAt = DateTime.MinValue; // 结果生成时间
        private static readonly object _cacheGate = new object();

        /// <summary>强制下次扫描重跑（用户手动刷新 / 拔插设备时调用）。</summary>
        public static void Invalidate() { lock (_cacheGate) { _cache = null; _cacheAt = DateTime.MinValue; } }

        /// <summary>扫一遍本机所有外接 USB 设备。调用方负责与蓝牙设备合并。
        /// 枚举要走 5 个设备类、几百个 PnP 节点的父链遍历，加 30 秒缓存避免
        /// 高频刷新时反复做这些注册表读操作。</summary>
        public static List<BtDevice> Scan()
        {
            lock (_cacheGate)
            {
                if (_cache != null && (DateTime.Now - _cacheAt).TotalSeconds < 30)
                    return new List<BtDevice>(_cache);   // 拷贝一份，调用方改字段不影响缓存
            }

            List<BtDevice> result = Build();
            lock (_cacheGate) { _cache = new List<BtDevice>(result); _cacheAt = DateTime.Now; }
            return result;
        }

        private static List<BtDevice> Build()
        {
            List<BtDevice> result = new List<BtDevice>();

            List<Node> nodes = new List<Node>();
            Collect(Native.GUID_DEVCLASS_HIDCLASS, nodes, DeviceKind.Unknown);
            Collect(Native.GUID_DEVCLASS_USB, nodes, DeviceKind.Unknown);
            // 鼠标 / 键盘设备类里的节点是「用法集合」，给分组定类型最准
            Collect(Native.GUID_DEVCLASS_MOUSE, nodes, DeviceKind.Mouse);
            Collect(Native.GUID_DEVCLASS_KEYBOARD, nodes, DeviceKind.Keyboard);
            // 磁盘类：U 盘 / 移动硬盘的 USBSTOR 节点（内置系统盘是 SCSI\ / NVME\，会被外接判定排除）
            Collect(Native.GUID_DEVCLASS_DISKDRIVE, nodes, DeviceKind.Unknown);

            Dictionary<string, Node> byInst = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nodes.Count; i++)
            {
                Node n = nodes[i];
                Node old;
                if (byInst.TryGetValue(n.Inst, out old))
                {
                    if (old.ClassHint == DeviceKind.Unknown) old.ClassHint = n.ClassHint;
                    if (!old.Storage) old.Storage = n.Storage;
                    continue;
                }
                byInst[n.Inst] = n;
            }

            Dictionary<string, List<Node>> groups =
                new Dictionary<string, List<Node>>(StringComparer.OrdinalIgnoreCase);
            foreach (Node n in byInst.Values)
            {
                n.Group = TopOf(n, byInst);
                List<Node> g;
                if (!groups.TryGetValue(n.Group, out g))
                {
                    g = new List<Node>();
                    groups[n.Group] = g;
                }
                g.Add(n);
            }

            foreach (KeyValuePair<string, List<Node>> kv in groups)
            {
                List<Node> g = kv.Value;

                if (HasBluetooth(g)) { TraceGroup(kv, "蓝牙设备（交给蓝牙扫描）"); continue; }
                if (!IsExternalGroup(kv.Key, g)) { TraceGroup(kv, "板载 / 系统节点（非外接设备）"); continue; }

                string name = PickName(g);
                LinkKind link = LinkOf(g, name ?? "");
                if (link == LinkKind.Unknown) { TraceGroup(kv, "连接方式未知"); continue; }
                if (!string.IsNullOrEmpty(name) && IsNoise(name)) { TraceGroup(kv, "系统功能节点：" + name); continue; }

                DeviceKind kind = KindOf(g, name ?? "", link);
                if (string.IsNullOrEmpty(name))
                {
                    // 名字全是套话（"USB 根集线器" 之类）：本来就是系统节点，不收
                    if (GroupIsNoise(g)) { TraceGroup(kv, "没有可读名字且是系统节点"); continue; }
                    name = FallbackName(link, kind);
                }

                TraceGroup(kv, "收录 " + link + " / " + kind + " → " + name);

                BtDevice d = new BtDevice();
                d.Link = link;
                d.Name = name;
                d.Kind = kind;
                d.Connected = true;
                d.PresentInPnp = true;
                d.Remembered = true;
                d.Id = DeviceIdOf(kv.Key);
                d.InstanceId = TopInstance(g);

                int bat = BatteryOf(g);
                if (bat >= 0)
                {
                    d.Battery = bat;
                    d.BatteryRaw = bat;
                    d.BatteryUpdated = DateTime.Now;
                }
                result.Add(d);
            }

            return result;
        }

        // ------------------------------------------------------------ 枚举与归并

        private static void Collect(Guid cls, List<Node> nodes, DeviceKind hint)
        {
            IntPtr set = Native.SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return;
            try
            {
                for (int i = 0; i < MaxNodes; i++)
                {
                    Native.SP_DEVINFO_DATA did = Native.SP_DEVINFO_DATA.Create();
                    if (!Native.SetupDiEnumDeviceInfo(set, i, ref did)) break;

                    StringBuilder sb = new StringBuilder(512);
                    int need;
                    if (!Native.SetupDiGetDeviceInstanceIdW(set, ref did, sb, 512, out need)) continue;
                    string inst = sb.ToString();
                    if (string.IsNullOrEmpty(inst)) continue;

                    Node n = new Node();
                    n.Inst = inst;
                    n.Parent = GetString(set, ref did, Native.PKEY_PARENT);
                    n.BusDesc = GetString(set, ref did, Native.PKEY_BUS_DESC);
                    n.Friendly = GetRegString(set, ref did, Native.SPDRP_FRIENDLYNAME);
                    n.Desc = GetRegString(set, ref did, Native.SPDRP_DEVICEDESC);
                    n.Battery = GetBattery(set, ref did);
                    n.Capabilities = GetDword(set, ref did, Native.SPDRP_CAPABILITIES);
                    n.Storage = inst.StartsWith("USBSTOR\\", StringComparison.OrdinalIgnoreCase);
                    n.ClassHint = hint;
                    nodes.Add(n);
                }
            }
            finally { Native.SetupDiDestroyDeviceInfoList(set); }
        }

        /// <summary>顺着父节点往上走到最顶层（遇到集线器 / 主机控制器就停），作为归并键。</summary>
        private static string TopOf(Node n, Dictionary<string, Node> byInst)
        {
            string cur = n.Inst;
            for (int depth = 0; depth < MaxDepth; depth++)
            {
                Node self;
                if (!byInst.TryGetValue(cur, out self)) break;
                string parent = self.Parent;
                if (string.IsNullOrEmpty(parent)) break;
                if (IsBorder(parent)) break;          // 根集线器 / 控制器不是设备本身

                Node p;
                if (!byInst.TryGetValue(parent, out p)) break;
                if (IsBorder(p.Inst)) break;
                cur = p.Inst;
            }
            return cur;
        }

        private static bool IsBorder(string inst)
        {
            if (string.IsNullOrEmpty(inst)) return true;
            return inst.StartsWith("USB\\ROOT_HUB", StringComparison.OrdinalIgnoreCase)
                || inst.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)
                // 按钮/热键转换器是系统虚拟节点，下面挂的才是真正的键鼠集合
                || inst.StartsWith("BUTTONCONVERTER\\", StringComparison.OrdinalIgnoreCase);
        }

        private static bool HasBluetooth(List<Node> g)
        {
            for (int i = 0; i < g.Count; i++)
            {
                string inst = g[i].Inst ?? "";
                if (inst.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase)
                    || inst.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase)
                    || inst.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase)
                    || inst.StartsWith("BTHHFENUM\\", StringComparison.OrdinalIgnoreCase))
                    return true;
                // 有些蓝牙 HID 集合长成 HID\{00001812-...}，按服务 UUID 认出来
                if (inst.IndexOf("{00001812", StringComparison.OrdinalIgnoreCase) >= 0
                    || inst.IndexOf("{00001124", StringComparison.OrdinalIgnoreCase) >= 0
                    || inst.IndexOf("{0000110B", StringComparison.OrdinalIgnoreCase) >= 0
                    || inst.IndexOf("{0000110A", StringComparison.OrdinalIgnoreCase) >= 0
                    || inst.IndexOf("{0000111E", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 只保留「后插上来的外接设备」。
        /// 1) 归并后的顶层节点必须是 USB\VID_xxxx&amp;PID_xxxx —— 这是 USB 总线枚举出来的设备节点。
        ///    USB\ROOT_HUB（集线器）、PCI\（控制器）、ACPI\ / I2C HID（板载触摸板）、
        ///    HID\CONVERTEDDEVICE（PS/2 键盘）、BUTTONCONVERTER\（热键虚拟节点）、
        ///    SCSI\ / NVME\（内置硬盘）都不满足，全部排除。
        /// 2) 笔记本内置的 USB 集成设备（摄像头、指纹模块）也挂在 USB\VID_ 上，
        ///    再用名字里的集成特征剔除；有线键鼠、接收器、U 盘不含这些词，正常保留。
        /// </summary>
        private static bool IsExternalGroup(string topInst, List<Node> g)
        {
            if (string.IsNullOrEmpty(topInst)) return false;
            if (!topInst.StartsWith("USB\\VID_", StringComparison.OrdinalIgnoreCase)) return false;

            StringBuilder all = new StringBuilder();
            for (int i = 0; i < g.Count; i++)
            {
                if (!string.IsNullOrEmpty(g[i].BusDesc)) all.Append(' ').Append(g[i].BusDesc);
                if (!string.IsNullOrEmpty(g[i].Friendly)) all.Append(' ').Append(g[i].Friendly);
                if (!string.IsNullOrEmpty(g[i].Desc)) all.Append(' ').Append(g[i].Desc);
            }
            string n = all.ToString().ToLowerInvariant();

            // 名字直接写了「集成 / 内置」的，一律是板载设备
            if (n.Contains("integrated") || n.Contains("集成") || n.Contains("内置")) return false;

            // 集成影像 / 生物识别模块：笔记本内置摄像头、指纹器也挂在 USB\VID_ 上。
            // 设备本身明确「可移除」时（外接摄像头 / 外接指纹器）保留，否则当作板载剔除。
            bool removable = IsRemovable(g);
            if (!removable
                && (n.Contains("camera") || n.Contains("webcam") || n.Contains("摄像头") || n.Contains("相机")))
                return false;
            if (!removable
                && (n.Contains("fingerprint") || n.Contains("指纹") || n.Contains("touch sensor")))
                return false;
            return true;
        }

        /// <summary>顶层 USB 设备节点带 CM_DEVCAP_REMOVABLE 位 = 真的能从机器上拔下来。</summary>
        private static bool IsRemovable(List<Node> g)
        {
            for (int i = 0; i < g.Count; i++)
            {
                if (!(g[i].Inst ?? "").StartsWith("USB\\VID_", StringComparison.OrdinalIgnoreCase)) continue;
                if ((g[i].Capabilities & Native.CM_DEVCAP_REMOVABLE) != 0) return true;
            }
            return false;
        }

        // ------------------------------------------------------------ 判定

        private static LinkKind LinkOf(List<Node> g, string name)
        {
            for (int i = 0; i < g.Count; i++)
            {
                string inst = g[i].Inst ?? "";
                if (inst.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
                    return IsReceiver(g, name) ? LinkKind.Receiver : LinkKind.Usb;
            }
            return LinkKind.Unknown;
        }

        /// <summary>
        /// 2.4G 接收器：名字里带 receiver / 接收器 / Unifying / Bolt / dongle，
        /// 或者它报了电量——有线设备不会报电量，能报的基本都是接收器后面的无线键鼠。
        /// </summary>
        private static bool IsReceiver(List<Node> g, string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("receiver") || n.Contains("接收器") || n.Contains("unifying")
                || n.Contains("bolt") || n.Contains("dongle") || n.Contains("2.4g"))
                return true;
            for (int i = 0; i < g.Count; i++)
                if (g[i].Battery >= 0) return true;
            return false;
        }

        private static DeviceKind KindOf(List<Node> g, string name, LinkKind link)
        {
            // U 盘 / 移动硬盘：分组里有 USBSTOR 磁盘节点，或名字带大容量存储特征
            for (int i = 0; i < g.Count; i++) if (g[i].Storage) return DeviceKind.Storage;
            string nl = (name ?? "").ToLowerInvariant();
            if (nl.Contains("大容量存储") || nl.Contains("mass storage") || nl.Contains("usb 存储")
                || nl.Contains("u 盘") || nl.Contains("u盘") || nl.Contains("flash disk")
                || nl.Contains("移动存储") || nl.Contains("移动硬盘"))
                return DeviceKind.Storage;

            StringBuilder all = new StringBuilder();
            for (int i = 0; i < g.Count; i++)
            {
                if (!string.IsNullOrEmpty(g[i].Friendly)) all.Append(' ').Append(g[i].Friendly);
                if (!string.IsNullOrEmpty(g[i].Desc)) all.Append(' ').Append(g[i].Desc);
                if (!string.IsNullOrEmpty(g[i].BusDesc)) all.Append(' ').Append(g[i].BusDesc);
            }
            string blob = all.Length > 0 ? all.ToString() : name;

            DeviceKind byName = BtDevice.GuessKind(blob, 0);
            if (byName != DeviceKind.Unknown && byName != DeviceKind.Other) return byName;

            for (int i = 0; i < g.Count; i++)
                if (g[i].ClassHint != DeviceKind.Unknown) return g[i].ClassHint;

            return DeviceKind.Other;
        }

        // ------------------------------------------------------------ 名称

        private static string PickName(List<Node> g)
        {
            // 1) U 盘 / 移动硬盘：磁盘节点的友好名通常是品牌型号（"SanDisk Cruzer USB Device"）
            for (int i = 0; i < g.Count; i++)
                if (g[i].Storage && !Boring(g[i].Friendly) && !IsNoise(g[i].Friendly)
                    && !string.IsNullOrEmpty(g[i].Friendly)) return g[i].Friendly.Trim();
            // 2) USB 产品字符串最贴合用户认知（"Logitech USB Receiver" 这种）
            for (int i = 0; i < g.Count; i++)
                if (!Boring(g[i].BusDesc) && !IsNoise(g[i].BusDesc)) return g[i].BusDesc.Trim();
            // 3) 系统友好名
            for (int i = 0; i < g.Count; i++)
                if (!Boring(g[i].Friendly) && !IsNoise(g[i].Friendly)) return g[i].Friendly.Trim();
            // 4) 设备描述
            for (int i = 0; i < g.Count; i++)
                if (!Boring(g[i].Desc) && !IsNoise(g[i].Desc)) return g[i].Desc.Trim();
            // 5) 还有信息量的描述挑最长的
            string best = null;
            for (int i = 0; i < g.Count; i++)
            {
                string[] cand = new string[] { g[i].Friendly, g[i].BusDesc, g[i].Desc };
                for (int k = 0; k < cand.Length; k++)
                {
                    string v = cand[k];
                    if (string.IsNullOrEmpty(v) || Boring(v) || IsNoise(v)) continue;
                    if (best == null || v.Length > best.Length) best = v.Trim();
                }
            }
            return best;
        }

        /// <summary>纯套话，认不出是哪台设备。</summary>
        private static bool Boring(string s)
        {
            if (string.IsNullOrEmpty(s)) return true;
            string n = s.ToLowerInvariant().Trim();
            return n.Contains("输入设备") || n.Contains("input device")
                || n.Contains("复合设备") || n.Contains("composite device")
                || n.Contains("符合 hid 标准的设备") || n.Contains("hid-compliant device")
                || n.Contains("符合 hid 标准的控制设备")
                || n.Contains("用户控制") || n.Contains("consumer control")
                || n.Contains("系统控制器") || n.Contains("system control")
                || n.Contains("供应商定义") || n.Contains("vendor-defined")
                || n.Contains("控制装置") || n.Contains("control device")
                || n.Contains("input configuration") || n.Contains("i2c hid")
                || n.Contains("便携式设备") || n.Contains("portable device")
                || n.Contains("已转换") || n.Contains("converted")
                || n == "hid keyboard device" || n == "hid-compliant keyboard"
                || n == "符合 hid 标准的键盘" || n == "hid-compliant mouse"
                || n == "符合 hid 标准的鼠标" || n == "usb 键盘" || n == "usb keyboard"
                || n == "usb 设备" || n == "usb device" || n == "蓝牙外围设备"
                || n.Contains("外围设备") || n.Contains("peripheral device")
                || n.Contains("usb root hub") || n.Contains("根集线器")
                || n.StartsWith("bluetooth") || n.StartsWith("蓝牙");
        }

        /// <summary>集线器、主机控制器、指示灯驱动这类系统功能节点，不该当成外设。</summary>
        private static bool IsNoise(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            return n.Contains("root hub") || n.Contains("根集线器")
                || n.Contains("集线器") || n.Contains("hub")
                || n.Contains("主机控制器") || n.Contains("host controller")
                || n.Contains("驱动程序") || n.Contains("driver")
                || n.Contains("指示器") || n.Contains("indicator")
                || n.Contains("event filter")
                || n.Contains("converter");
        }

        /// <summary>整组的可读名字都指向系统节点（集线器 / 控制器 / 指示灯驱动）。</summary>
        private static bool GroupIsNoise(List<Node> g)
        {
            for (int i = 0; i < g.Count; i++)
            {
                if (IsNoise(g[i].Desc) || IsNoise(g[i].Friendly) || IsNoise(g[i].BusDesc))
                    continue;
                return false;
            }
            return true;
        }

        private static string FallbackName(LinkKind link, DeviceKind kind)
        {
            string k;
            switch (kind)
            {
                case DeviceKind.Mouse: k = "鼠标"; break;
                case DeviceKind.Keyboard: k = "键盘"; break;
                case DeviceKind.Touchpad: k = "触摸板"; break;
                case DeviceKind.Gamepad: k = "手柄"; break;
                case DeviceKind.Headset: k = "耳机"; break;
                case DeviceKind.Speaker: k = "音箱"; break;
                case DeviceKind.Microphone: k = "麦克风"; break;
                case DeviceKind.Camera: k = "摄像头"; break;
                case DeviceKind.Printer: k = "打印机"; break;
                case DeviceKind.Storage: k = "U 盘"; break;
                default: k = "设备"; break;
            }
            switch (link)
            {
                case LinkKind.Receiver: return "2.4G " + k;
                case LinkKind.Usb: return "USB " + k;
                default: return k;
            }
        }

        private static string TopInstance(List<Node> g)
        {
            string best = null;
            for (int i = 0; i < g.Count; i++)
            {
                string inst = g[i].Inst;
                if (string.IsNullOrEmpty(inst)) continue;
                if (inst.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase)
                 || inst.StartsWith("BUTTONCONVERTER\\", StringComparison.OrdinalIgnoreCase)) continue;
                if (best == null || Depth(inst) < Depth(best)) best = inst;
            }
            if (best == null)
                for (int i = 0; i < g.Count; i++)
                    if (best == null || Depth(g[i].Inst) < Depth(best)) best = g[i].Inst;
            return best;
        }

        /// <summary>"USB\VID_046D&amp;PID_C52B\5&amp;1A2B&amp;0&amp;1" → "USB\VID_046D&amp;PID_C52B"。</summary>
        private static string DeviceIdOf(string inst)
        {
            if (string.IsNullOrEmpty(inst)) return "";
            int i = inst.IndexOf('\\');
            if (i < 0) return inst;
            int j = inst.IndexOf('\\', i + 1);
            return j < 0 ? inst : inst.Substring(0, j);
        }

        private static int Depth(string inst)
        {
            int n = 0;
            for (int i = 0; i < inst.Length; i++) if (inst[i] == '\\') n++;
            return n;
        }

        private static int BatteryOf(List<Node> g)
        {
            for (int i = 0; i < g.Count; i++)
                if (g[i].Battery >= 0) return g[i].Battery;
            return -1;
        }

        // ------------------------------------------------------------ 诊断

        private static void TraceGroup(KeyValuePair<string, List<Node>> kv, string verdict)
        {
            if (!Verbose) return;
            Trace.AppendLine("## " + kv.Key + "  → " + verdict);
            for (int i = 0; i < kv.Value.Count; i++)
            {
                Node n = kv.Value[i];
                Trace.AppendLine("   " + n.Inst + " | bus=" + n.BusDesc + " | friendly=" + n.Friendly
                    + " | desc=" + n.Desc + " | bat=" + n.Battery
                    + " | caps=0x" + n.Capabilities.ToString("X")
                    + (((n.Capabilities & Native.CM_DEVCAP_REMOVABLE) != 0) ? " | 可移除" : "")
                    + (n.Storage ? " | USBSTOR" : ""));
            }
        }

        // ------------------------------------------------------------ 属性读取

        private static string GetString(IntPtr set, ref Native.SP_DEVINFO_DATA did, Native.PropertyKey key)
        {
            byte[] buf = new byte[1024];
            uint type, need;
            if (!Native.SetupDiGetDevicePropertyW(set, ref did, ref key, out type, buf, (uint)buf.Length, out need, 0))
                return null;
            if (type != 0x00000001 && type != 0x00000012) return null;
            return Encoding.Unicode.GetString(buf, 0, (int)need).TrimEnd('\0');
        }

        private static string GetRegString(IntPtr set, ref Native.SP_DEVINFO_DATA did, int prop)
        {
            byte[] buf = new byte[1024];
            uint type, need;
            if (Native.SetupDiGetDeviceRegistryPropertyW(set, ref did, prop, out type, buf, (uint)buf.Length, out need))
                return Encoding.Unicode.GetString(buf, 0, (int)need).TrimEnd('\0');
            return null;
        }

        private static uint GetDword(IntPtr set, ref Native.SP_DEVINFO_DATA did, int prop)
        {
            byte[] buf = new byte[16];
            uint type, need;
            if (!Native.SetupDiGetDeviceRegistryPropertyW(set, ref did, prop, out type, buf, (uint)buf.Length, out need))
                return 0;
            if (need >= 4) return BitConverter.ToUInt32(buf, 0);
            return 0;
        }

        private static int GetBattery(IntPtr set, ref Native.SP_DEVINFO_DATA did)
        {
            byte[] buf = new byte[16];
            Native.PropertyKey key = Native.PKEY_BT_BATTERY;
            uint type, need;
            if (!Native.SetupDiGetDevicePropertyW(set, ref did, ref key, out type, buf, (uint)buf.Length, out need, 0))
                return -1;
            if (type == Native.DEVPROP_TYPE_BYTE && need >= 1) return buf[0];
            if (type == 0x00000005 && need >= 2) return BitConverter.ToUInt16(buf, 0);
            if (type == 0x00000004 && need >= 4) return (int)BitConverter.ToUInt32(buf, 0);
            return -1;
        }
    }
}
