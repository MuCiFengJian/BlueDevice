using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace BlueDevice
{
    /// <summary>托盘主流程：定时扫描 → 更新托盘图标 → 通知。</summary>
    public class TrayApp : ApplicationContext
    {
        public Config Cfg;
        public BtService Svc = new BtService();
        public List<BtDevice> Devices = new List<BtDevice>();
        public string LastScanText = "--:--:--";

        public event EventHandler DevicesUpdated;

        private NotifyIcon _tray;
        private System.Windows.Forms.Timer _timer;
        private MainForm _form;
        private SideForm _side;
        private SettingsForm _settings;
        private Icon _icon;
        private ContextMenuStrip _menu;
        private int _scanning;                          // 0/1，扫描进行中（后台线程）
        private DateTime _lastScanAt = DateTime.MinValue; // 上次扫描发起时间（节流用）
        private bool _firstScan = true;
        private bool _noRadioNotified;
        private readonly Dictionary<string, int> _lowNotified = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private EventWaitHandle _showEvent;
        private Thread _listener;

        // 托盘悬停信息卡：停 0.3 秒弹出，光标离开托盘区域后收起
        private TrayTipForm _tip;
        private System.Windows.Forms.Timer _tipTimer;
        private DateTime _trayHoverStart = DateTime.MinValue;
        private Point _trayHoverPoint = Point.Empty;   // 托盘图标处（最近一次托盘 MouseMove 的光标位置）
        private int _tipOutsideTicks;

        public TrayApp(bool showPanel, bool topMost, bool showSettings, bool showSide, bool showNotify)
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            Cfg = Config.Load(Path.Combine(dir, "BlueDevice.toml"));
            Cfg.AutoStart = Startup.IsEnabled();

            _tray = new NotifyIcon();
            _tray.Visible = true;
            _tray.Icon = SystemIcons.Application;
            // 空文本 = 禁用系统自带的托盘悬停提示，改用自绘信息卡（TrayTipForm），
            // 否则原生提示框会和信息卡重叠冲突
            _tray.Text = "";
            _tray.MouseClick += delegate(object s, MouseEventArgs e)
            {
                HideTrayTip();
                if (e.Button == MouseButtons.Left) ShowPanel();
            };
            _tray.DoubleClick += delegate { HideTrayTip(); ShowPanel(); };
            _tray.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right) { HideTrayTip(); ShowTrayMenu(); }
            };
            _tray.MouseMove += delegate { OnTrayMouseMove(); };

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = Math.Max(3, Cfg.RefreshSeconds) * 1000;
            _timer.Tick += delegate { RefreshNow(false); };
            _timer.Start();

            // 托盘悬停信息卡的显隐巡检（180ms 足够跟手，又不打扰）
            _tipTimer = new System.Windows.Forms.Timer();
            _tipTimer.Interval = 180;
            _tipTimer.Tick += delegate { OnTipTick(); };
            _tipTimer.Start();

            // 连接态变化（AEP watcher / BLE 协议栈链路）：走轻量补丁——只用内存里的
            // 状态缓存刷新连接态，不碰 PnP / 蓝牙协议栈。链路正忙时做全量扫描会和
            // BLE 鼠标抢协议栈，造成状态一变就瞬间卡顿；全量扫描推后等链路安静再做。
            Aep.Changed += delegate
            {
                try
                {
                    if (_form != null && !_form.IsDisposed && _form.IsHandleCreated)
                        _form.BeginInvoke(new MethodInvoker(ApplyLightStatePatch));
                }
                catch { }
            };
            BleLink.Changed += delegate
            {
                try
                {
                    if (_form != null && !_form.IsDisposed && _form.IsHandleCreated)
                        _form.BeginInvoke(new MethodInvoker(ApplyLightStatePatch));
                }
                catch { }
            };

            Log.Write("启动 BlueDevice，配置文件 " + Cfg.Path);
            RefreshNow(true);

            // GATT 实时电量 / 充电状态：后台轮询，变化时合并刷新一次
            // 采样间隔固定不超过 10 秒：电量涨 1% 就能尽快反映到界面
            Gatt.PollSeconds = Cfg.ChargePollSeconds;
            Gatt.SetRefresh(Cfg.RefreshSeconds);
            Gatt.Enabled = Cfg.ChargeDetect;
            Gatt.Notify = Cfg.ChargeNotify;
            Gatt.SetWhitelist(Cfg.NotifyWhitelist);
            Gatt.Updated += delegate
            {
                // 轻量路径：GATT 推送每 2 秒左右就来一次，走全量 PnP 扫描会把
                // CPU 和 UI 都拖住。这里只把新电量合并进当前列表再重绘。
                try
                {
                    if (_form != null && !_form.IsDisposed && _form.IsHandleCreated)
                        _form.BeginInvoke(new MethodInvoker(delegate
                        {
                            try
                            {
                                List<BtDevice> cur = Devices;
                                if (cur == null || cur.Count == 0) return;
                                // 记录合并前的充电标志，合并后对比，状态翻转就即时提示
                                Dictionary<string, int> before = new Dictionary<string, int>();
                                for (int i = 0; i < cur.Count; i++)
                                    before[cur[i].Key] =
                                        (cur[i].Charging ? 1 : 0) | (cur[i].ChargeFull ? 2 : 0);

                                BtService.MergeCharge(cur);
                                NotifyChargeFlip(cur, before);

                                UpdateTrayIcon();
                                if (DevicesUpdated != null) DevicesUpdated(this, EventArgs.Empty);
                            }
                            catch (Exception ex) { Log.Error("GattUpdated", ex); }
                        }));
                }
                catch { }
            };
            if (Cfg.ChargeDetect)
            {
                Gatt.Start();
                Gatt.Kick();
            }

            EnsureForm();
            ListenForActivation();

            if (topMost) Cfg.PinTop = true;
            _form.TopMost = Cfg.PinTop;
            if (showPanel) ShowPanel();
            else if (showSide || Cfg.Sidebar) ShowSideDock();
            if (showSettings) ShowSettings();
            if (showNotify) ShowNotifyWhitelist();
            if (topMost && _settings != null) { _settings.TopMost = true; _settings.Activate(); }
        }

        // ------------------------------------------------------------ 对外接口

        /// <summary>打开推送白名单窗口。</summary>
        public void ShowNotifyWhitelist()
        {
            using (NotifyForm f = new NotifyForm(this)) f.ShowDialog();
        }

        /// <summary>白名单改动后重新应用：撤掉不该订阅的、立刻重新评估其它设备。</summary>
        public void ApplyNotifyWhitelist()
        {
            Gatt.SetWhitelist(Cfg.NotifyWhitelist);
            Gatt.Kick();
        }

        /// <summary>
        /// 从设备界面直接切换推送白名单（⋯ 菜单入口）。
        /// 加入前先主动探测设备是否支持 Notify：支持的才加入，不支持的明确告知。
        /// 在后台线程探测（GATT 属性读取要等蓝牙响应），完成后回 UI 提示。
        /// </summary>
        public void ToggleNotifyWhitelist(BtDevice d)
        {
            if (d == null || d.IsLocal || string.IsNullOrEmpty(d.Address)) return;
            string mac = Config.NormalizeAddress(d.Address);
            BtDevice dev = d;

            if (Cfg.NotifyWhitelist.Contains(mac))
            {
                // 已在名单里 → 移出（移出不需要探测）
                List<string> list = new List<string>(Cfg.NotifyWhitelist);
                list.Remove(mac);
                Cfg.SetNotifyWhitelist(list);
                Cfg.Save();
                ApplyNotifyWhitelist();
                Toast("已移出推送白名单 · " + dev.DisplayName + "（恢复轮询）");
                RefreshNow(false);
                return;
            }

            Toast("正在检测 " + dev.DisplayName + " 是否支持推送…");
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool? cap = null;
                try { cap = Gatt.ProbeNotify(dev.Address); }
                catch (Exception ex) { Log.Error("ProbeNotify", ex); }

                string msg;
                if (cap == true)
                {
                    List<string> list = new List<string>(Cfg.NotifyWhitelist);
                    if (!list.Contains(mac)) list.Add(mac);
                    Cfg.SetNotifyWhitelist(list);
                    Cfg.Save();
                    ApplyNotifyWhitelist();
                    msg = "已加入推送白名单 · " + dev.DisplayName + "（电量改为纯推送，不再轮询）";
                    Log.Write("白名单加入 " + dev.DisplayName + " " + mac + "（探测：支持推送）");
                }
                else if (cap == false)
                    msg = dev.DisplayName + " 不支持电量推送，未加入白名单";
                else
                    msg = "无法检测 " + dev.DisplayName + "（未发现电池服务），未加入白名单";

                Post(delegate
                {
                    Toast(msg);
                    RefreshNow(false);
                });
            });
        }

        public MainForm EnsureForm()
        {
            if (_form == null || _form.IsDisposed)
            {
                _form = new MainForm(this);
                IntPtr h = _form.Handle;   // 预创建句柄，便于跨线程调用
            }
            return _form;
        }

        public void ShowPanel()
        {
            if (Cfg.Sidebar) { Cfg.Sidebar = false; Cfg.Save(); }
            HideSideDock();

            MainForm f = EnsureForm();
            if (!f.Visible) f.Show();
            f.WindowState = FormWindowState.Normal;
            f.EnsureOnScreen();
            f.Activate();
            f.BringToFront();
        }

        /// <summary>收成贴在屏幕左 / 右边缘的侧边栏。</summary>
        public void CollapseToSide(string edge)
        {
            Cfg.SideDock = string.Equals(edge, "left", StringComparison.OrdinalIgnoreCase) ? "left" : "right";
            Cfg.Sidebar = true;
            Cfg.SideX = -1;               // 收起 = 回到边缘标准位，清掉自由拖动坐标
            Cfg.SideY = -1;
            Cfg.Save();

            if (_form != null && !_form.IsDisposed) _form.Hide();
            ShowSideDock();
        }

        /// <summary>从侧边栏展开回控制面板。</summary>
        public void ExpandPanel()
        {
            ShowPanel();
        }

        public void ShowSideDock()
        {
            if (_side == null || _side.IsDisposed)
            {
                _side = new SideForm(this);
            }
            _side.Restore(Cfg);
            if (!_side.Visible) _side.Show();
            _side.TopMost = true;          // 侧栏是桌面小挂件，必须浮在其它窗口上方
            _side.Invalidate();
            _side.BringToFront();
        }

        /// <summary>把侧栏当前（窄条）位置写回配置。</summary>
        public void SaveSidePosition()
        {
            if (_side == null || _side.IsDisposed) return;
            _side.SavePosition(Cfg);
            Cfg.Save();
        }

        private void HideSideDock()
        {
            if (_side != null && !_side.IsDisposed && _side.Visible) _side.Hide();
        }

        /// <summary>把当前侧栏画面存成 PNG（自检 / 文档配图用）。</summary>
        /// <summary>把任意窗口画成 PNG（自检 / 文档配图用，不依赖屏幕抓取）。</summary>
        public static bool CaptureForm(Form f, string path)
        {
            try
            {
                if (f == null || f.IsDisposed) return false;
                f.Show();
                Application.DoEvents();
                using (Bitmap bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                return true;
            }
            catch (Exception ex) { Log.Error("CaptureForm", ex); return false; }
        }

        public bool CaptureSettings(string path)
        {
            ShowSettings();
            return CaptureForm(_settings, path);
        }

        public bool CaptureNotify(string path)
        {
            try
            {
                using (NotifyForm f = new NotifyForm(this))
                    return CaptureForm(f, path);
            }
            catch (Exception ex) { Log.Error("CaptureNotify", ex); return false; }
        }

        /// <summary>把托盘悬停信息卡画成 PNG（自检 / 文档配图用）。</summary>
        public bool CaptureTip(string path)
        {
            try
            {
                using (TrayTipForm f = new TrayTipForm())
                {
                    f.UpdateData(Devices, Cfg);
                    f.Location = new Point(200, 200);
                    return CaptureForm(f, path);
                }
            }
            catch (Exception ex) { Log.Error("CaptureTip", ex); return false; }
        }

        /// <summary>把状态栏通知气泡画成 PNG（自检 / 文档配图用）。</summary>
        public bool CaptureToast(string path)
        {
            try
            {
                return CaptureForm(ToastForm.Snapshot(), path);
            }
            catch (Exception ex) { Log.Error("CaptureToast", ex); return false; }
        }

        /// <summary>把主面板画成 PNG（自检 / 文档配图用，不受屏幕遮挡影响）。</summary>
        public bool CapturePanel(string path)
        {
            return CapturePanel(path, -1);
        }

        public bool CapturePanel(string path, int scroll)
        {
            try
            {
                MainForm f = EnsureForm();
                f.Show();
                f.Activate();
                Application.DoEvents();
                if (scroll >= 0) f.SetScrollForShot(scroll);
                using (Bitmap bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                return true;
            }
            catch (Exception ex) { Log.Error("CapturePanel", ex); return false; }
        }

        public bool CaptureSideDock(string path)
        {
            return CaptureSideDock(path, false);
        }

        /// <summary>同上，expanded = 悬停展开态。</summary>
        public bool CaptureSideDock(string path, bool expanded)
        {
            try
            {
                if (_side == null || _side.IsDisposed) return false;
                _side.Expanded = expanded;
                Application.DoEvents();
                using (Bitmap bmp = new Bitmap(_side.Width, _side.Height))
                {
                    _side.DrawToBitmap(bmp, new Rectangle(0, 0, _side.Width, _side.Height));
                    bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>把「置顶」状态应用到主面板。</summary>
        public void ApplyPinTop()
        {
            if (_form != null && !_form.IsDisposed) _form.TopMost = Cfg.PinTop;
        }

        public void ShowSettings()
        {
            if (_settings != null && !_settings.IsDisposed)
            {
                _settings.Activate();
                return;
            }
            _settings = new SettingsForm(this);
            _settings.Show();
            _settings.Activate();
        }

        public void SaveConfig()
        {
            Cfg.Save();
        }

        public void ResetTimer()
        {
            _timer.Interval = Math.Max(3, Cfg.RefreshSeconds) * 1000;
            _timer.Stop();
            _timer.Start();
        }

        public void RefreshNow(bool userInitiated)
        {
            if (userInitiated)
            {
                LocalDevices.Invalidate();   // 手动刷新：本地设备缓存作废，重跑一遍
                RunScan();
                return;
            }

            // 自动触发（定时器 / 事件推送）做节流：两次扫描至少间隔 2 秒，
            // 太近的触发合并到 _later 定时器上延迟执行，避免短时间反复全量扫描。
            if ((DateTime.UtcNow - _lastScanAt).TotalMilliseconds < 2000)
            {
                RefreshLater(2000);
                return;
            }
            RunScan();
        }

        /// <summary>连接 / 断开 / 解绑等操作完成后刷新界面。
        /// 先走轻量补丁立刻反映状态（零协议栈访问，不与刚翻转的链路抢时间），
        /// 完整扫描推后一点做确认。</summary>
        private void RefreshAfterOp()
        {
            ApplyLightStatePatch();
        }

        /// <summary>执行一次扫描。扫描（PnP 枚举 + 属性读取）放后台线程，
        /// 结果合并回 UI 线程——扫描期间界面和光标交互完全不受影响。</summary>
        private void RunScan()
        {
            // 启动早期表单还没建好时保持同步路径（此时本来就在 UI 线程上）
            if (_form == null || _form.IsDisposed || !_form.IsHandleCreated)
            {
                List<BtDevice> list0 = Svc.Scan();
                for (int i = 0; i < list0.Count; i++)
                {
                    BtService.Complete(list0[i]);
                    ApplyAlias(list0[i]);
                }
                try { CommitScan(list0); } catch (Exception ex) { Log.Error("RefreshNow", ex); }
                return;
            }

            if (System.Threading.Interlocked.Exchange(ref _scanning, 1) == 1)
            {
                RefreshLater(1500);          // 上一轮还没跑完：合并这次触发
                return;
            }
            _lastScanAt = DateTime.UtcNow;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                // 扫描降到低优先级：枚举时的 CPU 尖峰不与鼠标输入处理抢时间
                System.Threading.Thread self = System.Threading.Thread.CurrentThread;
                System.Threading.ThreadPriority restore = self.Priority;
                try { self.Priority = System.Threading.ThreadPriority.BelowNormal; } catch { }
                List<BtDevice> list = null;
                Exception err = null;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    list = Svc.Scan();
                    for (int i = 0; i < list.Count; i++)
                    {
                        BtService.Complete(list[i]);
                        ApplyAlias(list[i]);
                    }
                }
                catch (Exception ex) { err = ex; }
                sw.Stop();
                try { self.Priority = restore; } catch { }
                Log.Write("扫描完成 " + (list == null ? -1 : list.Count) + " 台 · " + sw.ElapsedMilliseconds + "ms");

                try
                {
                    _form.BeginInvoke(new MethodInvoker(delegate
                    {
                        try
                        {
                            if (err != null) throw err;
                            CommitScan(list);
                        }
                        catch (Exception ex2) { Log.Error("RefreshNow", ex2); }
                        finally { System.Threading.Interlocked.Exchange(ref _scanning, 0); }
                    }));
                }
                catch
                {
                    System.Threading.Interlocked.Exchange(ref _scanning, 0);
                }
            });
        }

        /// <summary>
        /// 连接状态变化的轻量响应（必须在 UI 线程调用）。
        /// 只用内存里的 AEP / 协议栈状态缓存刷新连接态并重绘，不碰 PnP 与蓝牙协议栈：
        /// 设备连断的瞬间协议栈正忙，此时做全量扫描（BluetoothFindFirstDevice 等）
        /// 会和 BLE 鼠标的报文收发抢协议栈，造成「状态一变就卡一下」。
        /// 增删设备仍需全量扫描确认，推后 5 秒等链路安静再做（多次触发自动合并）。
        /// </summary>
        private void ApplyLightStatePatch()
        {
            List<BtDevice> cur = Devices;
            if (cur == null || cur.Count == 0) return;

            // 记录补丁前的连接态，翻转才提示
            Dictionary<string, bool> connBefore = new Dictionary<string, bool>();
            for (int i = 0; i < cur.Count; i++)
                connBefore[cur[i].Key] = cur[i].Connected;

            BtService.PatchConnectionStates(cur);

            DeviceChanges ch = new DeviceChanges();
            for (int i = 0; i < cur.Count; i++)
            {
                BtDevice d = cur[i];
                bool old;
                if (!connBefore.TryGetValue(d.Key, out old)) continue;
                if (old == d.Connected) continue;
                if (d.Connected) ch.Connected.Add(d); else ch.Disconnected.Add(d);
            }
            // 提示后同步快照，避免推后的全量扫描再提示一遍
            if (!ch.IsEmpty)
            {
                Notify(ch);
                Svc.CommitSnapshot(cur);
            }

            UpdateTrayIcon();
            if (DevicesUpdated != null) DevicesUpdated(this, EventArgs.Empty);

            // 设备增删（新配对 / 拔掉）内存补丁看不到，推后一次全量扫描兜底
            RefreshLater(5000);
        }

        /// <summary>把扫描结果落到界面（必须在 UI 线程调用）。</summary>
        private void CommitScan(List<BtDevice> list)
        {
            // 记录合并前的充电标志，合并后对比，状态翻转就即时提示
            Dictionary<string, int> chargeBefore = new Dictionary<string, int>();
            List<BtDevice> prev = Devices;
            if (prev != null)
                for (int i = 0; i < prev.Count; i++)
                    chargeBefore[prev[i].Key] =
                        (prev[i].Charging ? 1 : 0) | (prev[i].ChargeFull ? 2 : 0);

            DeviceChanges ch = Svc.Compare(list);
            Svc.CommitSnapshot(list);

            Devices = list;
            LastScanText = DateTime.Now.ToString("HH:mm:ss");

            if (!_firstScan) Notify(ch);
            _firstScan = false;

            NotifyChargeFlip(list, chargeBefore);

            if (!Svc.HasRadio && !_noRadioNotified)
            {
                _noRadioNotified = true;
                Balloon("没有可用的蓝牙适配器", "请确认蓝牙已开启，或适配器驱动正常。");
            }

            UpdateTrayIcon();
            if (DevicesUpdated != null) DevicesUpdated(this, EventArgs.Empty);
        }

        /// <summary>对比充电标志翻转并弹提示（开始充电 / 已充满）。old 为空字典时跳过。</summary>
        private void NotifyChargeFlip(List<BtDevice> list, Dictionary<string, int> before)
        {
            if (before.Count == 0) return;
            for (int i = 0; i < list.Count; i++)
            {
                BtDevice d = list[i];
                int old;
                if (!before.TryGetValue(d.Key, out old)) continue;
                int now = (d.Charging ? 1 : 0) | (d.ChargeFull ? 2 : 0);
                if (now == old) continue;
                if ((now & 1) != 0 && (old & 1) == 0) Toast(d.DisplayName + " 正在充电");
                else if ((now & 2) != 0 && (old & 2) == 0) Toast(d.DisplayName + " 已充满");
            }
        }

        private string _traySig;          // 上次托盘图标的内容签名（没变就不重建图标）
        private bool _trayLight = true;
        private DateTime _trayLightAt = DateTime.MinValue;

        /// <summary>系统主题（60 秒缓存一次，避免每次重建图标都读注册表）。</summary>
        private bool TrayLight()
        {
            if ((DateTime.Now - _trayLightAt).TotalSeconds > 60)
            {
                _trayLight = SystemUsesLightTheme();
                _trayLightAt = DateTime.Now;
            }
            return _trayLight;
        }

        public void UpdateTrayIcon()
        {
            try
            {
                BtDevice d = PrimaryDevice();
                bool light = TrayLight();

                int conn = 0;
                for (int i = 0; i < Devices.Count; i++)
                    if (Devices[i].Connected) conn++;

                // 内容签名：电量 / 充电 / 主题 / 选中设备 / 图标样式 / 连接数 都没变就不重建。
                // 重建图标 = GDI 绘制 + Shell_NotifyIcon 同步通知资源管理器，
                // 每两秒来一次会让 Explorer 忙碌，光标交互出现「一顿一冲」的卡顿感。
                string sig = (d == null ? "-" : d.Key)
                    + "|" + (d != null && d.Battery.HasValue ? d.Battery.Value : -1)
                    + "|" + (d != null && d.Charging ? 1 : 0) + "|" + (d != null && d.ChargeFull ? 1 : 0)
                    + "|" + (d != null && d.Connected ? 1 : 0)
                    + "|" + Cfg.IconStyle + "|" + (light ? 1 : 0) + "|" + conn;
                bool same = sig == _traySig && _icon != null;
                _traySig = sig;

                if (!same)
                {
                    Icon ico = IconFactory.Build(Cfg, d, light, conn);
                    _tray.Icon = ico;
                    if (_icon != null) _icon.Dispose();
                    _icon = ico;
                }
            }
            catch (Exception ex)
            {
                Log.Error("UpdateTrayIcon", ex);
            }
        }

        public void ApplyAliases()
        {
            for (int i = 0; i < Devices.Count; i++) ApplyAlias(Devices[i]);
            if (_form != null && !_form.IsDisposed) _form.Invalidate();
        }

        private void ApplyAlias(BtDevice d)
        {
            string alias;
            d.Alias = "";
            if (d.Name != null && Cfg.Aliases.TryGetValue(d.Name, out alias)) d.Alias = alias;
            else if (Cfg.Aliases.TryGetValue(d.Key, out alias)) d.Alias = alias;
        }

        public BtDevice PrimaryDevice()
        {
            if (Cfg.LowestBatteryOnly)
            {
                BtDevice best = null;
                for (int i = 0; i < Devices.Count; i++)
                {
                    BtDevice d = Devices[i];
                    if (!d.Connected || !d.Battery.HasValue) continue;
                    if (best == null || d.Battery.Value < best.Battery.Value) best = d;
                }
                if (best != null) return best;
            }

            BtDevice sel = BtDevice.FindByKey(Devices, Cfg.SelectedAddress);
            // 显式选中的设备若读不到电量（例如误选了内置摄像头 / U 盘），不让它占着托盘：
            // 托盘图标本来就是画电量百分比的，占着不画会让人以为「设备不见了」
            if (sel != null && sel.Battery.HasValue) return sel;

            // 优先挑「在线且有电量」的设备：没有电量通道的外接设备不该占据概览区
            for (int i = 0; i < Devices.Count; i++)
                if (Devices[i].Connected && Devices[i].Battery.HasValue) return Devices[i];
            for (int i = 0; i < Devices.Count; i++)
                if (Devices[i].Battery.HasValue) return Devices[i];
            for (int i = 0; i < Devices.Count; i++)
                if (Devices[i].Connected) return Devices[i];
            return Devices.Count > 0 ? Devices[0] : null;
        }

        // ------------------------------------------------------------ 设备操作

        /// <summary>把动作切回 UI 线程执行（BLE 的连接尝试在后台线程跑，可能需要几秒）。</summary>
        private void Post(Action a)
        {
            try
            {
                MainForm f = _form;
                if (f != null && !f.IsDisposed && f.IsHandleCreated) f.BeginInvoke(a);
                else a();
            }
            catch { }
        }

        /// <summary>
        /// BLE 外设的连接 / 断开 = 启用 / 禁用它的系统设备节点。
        /// 权限不足时会弹一次 UAC（由提权实例完成操作），托盘本体仍是普通权限。
        /// </summary>
        private void ToggleBle(BtDevice d, bool connect)
        {
            BtDevice dev = d;
            Toast(connect ? "正在连接 · " + dev.DisplayName : "正在断开 · " + dev.DisplayName);
            Log.Write("BLE " + (connect ? "connect" : "disconnect") + " 请求 · " + dev.DisplayName);

            ThreadPool.QueueUserWorkItem(delegate
            {
                string err = null;
                bool ok = false;
                try { ok = Svc.ToggleBleLink(dev, connect, out err); }
                catch (Exception ex) { err = ex.Message; Log.Error("ToggleBle", ex); }
                Log.Write("BLE " + (connect ? "connect " : "disconnect ") + dev.DisplayName
                          + " => " + (ok ? "ok" : err));

                bool conn = false, paired = false;
                try { Aep.TryGet(dev.Address, out conn, out paired); } catch { }

                string msg;
                if (!ok)
                    msg = (connect ? "连接失败：" : "断开失败：") + err;
                else if (connect)
                    msg = conn ? "已连接 · " + dev.DisplayName : "已启用 · 按一下设备上的按键即可连接";
                else
                {
                    // 禁用成功：立即把这台设备置为未连接（不等下一次扫描）
                    dev.Disabled = true;
                    dev.Connected = false;
                    msg = "已断开 · " + dev.DisplayName + "（设备上的按键被按过会自动重连）";
                }

                Post(delegate
                {
                    Toast(msg);
                    RefreshAfterOp();        // 刚切完连接态，立刻重扫反映到界面
                    Gatt.Kick();
                });
            });
        }

        public void ConnectDevice(BtDevice d)
        {
            BtDevice dev = d;
            if (dev.IsLocal)
            {
                // 外接设备没有「软件连接」这回事：插上即用，拔掉即消失
                Toast("外接设备 · 插上即可使用，无需连接");
                return;
            }
            if (dev.IsBle)
            {
                bool disabled = false;
                if (Pnp.IsDisabled(dev.InstanceId, out disabled) && !disabled)
                {
                    // 节点本来是启用的：设备只是休眠，软件无法把它叫醒
                    Toast(dev.DisplayName + " 休眠中 · 按一下设备上的按键即可连接");
                    return;
                }
                ToggleBle(dev, true);
                return;
            }

            try
            {
                string err;
                bool ok = Svc.TryConnect(dev, out err);
                Toast(ok ? "已发送连接请求 · " + dev.DisplayName : "连接失败：" + err);
                Log.Write("Connect " + dev.DisplayName + " => " + (ok ? "ok" : err));
            }
            catch (Exception ex)
            {
                Log.Error("ConnectDevice", ex);
                Toast("连接失败：" + ex.Message);
            }
            RefreshAfterOp();                // 经典蓝牙：轻量补丁立刻反馈
            RefreshLater(2200);              // 2.2 秒后补一次全量扫描（系统需要时间生效）
            Gatt.Kick();
        }

        public void DisconnectDevice(BtDevice d)
        {
            BtDevice dev = d;

            if (dev.IsLocal)
            {
                Toast("外接设备 · 拔掉即可断开");
                return;
            }

            if (dev.IsBle)
            {
                if (MessageBox.Show("断开「" + dev.DisplayName + "」会临时禁用它的系统设备节点，\n" +
                        "断开期间设备不可用。之后点「连接」即可恢复。\n\n" +
                        "这一步需要管理员授权（会弹出一次 UAC 确认）。确定继续吗？",
                        "断开连接", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                    return;
                ToggleBle(dev, false);
                return;
            }

            if (MessageBox.Show("断开「" + dev.DisplayName + "」会临时禁用它的蓝牙服务。\n" +
                    "之后点「连接」或在 Windows 蓝牙设置里重新连接即可恢复。\n\n确定断开吗？",
                    "断开连接", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            try
            {
                string err;
                bool ok = Svc.TryDisconnect(dev, out err);
                Toast(ok ? "已断开 · " + dev.DisplayName : "断开失败：" + err);
                Log.Write("Disconnect " + dev.DisplayName + " => " + (ok ? "ok" : err));
            }
            catch (Exception ex)
            {
                Log.Error("DisconnectDevice", ex);
                Toast("断开失败：" + ex.Message);
            }
            RefreshAfterOp();
            RefreshLater(2200);
            Gatt.Kick();
        }

        public void UnpairDevice(BtDevice d)
        {
            string err = null;
            bool ok = false;
            try { ok = Svc.TryUnpair(d, out err); }
            catch (Exception ex) { Log.Error("UnpairDevice", ex); err = ex.Message; }
            if (ok)
            {
                Toast("已解除配对 · " + d.DisplayName);
                if (string.Equals(Cfg.SelectedAddress, d.Key, StringComparison.OrdinalIgnoreCase))
                {
                    Cfg.SelectedAddress = "";
                    Cfg.Save();
                }
            }
            else Toast("解除配对失败：" + err);
            // 解绑后设备要从列表消失，必须全量扫描；推后一点让协议栈先处理完
            RefreshLater(1200);
        }

        public void OpenBluetoothSettings()
        {
            try { System.Diagnostics.Process.Start("ms-settings:bluetooth"); }
            catch (Exception ex) { Log.Error("OpenBluetoothSettings", ex); }
        }

        /// <summary>打开设备管理器（外接设备没有「连接」按钮，给个查看详情的地方）。</summary>
        public void OpenDeviceManager()
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = "devmgmt.msc";
                psi.UseShellExecute = true;
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex) { Log.Error("OpenDeviceManager", ex); }
        }

        public void OpenConfigFile()
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                psi.FileName = Cfg.Path;
                psi.UseShellExecute = true;
                System.Diagnostics.Process.Start(psi);
            }
            catch
            {
                try
                {
                    System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo();
                    psi.FileName = "notepad.exe";
                    psi.Arguments = "\"" + Cfg.Path + "\"";
                    psi.UseShellExecute = true;
                    System.Diagnostics.Process.Start(psi);
                }
                catch (Exception ex) { Log.Error("OpenConfigFile", ex); }
            }
        }

        private System.Windows.Forms.Timer _later;

        /// <summary>延迟刷新：多次调用合并成一次，避免短时间反复扫描。</summary>
        private void RefreshLater(int ms)
        {
            if (_later == null)
            {
                _later = new System.Windows.Forms.Timer();
                _later.Tick += delegate
                {
                    _later.Stop();
                    RefreshNow(false);
                };
            }
            _later.Stop();
            _later.Interval = ms;
            _later.Start();
        }

        /// <summary>提示条统一走状态栏气泡：无论停在哪个界面，都从任务栏通知区弹出。</summary>
        private void Toast(string msg)
        {
            ToastForm.Show(msg);
        }

        // ------------------------------------------------------------ 托盘

        /// <summary>
        /// 鼠标在托盘图标上移动：记录图标所在位置（悬停期间以此为中心判定「是否还在附近」）。
        /// 注意不能用「最后一次移动时间」判离——鼠标停稳后不再有 MouseMove，
        /// 按时间判会把静止悬停误判成离开，信息卡闪一下就收起。
        /// </summary>
        private void OnTrayMouseMove()
        {
            DateTime now = DateTime.Now;
            Point p = Native.CursorPos();
            bool near = !_trayHoverPoint.IsEmpty
                && Math.Abs(p.X - _trayHoverPoint.X) < 140 && Math.Abs(p.Y - _trayHoverPoint.Y) < 140;
            if (!near) _trayHoverStart = now;   // 从远处新进入图标区域
            _trayHoverPoint = p;
        }

        /// <summary>显隐巡检：光标停在托盘附近约 0.3 秒弹出；只有光标真正离开托盘区域才收起。</summary>
        private void OnTipTick()
        {
            try
            {
                DateTime now = DateTime.Now;
                Point cur = Native.CursorPos();
                bool nearTray = !_trayHoverPoint.IsEmpty
                    && Math.Abs(cur.X - _trayHoverPoint.X) < 160 && Math.Abs(cur.Y - _trayHoverPoint.Y) < 160;
                bool tipHot = _tip != null && !_tip.IsDisposed && _tip.Visible && _tip.ContainsCursor();

                if (_tip != null && !_tip.IsDisposed && _tip.Visible)
                {
                    if (nearTray || tipHot)
                    {
                        _tipOutsideTicks = 0;
                        _tip.UpdateData(Devices, Cfg);   // 悬停期间电量变了就地刷新
                        return;
                    }
                    // 连续两次巡检都在区域外才收起，避免边界抖动闪断
                    if (++_tipOutsideTicks >= 2) HideTrayTip();
                    return;
                }

                _tipOutsideTicks = 0;
                if (nearTray && _trayHoverStart != DateTime.MinValue
                    && (now - _trayHoverStart).TotalMilliseconds >= 300)
                    ShowTrayTip();
                else if (!nearTray)
                {
                    _trayHoverStart = DateTime.MinValue;
                    _trayHoverPoint = Point.Empty;
                }
            }
            catch { }
        }

        private void ShowTrayTip()
        {
            try
            {
                if (_tip == null || _tip.IsDisposed)
                {
                    _tip = new TrayTipForm();
                    _tip.Clicked = delegate { HideTrayTip(); ShowPanel(); };
                }
                _tip.UpdateData(Devices, Cfg);
                _tip.ShowNear(_trayHoverPoint.IsEmpty ? Native.CursorPos() : _trayHoverPoint);
            }
            catch (Exception ex) { Log.Error("ShowTrayTip", ex); }
        }

        private void HideTrayTip()
        {
            try
            {
                _tipOutsideTicks = 0;
                if (_tip != null && !_tip.IsDisposed && _tip.Visible) _tip.Hide();
            }
            catch { }
        }

        private void ShowTrayMenu()
        {
            if (_menu != null) { _menu.Dispose(); _menu = null; }

            _menu = new ContextMenuStrip();
            _menu.Renderer = new DarkRenderer();
            _menu.ShowImageMargin = false;
            _menu.Font = Ui.F(12.5f);
            _menu.BackColor = ColorTranslator.FromHtml("#20252F");
            _menu.ForeColor = Ui.Text;

            ToolStripMenuItem open = new ToolStripMenuItem("打开控制面板");
            open.Font = Ui.F(12.5f, FontStyle.Bold);
            open.Click += delegate { ShowPanel(); };
            _menu.Items.Add(open);

            ToolStripMenuItem refresh = new ToolStripMenuItem("刷新电量");
            refresh.Click += delegate { RefreshNow(true); };
            _menu.Items.Add(refresh);

            ToolStripMenuItem side = new ToolStripMenuItem("收起为侧边栏");
            side.Click += delegate { CollapseToSide(Cfg.SideDock); };
            _menu.Items.Add(side);

            ToolStripMenuItem pin = new ToolStripMenuItem("窗口置顶");
            pin.Checked = Cfg.PinTop;
            pin.Click += delegate
            {
                Cfg.PinTop = !Cfg.PinTop;
                ApplyPinTop();
                Cfg.Save();
            };
            _menu.Items.Add(pin);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem show = new ToolStripMenuItem("托盘显示");
            for (int i = 0; i < Devices.Count; i++)
            {
                BtDevice d = Devices[i];
                if (!d.Connected && !Cfg.ShowDisconnected) continue;
                // 只提供能显示电量的设备：选一台没有电量通道的外接设备，托盘图标会变成空白
                if (!d.Battery.HasValue) continue;
                ToolStripMenuItem item = new ToolStripMenuItem(
                    d.ShortName(24) + "   " + d.Battery.Value + "%");
                item.Checked = string.Equals(d.Key, Cfg.SelectedAddress, StringComparison.OrdinalIgnoreCase);
                BtDevice captured = d;
                item.Click += delegate
                {
                    Cfg.SelectedAddress = captured.Key;
                    Cfg.LowestBatteryOnly = false;
                    Cfg.Save();
                    UpdateTrayIcon();
                    if (_form != null && !_form.IsDisposed) _form.Invalidate();
                };
                show.DropDownItems.Add(item);
            }
            if (show.DropDownItems.Count == 0)
            {
                ToolStripMenuItem empty = new ToolStripMenuItem("（没有能显示电量的设备）");
                empty.Enabled = false;
                show.DropDownItems.Add(empty);
            }
            show.DropDownItems.Add(new ToolStripSeparator());
            ToolStripMenuItem lowest = new ToolStripMenuItem("自动：显示电量最低的设备");
            lowest.Checked = Cfg.LowestBatteryOnly;
            lowest.Click += delegate
            {
                Cfg.LowestBatteryOnly = true;
                Cfg.Save();
                UpdateTrayIcon();
                if (_form != null && !_form.IsDisposed) _form.Invalidate();
            };
            show.DropDownItems.Add(lowest);
            _menu.Items.Add(show);

            ToolStripMenuItem style = new ToolStripMenuItem("图标样式");
            AddStyleItem(style, "蓝牙图标", "bt");
            AddStyleItem(style, "数字", "number");
            AddStyleItem(style, "圆环", "ring");
            AddStyleItem(style, "电池", "battery");
            AddStyleItem(style, "自定义图片", "image");
            _menu.Items.Add(style);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem auto = new ToolStripMenuItem("开机自启");
            auto.Checked = Startup.IsEnabled();
            auto.Click += delegate
            {
                bool on = !Startup.IsEnabled();
                Startup.Set(on);
                Cfg.AutoStart = on;
                Cfg.Save();
            };
            _menu.Items.Add(auto);

            ToolStripMenuItem settings = new ToolStripMenuItem("设置…");
            settings.Click += delegate { ShowSettings(); };
            _menu.Items.Add(settings);

            _menu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exit = new ToolStripMenuItem("退出");
            exit.Click += delegate { ExitApp(); };
            _menu.Items.Add(exit);

            _menu.Show(Cursor.Position);
        }

        private void AddStyleItem(ToolStripMenuItem parent, string text, string style)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.Checked = Cfg.IconStyle == style;
            item.Click += delegate
            {
                Cfg.IconStyle = style;
                Cfg.Save();
                UpdateTrayIcon();
                if (_settings != null && !_settings.IsDisposed) _settings.Close();
            };
            parent.DropDownItems.Add(item);
        }

        public void ExitApp()
        {
            Log.Write("退出");
            if (_timer != null) _timer.Stop();
            if (_tipTimer != null) _tipTimer.Stop();
            if (_tip != null) { try { _tip.Close(); _tip.Dispose(); } catch { } _tip = null; }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            if (_icon != null) _icon.Dispose();
            ExitThread();
        }

        // ------------------------------------------------------------ 通知

        private void Notify(DeviceChanges c)
        {
            if (Cfg.NotifyLowBattery)
            {
                for (int i = 0; i < c.BatteryChanged.Count; i++)
                {
                    BtDevice d = c.BatteryChanged[i];
                    if (!d.Battery.HasValue || !d.Connected) continue;
                    int pct = d.Battery.Value;
                    int last;
                    if (pct <= Cfg.LowBatteryThreshold)
                    {
                        if (_lowNotified.TryGetValue(d.Key, out last) && last <= pct) continue;
                        _lowNotified[d.Key] = pct;
                        Balloon("电量偏低 · " + d.DisplayName, "剩余 " + pct + "%，建议尽快充电。");
                    }
                    else if (pct > Cfg.LowBatteryThreshold + 5)
                    {
                        _lowNotified.Remove(d.Key);
                    }
                }
            }

            if (Cfg.NotifyReconnect)
                for (int i = 0; i < c.Connected.Count; i++)
                    Balloon("设备已连接", c.Connected[i].DisplayName + " 已接入");

            if (Cfg.NotifyDisconnect)
                for (int i = 0; i < c.Disconnected.Count; i++)
                    Balloon("设备已断开", c.Disconnected[i].DisplayName + " 已离线");

            if (Cfg.NotifyAdded)
                for (int i = 0; i < c.Added.Count; i++)
                    Balloon("发现新设备", c.Added[i].DisplayName);

            if (Cfg.NotifyRemoved)
                for (int i = 0; i < c.Removed.Count; i++)
                    Balloon("设备已移除", c.Removed[i].DisplayName);
        }

        /// <summary>通知气泡：与 Toast 同一通道，固定从状态栏弹出（不再走系统托盘气泡）。</summary>
        private void Balloon(string title, string text)
        {
            ToastForm.Show(title, text);
        }

        // ------------------------------------------------------------ 其它

        public static bool SystemUsesLightTheme()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k == null) return false;
                    object v = k.GetValue("SystemUsesLightTheme");
                    if (v is int) return (int)v == 1;
                }
            }
            catch { }
            return false;
        }

        private void ListenForActivation()
        {
            try
            {
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "BlueDevice.ShowPanel");
                _listener = new Thread(delegate()
                {
                    while (true)
                    {
                        _showEvent.WaitOne();
                        try
                        {
                            MainForm f = _form;
                            if (f != null && !f.IsDisposed && f.IsHandleCreated)
                                f.BeginInvoke(new MethodInvoker(ShowPanel));
                        }
                        catch { }
                    }
                });
                _listener.IsBackground = true;
                _listener.Start();
            }
            catch (Exception ex)
            {
                Log.Error("ListenForActivation", ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_tipTimer != null) _tipTimer.Dispose();
                if (_tip != null) { try { _tip.Dispose(); } catch { } }
                if (_tray != null) _tray.Dispose();
                if (_icon != null) _icon.Dispose();
                if (_menu != null) _menu.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>仅用于界面自检：强制把设备标记成充电中（--demo-charge）。</summary>
    internal static class Demo
    {
        public static bool ForceCharge;
    }

    /// <summary>命令行诊断：--dump 把当前扫描结果写入文本文件，便于排查。</summary>
    internal static class Diag
    {
        /// <summary>命令行验证 GATT 电量 / 充电判定（--charge）。</summary>
        public static void Charge()
        {
            StringBuilder sb = new StringBuilder();
            Aep.Ensure();
            Aep.WaitFirst(3000);

            Config cfg = Config.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice.toml"));
            Gatt.Enabled = cfg.ChargeDetect;
            Gatt.Start();

            BtService svc = new BtService();
            svc.Scan();                     // 登记电池服务节点
            for (int round = 1; round <= 2; round++)
            {
                Gatt.Kick();
                Thread.Sleep(12000);        // 首次 GATT 建链 + 读取要几秒
                List<BtDevice> list = svc.Scan();
                sb.AppendLine("第 " + round + " 轮 " + DateTime.Now.ToString("HH:mm:ss"));
                DumpChargeList(sb, list);
                sb.AppendLine();
            }

            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_charge.txt"),
                sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// 观察推送延迟（--push 秒数）：订阅电量推送后记录每次电量变化的时间点，
        /// 用来确认「插上充电线到界面更新」到底花了多久。
        /// </summary>
        public static void Push(int seconds)
        {
            Aep.Ensure();
            Aep.WaitFirst(2500);

            Config cfg = Config.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice.toml"));
            Gatt.Enabled = true;
            Gatt.Notify = cfg.ChargeNotify;
            Gatt.IntervalSeconds = 30;              // 只看推送，别让轮询掩盖效果
            Gatt.Start();

            BtService svc = new BtService();
            svc.Scan();
            Gatt.Kick();

            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_push.txt");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("推送观测开始 " + DateTime.Now.ToString("HH:mm:ss.fff")
                + "   持续 " + seconds + " 秒，期间插拔充电线即可看到延迟");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

            Dictionary<string, int> last = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            DateTime end = DateTime.Now.AddSeconds(Math.Max(10, seconds));
            while (DateTime.Now < end)
            {
                List<BtDevice> list = svc.Scan();
                for (int i = 0; i < list.Count; i++)
                {
                    BtDevice d = list[i];
                    ChargeSample s = Gatt.Get(d.Address);
                    if (s == null) continue;
                    int old;
                    bool fresh = !last.TryGetValue(d.Address, out old);
                    if (!fresh && old == s.Level) continue;
                    last[d.Address] = s.Level;

                    sb.AppendLine(DateTime.Now.ToString("HH:mm:ss.fff")
                        + "  " + d.DisplayName
                        + "  level=" + (s.Level < 0 ? "-" : s.Level.ToString())
                        + "  charging=" + d.Charging
                        + "  bat=" + (d.Battery.HasValue ? d.Battery.Value.ToString() : "-")
                        + "  subs=" + Gatt.LiveSubs
                        + (fresh ? "  (首次)" : "  ← 变化"));
                    File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
                }
                Thread.Sleep(250);
            }
            sb.AppendLine("结束 " + DateTime.Now.ToString("HH:mm:ss.fff"));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>dump 已连接设备的厂商私有服务特征（--vendor 秒数）。</summary>
        public static void Vendor(int seconds)
        {
            Aep.Ensure();
            Aep.WaitFirst(2500);
            BtService svc = new BtService();
            List<BtDevice> list = svc.Scan();

            BtDevice pick = null;
            for (int i = 0; i < list.Count; i++) if (list[i].Connected) { pick = list[i]; break; }
            if (pick == null) { Console.WriteLine("没有已连接设备"); return; }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("目标：" + pick.DisplayName + "  " + pick.Address);
            DateTime end = DateTime.Now.AddSeconds(Math.Max(5, seconds));
            while (DateTime.Now < end)
            {
                ChargeSample c = Gatt.ReadNow(pick.Address);
                int pnp = -1;
                List<BtDevice> now = svc.Scan();
                for (int i = 0; i < now.Count; i++)
                    if (string.Equals(now[i].Address, pick.Address, StringComparison.OrdinalIgnoreCase) && now[i].Battery.HasValue)
                        pnp = now[i].Battery.Value;
                sb.AppendLine(DateTime.Now.ToString("HH:mm:ss") + "  2A19=" + (c == null ? "fail" : c.Level.ToString())
                    + "  pnp=" + (pnp < 0 ? "-" : pnp.ToString()));
                sb.Append(Gatt.DumpVendor(pick.Address));
                Thread.Sleep(4000);
            }
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_vendor.txt"),
                sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>逐次采样同一台设备的原始读数（--sample 秒数），用来观察充电时的变化。</summary>
        public static void Sample(int seconds)
        {
            Aep.Ensure();
            Aep.WaitFirst(2500);
            BtService svc = new BtService();
            List<BtDevice> list = svc.Scan();

            BtDevice pick = null;
            for (int i = 0; i < list.Count; i++) if (list[i].Connected) { pick = list[i]; break; }
            if (pick == null) { Console.WriteLine("没有已连接设备"); return; }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("采样目标：" + pick.DisplayName + "  " + pick.Address);
            DateTime end = DateTime.Now.AddSeconds(Math.Max(5, seconds));
            while (DateTime.Now < end)
            {
                ChargeSample s = Gatt.ReadNow(pick.Address);
                int pnp = -1;
                List<BtDevice> now = svc.Scan();
                for (int i = 0; i < now.Count; i++)
                    if (string.Equals(now[i].Address, pick.Address, StringComparison.OrdinalIgnoreCase) && now[i].Battery.HasValue)
                        pnp = now[i].Battery.Value;
                sb.AppendLine(DateTime.Now.ToString("HH:mm:ss")
                    + "  gatt=" + (s == null ? "fail" : (s.Level < 0 ? "-" : s.Level.ToString()))
                    + "  pnp=" + (pnp < 0 ? "-" : pnp.ToString())
                    + "  connected=" + (now.Count > 0 && now[0].Connected)
                    + "  extra=" + (s == null ? "" : s.Extra));
                Thread.Sleep(5000);
            }
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_sample.txt"),
                sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>
        /// 全量 GATT 特征枚举 + 短时观察（--probe-gatt [MAC]）：
        /// 1) 列出该设备在 PnP 里的全部 GATT 服务节点，逐个打开、枚举全部特征（UUID / 属性 / 当前值）；
        /// 2) 每 4 秒走一次真实 Store 判定路径，打印 level / charging / known 的变化。
        /// 用来回答「这台设备到底把充电状态放在哪个特征里」「涨点推断为什么没生效」。
        /// </summary>
        public static void ProbeGatt(string macFilter, int seconds)
        {
            StringBuilder sb = new StringBuilder();
            string filter = "";
            if (!string.IsNullOrEmpty(macFilter))
            {
                filter = macFilter.Replace(":", "").Replace("-", "").ToUpperInvariant();
                sb.AppendLine("过滤 MAC：" + filter);
            }
            sb.AppendLine("时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

            // 当前登记的电池服务节点（PollAll 实际会轮询的清单）
            List<KeyValuePair<string, string>> reg = Gatt.Services();
            sb.AppendLine();
            sb.AppendLine("== 已登记的电池服务节点（PollAll 轮询清单）==");
            for (int i = 0; i < reg.Count; i++)
                sb.AppendLine("  " + reg[i].Key + " → " + reg[i].Value);

            // 全部 GATT 服务节点（不限 180F / 1912），逐特征 dump 当前值
            sb.AppendLine();
            sb.AppendLine("== 全部 GATT 服务与特征 ==");
            sb.Append(Gatt.DumpAllServices(filter));

            // 观察循环：真实 Store 路径
            List<KeyValuePair<string, string>> bats = Gatt.Services();
            string watch = null;
            for (int i = 0; i < bats.Count; i++)
                if (filter.Length == 0 || bats[i].Key == filter) { watch = bats[i].Key; break; }
            sb.AppendLine();
            sb.AppendLine("== 观察循环（每 4 秒一次真实 Store 判定）目标 " + (watch ?? "(无)") + " ==");
            if (watch != null)
            {
                Gatt.Enabled = true;
                int rounds = Math.Max(3, seconds / 4);
                for (int r = 1; r <= rounds; r++)
                {
                    ChargeSample s = Gatt.ReadAndStore(watch);
                    sb.AppendLine(DateTime.Now.ToString("HH:mm:ss.fff")
                        + "  round=" + r
                        + "  level=" + (s == null ? "fail" : (s.Level < 0 ? "-" : s.Level.ToString()))
                        + "  charging=" + (s == null ? "-" : s.Charging.ToString())
                        + "  full=" + (s == null ? "-" : s.Full.ToString())
                        + "  known=" + (s == null ? "-" : s.Known.ToString())
                        + "  vendor=" + (s == null || s.Vendor.Length == 0 ? "-" : s.Vendor));
                    Thread.Sleep(4000);
                }
            }

            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_gatt.txt"),
                sb.ToString(), new UTF8Encoding(false));
        }

        private static void DumpChargeList(StringBuilder sb, List<BtDevice> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                BtDevice d = list[i];
                ChargeSample s = Gatt.Get(d.Address);
                sb.AppendLine(string.Format(
                    "{0} | {1} | connected={2} | bat={3} | charging={4} | full={5} | known={6} | gattLevel={7} | at={8} | vendor={9}",
                    d.Address, d.DisplayName, d.Connected,
                    d.Battery.HasValue ? d.Battery.Value.ToString() : "null",
                    d.Charging, d.ChargeFull, d.ChargingKnown,
                    s == null ? "-" : (s.Level >= 0 ? s.Level.ToString() : "-"),
                    s == null || s.At == DateTime.MinValue ? "-" : s.At.ToString("HH:mm:ss"),
                    s == null || s.Vendor.Length == 0 ? "-" : s.Vendor));
            }
        }

        /// <summary>命令行验证 BLE 连接 / 断开（--ble-connect / --ble-disconnect）。</summary>
        public static void Ble(string mac, bool connect)
        {
            StringBuilder sb = new StringBuilder();
            Aep.Ensure();
            Aep.WaitFirst(3000);

            BtService svc = new BtService();
            List<BtDevice> list = svc.Scan();
            BtDevice dev = BtDevice.FindByAddress(list, mac);
            if (dev == null)
            {
                sb.AppendLine("mac=" + mac + " 未扫描到该设备");
            }
            else
            {
                sb.AppendLine("dev=" + dev.DisplayName + " ble=" + dev.IsBle + " inst=" + dev.InstanceId);
                bool disabled = false;
                bool known = Pnp.IsDisabled(dev.InstanceId, out disabled);
                sb.AppendLine("nodeKnown=" + known + " disabled=" + disabled + " elevated=" + Pnp.IsElevated);

                DateTime t0 = DateTime.UtcNow;
                string err = null;
                bool ok;
                try { ok = svc.ToggleBleLink(dev, connect, out err); }
                catch (Exception ex) { ok = false; err = ex.GetType().Name + ": " + ex.Message; }
                sb.AppendLine("action=" + (connect ? "connect" : "disconnect")
                    + " ok=" + ok + " err=" + (err ?? "-")
                    + " cost=" + (int)(DateTime.UtcNow - t0).TotalMilliseconds + "ms");

                Thread.Sleep(1200);
                bool conn, paired;
                bool k = Aep.TryGet(mac, out conn, out paired);
                sb.AppendLine("aepKnown=" + k + " connected=" + conn + " paired=" + paired);

                list = svc.Scan();
                BtDevice after = BtDevice.FindByAddress(list, mac);
                sb.AppendLine("afterScan=" + (after == null ? "设备不在列表中" : "connected=" + after.Connected
                    + " bat=" + (after.Battery.HasValue ? after.Battery.Value.ToString() : "-")));
            }

            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_ble.txt"),
                sb.ToString(), Encoding.UTF8);
        }

        /// <summary>对比 SetupAPI 与 Configuration Manager 两条读取路径，定位电量读不到的原因。</summary>
        public static void ProbeApi()
        {
            StringBuilder sb = new StringBuilder();
            Guid cls = Native.GUID_DEVCLASS_BLUETOOTH;
            IntPtr set = Native.SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT);
            sb.AppendLine("set=" + set);
            if (set != IntPtr.Zero)
            {
                for (int i = 0; i < 200; i++)
                {
                    Native.SP_DEVINFO_DATA did = Native.SP_DEVINFO_DATA.Create();
                    if (!Native.SetupDiEnumDeviceInfo(set, i, ref did)) break;
                    StringBuilder id = new StringBuilder(512);
                    int need0;
                    if (!Native.SetupDiGetDeviceInstanceIdW(set, ref did, id, 512, out need0)) continue;
                    string inst = id.ToString();
                    if (inst.IndexOf("DEV_", StringComparison.OrdinalIgnoreCase) < 0) continue;

                    Native.PropertyKey key = Native.PKEY_BT_BATTERY;
                    byte[] buf = new byte[16];
                    uint type, need;
                    bool ok = Native.SetupDiGetDevicePropertyW(set, ref did, ref key, out type, buf, 16, out need, 0);
                    int err = Marshal.GetLastWin32Error();

                    uint csize = 16;
                    uint ctype;
                    byte[] cbuf = new byte[16];
                    int cm = Native.CM_Get_DevNode_PropertyW(did.DevInst, ref key, out ctype, cbuf, ref csize, 0);

                    sb.AppendLine(inst);
                    sb.AppendLine("  SetupDi ok=" + ok + " err=" + err + " type=" + type + " need=" + need
                        + " val=" + (ok ? buf[0].ToString() : "-") + " devInst=" + did.DevInst);
                    sb.AppendLine("  CM      ret=" + cm + " type=" + ctype + " size=" + csize
                        + " val=" + (cm == 0 ? cbuf[0].ToString() : "-"));
                }
                Native.SetupDiDestroyDeviceInfoList(set);
            }
            File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_probe.txt"),
                sb.ToString(), new UTF8Encoding(false));
        }

        /// <summary>把三种图标样式渲染成对照图，便于检查绘制效果。</summary>
        public static void DumpIcons()
        {
            try
            {
                Config cfg = Config.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice.toml"));
                int cell = 64, cols = 6, rows = 4;
                // 三种样式 × 亮/暗背景 × 连接/断开，拼成对照图
                using (Bitmap bmp2 = new Bitmap(cell * cols, cell * rows))
                using (Graphics g2 = Graphics.FromImage(bmp2))
                {
                    g2.Clear(ColorTranslator.FromHtml("#202020"));
                    using (SolidBrush lb = new SolidBrush(ColorTranslator.FromHtml("#F3F3F3")))
                        g2.FillRectangle(lb, 0, cell, cell * cols, cell);

                    string[] styles2 = new string[] { "bt", "number", "ring", "battery", "bt", "bt" };
                    int[] values2 = new int[] { 74, 74, 74, 6, 15, 100 };
                    bool[] conn2 = new bool[] { true, true, true, false, false, true };

                    for (int i = 0; i < cols; i++)
                    {
                        for (int row = 0; row < rows; row++)
                        {
                            Config c2 = Config.Load(cfg.Path);
                            c2.IconStyle = styles2[i];
                            c2.FollowConnectionColor = row != 2;

                            BtDevice d = new BtDevice();
                            d.Battery = values2[i];
                            d.Connected = row == 0 ? true : (row == 1 ? false : conn2[i]);
                            if (row == 3) { d.Connected = true; d.Charging = true; }

                            using (Icon ico = IconFactory.Build(c2, d, row == 1, row == 0 ? (i == 5 ? 12 : 3) : -1))
                            using (Bitmap ib = ico.ToBitmap())
                                g2.DrawImage(ib, i * cell + (cell - 32) / 2, row * cell + (cell - 32) / 2, 32, 32);
                        }
                    }
                    bmp2.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_icons.png"),
                        System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            catch (Exception ex)
            {
                Log.Error("DumpIcons", ex);
            }
        }

        /// <summary>--local：打印外接 USB 设备的归并结果与「是否外接」判定过程。</summary>
        public static void DumpLocal()
        {
            try
            {
                LocalDevices.Verbose = true;
                LocalDevices.Trace.Length = 0;
                LocalDevices.Invalidate();   // 诊断要看实时判定过程，不走缓存
                List<BtDevice> list = LocalDevices.Scan();

                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.AppendLine("本地设备 count=" + list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    BtDevice d = list[i];
                    sb.AppendLine(string.Format("[{0}] {1} | kind={2} | bat={3} | id={4} | inst={5}",
                        d.Link, d.Name, d.Kind, d.Battery.HasValue ? d.Battery.Value.ToString() : "null",
                        d.Id, d.InstanceId));
                }
                sb.AppendLine();
                sb.Append(LocalDevices.Trace.ToString());
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_local.txt"),
                    sb.ToString(), new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex) { Log.Error("Diag.DumpLocal", ex); }
        }

        /// <summary>--probe：在蓝牙类设备节点上扫描两个属性集的 pid 1..40，
        /// 并用 CM_Get_Child 数子节点，用于校准连接态判定依据。</summary>
        public static void ProbeProps()
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                Guid cls = Native.GUID_DEVCLASS_BLUETOOTH;
                IntPtr set = Native.SetupDiGetClassDevs(ref cls, IntPtr.Zero, IntPtr.Zero, Native.DIGCF_PRESENT);
                if (set == IntPtr.Zero || set == new IntPtr(-1)) { sb.AppendLine("打开设备集失败"); return; }
                Guid fmtA = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");
                Guid fmtB = new Guid("4340A6C5-93FA-4706-972C-7B648008A5A7");
                try
                {
                    for (int i = 0; i < 256; i++)
                    {
                        Native.SP_DEVINFO_DATA did = Native.SP_DEVINFO_DATA.Create();
                        if (!Native.SetupDiEnumDeviceInfo(set, i, ref did)) break;

                        // 顺带做子节点遍历对照：节点自身状态 + 子节点数 + 第一个子节点状态
                        int child, n = 0, guard = 0;
                        uint nst, npb;
                        if (Native.CM_Get_DevNode_Status(out nst, out npb, did.DevInst, 0) == 0)
                            sb.AppendLine("node devinst=" + did.DevInst
                                + " status=0x" + nst.ToString("X") + " problem=" + npb);
                        if (Native.CM_Get_Child(out child, did.DevInst, 0) == 0)
                        {
                            uint cst, cpb;
                            Native.CM_Get_DevNode_Status(out cst, out cpb, child, 0);
                            n = 1;
                            int sib = child;
                            while (guard++ < 64 && Native.CM_Get_Sibling(out sib, sib, 0) == 0) n++;
                            sb.AppendLine("  children=" + n
                                + " firstChildStatus=0x" + cst.ToString("X") + " firstChildProblem=" + cpb);
                        }

                        for (int f = 0; f < 2; f++)
                        {
                            Guid fmt = f == 0 ? fmtA : fmtB;
                            for (int pid = 1; pid <= 40; pid++)
                            {
                                byte[] buf = new byte[16384]; uint t, need;
                                Native.PropertyKey k = new Native.PropertyKey(fmt, pid);
                                if (!Native.SetupDiGetDevicePropertyW(set, ref did, ref k, out t, buf,
                                    (uint)buf.Length, out need, 0)) continue;
                                if (need == 0 || need > buf.Length) continue;
                                string s;
                                if (t == 0x12 || t == 0x18 || t == 0x11)
                                    s = Encoding.Unicode.GetString(buf, 0, (int)need);
                                else
                                    s = BitConverter.ToString(buf, 0, Math.Min((int)need, 20));
                                s = s.Replace("\0", "|").TrimEnd('|');
                                if (s.IndexOf("BTHLE", StringComparison.OrdinalIgnoreCase) < 0
                                    && s.IndexOf("2AFD", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                sb.AppendLine("fmt=" + (f == 0 ? "A" : "B") + " pid=" + pid
                                    + " type=0x" + t.ToString("X") + " need=" + need
                                    + " :: " + (s.Length > 160 ? s.Substring(0, 160) + "..." : s));
                            }
                        }
                    }
                }
                finally { Native.SetupDiDestroyDeviceInfoList(set); }
            }
            finally
            {
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_probe.txt"),
                    sb.ToString(), new UTF8Encoding(false));
            }
        }

        public static void Dump()
        {            try
            {
                Config cfg = Config.Load(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice.toml"));
                Aep.Ensure();
                Aep.WaitFirst(3000);
                BtService svc = new BtService();
                List<BtDevice> list = svc.Scan();
                // 等 BleLink 后台轮询跑完第一轮，再扫一次看 stack 值
                Thread.Sleep(3500);
                list = svc.Scan();

                System.Text.StringBuilder sb = new System.Text.StringBuilder();
                sb.AppendLine("dpi scale=" + Ui.Scale + "  screen=" + System.Windows.Forms.Screen.PrimaryScreen.Bounds);
                sb.AppendLine("hasRadio=" + svc.HasRadio + "  radio=" + svc.RadioName
                    + "  err=" + svc.LastError);
                sb.AppendLine("count=" + list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    BtDevice d = list[i];
                    BtService.Complete(d);
                    sb.AppendLine(string.Format(
                        "[{14}] {0} | {1} | kind={2} | bat={3} | connected={4} | charging={5} | full={6} | remembered={7} | ble={8} | aep={9} | radio={10} | cod={11} | lastSeen={12} | inst={13} | id={15} | children={16} | disabled={17} | aepconn={18} | stack={19}",
                        string.IsNullOrEmpty(d.Address) ? "-" : d.Address, d.Name, d.Kind,
                        d.Battery.HasValue ? d.Battery.Value.ToString() : "null",
                        d.Connected, d.Charging, d.ChargeFull, d.Remembered, d.IsBle, d.AepKnown,
                        d.HasRadioInfo, d.ClassOfDevice,
                        d.LastSeen == DateTime.MinValue ? "-" : d.LastSeen.ToString("yyyy-MM-dd HH:mm"),
                        d.InstanceId, d.Link, d.Id, d.HasPnpChildren, d.Disabled, d.AepConn,
                        d.StackKnown ? (d.StackOnline ? "on" : "off") : "?"));
                }
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_dump.txt"),
                    sb.ToString(), new System.Text.UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Log.Error("Diag.Dump", ex);
            }
        }
    }

    internal static class Program
    {
        private static bool HasArg(string[] args, string name)
        {
            if (args == null) return false;
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static int ArgInt(string[] args, string name, int fallback)
        {
            string v = ValueOf(args, name);
            int n;
            if (v != null && int.TryParse(v, out n)) return n;
            return fallback;
        }

        private static string ValueOf(string[] args, string name)
        {
            if (args == null) return null;
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }

        [STAThread]
        private static void Main(string[] args)
        {
            Native.EnableDpiAwareness();
            Ui.InitScale();

            if (HasArg(args, "--local")) { Diag.DumpLocal(); return; }
            if (HasArg(args, "--probe")) { Diag.ProbeProps(); return; }

            if (HasArg(args, "--dump"))
            {
                Diag.Dump();
                return;
            }

            if (HasArg(args, "--icons"))
            {
                Diag.DumpIcons();
                return;
            }

            Demo.ForceCharge = HasArg(args, "--demo-charge");

            if (HasArg(args, "--vendor")) { Diag.Vendor(ArgInt(args, "--vendor", 12)); return; }

            if (HasArg(args, "--sample")) { Diag.Sample(ArgInt(args, "--sample", 60)); return; }

            if (HasArg(args, "--push")) { Diag.Push(ArgInt(args, "--push", 30)); return; }

            if (HasArg(args, "--charge"))
            {
                Diag.Charge();
                return;
            }

            if (HasArg(args, "--probe-gatt"))
            {
                string pm = ValueOf(args, "--probe-gatt");
                if (pm != null && pm.StartsWith("--")) pm = null;   // --probe-gatt --watch 45 这种写法
                Diag.ProbeGatt(pm, ArgInt(args, "--watch", 30));
                return;
            }

            string bc = ValueOf(args, "--ble-connect");
            if (bc != null) { Diag.Ble(bc, true); return; }
            string bd = ValueOf(args, "--ble-disconnect");
            if (bd != null) { Diag.Ble(bd, false); return; }

            // 提权实例：--pnp enable|disable "<instanceId>"，结果写文件由主实例读取
            if (HasArg(args, "--pnp"))
            {
                string act = null, inst = null;
                for (int i = 0; i < args.Length; i++)
                {
                    if (!string.Equals(args[i], "--pnp", StringComparison.OrdinalIgnoreCase)) continue;
                    if (i + 1 < args.Length) act = args[i + 1];
                    if (i + 2 < args.Length) inst = args[i + 2];
                }
                Pnp.RunCli(act, inst);
                return;
            }

            if (HasArg(args, "--probe"))
            {
                Diag.ProbeApi();
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 自检：--shot <png> 打开面板 → 画成位图 → 退出
            string shot = ValueOf(args, "--shot");
            if (shot != null)
            {
                TrayApp shotApp = new TrayApp(true, false, false, false, false);
                string what = ValueOf(args, "--shot-what");
                if (string.IsNullOrEmpty(what)) what = "panel";
                System.Windows.Forms.Timer shotTimer = new System.Windows.Forms.Timer();
                shotTimer.Interval = 1800;
                shotTimer.Tick += delegate
                {
                    shotTimer.Stop();
                    bool ok;
                    switch (what.ToLowerInvariant())
                    {
                        case "settings": ok = shotApp.CaptureSettings(shot); break;
                        case "notify": ok = shotApp.CaptureNotify(shot); break;
                        case "tip": ok = shotApp.CaptureTip(shot); break;
                        case "toast": ok = shotApp.CaptureToast(shot); break;
                        case "side":
                            shotApp.ShowSideDock();
                            Application.DoEvents();
                            ok = shotApp.CaptureSideDock(shot, true);
                            break;
                        case "sidenarrow":
                            shotApp.ShowSideDock();
                            Application.DoEvents();
                            ok = shotApp.CaptureSideDock(shot, false);
                            break;
                        default: ok = shotApp.CapturePanel(shot, ArgInt(args, "--shot-scroll", -1)); break;
                    }
                    Log.Write("shot " + what + " " + (ok ? "ok " : "fail ") + shot);
                    Application.Exit();
                };
                shotTimer.Start();
                Application.Run(shotApp);
                return;
            }

            bool created;
            using (Mutex mutex = new Mutex(true, "Local\\BlueDevice_SingleInstance", out created))
            {
                if (!created)
                {
                    try
                    {
                        EventWaitHandle ev = EventWaitHandle.OpenExisting("BlueDevice.ShowPanel");
                        ev.Set();
                    }
                    catch { }
                    return;
                }

                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    Log.Error("ThreadException", e.Exception);
                    MessageBox.Show("程序遇到问题：" + e.Exception.Message + "\n\n详情见 BlueDevice.log",
                        "BlueDevice", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Log.Error("Unhandled", e.ExceptionObject as Exception);
                };

                Application.Run(new TrayApp(HasArg(args, "--show"), HasArg(args, "--topmost"),
                    HasArg(args, "--settings"), HasArg(args, "--side"), HasArg(args, "--notify")));
            }
        }
    }
}
