using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Foundation;
using Windows.Storage.Streams;

namespace BlueDevice
{
    /// <summary>一次 GATT 电池采样的结果。</summary>
    public class ChargeSample
    {
        public int Level = -1;              // 0..100，-1 = 没读到（保留上一次成功读到的值）
        public DateTime LevelAt = DateTime.MinValue;   // 上一次成功读到电量的时间
        public bool Charging;               // 正在充电
        public bool Known;                  // true = 设备自己上报的充电标志
        public bool Full;                   // 已充满
        public string Vendor = "";          // 厂商私有特征的原始字节（诊断用）
        public string Extra = "";           // 其它特征的原值（诊断用）
        public DateTime At = DateTime.MinValue;
        public DateTime LastRise = DateTime.MinValue;
        public DateTime FullAt = DateTime.MinValue;
        public int RiseBase = -1;           // 最近低点基准：单次 +1 是噪声，累计比它高 ≥2 点才是充电证据
    }

    /// <summary>
    /// 通过 GATT 电池服务（0x180F / 0x2A19）读实时电量，并据此判断充电状态。
    ///
    /// 背景：Windows 只在 PnP 属性里给出一个缓存电量（DEVPKEY_Bluetooth_BatteryLevel），
    /// 既没有刷新机制，也没有充电标志；AEP 里的 System.Devices.BatteryPlusCharging 对蓝牙外设
    /// 一律为 null。能拿到实时数据的唯一途径是直接读外设的 GATT 电池服务。
    ///
    /// 充电状态的判定顺序：
    ///   1) 设备自报（0x2BED Battery Level Status 的 Power State 位。键盘等设备充电时
    ///      电量可能长时间不动，只有自报才抓得到；自报值不会被下面的推断覆盖）；
    ///   2) 电量上涨 → 判定为充电中（无线鼠标充电时通常每分钟涨 1% 以上）。
    ///      要求「一步涨 ≥2」或「累计比最近低点高 ≥2」——单次 +1 是设备电量的
    ///      ±1 测量抖动，不算证据，否则没充电也会误显 ⚡；
    ///   3) 电量下降 / 6 分钟不涨 → 取消充电状态（拔线后电量持平，不能挂太久）。
    /// 因为「满电静置」和「充满后插着线」在数据上完全一样，100% 时会先标「充电中」，
    /// 静置数分钟后改标「已充满」。
    /// </summary>
    internal static class Gatt
    {
        private static readonly Guid UuidBatteryLevel = new Guid("00002a19-0000-1000-8000-00805f9b34fb");
        private static readonly Guid UuidBatteryLevelStatus = new Guid("00002bed-0000-1000-8000-00805f9b34fb");

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, string> _svcIds =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);          // MAC → 服务接口 ID
        private static readonly Dictionary<string, string> _vendorIds =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);          // MAC → 厂商私有服务接口 ID
        private static readonly Dictionary<string, ChargeSample> _cache =
            new Dictionary<string, ChargeSample>(StringComparer.OrdinalIgnoreCase);    // MAC → 最近采样
        private static readonly Dictionary<string, Sub> _subs =
            new Dictionary<string, Sub>(StringComparer.OrdinalIgnoreCase);             // MAC → 推送订阅
        private static readonly Dictionary<string, DateTime> _noPush =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);        // MAC → 上次确认"不支持推送"的时间
        private static readonly List<string> _whitelist = new List<string>();          // 只用推送的设备（空 = 全部自动）
        private static readonly Dictionary<string, bool> _caps =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);             // MAC → 是否支持推送
        private static readonly Dictionary<string, DateTime> _verifyAt =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);        // MAC → 上次复核读取时间（订阅设备兜底）

        /// <summary>订阅设备的复核读取间隔（秒）。充电时设备往往静默改特征值不发通知，
        /// 需要低频主动读来发现「开始充电 / 已充满」。</summary>
        private const int VerifySeconds = 30;

        private static readonly ManualResetEvent Wake = new ManualResetEvent(false);
        private static volatile bool _started;
        private static int _svcLogged = -1;

        /// <summary>轮询间隔（秒）。</summary>
        public static int IntervalSeconds = 15;
        /// <summary>手动指定轮询间隔（2~300 秒）；0 = 自动（跟着面板刷新间隔，限制在 5~10 秒）。</summary>
        public static int PollSeconds = 0;
        /// <summary>总开关。</summary>
        public static bool Enabled = true;

        /// <summary>
        /// 用 GATT 推送（CCCD Notify）代替轮询：设备电量一变就主动上报，
        /// 插拔充电线这种突变能在 1~2 秒内反映出来。不支持推送的设备自动退回轮询。
        /// </summary>
        public static bool Notify = true;

        /// <summary>当前还活着的推送订阅数（诊断用）。</summary>
        public static int LiveSubs { get { lock (Gate) return _subs.Count; } }

        /// <summary>采样结果变化时触发（后台线程）。</summary>
        public static event EventHandler Updated;

        // ---------------------------------------------------------------- 对外

        public static ChargeSample Get(string address)
        {
            string k = Key(address);
            if (k.Length != 12) return null;
            lock (Gate)
            {
                ChargeSample s;
                return _cache.TryGetValue(k, out s) ? s : null;
            }
        }

        public static void Start()
        {
            if (_started) return;
            _started = true;
            try
            {
                Thread t = new Thread(Loop);
                t.IsBackground = true;
                t.Name = "GattPoller";
                try { t.SetApartmentState(ApartmentState.MTA); } catch { }
                t.Start();
            }
            catch (Exception ex)
            {
                _started = false;
                Log.Write("GATT 线程启动失败：" + ex.Message);
            }
        }

        /// <summary>当前登记到的「电池服务节点」（诊断用）。</summary>
        public static List<KeyValuePair<string, string>> Services()
        {
            lock (Gate) return new List<KeyValuePair<string, string>>(_svcIds);
        }

        /// <summary>同步读一次（诊断 / 手动刷新用）。</summary>
        public static ChargeSample ReadNow(string address)
        {
            string k = Key(address), id = null;
            lock (Gate) { if (!_svcIds.TryGetValue(k, out id)) return null; }
            return ReadOne(k, id);
        }

        /// <summary>诊断用：读一次并走完整的 Store 判定（真实推断路径），返回判定后的采样。</summary>
        public static ChargeSample ReadAndStore(string address)
        {
            string k = Key(address), id = null;
            lock (Gate) { if (!_svcIds.TryGetValue(k, out id)) return null; }
            ChargeSample s = ReadOne(k, id);
            if (s == null) return null;
            Store(k, s);
            return Get(address);
        }

        /// <summary>立刻跑一轮（连接成功、用户手动刷新时调用）。</summary>
        public static void Kick()
        {
            try { Wake.Set(); } catch { }
        }

        /// <summary>
        /// 设置推送白名单：名单非空时，只有名单里的设备订阅推送，其余一律轮询；
        /// 名单为空 = 自动（支持推送的设备都订阅）。
        /// </summary>
        public static void SetWhitelist(IEnumerable<string> addresses)
        {
            List<string> drop = new List<string>();
            lock (Gate)
            {
                _whitelist.Clear();
                if (addresses != null)
                    foreach (string a in addresses)
                    {
                        string k = Key(a);
                        if (k.Length == 12 && !_whitelist.Contains(k)) _whitelist.Add(k);
                    }
                foreach (string mac in _subs.Keys)
                    if (!Allowed(mac)) drop.Add(mac);
            }
            for (int i = 0; i < drop.Count; i++) DropSub(drop[i], "已移出推送白名单");
            Kick();
        }

        /// <summary>名单为空 = 全部允许；否则只允许名单内的设备。</summary>
        private static bool Allowed(string mac)
        {
            lock (Gate)
            {
                if (_whitelist.Count == 0) return true;
                return _whitelist.Contains(mac);
            }
        }

        /// <summary>白名单里是否有这台设备（界面标状态用）。</summary>
        public static bool InWhitelist(string address)
        {
            string k = Key(address);
            lock (Gate) return _whitelist.Contains(k);
        }

        /// <summary>已探测到的推送能力：true 支持 / false 不支持 / null 还没探测过。</summary>
        public static bool? Capability(string address)
        {
            string k = Key(address);
            lock (Gate)
            {
                bool v;
                return _caps.TryGetValue(k, out v) ? (bool?)v : null;
            }
        }

        /// <summary>
        /// 主动探测一台设备支不支持推送（不订阅、只读特征属性）。
        /// 界面里"自动检测"用的就是它；结果会缓存，订阅时也会顺带写入。
        /// </summary>
        public static bool? ProbeNotify(string address)
        {
            string k = Key(address), id = null;
            lock (Gate) { if (!_svcIds.TryGetValue(k, out id)) return null; }
            if (id == null) return null;

            GattDeviceService svc;
            GattCharacteristic ch;
            bool canNotify;
            try
            {
                if (!TryFindBattery(id, out svc, out ch, out canNotify)) return null;
            }
            catch { return null; }
            finally { }

            try { if (svc != null) svc.Dispose(); } catch { }
            lock (Gate) _caps[k] = canNotify;
            return canNotify;
        }

        /// <summary>
        /// 按面板的刷新间隔推导采样周期。没订阅推送的设备全靠这个周期去读，
        /// 所以既不能太慢（看不出电量在涨），也不能跟着面板的 120 秒走。
        /// </summary>
        public static void SetRefresh(int refreshSeconds)
        {
            IntervalSeconds = PollSeconds > 0
                ? Math.Max(2, Math.Min(PollSeconds, 300))
                : Math.Max(5, Math.Min(refreshSeconds, 10));
        }

        /// <summary>
        /// 登记每台设备的「电池服务」设备接口路径。由 BtService 在 PnP 枚举时顺带收集，
        /// 这样不用再做一次设备枚举（FindAllAsync 对蓝牙要等 30 秒，不可用）。
        /// </summary>
        public static void SetServices(Dictionary<string, string> map)
        {
            int n;
            lock (Gate)
            {
                _svcIds.Clear();
                if (map != null)
                    foreach (KeyValuePair<string, string> kv in map)
                    {
                        string k = Key(kv.Key);
                        if (k.Length == 12) _svcIds[k] = kv.Value;
                    }
                n = _svcIds.Count;
            }
            if (n != _svcLogged)
            {
                _svcLogged = n;
                StringBuilder ids = new StringBuilder();
                lock (Gate)
                {
                    foreach (string k in _svcIds.Keys)
                    {
                        if (ids.Length > 0) ids.Append(",");
                        ids.Append(k);
                    }
                }
                Log.Write("GATT 电池服务节点：" + n + " 个 [" + ids + "]");
            }
        }

        /// <summary>
        /// 把 BTHLEDEVICE\{0000180F-...}\8&amp;... 这样的实例 ID 换成设备接口路径：
        /// \\?\bthledevice#{0000180f-...}#8&amp;...#{6e3bb679-4372-40c8-9eaa-4509df260cd8}
        /// </summary>
        public static string InterfacePath(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            if (instanceId.IndexOf("{0000180F", StringComparison.OrdinalIgnoreCase) < 0) return null;
            return ServicePath(instanceId);
        }

        /// <summary>任意 GATT 服务节点的实例 ID → 设备接口路径。</summary>
        public static string ServicePath(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return null;
            if (!instanceId.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase)) return null;
            if (instanceId.IndexOf('{') < 0) return null;
            string s = instanceId.ToLowerInvariant().Replace('\\', '#');
            return "\\\\?\\" + s + "#{6e3bb679-4372-40c8-9eaa-4509df260cd8}";
        }

        /// <summary>登记厂商私有服务节点（0x1912 / 0x10203-... 这类非标准服务）。</summary>
        public static void SetVendor(Dictionary<string, string> map)
        {
            lock (Gate)
            {
                _vendorIds.Clear();
                if (map != null)
                    foreach (KeyValuePair<string, string> kv in map)
                    {
                        string k = Key(kv.Key);
                        if (k.Length == 12) _vendorIds[k] = kv.Value;
                    }
            }
        }

        /// <summary>把某台设备所有私有服务特征的原值 dump 出来（诊断用）。</summary>
        public static string DumpVendor(string address)
        {
            string k = Key(address), id = null;
            lock (Gate) { if (!_vendorIds.TryGetValue(k, out id)) return "(没有私有服务节点)"; }

            GattDeviceService svc = null;
            StringBuilder sb = new StringBuilder();
            try
            {
                svc = Wait(GattDeviceService.FromIdAsync(id), 6000);
                if (svc == null) return "(打不开服务)";
                GattCharacteristicsResult cr = Wait(svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached), 5000);
                if (cr == null || cr.Status != GattCommunicationStatus.Success || cr.Characteristics == null)
                    return "(枚举特征失败 " + (cr == null ? "null" : cr.Status.ToString()) + ")";
                foreach (GattCharacteristic c in cr.Characteristics)
                {
                    string v = "read-fail";
                    try
                    {
                        GattReadResult rr = Wait(c.ReadValueAsync(BluetoothCacheMode.Uncached), 3000);
                        if (rr != null && rr.Status == GattCommunicationStatus.Success)
                        {
                            byte[] b = Bytes(rr.Value);
                            v = b == null ? "-" : BitConverter.ToString(b);
                        }
                    }
                    catch { }
                    sb.AppendLine("    " + c.Uuid + "  props=" + c.CharacteristicProperties + "  val=" + v);
                }
            }
            catch (Exception ex) { sb.AppendLine("    <err " + ex.Message + ">"); }
            finally { if (svc != null) try { svc.Dispose(); } catch { } }
            return sb.ToString();
        }

        /// <summary>
        /// 诊断用：枚举设备（filter = 12 位 MAC，空 = 全部）在 PnP 里的**全部** GATT 服务节点
        /// （不限 180F / 1912），逐个打开并 dump 每个特征的 UUID / 属性 / 当前值。
        /// 回答「这台设备到底把充电状态放在哪个特征里」。顺带把电池服务路径并进轮询登记表。
        /// </summary>
        public static string DumpAllServices(string filter)
        {
            StringBuilder sb = new StringBuilder();
            Guid cls = Native.GUID_DEVCLASS_BLUETOOTH;
            IntPtr set = Native.SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return "(SetupAPI 打不开蓝牙设备集)" + Environment.NewLine;

            Dictionary<string, string> batPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                for (int i = 0; i < 512; i++)
                {
                    Native.SP_DEVINFO_DATA did = Native.SP_DEVINFO_DATA.Create();
                    if (!Native.SetupDiEnumDeviceInfo(set, i, ref did)) break;
                    StringBuilder idb = new StringBuilder(512);
                    int need;
                    if (!Native.SetupDiGetDeviceInstanceIdW(set, ref did, idb, 512, out need)) continue;
                    string inst = idb.ToString();
                    if (!inst.StartsWith("BTHLEDEVICE\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(filter) && inst.ToUpperInvariant().IndexOf(filter) < 0) continue;

                    string path = ServicePath(inst);
                    sb.AppendLine("服务节点 " + inst);
                    sb.AppendLine("  path " + (path == null ? "(null)" : path));
                    if (path == null) continue;

                    if (inst.IndexOf("{0000180F", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string hex = ExtractHexMac(inst);
                        if (hex != null) batPaths[hex] = path;
                    }

                    try
                    {
                        GattDeviceService svc = Wait(GattDeviceService.FromIdAsync(path), 8000);
                        if (svc == null) { sb.AppendLine("  (打不开服务，设备未连接？)"); continue; }
                        GattCharacteristicsResult cr = Wait(svc.GetCharacteristicsAsync(BluetoothCacheMode.Uncached), 5000);
                        if (cr == null || cr.Status != GattCommunicationStatus.Success || cr.Characteristics == null)
                        {
                            sb.AppendLine("  (枚举特征失败 " + (cr == null ? "timeout" : cr.Status.ToString()) + ")");
                            try { svc.Dispose(); } catch { }
                            continue;
                        }
                        foreach (GattCharacteristic c in cr.Characteristics)
                        {
                            string hexVal;
                            try
                            {
                                GattReadResult rr = Wait(c.ReadValueAsync(BluetoothCacheMode.Uncached), 2500);
                                if (rr != null && rr.Status == GattCommunicationStatus.Success)
                                {
                                    byte[] b = Bytes(rr.Value);
                                    hexVal = b == null ? "-" : BitConverter.ToString(b);
                                }
                                else hexVal = "(read " + (rr == null ? "timeout" : rr.Status.ToString()) + ")";
                            }
                            catch (Exception ex) { hexVal = "(ex " + ex.Message + ")"; }
                            sb.AppendLine("  char " + c.Uuid + "  props=" + c.CharacteristicProperties + "  value=" + hexVal);
                        }
                        try { svc.Dispose(); } catch { }
                    }
                    catch (Exception ex) { sb.AppendLine("  (异常 " + ex.Message + ")"); }
                }
            }
            finally
            {
                Native.SetupDiDestroyDeviceInfoList(set);
                lock (Gate)
                {
                    foreach (KeyValuePair<string, string> kv in batPaths)
                    {
                        string k = Key(kv.Key);
                        if (k.Length == 12) _svcIds[k] = kv.Value;
                    }
                }
            }
            return sb.ToString();
        }

        /// <summary>从服务实例 ID 里抽出 12 位 MAC 十六进制（大写）：…_DEV_…_AABBCCDDEEFF\8&amp;… 。</summary>
        private static string ExtractHexMac(string inst)
        {
            int p1 = inst.IndexOf('\\');
            int p2 = p1 < 0 ? -1 : inst.IndexOf('\\', p1 + 1);
            if (p1 < 0 || p2 <= p1) return null;
            string seg = inst.Substring(p1 + 1, p2 - p1 - 1);
            StringBuilder sb = new StringBuilder(12);
            for (int c = seg.Length - 1; c >= 0 && sb.Length < 12; c--)
            {
                char ch = seg[c];
                if (Uri.IsHexDigit(ch)) sb.Insert(0, char.ToUpperInvariant(ch));
                else if (sb.Length > 0) break;
            }
            return sb.Length == 12 ? sb.ToString() : null;
        }

        /// <summary>设备已经不需要跟踪了（解除配对等）。</summary>
        public static void Forget(string address)
        {
            string k = Key(address);
            DropSub(k, "设备已从列表移除");
            DropReader(k);
            lock (Gate)
            {
                _cache.Remove(k);
                _svcIds.Remove(k);
                _vendorIds.Remove(k);
                _noPush.Remove(k);
                _caps.Remove(k);
            }
        }

        // ---------------------------------------------------------------- 推送

        /// <summary>
        /// 一台设备的推送订阅：保持 GattDeviceService 不释放，CCCD 打开后
        /// 设备每次电量变化（多数鼠标每 2 秒推一次）都会回调到这里。
        /// </summary>
        private sealed class Sub
        {
            public string Mac;
            public GattDeviceService Svc;
            public GattCharacteristic Ch;
            public DateTime At = DateTime.Now;          // 建立订阅的时间
            public DateTime LastPush = DateTime.MinValue;
            public int Pushes;

            public void Attach() { try { Ch.ValueChanged += OnValue; } catch { } }
            public void Detach() { try { Ch.ValueChanged -= OnValue; } catch { } }

            private void OnValue(GattCharacteristic sender, GattValueChangedEventArgs args)
            {
                try
                {
                    byte[] b = Bytes(args.CharacteristicValue);
                    if (b == null || b.Length < 1) return;
                    LastPush = DateTime.Now;
                    Pushes++;

                    ChargeSample s = new ChargeSample();
                    s.Level = b[0];
                    s.LevelAt = s.At = LastPush;

                    ChargeSample old = Get(Mac);
                    if (old != null && old.Level >= 0 && old.Level != s.Level)
                        Log.Write("推送 " + Mac + " 电量变化 " + old.Level + " → " + s.Level
                            + "  @" + LastPush.ToString("HH:mm:ss.fff"));

                    if (Store(Mac, s)) Fire();
                }
                catch (Exception ex)
                {
                    Log.Write("GATT 推送回调异常（" + Mac + "）：" + ex.Message);
                }
            }
        }

        /// <summary>打开电池服务并找到 0x2A19；canNotify = 支持 Notify / Indicate。</summary>
        private static bool TryFindBattery(string svcId, out GattDeviceService svc,
            out GattCharacteristic ch, out bool canNotify)
        {
            svc = null; ch = null; canNotify = false;
            GattDeviceService s = Wait(GattDeviceService.FromIdAsync(svcId), 8000);
            if (s == null) return false;

            GattCharacteristicsResult cr = Wait(s.GetCharacteristicsAsync(BluetoothCacheMode.Uncached), 5000);
            if (cr == null || cr.Status != GattCommunicationStatus.Success || cr.Characteristics == null)
            {
                try { s.Dispose(); } catch { }
                return false;
            }
            foreach (GattCharacteristic c in cr.Characteristics)
            {
                if (c.Uuid != UuidBatteryLevel) continue;
                GattCharacteristicProperties p = c.CharacteristicProperties;
                canNotify = (p & GattCharacteristicProperties.Notify) != 0 ||
                            (p & GattCharacteristicProperties.Indicate) != 0;
                svc = s; ch = c;
                return true;
            }
            try { s.Dispose(); } catch { }
            return false;
        }

        /// <summary>给一台设备建立推送订阅；不支持推送则返回 false（由调用方退回轮询）。</summary>
        private static bool EnsureSub(string mac, string svcId)
        {
            lock (Gate) { if (_subs.ContainsKey(mac)) return true; }

            GattDeviceService svc;
            GattCharacteristic ch;
            bool canNotify;
            try
            {
                if (!TryFindBattery(svcId, out svc, out ch, out canNotify))
                    return false;                  // 服务都打不开，先按"暂不支持"处理
            }
            catch (Exception ex)
            {
                Log.Write("建立推送订阅失败（" + mac + "）：" + ex.Message);
                return false;
            }

            lock (Gate) _caps[mac] = canNotify;
            if (!canNotify)
            {
                try { svc.Dispose(); } catch { }
                return false;                      // 只能读，老老实实轮询
            }

            GattClientCharacteristicConfigurationDescriptorValue v =
                (ch.CharacteristicProperties & GattCharacteristicProperties.Notify) != 0
                    ? GattClientCharacteristicConfigurationDescriptorValue.Notify
                    : GattClientCharacteristicConfigurationDescriptorValue.Indicate;

            try
            {
                GattCommunicationStatus st =
                    Wait(ch.WriteClientCharacteristicConfigurationDescriptorAsync(v), 4000);
                if (st != GattCommunicationStatus.Success)
                {
                    Log.Write("订阅推送失败（" + mac + "）：" + st);
                    try { svc.Dispose(); } catch { }
                    return false;
                }
            }
            catch (Exception ex)
            {
                Log.Write("订阅推送异常（" + mac + "）：" + ex.Message);
                try { svc.Dispose(); } catch { }
                return false;
            }

            Sub sub = new Sub();
            sub.Mac = mac;
            sub.Svc = svc;
            sub.Ch = ch;
            sub.Attach();
            lock (Gate) { _subs[mac] = sub; _noPush.Remove(mac); }
            Log.Write("已订阅电量推送：" + mac + "（" + v + "）");

            // 订阅成功时设备通常会立刻补一帧当前值；没补也不要紧，
            // 下一次电量变化照样会推过来。
            return true;
        }

        /// <summary>丢掉一台设备的订阅（断开 / 长时间没有推送）。</summary>
        private static void DropSub(string mac, string why)
        {
            Sub sub = null;
            lock (Gate)
            {
                if (_subs.TryGetValue(mac, out sub)) _subs.Remove(mac);
            }
            if (sub == null) return;
            sub.Detach();
            try
            {
                Wait(sub.Ch.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.None), 1500);
            }
            catch { }
            try { sub.Svc.Dispose(); } catch { }
            Log.Write("取消推送订阅：" + mac + "（" + why + "）");
        }

        /// <summary>清理已经没有心跳的订阅：设备睡眠 / 走远了，退回轮询探测。</summary>
        private static void PruneStale()
        {
            List<string> dead = new List<string>();
            DateTime now = DateTime.Now;
            lock (Gate)
            {
                foreach (Sub s in _subs.Values)
                {
                    DateTime last = s.LastPush == DateTime.MinValue ? s.At : s.LastPush;
                    // 从没推送过：一分钟还没动静就算失败（有的设备要等下一次变化）
                    // 推送过：给五分钟容差，之后退回轮询，避免一直干等
                    double limit = s.Pushes == 0 ? 60 : 300;
                    if ((now - last).TotalSeconds > limit) dead.Add(s.Mac);
                }
            }
            for (int i = 0; i < dead.Count; i++)
            {
                string mac = dead[i];
                Sub sub;
                bool never;
                lock (Gate) never = _subs.TryGetValue(mac, out sub) && sub.Pushes == 0;
                DropSub(mac, never ? "订阅后一直没有推送" : "五分钟没有推送");
                if (never) MarkNoPush(mac);
            }
        }

        /// <summary>这台设备现在值不值得再试一次订阅。</summary>
        private static bool CanTrySub(string mac)
        {
            lock (Gate)
            {
                DateTime t;
                if (!_noPush.TryGetValue(mac, out t)) return true;
                return (DateTime.Now - t).TotalMinutes > 10;   // 十分钟后再碰运气
            }
        }

        /// <summary>记下"这台设备不支持推送"；返回是否是第一次记。</summary>
        private static bool MarkNoPush(string mac)
        {
            lock (Gate)
            {
                bool had = _noPush.ContainsKey(mac);
                _noPush[mac] = DateTime.Now;
                return !had;
            }
        }

        // ---------------------------------------------------------------- 线程

        private static void Loop()
        {
            try { RoInitialize(1); } catch { }

            while (true)
            {
                try
                {
                    if (Enabled)
                    {
                        PruneStale();
                        PollAll();
                    }
                    else DropAllSubs();
                }
                catch (Exception ex) { Log.Write("GATT 轮询异常：" + ex.Message); }

                Wake.WaitOne(IntervalMs());
                Wake.Reset();
            }
        }

        /// <summary>
        /// 下一轮的等待时间：开了推送的设备靠回调，轮询只用来查连接态，可以慢一点；
        /// 没有推送的设备（或关掉推送时）才是真正的采样周期。
        /// </summary>
        private static int IntervalMs()
        {
            int sec = Notify ? Math.Max(2, IntervalSeconds) : Math.Max(5, IntervalSeconds);
            return sec * 1000;
        }

        private static void DropAllSubs()
        {
            List<string> all = new List<string>();
            lock (Gate) foreach (string k in _subs.Keys) all.Add(k);
            for (int i = 0; i < all.Count; i++) DropSub(all[i], "采样已关闭");
        }

        private static void PollAll()
        {
            List<KeyValuePair<string, string>> jobs = new List<KeyValuePair<string, string>>();
            lock (Gate)
                foreach (KeyValuePair<string, string> kv in _svcIds) jobs.Add(kv);

            bool changed = false;
            for (int i = 0; i < jobs.Count; i++)
            {
                string mac = jobs[i].Key;

                bool conn, paired;
                bool aepOk = Aep.TryGet(mac, out conn, out paired);
                // 与 UI 同一口径：AEP 说连着，或协议栈链路在线，都算已连接。
                // 只信 AEP 会把「AEP 恒报断开」的 BLE 键盘永远当离线、根本轮询不到。
                bool linkOn = false, linkKnown = false;
                BleLink.TryGet(mac, out linkOn, out linkKnown);
                if ((!aepOk || !conn) && !(linkKnown && linkOn))
                {
                    MarkOffline(mac);
                    DropSub(mac, "设备已断开");
                    continue;
                }

                bool hasSub;
                lock (Gate) hasSub = _subs.ContainsKey(mac);
                if (hasSub)
                {
                    // 低频复核读取：不少设备（含 Inphic In9）插上充电线后静默把
                    // 电量特征改成 100，不发任何通知——只靠推送会完全漏掉「开始充电」。
                    // 每 30 秒主动读一次兜底（后台线程单次读约 0.5s，成本可忽略）。
                    bool due;
                    lock (Gate)
                    {
                        DateTime last;
                        due = !_verifyAt.TryGetValue(mac, out last) ||
                              (DateTime.Now - last).TotalSeconds >= VerifySeconds;
                        if (due) _verifyAt[mac] = DateTime.Now;
                    }
                    if (due)
                    {
                        ChargeSample v = ReadOne(mac, jobs[i].Value);
                        if (v != null && v.Level >= 0)
                        {
                            ChargeSample old;
                            bool had;
                            lock (Gate) had = _cache.TryGetValue(mac, out old);
                            if (had && old.Level >= 0 && v.Level != old.Level)
                                Log.Write("复核读取 " + mac + " 电量变化 " + old.Level + " → " + v.Level);
                        }
                        if (v != null && Store(mac, v)) changed = true;
                    }
                    continue;          // 常规采样仍靠推送
                }

                if (Notify && Allowed(mac) && CanTrySub(mac))
                {
                    if (EnsureSub(mac, jobs[i].Value))
                    {
                        // 订阅成功后再读一次做种子值（顺便取私有特征），之后全靠推送
                        ChargeSample seed = ReadOne(mac, jobs[i].Value);
                        if (seed != null && Store(mac, seed)) changed = true;
                        continue;
                    }
                    // 记一笔，十分钟内不再重试；第一次发现时写日志，方便确认谁在轮询
                    if (MarkNoPush(mac))
                        Log.Write("该设备不支持电量推送，改用轮询：" + mac);
                }

                ChargeSample s = ReadOne(mac, jobs[i].Value);
                if (s == null) continue;
                if (Store(mac, s)) changed = true;
            }
            if (changed) Fire();
        }

        /// <summary>
        /// 读一台设备的电量（+ 私有特征）。失败返回 null。
        /// 设备服务与特征句柄按 MAC 缓存复用：每轮只发一次特征读取请求。
        /// （之前每次读都要重开服务 + 枚举全部特征 + 逐个读，一轮十几条 ATT 请求，
        /// 和 BLE 鼠标抢无线链路，是光标「一顿一冲」的另一个源头。）
        /// </summary>
        private static ChargeSample ReadOne(string mac, string svcId)
        {
            ReadCtx ctx = GetReader(mac, svcId);
            if (ctx == null) return null;
            try
            {
                ChargeSample s = new ChargeSample();
                s.At = DateTime.Now;

                // 常规采样只读电池特征（0x2A19）——一条 ATT 请求搞定
                GattReadResult rr = Wait(ctx.Bat.ReadValueAsync(BluetoothCacheMode.Uncached), 4000);
                if (rr == null || rr.Status != GattCommunicationStatus.Success)
                {
                    DropReader(mac);      // 句柄可能已失效，下次重开
                    return null;
                }
                byte[] b = Bytes(rr.Value);
                if (b != null && b.Length >= 1)
                {
                    s.Level = b[0];
                    s.LevelAt = s.At;
                }

                // 电池状态特征（0x2BED）：充电状态的权威来源。每轮都读（一条 ATT 请求）——
                // 键盘等设备充电时电量长时间不动，只读 0x2A19 会一直漏判「充电中」。
                if (ctx.BatStatus != null)
                {
                    GattReadResult br = Wait(ctx.BatStatus.ReadValueAsync(BluetoothCacheMode.Uncached), 2500);
                    if (br != null && br.Status == GattCommunicationStatus.Success)
                    {
                        byte[] bb = Bytes(br.Value);
                        s.Vendor = "2bed:" + (bb == null ? "-" : BitConverter.ToString(bb));
                        ParseBatteryStatus(s, bb);
                    }
                }

                // 其它特征只在本会话第一轮读一次留档（充电判定用不到，纯诊断信息）
                if (!ctx.ExtrasRead)
                {
                    ctx.ExtrasRead = true;
                    for (int i = 0; i < ctx.Extras.Count; i++)
                    {
                        GattCharacteristic c = ctx.Extras[i];
                        GattReadResult er = Wait(c.ReadValueAsync(BluetoothCacheMode.Uncached), 2500);
                        if (er == null || er.Status != GattCommunicationStatus.Success) continue;
                        byte[] eb = Bytes(er.Value);
                        string hex = eb == null ? "-" : BitConverter.ToString(eb);
                        s.Extra += (s.Extra.Length > 0 ? " " : "") + Short(c.Uuid.ToString()) + "=" + hex;
                    }
                }
                return s;
            }
            catch (Exception ex)
            {
                DropReader(mac);
                Log.Write("GATT 读取 " + mac + " 失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 解析 0x2BED Battery Level Status：Flags(1 字节) + Power State(2 字节，小端) + 可选字段。
        /// Power State 位段（GATT 规范补充）：
        ///   bit0 电池存在；bit1-2 有线电源连接（0 未连/1 已连/2 未知）；bit3-4 无线电源连接；
        ///   bit5-6 充电状态（0 未知/1 充电中/2 放电中/3 放电不活跃）。
        /// 设备明确上报（1/2/3）时置 Known，"未知"或数据不合法时返回 false（回退到涨跌推断）。
        /// 少数非标准实现只回 1 字节 0/1（或 ASCII '0'/'1'）表示是否充电，一并兼容。
        /// </summary>
        private static bool ParseBatteryStatus(ChargeSample s, byte[] b)
        {
            if (b == null || b.Length == 0) return false;

            if (b.Length == 1)
            {
                // 非标准实现：单字节表示是否充电
                if (b[0] == 1 || b[0] == (byte)'1')
                {
                    s.Known = true;
                    s.Charging = true;
                    s.Full = false;
                    return true;
                }
                if (b[0] == 0 || b[0] == (byte)'0')
                {
                    s.Known = true;
                    s.Charging = false;
                    s.Full = false;
                    return true;
                }
                return false;
            }

            if (b.Length < 3) return false;
            int power = b[1] | (b[2] << 8);          // Power State，小端
            int state = (power >> 5) & 0x03;         // 0 未知 1 充电中 2 放电中 3 放电不活跃
            if (state == 0) return false;            // 设备也不知道 → 回退推断

            s.Known = true;
            if (state == 1)
            {
                s.Charging = true;
                s.Full = false;
            }
            else
            {
                s.Charging = false;
                // 3 = 放电不活跃（闲置）：满电时即「已充满」；未满则只是没在充
                s.Full = state == 3 && s.Level >= 100;
            }
            return true;
        }

        /// <summary>轮询用的缓存句柄：服务 + 电池特征 + 电池状态特征 + 其它特征列表。</summary>
        private sealed class ReadCtx
        {
            public GattDeviceService Svc;
            public GattCharacteristic Bat;
            public GattCharacteristic BatStatus;    // 0x2BED，充电状态的权威来源
            public List<GattCharacteristic> Extras = new List<GattCharacteristic>();
            public bool ExtrasRead;
        }

        private static readonly Dictionary<string, ReadCtx> _readers =
            new Dictionary<string, ReadCtx>(StringComparer.OrdinalIgnoreCase);

        private static ReadCtx GetReader(string mac, string svcId)
        {
            lock (Gate)
            {
                ReadCtx c;
                if (_readers.TryGetValue(mac, out c)) return c;
            }
            try
            {
                GattDeviceService svc = Wait(GattDeviceService.FromIdAsync(svcId), 8000);
                if (svc == null) return null;
                GattCharacteristicsResult cr = Wait(svc.GetCharacteristicsAsync(BluetoothCacheMode.Cached), 5000);
                if (cr == null || cr.Status != GattCommunicationStatus.Success || cr.Characteristics == null)
                {
                    try { svc.Dispose(); } catch { }
                    return null;
                }
                ReadCtx ctx = new ReadCtx();
                ctx.Svc = svc;
                foreach (GattCharacteristic c in cr.Characteristics)
                {
                    if (c.Uuid == UuidBatteryLevel) ctx.Bat = c;
                    else if (c.Uuid == UuidBatteryLevelStatus) ctx.BatStatus = c;
                    else ctx.Extras.Add(c);
                }
                if (ctx.Bat == null)
                {
                    try { svc.Dispose(); } catch { }
                    return null;
                }

                // 顺带记录电量特征的推送能力（Notify / Indicate 属性免费拿到，
                // 不用单独探测）。界面「设备原因无法获取充电状态」提示用的就是它。
                GattCharacteristicProperties bp = ctx.Bat.CharacteristicProperties;
                bool canPush = (bp & GattCharacteristicProperties.Notify) != 0 ||
                               (bp & GattCharacteristicProperties.Indicate) != 0;

                lock (Gate)
                {
                    ReadCtx old;
                    if (_readers.TryGetValue(mac, out old))
                    {
                        try { svc.Dispose(); } catch { }   // 并发下复用先到的，后到的释放
                        ctx = old;
                    }
                    else _readers[mac] = ctx;
                    _caps[mac] = canPush;
                }
                return ctx;
            }
            catch (Exception ex)
            {
                Log.Write("GATT 打开服务 " + mac + " 失败：" + ex.Message);
                return null;
            }
        }

        private static void DropReader(string mac)
        {
            ReadCtx c = null;
            lock (Gate)
            {
                if (_readers.TryGetValue(mac, out c)) _readers.Remove(mac);
            }
            if (c == null) return;
            try { c.Svc.Dispose(); } catch { }
        }

        // ---------------------------------------------------------------- 推算

        /// <summary>写入采样并推算充电状态；返回是否有变化。</summary>
        private static bool Store(string mac, ChargeSample s)
        {
            bool changed = false;
            lock (Gate)
            {
                ChargeSample o;
                bool had = _cache.TryGetValue(mac, out o);

                // 设备自报（0x2BED）优先于「电量涨跌」推断：键盘等设备充电时电量
                // 可能长时间不动，推断会漏判；设备明确上报时不被推断覆盖。
                bool selfKnown = s.Known;
                bool selfCharging = s.Charging;
                bool selfFull = s.Full;

                if (had)
                {
                    s.Charging = o.Charging;
                    s.Known = o.Known;
                    s.Full = o.Full;
                    s.LastRise = o.LastRise;
                    s.FullAt = o.FullAt;
                    s.RiseBase = o.RiseBase;
                    s.Vendor = s.Vendor.Length > 0 ? s.Vendor : o.Vendor;

                    if (s.Level < 0)
                    {
                        // 这一轮没读到：沿用上一次成功读到的值，
                        // 避免界面在两次采样之间突然退回系统里的旧缓存值。
                        s.Level = o.Level;
                        s.LevelAt = o.LevelAt;
                    }
                }

                DateTime now = DateTime.Now;

                if (selfKnown)
                {
                    // 设备自己上报了充电状态：权威值，直接采用
                    if (!had || !o.Known || o.Charging != selfCharging || o.Full != selfFull)
                        changed = true;
                    s.Known = true;
                    s.Charging = selfCharging;
                    s.Full = selfFull;
                    s.LastRise = DateTime.MinValue;
                    s.FullAt = selfFull ? now : DateTime.MinValue;
                }
                else if (s.Level >= 0 && had && o.Level >= 0 && s.Level != o.Level)
                {
                    if (s.Level > o.Level)
                    {
                        int rise = s.Level - o.Level;
                        // 上次读数太旧（典型：键盘充电时 BLE 休眠断开，重连后才读到涨了的电量）
                        bool stale = o.LevelAt == DateTime.MinValue ||
                                     (now - o.LevelAt).TotalMinutes > 3;
                        int baseLv = s.RiseBase >= 0 ? s.RiseBase : o.Level;

                        if (!stale && rise > 10)
                        {
                            // 新鲜读数一下跳太多 = 设备刚醒来、上一笔是旧值，当重新取基准
                            s.Charging = false;
                            s.Full = false;
                            s.FullAt = DateTime.MinValue;
                            s.LastRise = DateTime.MinValue;
                            s.RiseBase = s.Level;
                        }
                        else if (rise >= 2 || s.Level >= baseLv + 2)
                        {
                            // 两条证据之一即判充电：一步涨 ≥2（断连间隙里的涨幅也算），
                            // 或累计比最近低点高 ≥2。单次 +1 不能判——实测设备电量有
                            // ±1 抖动（14ms 内 82→81→82），旧逻辑把噪声当充电，
                            // 置真后要挂到「20 分钟不涨」才清，于是没充电也一直显示 ⚡。
                            if (!s.Charging) changed = true;
                            s.Charging = true;
                            s.Full = false;
                            s.FullAt = DateTime.MinValue;
                            s.LastRise = now;
                        }
                        else if (s.Charging)
                        {
                            // 已在充电：单点涨幅算续期（慢充设备每 1~2 分钟才涨 1 点）
                            s.LastRise = now;
                        }
                        // 疑似噪声的单点上涨：不动充电标志、不抬高低点基准，
                        // 等累计到「低点 +2」再判充电
                    }
                    else
                    {
                        // 电量在掉，肯定没在充电；下跌即把低点基准重置为新读数
                        if (s.Charging) changed = true;
                        s.Charging = false;
                        s.Full = false;
                        s.FullAt = DateTime.MinValue;
                        s.LastRise = DateTime.MinValue;
                        s.RiseBase = s.Level;
                    }
                    changed = true;
                }

                if (!selfKnown)
                {
                    if (s.Charging && s.Level >= 100)
                    {
                        // 充满后电量不再变化：持续一小段时间就改标「已充满」
                        if (s.FullAt == DateTime.MinValue) s.FullAt = now;
                        else if ((now - s.FullAt).TotalMinutes > 3 && !s.Full)
                        {
                            s.Full = true;
                            s.Charging = false;      // 充满后不再叫"充电中"，改显示"已充满"
                            changed = true;
                        }
                    }

                    // 没涨也没满：一段时间不涨说明只是静置，不是在充电。
                    // 6 分钟（充电中实测每 1~2 分钟涨 1 点，6 分钟够几轮采样）——
                    // 旧版 20 分钟太钝：拔掉充电线后电量持平，⚡ 会残留 20 分钟，
                    // 看起来就像「没充电却显示充电」。
                    if (s.Charging && !s.Full && s.Level < 100 && s.LastRise != DateTime.MinValue &&
                        (now - s.LastRise).TotalMinutes > 6)
                    {
                        s.Charging = false;
                        s.RiseBase = s.Level;   // 重新取基准，避免旧低点让后续单点 +1 误判
                        changed = true;
                    }
                }

                _cache[mac] = s;
                if (!had)
                {
                    changed = true;
                    if (s.RiseBase < 0) s.RiseBase = s.Level;   // 首个采样即低点基准
                }
            }
            return changed;
        }

        /// <summary>
        /// 设备断开：清掉充电状态（含自报标志），**保留电量基准**——
        /// 键盘等设备常常「插线充电时 BLE 休眠断开」，涨幅都发生在断连间隙里；
        /// 重连后对比断前读数（涨幅明显 = 充过电）是这类设备唯一的充电信号。
        /// </summary>
        private static void MarkOffline(string mac)
        {
            lock (Gate)
            {
                ChargeSample o;
                if (!_cache.TryGetValue(mac, out o)) return;
                o.Charging = false;
                o.Full = false;
                o.Known = false;
                o.FullAt = DateTime.MinValue;
            }
        }

        private static void Fire()
        {
            EventHandler h = Updated;
            if (h == null) return;
            try { h(null, EventArgs.Empty); } catch { }
        }

        // ---------------------------------------------------------------- 工具

        private static byte[] Bytes(IBuffer buf)
        {
            if (buf == null || buf.Length == 0) return null;
            byte[] b = new byte[buf.Length];
            using (DataReader dr = DataReader.FromBuffer(buf)) dr.ReadBytes(b);
            return b;
        }

        /// <summary>把 128 位 UUID 缩成末 4 位，方便看诊断输出。</summary>
        private static string Short(string uuid)
        {
            if (string.IsNullOrEmpty(uuid)) return "";
            int i = uuid.IndexOf('-');
            return i > 0 ? uuid.Substring(0, i) : uuid;
        }

        private static string Key(string addr)
        {
            if (string.IsNullOrEmpty(addr)) return "";
            StringBuilder sb = new StringBuilder(12);
            for (int i = 0; i < addr.Length && sb.Length < 12; i++)
            {
                char c = addr[i];
                if (c == ':' || c == '-' || c == '&') continue;
                if (!Uri.IsHexDigit(c)) return "";
                sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>等一个 WinRT 异步操作完成（超时返回 default）。</summary>
        private static T Wait<T>(IAsyncOperation<T> op, int ms)
        {
            if (op == null) return default(T);
            ManualResetEventSlim ev = new ManualResetEventSlim(false);
            T result = default(T);
            op.Completed = delegate (IAsyncOperation<T> o, AsyncStatus st)
            {
                try { if (st == AsyncStatus.Completed) result = o.GetResults(); }
                catch { }
                ev.Set();
            };
            ev.Wait(ms);
            ev.Dispose();
            return result;
        }

        [DllImport("combase.dll")]
        private static extern int RoInitialize(int initType);
    }
}
