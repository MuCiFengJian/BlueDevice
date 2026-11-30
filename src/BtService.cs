using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BlueDevice
{
    /// <summary>设备变化事件集合。</summary>
    public class DeviceChanges
    {
        public List<BtDevice> Added = new List<BtDevice>();
        public List<BtDevice> Removed = new List<BtDevice>();
        public List<BtDevice> Connected = new List<BtDevice>();
        public List<BtDevice> Disconnected = new List<BtDevice>();
        public List<BtDevice> BatteryChanged = new List<BtDevice>();
        public List<BtDevice> LowBattery = new List<BtDevice>();

        public bool IsEmpty
        {
            get
            {
                return Added.Count == 0 && Removed.Count == 0 && Connected.Count == 0
                    && Disconnected.Count == 0 && BatteryChanged.Count == 0 && LowBattery.Count == 0;
            }
        }
    }

    /// <summary>蓝牙设备扫描与控制。</summary>
    public class BtService
    {
        private List<BtDevice> _last = new List<BtDevice>();
        private Dictionary<string, Native.BLUETOOTH_DEVICE_INFO> _infos =
            new Dictionary<string, Native.BLUETOOTH_DEVICE_INFO>(StringComparer.OrdinalIgnoreCase);

        public string RadioName = "";
        public bool HasRadio;
        public string LastError = "";

        // ---------------------------------------------------------------- 扫描

        public List<BtDevice> Scan()
        {
            Dictionary<string, BtDevice> map =
                new Dictionary<string, BtDevice>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Native.BLUETOOTH_DEVICE_INFO> infos =
                new Dictionary<string, Native.BLUETOOTH_DEVICE_INFO>(StringComparer.OrdinalIgnoreCase);
            LastError = "";

            // 连接态以 Windows 设备关联（AEP）枚举为准：watcher 首次枚举来自系统缓存，
            // 之后靠事件推送更新，这里只需确保它已启动。
            Aep.Ensure();
            if (!Aep.Available) Aep.WaitFirst(600);

            ScanSetupApi(map);
            ScanRadio(map, infos);
            ApplyAep(map);
            ApplyCharge(map);

            // BLE 键鼠的在线证据（协议栈链路查询）：把当前所有 BLE 地址交给后台轮询
            List<string> bleAddrs = new List<string>();
            foreach (BtDevice d in map.Values)
                if (d.IsBle && !string.IsNullOrEmpty(d.Address)) bleAddrs.Add(d.Address);
            BleLink.SetWatch(bleAddrs);

            _infos = infos;

            List<BtDevice> list = new List<BtDevice>(map.Values);
            for (int i = list.Count - 1; i >= 0; i--)
            {
                BtDevice d = list[i];
                if (string.IsNullOrEmpty(d.Name) && !d.Connected && d.InstanceId == null) list.RemoveAt(i);
            }

            MergeLocal(list);

            // BLE 外设开启地址隐私后会换 MAC 重连：旧地址的节点还在但永远连不上。
            // 若同名 BLE 设备已有一条「已连接」记录，把这条僵尸记录剔除。
            for (int i = list.Count - 1; i >= 0; i--)
            {
                BtDevice d = list[i];
                if (!d.IsBle || d.Connected || d.HasPnpChildren || string.IsNullOrEmpty(d.Name)) continue;
                for (int k = 0; k < list.Count; k++)
                {
                    BtDevice o = list[k];
                    if (o == d || !o.Connected || !o.IsBle) continue;
                    if (!string.Equals(o.Name, d.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    list.RemoveAt(i);
                    Log.Write("剔除换址僵尸记录：" + d.Name + " " + d.Address);
                    break;
                }
            }

            list.Sort(CompareDevices);
            _last = list;
            return list;
        }

        /// <summary>
        /// 并入外接 USB / 2.4G 接收器 / U 盘设备（板载设备不在扫描结果里）。
        /// 同一台设备如果两种链路都在（例如键鼠同时插着接收器和蓝牙），只留蓝牙那条。
        /// </summary>
        private static void MergeLocal(List<BtDevice> list)
        {
            List<BtDevice> local;
            try { local = LocalDevices.Scan(); }
            catch (Exception ex)
            {
                Log.Write("本地设备枚举失败：" + ex.Message);
                return;
            }
            if (local.Count == 0) return;

            for (int i = 0; i < local.Count; i++)
            {
                BtDevice n = local[i];
                bool dup = false;
                for (int k = 0; k < list.Count; k++)
                {
                    BtDevice d = list[k];
                    if (!d.Connected) continue;
                    if (!string.Equals(d.Name, n.Name, StringComparison.OrdinalIgnoreCase)) continue;
                    dup = true;
                    break;
                }
                if (dup) continue;
                list.Add(n);
            }
        }

        private static int CompareDevices(BtDevice a, BtDevice b)
        {
            if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
            // 先按设备类别分组（鼠标 → 输入 → 手柄 → 音频 → 存储 → …），组内再按类型、名称；
            // 连接方式标注在每张卡片上，不再作为分组依据
            int ga = a.GroupRank, gb = b.GroupRank;
            if (ga != gb) return ga.CompareTo(gb);
            int ka = (int)a.Kind, kb = (int)b.Kind;
            if (ka != kb) return ka.CompareTo(kb);
            return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
        }

        /// <summary>从 PnP 设备树读设备节点、名称与电量（Windows 设置页用的是同一个属性）。</summary>
        private void ScanSetupApi(Dictionary<string, BtDevice> map)
        {
            Guid cls = Native.GUID_DEVCLASS_BLUETOOTH;
            IntPtr set = Native.SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return;
            // 顺带收集「电池服务」的设备接口路径，供 GATT 读实时电量用
            Dictionary<string, string> svcPaths =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> vendorPaths =
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (int i = 0; i < 512; i++)
                {
                    Native.SP_DEVINFO_DATA did = Native.SP_DEVINFO_DATA.Create();
                    if (!Native.SetupDiEnumDeviceInfo(set, i, ref did)) break;

                    StringBuilder sb = new StringBuilder(512);
                    int need;
                    if (!Native.SetupDiGetDeviceInstanceIdW(set, ref did, sb, 512, out need)) continue;
                    string inst = sb.ToString();

                    // 服务子节点（BTHLEDEVICE\{服务UUID}_...）：只记接口路径，不进设备列表
                    if (inst.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase))
                    {
                        string smac = AddressFromServiceId(inst);
                        string path = Gatt.ServicePath(inst);
                        if (smac != null && path != null)
                        {
                            if (inst.IndexOf("{0000180F", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                if (!svcPaths.ContainsKey(smac)) svcPaths[smac] = path;
                            }
                            else if (inst.IndexOf("{00010203-0405-0607-0809-0A0B0C0D1912", StringComparison.OrdinalIgnoreCase) >= 0)
                            {
                                if (!vendorPaths.ContainsKey(smac)) vendorPaths[smac] = path;
                            }
                        }
                        continue;
                    }

                    string addr = AddressFromInstanceId(inst);
                    if (addr == null) continue;                      // 跳过适配器 / 其它服务子节点

                    BtDevice d;
                    if (!map.TryGetValue(addr, out d))
                    {
                        d = new BtDevice();
                        d.Address = addr;
                        map[addr] = d;
                    }
                    d.InstanceId = inst;
                    if (inst.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase))
                    {
                        // 注意：已配对的 BLE 外设即使断开，设备节点依然存在（只是不在活动链路），
                        // 所以这里只标记类型与配对，连接态交给 AEP 与「子设备」判定。
                        d.IsBle = true;
                        d.Link = LinkKind.BluetoothLe;
                        d.Remembered = true;
                        d.PresentInPnp = true;
                        // BLE 键鼠在线证据改由 BleLink（协议栈链路查询）提供：
                        // 「子节点存在」不成立 —— 实测断开后 GATT/HID 子节点依然留在树里，仅作诊断参考。
                        d.HasPnpChildren = HasPresentChildren(set, ref did);
                        // 节点被禁用（「断开」操作 / 设备管理器）：一律视为未连接
                        d.Disabled = IsDisabled(did.DevInst);
                    }

                    string name = GetRegString(set, ref did, Native.SPDRP_FRIENDLYNAME);
                    if (string.IsNullOrEmpty(name)) name = GetRegString(set, ref did, Native.SPDRP_DEVICEDESC);
                    if (!string.IsNullOrEmpty(name))
                    {
                        if (string.IsNullOrEmpty(d.Name) || IsGenericName(d.Name)) d.Name = name;
                    }

                    int bat = GetBattery(set, ref did);
                    if (bat >= 0)
                    {
                        if (d.BatteryRaw < 0) d.BatteryUpdated = DateTime.Now;
                        d.BatteryRaw = bat;
                        d.Battery = bat;
                    }
                }
            }
            finally
            {
                Native.SetupDiDestroyDeviceInfoList(set);
                Gatt.SetServices(svcPaths);
                Gatt.SetVendor(vendorPaths);
            }
        }

        /// <summary>
        /// 电池服务节点的实例 ID 里带 MAC：
        /// BTHLEDEVICE\{0000180F-...}_DEV_VID&amp;02248A_PID&amp;8266_REV&amp;0001_AABBCCDDEEFF\8&amp;...
        /// </summary>
        private static string AddressFromServiceId(string inst)
        {
            int b1 = inst.IndexOf('\\');
            if (b1 < 0) return null;
            int b2 = inst.IndexOf('\\', b1 + 1);
            if (b2 < 0) return null;
            string head = inst.Substring(b1 + 1, b2 - b1 - 1);
            int us = head.LastIndexOf('_');
            if (us < 0 || head.Length - us - 1 < 12) return null;
            string hex = head.Substring(us + 1, 12);
            ulong v;
            if (!ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out v)) return null;
            return Native.FormatAddress(v);
        }

        private static bool IsGenericName(string n)
        {
            return n.StartsWith("Bluetooth LE Device", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("Bluetooth Device", StringComparison.OrdinalIgnoreCase)
                || n == "蓝牙外围设备" || n == "蓝牙低功耗设备" || n == "Bluetooth 外围设备";
        }

        /// <summary>
        /// 用 AEP 数据覆盖连接态（经典蓝牙的主判据）。
        /// 「子节点存在」不作为在线证据：实测 BLE 键鼠断开后 GATT/HID 子节点依然留在 PnP 树里。
        /// BLE 键鼠改用协议栈链路查询（BleLink）补判：AEP 对某些 BLE 键盘恒报断开，不可靠。
        /// 节点被禁用（断开操作 / 设备管理器）时一律视为未连接。
        /// </summary>
        private static void ApplyAep(Dictionary<string, BtDevice> map)
        {
            bool haveData = Aep.Available;
            foreach (BtDevice d in map.Values) ApplyStateOne(d, haveData);
        }

        /// <summary>单台设备的连接态判定（AEP 缓存 + 协议栈链路缓存 + 禁用标记）。</summary>
        private static void ApplyStateOne(BtDevice d, bool haveData)
        {
            bool conn, paired;
            if (Aep.TryGet(d.Address, out conn, out paired))
            {
                d.AepKnown = true;
                d.AepConn = conn;
                d.Connected = conn;
                if (paired) d.Remembered = true;
            }
            else if (haveData && d.IsBle && !d.HasRadioInfo)
            {
                d.AepKnown = false;
                d.Connected = false;
            }

            // BLE 键鼠：协议栈里能看到 LE 链路 = 在线（比 AEP 可靠）
            if (d.IsBle && d.Disabled == false)
            {
                bool online, known;
                if (BleLink.TryGet(d.Address, out online, out known) && known)
                {
                    d.StackOnline = online;
                    d.StackKnown = true;
                    if (online) d.Connected = true;
                    else if (d.IsBle && !d.HasRadioInfo) d.Connected = false;
                }
            }

            if (d.Disabled) d.Connected = false;
        }

        /// <summary>
        /// 轻量连接态补丁：只读内存里的 AEP / BleLink 状态缓存，不碰 PnP 与蓝牙协议栈。
        /// 供连接状态变化事件即时响应——链路正忙时做全量扫描（BluetoothFindFirstDevice）
        /// 会和 BLE 鼠标抢协议栈，造成瞬间卡顿；内存补丁零成本、零干扰。
        /// </summary>
        public static void PatchConnectionStates(List<BtDevice> list)
        {
            if (list == null) return;
            bool haveData = Aep.Available;
            for (int i = 0; i < list.Count; i++) ApplyStateOne(list[i], haveData);
            list.Sort(CompareDevices);
        }

        /// <summary>
        /// 合并 GATT 采样结果：已连接设备用电量表最新读到的实时值（比 PnP 里的缓存新），
        /// 同时带上充电状态。未连接设备只保留原来的缓存电量，不显示充电。
        /// </summary>
        /// <summary>
        /// 轻量路径：把 GATT 缓存里的电量 / 充电值合并进当前列表，不做任何 PnP 枚举。
        /// GATT 推送每两秒就来一次，走全量扫描会把 UI 和 CPU 都拖住；这里只动内存。
        /// </summary>
        public static void MergeCharge(List<BtDevice> list)
        {
            if (list == null) return;
            Dictionary<string, BtDevice> map = new Dictionary<string, BtDevice>();
            for (int i = 0; i < list.Count; i++) map[i.ToString()] = list[i];
            ApplyCharge(map);
        }

        private static void ApplyCharge(Dictionary<string, BtDevice> map)
        {
            foreach (BtDevice d in map.Values)
            {
                // 推送能力（设备侧 Notify/Indicate 属性）：界面提示「设备原因无法获取充电状态」用
                if (!string.IsNullOrEmpty(d.Address)) d.PushCap = Gatt.Capability(d.Address);

                ChargeSample s = Gatt.Get(d.Address);
                if (!d.Connected)
                {
                    // 未连接设备只保留缓存电量，不显示充电：充电标志在设备关机/断开的
                    // 瞬间会残留在内存里（GATT 侧要等下一轮轮询才发现断开），
                    // 不清掉就会留下关不掉的黄色进度条。
                    d.Charging = false;
                    d.ChargeFull = false;
                    d.ChargeEstimate = false;
                    d.ChargingKnown = false;
                    continue;
                }
                if (s == null) continue;

                int sys = d.Battery.HasValue ? d.Battery.Value : -1;
                int live = s.Level;

                // 不少 BLE 外设（含这只 Inphic In9）在插上充电线后，会把电量特征
                // 固定写成 100 当作「正在充电」的占位值。此时系统 HID 电量通道里
                // 留的才是插线前的真实读数，两者矛盾时以低值为准。
                bool sentinel = live >= 100 && sys >= 0 && sys < 95;

                if (sentinel)
                {
                    d.Battery = sys;            // 显示插线前的真实读数
                    d.BatteryRaw = sys;
                    d.Charging = true;          // 100 这个占位值本身就是充电信号
                    d.ChargeEstimate = true;    // 但设备此刻不上报准确电量
                    d.ChargeFull = false;
                }
                else
                {
                    if (live >= 0)
                    {
                        // 设备实时值优先：即使这一轮读取失败，也用上一次成功读到的实时值，
                        // 不去回退系统缓存（那个值可能停留在几十分钟前）。
                        d.Battery = live;
                        d.BatteryRaw = live;
                        d.BatteryUpdated = s.LevelAt != DateTime.MinValue ? s.LevelAt : s.At;
                        d.BatteryLive = true;
                    }
                    d.Charging = s.Charging;
                    d.ChargingKnown = s.Known;
                    d.ChargeFull = s.Full;
                }
                if (Demo.ForceCharge && d.Battery.HasValue && d.Connected)
                {
                    // 仅界面自检：造一个「87% 正在充电」的样子
                    d.Battery = 87;
                    d.Charging = true;
                    d.ChargeFull = false;
                }
            }
        }

        /// <summary>从 bthprops 读连接 / 配对状态，这是唯一可靠的"已连接"判断。</summary>
        private void ScanRadio(Dictionary<string, BtDevice> map,
            Dictionary<string, Native.BLUETOOTH_DEVICE_INFO> infos)
        {
            IntPtr radio, find = IntPtr.Zero;
            Native.BLUETOOTH_FIND_RADIO_PARAMS frp = Native.BLUETOOTH_FIND_RADIO_PARAMS.Create();
            find = Native.BluetoothFindFirstRadio(ref frp, out radio);
            if (find == IntPtr.Zero)
            {
                HasRadio = false;
                RadioName = "";
                if (string.IsNullOrEmpty(LastError)) LastError = "未检测到蓝牙适配器";
                return;
            }

            HasRadio = true;
            try
            {
                Native.BLUETOOTH_RADIO_INFO ri = Native.BLUETOOTH_RADIO_INFO.Create();
                if (Native.BluetoothGetRadioInfo(radio, ref ri) == 0)
                    RadioName = ri.szName;

                Native.BLUETOOTH_DEVICE_SEARCH_PARAMS sp = Native.BLUETOOTH_DEVICE_SEARCH_PARAMS.Create();
                sp.fReturnAuthenticated = 1;
                sp.fReturnRemembered = 1;
                sp.fReturnConnected = 1;
                sp.fReturnUnknown = 0;
                sp.fIssueInquiry = 0;
                sp.cTimeoutMultiplier = 0;
                sp.hRadio = radio;

                Native.BLUETOOTH_DEVICE_INFO info = Native.BLUETOOTH_DEVICE_INFO.Create();
                IntPtr hFind = Native.BluetoothFindFirstDevice(ref sp, ref info);
                if (hFind == IntPtr.Zero) return;
                try
                {
                    int guard = 0;
                    while (guard++ < 256)
                    {
                        string addr = Native.FormatAddress(info.Address.ullLong);
                        if (!string.IsNullOrEmpty(addr) && addr != "00:00:00:00:00:00")
                        {
                            BtDevice d;
                            if (!map.TryGetValue(addr, out d))
                            {
                                d = new BtDevice();
                                d.Address = addr;
                                map[addr] = d;
                            }
                            d.Connected = info.fConnected != 0;
                            d.Remembered = info.fRemembered != 0;
                            d.HasRadioInfo = true;
                            if (d.Link == LinkKind.Unknown) d.Link = LinkKind.BluetoothClassic;
                            d.Authenticated = info.fAuthenticated != 0;
                            d.ClassOfDevice = info.ulClassofDevice;
                            d.LastSeen = info.stLastSeen.ToDateTime();
                            d.LastUsed = info.stLastUsed.ToDateTime();
                            if (!string.IsNullOrEmpty(info.szName) &&
                                (string.IsNullOrEmpty(d.Name) || IsGenericName(d.Name)))
                                d.Name = info.szName;
                            infos[addr] = info;
                        }
                        info.dwSize = Marshal.SizeOf(typeof(Native.BLUETOOTH_DEVICE_INFO));
                        if (!Native.BluetoothFindNextDevice(hFind, ref info)) break;
                    }
                }
                finally
                {
                    Native.BluetoothFindDeviceClose(hFind);
                }
            }
            finally
            {
                Native.BluetoothFindRadioClose(find);
                Native.CloseHandle(radio);
            }
        }

        /// <summary>补全图标类型等派生字段。</summary>
        public static void Complete(BtDevice d)
        {
            d.Kind = BtDevice.GuessKind(d.Name, d.ClassOfDevice);
            if (d.Link == LinkKind.Unknown && !string.IsNullOrEmpty(d.Address))
                d.Link = d.IsBle ? LinkKind.BluetoothLe : LinkKind.BluetoothClassic;
        }

        private static string GetRegString(IntPtr set, ref Native.SP_DEVINFO_DATA did, int prop)
        {
            byte[] buf = new byte[1024];
            uint type, need;
            if (Native.SetupDiGetDeviceRegistryPropertyW(set, ref did, prop, out type, buf, (uint)buf.Length, out need))
                return Encoding.Unicode.GetString(buf, 0, (int)need).TrimEnd('\0');
            return null;
        }

        private static int GetBattery(IntPtr set, ref Native.SP_DEVINFO_DATA did)
        {
            byte[] buf = new byte[16];
            Native.PropertyKey key = Native.PKEY_BT_BATTERY;
            uint type, need;
            if (Native.SetupDiGetDevicePropertyW(set, ref did, ref key, out type, buf, (uint)buf.Length, out need, 0))
            {
                if (type == Native.DEVPROP_TYPE_BYTE && need >= 1) return buf[0];
                if (type == 0x00000005 && need >= 2) return BitConverter.ToUInt16(buf, 0);   // UINT16
                if (type == 0x00000007 && need >= 4) return (int)BitConverter.ToUInt32(buf, 0); // UINT32
                if (need == 1) return buf[0];
            }
            return -1;
        }

        /// <summary>设备节点下是否有子设备。BLE HID 外设在线的直接证据：
        /// 真正连上时系统挂出 GATT/HID 子节点，断开即移除。走 cfgmgr32 的子节点遍历。</summary>
        private static bool HasPresentChildren(IntPtr set, ref Native.SP_DEVINFO_DATA did)
        {
            int child;
            return did.DevInst != 0 && Native.CM_Get_Child(out child, did.DevInst, 0) == 0 && child != 0;
        }

        public const uint DN_HAS_PROBLEM = 0x00000400;
        public const uint CM_PROB_DISABLED = 0x00000016;   // 22

        /// <summary>节点是否被禁用（CM_PROB_DISABLED）。</summary>
        public static bool IsDisabled(int devInst)
        {
            if (devInst == 0) return false;
            uint status, problem;
            if (Native.CM_Get_DevNode_Status(out status, out problem, devInst, 0) != 0) return false;
            return (status & DN_HAS_PROBLEM) != 0 && problem == CM_PROB_DISABLED;
        }

        /// <summary>BTHENUM\DEV_XXXX / BTHLE\DEV_XXXX 才是外设本身。</summary>
        private static string AddressFromInstanceId(string inst)
        {
            if (inst == null) return null;
            int idx = inst.IndexOf("DEV_", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            // 只接受实例 ID 第一段直接以 DEV_ 开头（BTHENUM\DEV_... / BTHLE\DEV_...）
            int slash = inst.IndexOf('\\');
            if (slash < 0 || idx != slash + 1) return null;
            if (idx + 4 + 12 > inst.Length) return null;
            string hex = inst.Substring(idx + 4, 12);
            ulong v;
            if (!ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out v)) return null;
            return Native.FormatAddress(v);
        }

        // ---------------------------------------------------------------- 变化检测

        public DeviceChanges Compare(List<BtDevice> now)
        {
            DeviceChanges c = new DeviceChanges();
            for (int i = 0; i < now.Count; i++)
            {
                BtDevice n = now[i];
                BtDevice old = BtDevice.FindByKey(_prev, n.Key);
                if (old == null) { c.Added.Add(n); continue; }
                if (n.Connected != old.Connected)
                {
                    if (n.Connected) c.Connected.Add(n); else c.Disconnected.Add(n);
                }
                if (n.Battery != old.Battery && n.Battery.HasValue) c.BatteryChanged.Add(n);
            }
            for (int i = 0; i < _prev.Count; i++)
            {
                if (BtDevice.FindByKey(now, _prev[i].Key) == null) c.Removed.Add(_prev[i]);
            }
            return c;
        }

        private List<BtDevice> _prev = new List<BtDevice>();

        public void CommitSnapshot(List<BtDevice> now)
        {
            _prev = new List<BtDevice>();
            for (int i = 0; i < now.Count; i++) _prev.Add(now[i].Clone());
        }

        // ---------------------------------------------------------------- 控制

        /// <summary>尝试连接：对设备已安装的服务逐个启用，多数设备会因此被唤醒。</summary>
        public bool TryConnect(BtDevice dev, out string error)
        {
            return SetServices(dev, true, out error);
        }

        /// <summary>尝试断开：把已安装服务禁用，Windows 随即释放链路。</summary>
        public bool TryDisconnect(BtDevice dev, out string error)
        {
            return SetServices(dev, false, out error);
        }

        /// <summary>
        /// BLE 设备的「连接 / 断开」：本质是启用 / 禁用系统设备节点，
        /// 这是唯一能让 BLE 外设真正断开（并可以再连回来）的途径。
        /// </summary>
        public bool ToggleBleLink(BtDevice dev, bool enable, out string error)
        {
            error = null;
            if (!Pnp.SetEnabled(dev.InstanceId, enable, out error)) return false;
            // 丢掉缓存的协议栈实例：下次查询用全新会话，拿到切换后的真实链路状态
            BleLink.Drop(dev.Address);
            // 给系统一点时间重新枚举 / 回收链路
            Thread.Sleep(enable ? 1500 : 1200);
            BleLink.Drop(dev.Address);
            return true;
        }

        private bool SetServices(BtDevice dev, bool enable, out string error)
        {
            error = null;
            if (dev.IsBle)
            {
                error = "低功耗设备请走 ToggleBleLink";
                return false;
            }
            IntPtr radio, find = IntPtr.Zero;
            Native.BLUETOOTH_FIND_RADIO_PARAMS frp = Native.BLUETOOTH_FIND_RADIO_PARAMS.Create();
            find = Native.BluetoothFindFirstRadio(ref frp, out radio);
            if (find == IntPtr.Zero) { error = "未检测到蓝牙适配器"; return false; }

            try
            {
                Native.BLUETOOTH_DEVICE_INFO info;
                if (!_infos.TryGetValue(dev.Address, out info))
                {
                    info = Native.BLUETOOTH_DEVICE_INFO.Create();
                    info.Address.ullLong = Native.ParseAddressLong(dev.Address);
                    info.dwSize = Marshal.SizeOf(typeof(Native.BLUETOOTH_DEVICE_INFO));
                    if (Native.BluetoothGetDeviceInfo(radio, ref info) != 0)
                    {
                        error = "系统中找不到该设备（可能已取消配对）";
                        return false;
                    }
                }
                info.dwSize = Marshal.SizeOf(typeof(Native.BLUETOOTH_DEVICE_INFO));

                uint count = 32;
                IntPtr buf = Marshal.AllocHGlobal((int)count * 16);
                try
                {
                    uint r = Native.BluetoothEnumerateInstalledServices(radio, ref info, ref count, buf);
                    if (r != 0) { error = "无法读取设备服务列表（错误 " + r + "）"; return false; }
                    if (count == 0) { error = "该设备没有可用的蓝牙服务"; return false; }

                    uint flags = enable ? Native.BLUETOOTH_SERVICE_ENABLE : Native.BLUETOOTH_SERVICE_DISABLE;
                    uint last = 0;
                    for (int i = 0; i < count; i++)
                    {
                        IntPtr p = new IntPtr(buf.ToInt64() + i * 16);
                        Guid g = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
                        uint rr = Native.BluetoothSetServiceState(radio, ref info, ref g, flags);
                        if (rr != 0) last = rr;
                    }
                    if (last != 0)
                    {
                        error = "操作部分失败（错误 " + last + "），可能需要以管理员身份运行";
                        return false;
                    }
                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            finally
            {
                Native.BluetoothFindRadioClose(find);
                Native.CloseHandle(radio);
            }
        }

        /// <summary>解除配对（= Windows 设置里"删除设备"）。</summary>
        public bool TryUnpair(BtDevice dev, out string error)
        {
            error = null;
            Native.BLUETOOTH_ADDRESS addr = new Native.BLUETOOTH_ADDRESS();
            addr.ullLong = Native.ParseAddressLong(dev.Address);
            uint r = Native.BluetoothRemoveDevice(ref addr);
            if (r != 0)
            {
                error = r == 5 ? "需要管理员权限才能删除设备" : "删除失败（错误 " + r + "）";
                return false;
            }
            return true;
        }
    }
}
