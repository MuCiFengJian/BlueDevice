using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace BlueDevice
{
    /// <summary>
    /// 设备节点的启用 / 禁用 —— BLE（低功耗）外设唯一的程序内「连接 / 断开」手段。
    ///
    /// 经典蓝牙（耳机、手柄）可以靠 bthprops 的服务开关连/断，但 BLE 设备不在那套 API 里：
    /// GATT 会因 HID 服务被系统独占而失败（实测 GattCommunicationStatus.Unreachable），
    /// 而 Windows 自己也没给应用层留强制断链的接口。真正有效且可逆的做法，
    /// 就是设备管理器里那个「禁用设备 / 启用设备」：禁用节点 → 系统丢掉链路 → 设备断开；
    /// 启用节点 → 系统重新枚举并自动重连。
    ///
    /// 这一步需要管理员权限，所以权限不足时会以 runas 方式调起自己的一个临时实例去执行，
    /// 托盘本体保持普通权限运行。
    /// </summary>
    internal static class Pnp
    {
        private const int DN_HAS_PROBLEM = 0x00000400;
        private const int CM_PROB_DISABLED = 0x16;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(out uint status, out uint problemNumber, uint devInst, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Disable_DevNode(uint devInst, int flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Enable_DevNode(uint devInst, int flags);

        public static bool IsElevated
        {
            get
            {
                try
                {
                    WindowsIdentity id = WindowsIdentity.GetCurrent();
                    WindowsPrincipal p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch { return false; }
            }
        }

        /// <summary>节点是否处于「已禁用」状态。</summary>
        public static bool IsDisabled(string instanceId, out bool disabled)
        {
            disabled = false;
            uint devInst;
            if (CM_Locate_DevNodeW(out devInst, instanceId, 0) != 0) return false;
            uint status, problem;
            if (CM_Get_DevNode_Status(out status, out problem, devInst, 0) != 0) return false;
            disabled = (status & DN_HAS_PROBLEM) != 0 && problem == CM_PROB_DISABLED;
            return true;
        }

        private static bool Apply(string instanceId, bool enable, out int code)
        {
            code = 0;
            uint devInst;
            int cr = CM_Locate_DevNodeW(out devInst, instanceId, 0);
            if (cr != 0) { code = cr; return false; }
            cr = enable ? CM_Enable_DevNode(devInst, 0) : CM_Disable_DevNode(devInst, 0);
            code = cr;
            return cr == 0;
        }

        /// <summary>启用 / 禁用设备节点；权限不足时自动提权执行。</summary>
        public static bool SetEnabled(string instanceId, bool enable, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(instanceId))
            {
                error = "找不到设备节点";
                return false;
            }

            int code;
            if (Apply(instanceId, enable, out code)) return true;

            // 权限不足 → 提权跑一个临时实例
            if (IsElevated)
            {
                error = "系统拒绝了操作（代码 " + code + "）";
                return false;
            }

            string why;
            if (RunElevated(instanceId, enable, out why)) return true;

            error = why;
            return false;
        }

        private static string ResultPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BlueDevice_pnp.txt"); }
        }

        /// <summary>以管理员身份执行一次操作，结果通过临时文件回传。</summary>
        private static bool RunElevated(string instanceId, bool enable, out string error)
        {
            error = null;
            try { if (File.Exists(ResultPath)) File.Delete(ResultPath); }
            catch { }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Process.GetCurrentProcess().MainModule.FileName;
                psi.Arguments = "--pnp " + (enable ? "enable" : "disable") + " \"" + instanceId + "\"";
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;

                using (Process p = Process.Start(psi))
                {
                    if (p == null)
                    {
                        error = "无法启动管理员进程";
                        return false;
                    }
                    if (!p.WaitForExit(30000))
                    {
                        error = "等待管理员操作超时";
                        return false;
                    }
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // 1223 = 用户在 UAC 弹窗点了「否」
                error = ex.NativeErrorCode == 1223
                    ? "已取消管理员授权，操作未执行"
                    : "无法提权：" + ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                error = "无法提权：" + ex.Message;
                return false;
            }

            // 读回结果
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    if (File.Exists(ResultPath))
                    {
                        string txt = File.ReadAllText(ResultPath, Encoding.UTF8).Trim();
                        try { File.Delete(ResultPath); } catch { }
                        if (txt.StartsWith("ok")) return true;
                        error = txt.Length > 3 ? txt.Substring(3) : "操作失败";
                        return false;
                    }
                }
                catch { }
                Thread.Sleep(100);
            }
            error = "管理员进程没有返回结果";
            return false;
        }

        /// <summary>命令行入口：--pnp enable|disable "&lt;instanceId&gt;"（由提权实例调用）。</summary>
        public static void RunCli(string action, string instanceId)
        {
            bool enable = string.Equals(action, "enable", StringComparison.OrdinalIgnoreCase);
            int code;
            bool ok = Apply(instanceId, enable, out code);
            string txt = ok ? "ok" : "no 系统拒绝（代码 " + code + "）";
            try { File.WriteAllText(ResultPath, txt, Encoding.UTF8); }
            catch { }
        }
    }
}
