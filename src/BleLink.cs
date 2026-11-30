using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Foundation;

namespace BlueDevice
{
    /// <summary>
    /// 问蓝牙协议栈「这条 LE 链路还在吗」。
    ///
    /// 背景：BLE HID 外设（键鼠）的连接态很难拿准 ——
    ///   · AEP 的 IsConnected 对某些 BLE 键盘恒为 false（在线也报断开）；
    ///   · PnP 子节点断开后也不消失，不能当在线证据；
    ///   · GATT 服务被系统 HID 独占（GetGattServicesAsync 返回 Unreachable）。
    /// 但 BluetoothLEDevice.FromBluetoothAddressAsync + ConnectionStatus 只是问协议栈
    /// 「有没有这条 LE ACL 链路」，不需要访问 GATT，实测毫秒级返回。
    ///
    /// 实现：后台线程每 2 秒轮询一次已注册的 BLE 地址，扫描线程只读缓存，不阻塞 UI。
    /// </summary>
    internal static class BleLink
    {
        private static readonly object Gate = new object();
        // addr(12位hex大写) -> bool[2] { 在线, 查询成功过 }
        private static Dictionary<string, bool[]> _state =
            new Dictionary<string, bool[]>(StringComparer.OrdinalIgnoreCase);
        private static List<string> _watch = new List<string>();
        // addr -> 已打开的 BluetoothLEDevice 实例。重要优化：创建实例要向协议栈
        // 注册会话，反复创建/销毁会产生持续的协议栈活动（干扰 BLE HID 鼠标的
        // 报文收发，表现为光标卡顿）。缓存实例后 ConnectionStatus 只是读内存里的
        // 缓存值，轮询成本趋近于零。
        private static Dictionary<string, BluetoothLEDevice> _devs =
            new Dictionary<string, BluetoothLEDevice>(StringComparer.OrdinalIgnoreCase);
        private static Thread _loop;   // 保留引用，防止被回收
        private static bool _started;

        /// <summary>查询结果有变化时触发（后台线程）。</summary>
        public static event EventHandler Changed;

        /// <summary>注册要轮询的 BLE 地址集合（幂等，每次刷新时调用）。</summary>
        public static void SetWatch(List<string> addresses)
        {
            if (addresses == null) addresses = new List<string>();
            List<string> removed = null;
            lock (Gate)
            {
                bool same = addresses.Count == _watch.Count;
                if (same)
                    for (int i = 0; i < addresses.Count; i++)
                        if (!string.Equals(addresses[i], _watch[i], StringComparison.OrdinalIgnoreCase))
                        { same = false; break; }
                if (same) return;

                // 清理不再监听的地址：把对应的缓存实例还给协议栈
                removed = new List<string>();
                foreach (string a in _devs.Keys)
                    if (!addresses.Contains(a)) removed.Add(a);
                _watch = new List<string>(addresses);
            }
            if (removed != null)
                foreach (string a in removed)
                    CloseDev(a);
            Ensure();
        }

        public static bool TryGet(string address, out bool online, out bool known)
        {
            online = false; known = false;
            if (string.IsNullOrEmpty(address)) return false;
            lock (Gate)
            {
                bool[] v;
                if (_state.TryGetValue(address, out v))
                {
                    online = v[0]; known = v[1];
                    return true;
                }
                // GATT 侧传进来的是 Key() 归一后的 12 位无分隔 MAC，
                // 缓存键是 d.Address 的带冒号形式：换标准形式再查一次。
                string alt = Native.FormatAddress(Native.ParseAddressLong(address));
                if (alt.Length > 0 && !string.Equals(alt, address, StringComparison.OrdinalIgnoreCase)
                    && _state.TryGetValue(alt, out v))
                {
                    online = v[0]; known = v[1];
                    return true;
                }
            }
            return false;
        }

