using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace BlueDevice
{
    /// <summary>
    /// 读取蓝牙设备的"已连接 / 已配对"状态。
    /// 数据源是 Windows 的设备关联（AEP）枚举 —— 与"设置 &gt; 蓝牙和其他设备"同源，
    /// 因此经典蓝牙与 BLE（含 HID 键鼠）都能拿到准确连接态。
    /// 用常驻 DeviceWatcher 而不是 FindAllAsync：后者每次要等一个完整扫描周期（约 30 秒），
    /// 而 watcher 的初始枚举来自系统缓存（毫秒级），之后靠事件推送更新。
    /// </summary>
    internal static class Aep
    {
        private static readonly object Gate = new object();
        private static Dictionary<string, bool[]> _state = new Dictionary<string, bool[]>(StringComparer.Ordinal);

        private static DeviceWatcher _watcher;
        private static int _starting;
        private static volatile bool _ready;      // 至少收到过一条数据
        private static volatile bool _dead;       // watcher 已停止，需要重建

        /// <summary>连接态发生变化时触发（在后台线程上）。</summary>
        public static event EventHandler Changed;

        public static bool Available { get { return _ready; } }

        private static string Selector()
        {
            return "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" OR "
                 + "System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\") "
                 + "AND System.Devices.Aep.IsPaired:System.StructuredQueryType.Boolean#True";
        }

        /// <summary>确保 watcher 已启动（幂等）。</summary>
        public static void Ensure()
        {
            if (_dead) Interlocked.Exchange(ref _starting, 0);
            if (Interlocked.CompareExchange(ref _starting, 1, 0) != 0) return;
            try
            {
                Thread t = new Thread(Loop);
                t.IsBackground = true;
                t.Name = "AepWatcher";
                try { t.SetApartmentState(ApartmentState.MTA); } catch { }
                t.Start();
            }
            catch (Exception ex)
            {
                Interlocked.Exchange(ref _starting, 0);
                Log.Write("AEP 线程启动失败：" + ex.Message);
            }
        }

        /// <summary>首次扫描时稍等一会儿，避免刚启动时状态空白。</summary>
        public static void WaitFirst(int timeoutMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!_ready && DateTime.UtcNow < end) Thread.Sleep(10);
        }

        public static bool TryGet(string address, out bool connected, out bool paired)
        {
            connected = false;
            paired = false;
            bool[] v;
            lock (Gate)
            {
                if (!_state.TryGetValue(Key(address), out v)) return false;
                connected = v[0];
                paired = v[1];
            }
            return true;
        }

        private static void Loop()
        {
            try { RoInitialize(1); } catch { }

            // 线程常驻：负责创建 watcher，并在其意外停止后重建
            while (true)
            {
                try
                {
                    if (_watcher == null) Build();
                    else if (_watcher.Status != DeviceWatcherStatus.Started
                          && _watcher.Status != DeviceWatcherStatus.EnumerationCompleted
                          && _watcher.Status != DeviceWatcherStatus.Stopping)
                        Build();
                }
                catch (Exception ex)
                {
                    Log.Write("AEP watcher 维护失败：" + ex.Message);
                }
                Thread.Sleep(5000);
            }
        }

        private static void Build()
        {
            try
            {
                List<string> props = new List<string>();
                props.Add("System.Devices.Aep.IsConnected");
                props.Add("System.Devices.Aep.IsPaired");
                props.Add("System.Devices.Aep.DeviceAddress");

                DeviceWatcher w = DeviceInformation.CreateWatcher(Selector(), props,
                    DeviceInformationKind.AssociationEndpoint);

                w.Added += new TypedEventHandler<DeviceWatcher, DeviceInformation>(OnAdded);
                w.Updated += new TypedEventHandler<DeviceWatcher, DeviceInformationUpdate>(OnUpdated);
                w.Removed += new TypedEventHandler<DeviceWatcher, DeviceInformationUpdate>(OnRemoved);
                w.Stopped += new TypedEventHandler<DeviceWatcher, object>(OnStopped);

                w.Start();
                _watcher = w;
                _dead = false;
                Log.Write("AEP watcher 已启动");
            }
            catch (Exception ex)
            {
                _dead = true;
                Log.Write("AEP watcher 创建失败：" + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private static void OnAdded(DeviceWatcher sender, DeviceInformation di)
        {
            try
            {
                object addr, conn, paired;
                di.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out addr);
                di.Properties.TryGetValue("System.Devices.Aep.IsConnected", out conn);
                di.Properties.TryGetValue("System.Devices.Aep.IsPaired", out paired);
                string key = Key(addr == null ? null : addr.ToString());
                if (key.Length != 12) key = KeyFromId(di.Id);
                if (key.Length != 12) return;
                Store(key, conn is bool && (bool)conn, paired is bool && (bool)paired);
            }
            catch (Exception ex) { Log.Write("AEP Added 异常：" + ex.Message); }
        }

        private static void OnUpdated(DeviceWatcher sender, DeviceInformationUpdate du)
        {
            try
            {
                object addr, conn, paired;
                du.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out addr);
                du.Properties.TryGetValue("System.Devices.Aep.IsConnected", out conn);
                du.Properties.TryGetValue("System.Devices.Aep.IsPaired", out paired);
                if (conn == null && paired == null) return;      // 与连接态无关的更新

                string key = Key(addr == null ? null : addr.ToString());
                if (key.Length != 12) key = KeyFromId(du.Id);
                if (key.Length != 12) return;

                bool c, p;
                lock (Gate)
                {
                    bool[] cur;
                    if (!_state.TryGetValue(key, out cur)) return;   // 未登记的设备不处理
                    c = conn == null ? cur[0] : (conn is bool && (bool)conn);
                    p = paired == null ? cur[1] : (paired is bool && (bool)paired);
                }
                Store(key, c, p);
            }
            catch (Exception ex) { Log.Write("AEP Updated 异常：" + ex.Message); }
        }

        private static void OnRemoved(DeviceWatcher sender, DeviceInformationUpdate du)
        {
            try
            {
                string key = KeyFromId(du.Id);
                if (key.Length != 12) return;
                lock (Gate) _state.Remove(key);
                Fire();
            }
            catch { }
        }

        private static void OnStopped(DeviceWatcher sender, object e)
        {
            _dead = true;
            Log.Write("AEP watcher 已停止，将重建");
        }

        private static void Store(string key, bool connected, bool paired)
        {
            bool changed;
            lock (Gate)
            {
                bool[] cur;
                if (_state.TryGetValue(key, out cur))
                {
                    changed = cur[0] != connected;
                    cur[0] = connected;
                    cur[1] = paired;
                }
                else
                {
                    changed = true;
                    _state[key] = new bool[] { connected, paired };
                }
            }
            _ready = true;
            if (changed) Fire();
        }

        private static void Fire()
        {
            EventHandler h = Changed;
            if (h == null) return;
            try { h(null, EventArgs.Empty); } catch { }
        }

        /// <summary>把各种写法（AA:BB:.. / aabb.. / 带连字符）归一成 12 位大写十六进制。</summary>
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

        /// <summary>从 AEP 的 Id 取地址（从尾部反向收集 12 位十六进制，两种格式通吃）：
        /// BLE  "BluetoothLE#BluetoothLE00:11:22:33:44:55-aa:bb:cc:dd:ee:ff" → AABBCCDDEEFF
        /// 经典 "Bluetooth#Bluetoothaa:bb:cc:dd:ee:ff"                        → AABBCCDDEEFF</summary>
        private static string KeyFromId(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            StringBuilder sb = new StringBuilder(12);
            for (int i = id.Length - 1; i >= 0 && sb.Length < 12; i--)
            {
                char c = id[i];
                if (c == ':' || c == '-' || c == '&') continue;
                if (!Uri.IsHexDigit(c)) return "";
                sb.Append(char.ToUpperInvariant(c));
            }
            if (sb.Length < 12) return "";
            char[] a = sb.ToString().ToCharArray();
            Array.Reverse(a);
            return new string(a);
        }

        [DllImport("combase.dll")]
        private static extern int RoInitialize(int initType);
    }
}
