using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

namespace BlueDevice
{
    /// <summary>配置：BlueDevice.toml（TOML 子集，可手改）。</summary>
    public class Config
    {
        public string Path = "";

        // [general]
        public int RefreshSeconds = 15;
        public bool ShowDisconnected = true;
        public int MaxNameLength = 22;
        public int LowBatteryThreshold = 20;
        public bool AutoStart = false;
        public bool ChargeDetect = true;   // 通过 GATT 读实时电量 / 判断充电
        public bool ChargeNotify = true;   // 用 GATT 推送（Notify）代替轮询，插电 1~2 秒内就能反映
        public int ChargePollSeconds = 0;  // 不支持推送的设备多久读一次（0 = 自动 5~10 秒）
        public List<string> NotifyWhitelist = new List<string>();   // 只用推送、不轮询的设备（MAC）
        public bool PinTop = false;        // 面板窗口置顶
        public bool Sidebar = false;       // 是否以侧边栏形态显示（收起状态）
        public string SideDock = "right";  // 侧边栏停靠边：left / right
        public int SideX = -1;             // 侧边栏自由拖动后的位置（-1 = 未设置，按 side_dock 贴边）
        public int SideY = -1;
        public bool ShowLocal = true;      // 列表里是否显示外接 USB / 2.4G 设备（不含蓝牙）

        // [icon]
        public string IconStyle = "bt";        // bt | number | ring | battery | image
        public bool FollowConnectionColor = true;
        public bool LowBatteryRed = true;
        public string RingColor = "#4CD082";
        public string RingBackground = "#3A404E";
        public string TextColor = "";              // 留空 = 跟随系统主题
        public string ConnectedColor = "#35D07F";
        public string DisconnectedColor = "#8A91A5";

        // [display]
        public string SelectedAddress = "";
        public bool LowestBatteryOnly = false;

        // [notify]
        public bool NotifyLowBattery = true;
        public bool NotifyReconnect = true;
        public bool NotifyDisconnect = true;
        public bool NotifyAdded = false;
        public bool NotifyRemoved = false;

        public Dictionary<string, string> Aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static readonly string[] NotAliasSections = new string[] { "" };

        // ---------------------------------------------------------------- 读写

        public static Config Load(string path)
        {
            Config c = new Config();
            c.Path = path;
            if (!File.Exists(path)) { c.Save(); return c; }

            string section = "";
            string[] lines;
            try { lines = File.ReadAllLines(path, Encoding.UTF8); }
            catch { return c; }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = StripComment(lines[i]).Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().Trim('"');
                string val = line.Substring(eq + 1).Trim();
                string sval = Unquote(val);

                if (section == "device_aliases")
                {
                    c.Aliases[key] = sval;
                    continue;
                }

                switch (section + "." + key.ToLowerInvariant())
                {
                    case ".refresh_seconds": c.RefreshSeconds = ToInt(val, 15); break;
                    case ".show_disconnected": c.ShowDisconnected = ToBool(val, true); break;
                    case ".max_name_length": c.MaxNameLength = ToInt(val, 22); break;
                    case ".low_battery_threshold": c.LowBatteryThreshold = ToInt(val, 20); break;
                    case ".autostart": c.AutoStart = ToBool(val, false); break;
                    case ".charge_detect": c.ChargeDetect = ToBool(val, true); break;
                    case ".charge_notify": c.ChargeNotify = ToBool(val, true); break;
                    case ".charge_poll_seconds": c.ChargePollSeconds = ToInt(val, 0); break;
                    case ".notify_whitelist": c.SetWhitelist(sval); break;
                    case ".pin_top": c.PinTop = ToBool(val, false); break;
                    case ".sidebar": c.Sidebar = ToBool(val, false); break;
                    case ".side_dock": c.SideDock = sval; break;
                    case ".side_x": c.SideX = ToInt(val, -1); break;
                    case ".show_local": c.ShowLocal = ToBool(val, true); break;
                    case ".side_y": c.SideY = ToInt(val, -1); break;
                    case "general.refresh_seconds": c.RefreshSeconds = ToInt(val, 15); break;
                    case "general.show_disconnected": c.ShowDisconnected = ToBool(val, true); break;
                    case "general.max_name_length": c.MaxNameLength = ToInt(val, 22); break;
                    case "general.low_battery_threshold": c.LowBatteryThreshold = ToInt(val, 20); break;
                    case "general.autostart": c.AutoStart = ToBool(val, false); break;
                    case "general.charge_detect": c.ChargeDetect = ToBool(val, true); break;
                    case "general.charge_notify": c.ChargeNotify = ToBool(val, true); break;
                    case "general.charge_poll_seconds": c.ChargePollSeconds = ToInt(val, 0); break;
                    case "general.notify_whitelist": c.SetWhitelist(sval); break;
                    case "general.pin_top": c.PinTop = ToBool(val, false); break;
                    case "general.sidebar": c.Sidebar = ToBool(val, false); break;
                    case "general.side_dock": c.SideDock = sval; break;
                    case "general.side_x": c.SideX = ToInt(val, -1); break;
                    case "general.show_local": c.ShowLocal = ToBool(val, true); break;
                    case "general.side_y": c.SideY = ToInt(val, -1); break;
                    case "icon.style": c.IconStyle = sval; break;
                    case "icon.follow_connection_color": c.FollowConnectionColor = ToBool(val, true); break;
                    case "icon.low_battery_red": c.LowBatteryRed = ToBool(val, true); break;
                    case "icon.ring_color": c.RingColor = sval; break;
                    case "icon.background_color": c.RingBackground = sval; break;
                    case "icon.font_color": c.TextColor = sval; break;
                    case "icon.connected_color": c.ConnectedColor = sval; break;
                    case "icon.disconnected_color": c.DisconnectedColor = sval; break;
                    case "display.selected": c.SelectedAddress = sval; break;
                    case "display.lowest_battery_only": c.LowestBatteryOnly = ToBool(val, false); break;
                    case "notify.low_battery": c.NotifyLowBattery = ToBool(val, true); break;
                    case "notify.reconnect": c.NotifyReconnect = ToBool(val, true); break;
                    case "notify.disconnect": c.NotifyDisconnect = ToBool(val, true); break;
                    case "notify.device_added": c.NotifyAdded = ToBool(val, false); break;
                    case "notify.device_removed": c.NotifyRemoved = ToBool(val, false); break;
                }
            }
            return c;
        }