        public static void Ensure()
        {
            lock (Gate)
            {
                if (_started) return;
                _started = true;
            }
            Thread t = new Thread(Loop);
            t.IsBackground = true;
            t.Name = "BleLink";
            try { t.SetApartmentState(ApartmentState.MTA); } catch { }
            t.Start();
            _loop = t;
        }

        private static void Loop()
        {
            try { RoInitialize(1); } catch { }   // RO_INIT_MULTITHREADED
            while (true)
            {
                List<string> watch;
                lock (Gate) watch = new List<string>(_watch);
                for (int i = 0; i < watch.Count; i++)
                {
                    bool online, known;
                    if (Query(watch[i], out online, out known))
                    {
                        bool changed = false;
                        bool wasOnline = false;
                        lock (Gate)
                        {
                            bool[] cur;
                            if (!_state.TryGetValue(watch[i], out cur))
                            {
                                _state[watch[i]] = new bool[] { online, true };
                                changed = true;
                            }
                            else
                            {
                                wasOnline = cur[0];
                                changed = cur[0] != online;
                                cur[0] = online; cur[1] = true;
                            }
                        }
                        if (changed)
                        {
                            // 变为离线就把缓存实例还给协议栈：握着实例可能让链路
                            // 残留 / 干扰断开操作，下次上线重新拿新实例（仅状态
                            // 翻转时发生，频率极低，不影响性能）。
                            if (wasOnline && !online) CloseDev(watch[i]);
                            Fire();
                        }
                    }
                    Thread.Sleep(300);   // 两台设备错开一点
                }
                Thread.Sleep(2000);
            }
        }

        /// <summary>单次查询。返回 false = 查询失败（协议栈里没有这台设备等）。</summary>
        private static bool Query(string address, out bool online, out bool known)
        {
            online = false; known = false;
            try
            {
                BluetoothLEDevice dev = GetDev(address);
                if (dev == null) return false;
                online = dev.ConnectionStatus == BluetoothConnectionStatus.Connected;
                known = true;
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("BleLink 查询失败 " + address + "：" + ex.Message);
                CloseDev(address);
                return false;
            }
        }

        /// <summary>取地址对应的实例，没有则创建一次并缓存。失败时下次轮询重试。</summary>
        private static BluetoothLEDevice GetDev(string address)
        {
            lock (Gate)
            {
                BluetoothLEDevice d;
                if (_devs.TryGetValue(address, out d)) return d;
            }
            ulong a = Native.ParseAddressLong(address);
            if (a == 0) return null;
            BluetoothLEDevice dev = FromAddress(a);
            if (dev != null)
                lock (Gate) { if (!_devs.ContainsKey(address)) _devs[address] = dev; }
            return dev;
        }

        /// <summary>丢弃某地址的缓存实例（连接 / 断开操作后调用，
        /// 确保下次查询拿到反映新状态的全新会话）。</summary>
        public static void Drop(string address)
        {
            if (string.IsNullOrEmpty(address)) return;
            CloseDev(address);
        }

        private static void CloseDev(string address)
        {
            BluetoothLEDevice d;
            lock (Gate)
            {
                if (!_devs.TryGetValue(address, out d)) return;
                _devs.Remove(address);
            }
            try { ((IDisposable)d).Dispose(); } catch { }
        }

        private static BluetoothLEDevice FromAddress(ulong a)
        {
            // 不用 AsTask 扩展（csc 对 WinRT 扩展绑定不可靠），直接轮询异步操作状态
            var op = BluetoothLEDevice.FromBluetoothAddressAsync(a);
            if (op == null) return null;
            DateTime end = DateTime.UtcNow.AddSeconds(4);
            while (op.Status == AsyncStatus.Started && DateTime.UtcNow < end) Thread.Sleep(20);
            if (op.Status != AsyncStatus.Completed) return null;
            return op.GetResults();
        }

        private static void Fire()
        {
            EventHandler h = Changed;
            if (h == null) return;
            try { h(null, EventArgs.Empty); } catch { }
        }

        [DllImport("combase.dll")]
        private static extern int RoInitialize(int initType);
    }
}
