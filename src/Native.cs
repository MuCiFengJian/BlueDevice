using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace BlueDevice
{
    /// <summary>Windows 原生 API 封装：SetupAPI 读电量、bthprops 读连接状态与服务启停。</summary>
    internal static class Native
    {
        // ---- 常量 ----
        public const int DIGCF_PRESENT = 0x02;
        public const int SPDRP_DEVICEDESC = 0x00;
        public const int SPDRP_FRIENDLYNAME = 0x0C;
        public const int SPDRP_CAPABILITIES = 0x0F;

        public const uint DEVPROP_TYPE_BYTE = 0x00000003;
        /// <summary>CM_DEVCAP_REMOVABLE：设备可被物理拔除（会出现在「安全删除硬件」里）。</summary>
        public const uint CM_DEVCAP_REMOVABLE = 0x00000004;
        public const uint BLUETOOTH_SERVICE_DISABLE = 0x00000000;
        public const uint BLUETOOTH_SERVICE_ENABLE = 0x00000001;

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;

        public static readonly Guid GUID_DEVCLASS_BLUETOOTH =
            new Guid("e0cbf06c-cd8b-4647-bb8a-263b43f0f974");
        public static readonly Guid GUID_DEVCLASS_HIDCLASS =
            new Guid("745a17a0-74d3-11d0-b6fe-00a0c90f57da");
        public static readonly Guid GUID_DEVCLASS_USB =
            new Guid("36fc9e60-c465-11cf-8056-444553540000");
        public static readonly Guid GUID_DEVCLASS_MOUSE =
            new Guid("4d36e96f-e325-11ce-bfc1-08002be10318");
        public static readonly Guid GUID_DEVCLASS_KEYBOARD =
            new Guid("4d36e96b-e325-11ce-bfc1-08002be10318");
        /// <summary>磁盘驱动器类：U 盘 / 移动硬盘的 USBSTOR 磁盘节点在这里（内置盘走 SCSI / NVME）。</summary>
        public static readonly Guid GUID_DEVCLASS_DISKDRIVE =
            new Guid("4d36e967-e325-11ce-bfc1-08002be10318");

        /// <summary>DEVPKEY_Device_ContainerId —— 同一物理设备的各个节点（USB 设备 / HID 集合）共用一个容器。</summary>
        public static readonly PropertyKey PKEY_CONTAINER_ID =
            new PropertyKey(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);

        /// <summary>DEVPKEY_Device_BusReportedDeviceDesc —— USB 产品字符串（"Logitech USB Receiver" 这种）。</summary>
        public static readonly PropertyKey PKEY_BUS_DESC =
            new PropertyKey(new Guid("540B947E-8B40-45BC-A8A2-6A0B894CBDA2"), 4);

        /// <summary>DEVPKEY_Device_Parent —— 父节点实例 ID。</summary>
        public static readonly PropertyKey PKEY_PARENT =
            new PropertyKey(new Guid("4340A6C5-93FA-4706-972C-7B648008A5A7"), 8);

        /// <summary>DEVPKEY_Bluetooth_BatteryLevel —— Windows 设置页里那个电量百分比。</summary>
        public static readonly PropertyKey PKEY_BT_BATTERY =
            new PropertyKey(new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), 2);

        // ---- 结构体 ----
        [StructLayout(LayoutKind.Sequential)]
        public struct PropertyKey
        {
            public Guid fmtid;
            public int pid;
            public PropertyKey(Guid fmtid, int pid) { this.fmtid = fmtid; this.pid = pid; }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public int DevInst;
            public IntPtr Reserved;

            public static SP_DEVINFO_DATA Create()
            {
                SP_DEVINFO_DATA d = new SP_DEVINFO_DATA();
                d.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                return d;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEMTIME
        {
            public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;

            public DateTime ToDateTime()
            {
                if (wYear < 1601) return DateTime.MinValue;
                try { return new DateTime(wYear, wMonth, wDay, wHour, wMinute, wSecond); }
                catch { return DateTime.MinValue; }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BLUETOOTH_ADDRESS
        {
            public ulong ullLong;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct BLUETOOTH_DEVICE_INFO
        {
            public int dwSize;
            public BLUETOOTH_ADDRESS Address;
            public uint ulClassofDevice;
            public int fConnected;
            public int fRemembered;
            public int fAuthenticated;
            public SYSTEMTIME stLastSeen;
            public SYSTEMTIME stLastUsed;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;

            public static BLUETOOTH_DEVICE_INFO Create()
            {
                BLUETOOTH_DEVICE_INFO i = new BLUETOOTH_DEVICE_INFO();
                i.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_INFO));
                i.szName = "";
                return i;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            public int dwSize;
            public int fReturnAuthenticated;
            public int fReturnRemembered;
            public int fReturnUnknown;
            public int fReturnConnected;
            public int fIssueInquiry;
            public byte cTimeoutMultiplier;
            public IntPtr hRadio;

            public static BLUETOOTH_DEVICE_SEARCH_PARAMS Create()
            {
                BLUETOOTH_DEVICE_SEARCH_PARAMS p = new BLUETOOTH_DEVICE_SEARCH_PARAMS();
                p.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_DEVICE_SEARCH_PARAMS));
                return p;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BLUETOOTH_FIND_RADIO_PARAMS
        {
            public int dwSize;

            public static BLUETOOTH_FIND_RADIO_PARAMS Create()
            {
                BLUETOOTH_FIND_RADIO_PARAMS p = new BLUETOOTH_FIND_RADIO_PARAMS();
                p.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_FIND_RADIO_PARAMS));
                return p;
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct BLUETOOTH_RADIO_INFO
        {
            public int dwSize;
            public BLUETOOTH_ADDRESS address;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
            public string szName;
            public uint ulClassofDevice;
            public ushort lmpSubversion;
            public ushort manufacturer;

            public static BLUETOOTH_RADIO_INFO Create()
            {
                BLUETOOTH_RADIO_INFO r = new BLUETOOTH_RADIO_INFO();
                r.dwSize = Marshal.SizeOf(typeof(BLUETOOTH_RADIO_INFO));
                r.szName = "";
                return r;
            }
        }

        // ---- setupapi ----
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid ClassGuid, IntPtr Enumerator,
            IntPtr hwndParent, int Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiEnumDeviceInfo(IntPtr DeviceInfoSet, int MemberIndex,
            ref SP_DEVINFO_DATA DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceInstanceIdW(IntPtr DeviceInfoSet,
            ref SP_DEVINFO_DATA DeviceInfoData, StringBuilder DeviceInstanceId,
            int DeviceInstanceIdSize, out int RequiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDevicePropertyW(IntPtr DeviceInfoSet,
            ref SP_DEVINFO_DATA DeviceInfoData, ref PropertyKey PropertyKey, out uint PropertyType,
            byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize, uint Flags);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr DeviceInfoSet,
            ref SP_DEVINFO_DATA DeviceInfoData, int Property, out uint PropertyRegDataType,
            byte[] PropertyBuffer, uint PropertyBufferSize, out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern int CM_Get_DevNode_PropertyW(int dnDevInst, ref PropertyKey PropertyKey,
            out uint PropertyType, byte[] PropertyBuffer, ref uint PropertyBufferSize, int ulFlags);

        /// <summary>取第一个子设备节点（CM_RETN_SUCCESS = 0 为成功；无子设备返回 CR_FAILURE 系列）。</summary>
        [DllImport("cfgmgr32.dll")]
        public static extern int CM_Get_Child(out int pdnChild, int dnDevInst, int ulFlags);

        /// <summary>取兄弟节点。</summary>
        [DllImport("cfgmgr32.dll")]
        public static extern int CM_Get_Sibling(out int pdnSibling, int dnDevInst, int ulFlags);

        /// <summary>查询设备节点状态（CM_HAS_PROBLEM 等位）。</summary>
        [DllImport("cfgmgr32.dll")]
        public static extern int CM_Get_DevNode_Status(out uint ulStatus, out uint ulProblem, int dnDevInst, int ulFlags);

        // ---- bthprops ----
        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS p,
            out IntPtr phRadio);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern bool BluetoothFindRadioClose(IntPtr hFind);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS p,
            ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern bool BluetoothFindDeviceClose(IntPtr hFind);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern uint BluetoothGetDeviceInfo(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern uint BluetoothRemoveDevice(ref BLUETOOTH_ADDRESS pAddress);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi,
            ref Guid pGuidService, uint dwServiceFlags);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern uint BluetoothEnumerateInstalledServices(IntPtr hRadio,
            ref BLUETOOTH_DEVICE_INFO pbtdi, ref uint pcServiceInout, IntPtr pGuidServices);

        [DllImport("bthprops.cpl", SetLastError = true)]
        public static extern uint BluetoothGetRadioInfo(IntPtr hRadio, ref BLUETOOTH_RADIO_INFO pRadioInfo);

        // ---- 其它 ----
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        /// <summary>当前光标屏幕坐标。</summary>
        public static Point CursorPos()
        {
            POINT p;
            if (GetCursorPos(out p)) return new Point(p.X, p.Y);
            return Point.Empty;
        }

        public const int WM_NCLBUTTONDOWN = 0xA1;
        public const int HTCAPTION = 0x2;

        public static void EnableDpiAwareness()
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); }   // PER_MONITOR_AWARE_V2
            catch { try { SetProcessDPIAware(); } catch { } }
        }

        public static void EnableDarkTitleBar(IntPtr hwnd)
        {
            int on = 1;
            try { DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int)); }
            catch { }
        }

        public static void EnableRoundCorners(IntPtr hwnd)
        {
            int pref = DWMWCP_ROUND;
            try { DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int)); }
            catch { }
        }

        public static void StartDrag(IntPtr hwnd)
        {
            ReleaseCapture();
            SendMessage(hwnd, WM_NCLBUTTONDOWN, new IntPtr(HTCAPTION), IntPtr.Zero);
        }

        /// <summary>把 Bluetooth 地址（低 48 位）格式化为 AA:BB:CC:DD:EE:FF。</summary>
        public static string FormatAddress(ulong addr)
        {
            byte[] b = BitConverter.GetBytes(addr);
            StringBuilder sb = new StringBuilder(17);
            for (int i = 5; i >= 0; i--)
            {
                if (sb.Length > 0) sb.Append(':');
                sb.Append(b[i].ToString("X2"));
            }
            return sb.ToString();
        }

        public static ulong ParseAddressLong(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return 0;
            string hex = mac.Replace(":", "").Replace("-", "").Trim();
            ulong v;
            if (ulong.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out v)) return v;
            return 0;
        }
    }
}