        public void Save()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# BlueDevice 配置文件（TOML 子集，改完保存后重启程序生效）");
            sb.AppendLine();
            sb.AppendLine("[general]");
            sb.AppendLine("refresh_seconds = " + RefreshSeconds);
            sb.AppendLine("show_disconnected = " + Bool(ShowDisconnected));
            sb.AppendLine("max_name_length = " + MaxNameLength);
            sb.AppendLine("low_battery_threshold = " + LowBatteryThreshold);
            sb.AppendLine("autostart = " + Bool(AutoStart));
            sb.AppendLine("# 通过 GATT 读实时电量并判断是否在充电（占用极少，建议保持开启）");
            sb.AppendLine("charge_detect = " + Bool(ChargeDetect));
            sb.AppendLine("# 订阅设备的电量推送：插拔充电线的变化 1~2 秒内就能看到（设备不支持时自动退回轮询）");
            sb.AppendLine("charge_notify = " + Bool(ChargeNotify));
            sb.AppendLine("# 不支持推送的设备多久读一次电量（秒），0 = 自动（5~10 秒）");
            sb.AppendLine("charge_poll_seconds = " + ChargePollSeconds);
            sb.AppendLine("# 推送白名单：只订阅这些设备的电量推送、不再轮询（逗号分隔 MAC；留空 = 自动）");
            sb.AppendLine("notify_whitelist = \"" + string.Join(",", NotifyWhitelist.ToArray()) + "\"");
            sb.AppendLine("# 面板窗口是否置顶");
            sb.AppendLine("pin_top = " + Bool(PinTop));
            sb.AppendLine("# 是否以侧边栏形态显示（拖到屏幕左 / 右边缘会自动收起）");
            sb.AppendLine("sidebar = " + Bool(Sidebar));
            sb.AppendLine("side_dock = \"" + (SideDock == "left" ? "left" : "right") + "\"");
            sb.AppendLine("# 侧栏拖动后记住的位置（-1 = 未设置，按 side_dock 自动贴边）");
            sb.AppendLine("side_x = " + SideX);
            sb.AppendLine("# 设备列表里是否显示外接 USB / 2.4G 接收器 / U 盘（板载设备不显示）");
            sb.AppendLine("show_local = " + Bool(ShowLocal));
            sb.AppendLine("side_y = " + SideY);
            sb.AppendLine();
            sb.AppendLine("[icon]");
            sb.AppendLine("# style 可选：number（数字） / ring（圆环） / battery（电池） / image（自定义图片）");
            sb.AppendLine("style = \"" + IconStyle + "\"");
            sb.AppendLine("follow_connection_color = " + Bool(FollowConnectionColor));
            sb.AppendLine("low_battery_red = " + Bool(LowBatteryRed));
            sb.AppendLine("ring_color = \"" + RingColor + "\"");
            sb.AppendLine("background_color = \"" + RingBackground + "\"");
            sb.AppendLine("# 留空表示字体颜色跟随系统主题（浅色任务栏用深字，深色任务栏用白字）");
            sb.AppendLine("font_color = \"" + TextColor + "\"");
            sb.AppendLine("connected_color = \"" + ConnectedColor + "\"");
            sb.AppendLine("disconnected_color = \"" + DisconnectedColor + "\"");
            sb.AppendLine();
            sb.AppendLine("[display]");
            sb.AppendLine("# 托盘要显示电量的设备（MAC 地址）。留空则自动选择。");
            sb.AppendLine("selected = \"" + SelectedAddress + "\"");
            sb.AppendLine("# true = 忽略手动选择，始终显示已连接设备中电量最低的");
            sb.AppendLine("lowest_battery_only = " + Bool(LowestBatteryOnly));
            sb.AppendLine();
            sb.AppendLine("[notify]");
            sb.AppendLine("low_battery = " + Bool(NotifyLowBattery));
            sb.AppendLine("reconnect = " + Bool(NotifyReconnect));
            sb.AppendLine("disconnect = " + Bool(NotifyDisconnect));
            sb.AppendLine("device_added = " + Bool(NotifyAdded));
            sb.AppendLine("device_removed = " + Bool(NotifyRemoved));
            sb.AppendLine();
            sb.AppendLine("[device_aliases]");
            sb.AppendLine("# 设备名 = 别名，例如：");
            sb.AppendLine("# \"WH-1000XM6\" = \"Sony 耳机\"");
            foreach (KeyValuePair<string, string> kv in Aliases)
                sb.AppendLine("\"" + kv.Key.Replace("\"", "") + "\" = \"" + kv.Value.Replace("\"", "") + "\"");

            try { File.WriteAllText(Path, sb.ToString(), new UTF8Encoding(false)); }
            catch { }
        }

        public Color ParseColor(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            try
            {
                string h = hex.Trim();
                if (h.StartsWith("#")) h = h.Substring(1);
                if (h.Length == 6)
                {
                    int v = int.Parse(h, NumberStyles.HexNumber);
                    return Color.FromArgb(255, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
                }
            }
            catch { }
            return fallback;
        }

        private static string Bool(bool b) { return b ? "true" : "false"; }

        /// <summary>解析 "AA:BB:CC:DD:EE:FF, 11:22:..." 这样的白名单。</summary>
        private void SetWhitelist(string raw)
        {
            NotifyWhitelist.Clear();
            if (string.IsNullOrEmpty(raw)) return;
            string[] parts = raw.Split(new char[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string a = NormalizeAddress(parts[i]);
                if (a.Length == 17 && !NotifyWhitelist.Contains(a)) NotifyWhitelist.Add(a);
            }
        }

        /// <summary>把任意写法（含冒号 / 连字符 / 全小写）的地址统一成 AA:BB:CC:DD:EE:FF。</summary>
        public static string NormalizeAddress(string addr)
        {
            if (string.IsNullOrEmpty(addr)) return "";
            StringBuilder sb = new StringBuilder(12);
            for (int i = 0; i < addr.Length && sb.Length < 12; i++)
            {
                char c = addr[i];
                if (c == ':' || c == '-' || c == '&' || c == ' ') continue;
                if (!Uri.IsHexDigit(c)) return "";
                sb.Append(char.ToUpperInvariant(c));
            }
            if (sb.Length != 12) return "";
            StringBuilder outSb = new StringBuilder(17);
            for (int i = 0; i < 12; i += 2)
            {
                if (i > 0) outSb.Append(':');
                outSb.Append(sb[i]).Append(sb[i + 1]);
            }
            return outSb.ToString();
        }

        /// <summary>白名单增删（顺手归一化）。</summary>
        public void SetNotifyWhitelist(IEnumerable<string> addresses)
        {
            NotifyWhitelist.Clear();
            if (addresses == null) return;
            foreach (string a in addresses)
            {
                string n = NormalizeAddress(a);
                if (n.Length == 17 && !NotifyWhitelist.Contains(n)) NotifyWhitelist.Add(n);
            }
        }

        private static string StripComment(string line)
        {
            bool inQuote = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"') inQuote = !inQuote;
                else if (ch == '#' && !inQuote) return line.Substring(0, i);
            }
            return line;
        }

        private static string Unquote(string v)
        {
            v = v.Trim();
            if (v.Length >= 2 && v[0] == '"' && v[v.Length - 1] == '"')
                return v.Substring(1, v.Length - 2);
            return v;
        }

        private static int ToInt(string v, int def)
        {
            int n;
            return int.TryParse(Unquote(v), out n) ? n : def;
        }

        private static bool ToBool(string v, bool def)
        {
            string s = Unquote(v).ToLowerInvariant();
            if (s == "true" || s == "1" || s == "yes" || s == "on") return true;
            if (s == "false" || s == "0" || s == "no" || s == "off") return false;
            return def;
        }
    }

    /// <summary>开机自启（HKCU Run），以及简单日志。</summary>
    public static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "BlueDevice";

        public static bool IsEnabled()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    if (k == null) return false;
                    return k.GetValue(ValueName) != null;
                }
            }
            catch { return false; }
        }

        public static void Set(bool enabled)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (k == null) return;
                    if (enabled)
                        k.SetValue(ValueName, "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --tray");
                    else
                        k.DeleteValue(ValueName, false);
                }
            }
            catch { }
        }
    }

    public static class Log
    {
        private static readonly object Gate = new object();

        public static string FilePath
        {
            get { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice.log"); }
        }

        public static void Write(string msg)
        {
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(FilePath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine,
                        new UTF8Encoding(false));
                }
            }
            catch { }
        }

        public static void Error(string where, Exception ex)
        {
            Write("[" + where + "] " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);
        }
    }
}
