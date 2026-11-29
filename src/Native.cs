using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TaskbarHost
{
    /// <summary>Win32 互操作与小工具函数。</summary>
    public static class Native
    {
        [DllImport("kernel32.dll")]
        static extern uint GetCurrentProcessId();

        public static readonly uint CurrentPid = GetCurrentProcessId();

        /// <summary>UI 缩放系数（96dpi=1）；弹窗、按钮等逻辑像素换算用。</summary>
        public static float UiScale()
        {
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

        [DllImport("shcore.dll")]
        static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        /// <summary>指定矩形所在显示器的实时 DPI 缩放。Graphics.FromHwnd(0) 在远程桌面切换缩放后有缓存/滞后，
        /// 任务栏高度与 WebView2 rasterization scale 都必须按目标显示器现值算。</summary>
        public static float ScaleForBounds(System.Drawing.Rectangle bounds)
        {
            try
            {
                var pt = new POINT { X = bounds.Left + bounds.Width / 2, Y = bounds.Bottom - 1 };
                var mon = MonitorFromPoint(pt, 2); // MONITOR_DEFAULTTONEAREST
                if (mon != IntPtr.Zero && GetDpiForMonitor(mon, 0, out var dpiX, out _) == 0 && dpiX > 0)
                    return dpiX / 96f;
            }
            catch { }
            return UiScale();
        }

        [DllImport("user32.dll")]
        static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        /// <summary>宿主按物理像素定位任务栏，必须先声明 Per-Monitor-V2。</summary>
        public static void EnablePerMonitorDpiAwareness()
        {
            try { SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2); }
            catch { /* 旧系统忽略 */ }
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);

        /// <summary>主屏物理像素范围（本进程 Per-Monitor-V2）。直接问系统不走 Screen 缓存：
        /// 远程桌面换分辨率/重连后立刻是新值。</summary>
        public static System.Drawing.Rectangle PrimaryScreenBounds() =>
            new System.Drawing.Rectangle(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));

        // ---------- 物理内存占用（任务栏徽章，本地直读不占 helper 管道） ----------

        [StructLayout(LayoutKind.Sequential)]
        struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        /// <summary>物理内存占用：percent=占用%，usedGb/totalGb 一位小数 GB；失败返回 null。</summary>
        public static object MemoryStatus()
        {
            var st = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref st) || st.ullTotalPhys == 0) return null;
            return new
            {
                percent = (int)st.dwMemoryLoad,
                usedGb = Math.Round((st.ullTotalPhys - st.ullAvailPhys) / 1073741824.0, 1),
                totalGb = Math.Round(st.ullTotalPhys / 1073741824.0, 1),
            };
        }

        // ---------- 多屏枚举（实时，不走 Screen 缓存）与全屏前台判定 ----------

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public int cbSize;
            public RECT Monitor;
            public RECT Work;
            public uint Flags;
        }

        const uint MONITORINFOF_PRIMARY = 1;

        delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")]
        static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

        /// <summary>所有显示器的物理像素范围（实时 EnumDisplayMonitors）+ 是否主屏。
        /// 副屏出现/消失后立刻是新值，不用 Screen.AllScreens（有缓存）。</summary>
        public static System.Collections.Generic.List<(System.Drawing.Rectangle Bounds, bool Primary)> ScreenBounds()
        {
            var list = new System.Collections.Generic.List<(System.Drawing.Rectangle, bool)>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMon, hdc, rect, data) =>
            {
                var mi = new MONITORINFO();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
                if (GetMonitorInfo(hMon, ref mi))
                {
                    var r = mi.Monitor;
                    list.Add((System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom),
                              (mi.Flags & MONITORINFOF_PRIMARY) != 0));
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        const int DWMWA_CLOAKED = 14;

        [DllImport("user32.dll")]
        static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [StructLayout(LayoutKind.Sequential)]
        struct WindowCompositionAttributeData { public int Attribute; public IntPtr Data; public int SizeOfData; }

        [StructLayout(LayoutKind.Sequential)]
        struct AccentPolicy { public int AccentState; public int AccentFlags; public int GradientColor; public int AnimationId; }

        // ===== 蓝牙耳机连/断（bthprops/irprops + radio IOCTL，用户态即可）=====
        [StructLayout(LayoutKind.Sequential)]
        struct BT_FIND_RADIO { public uint dwSize; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct BT_SEARCH { public uint dwSize; public int fAuth, fRem, fUnk, fConn, fInq; public byte cTimeout; public IntPtr hRadio; }
        [StructLayout(LayoutKind.Sequential)]
        public struct SYS_TIME { public short y, mo, dow, d, h, mi, s, ms; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct BT_DEVICE_INFO
        {
            public uint dwSize; public ulong Address; public uint cls;
            public int Connected, Remembered, Authenticated;
            public SYS_TIME seen, used;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
        }
        [DllImport("bthprops.cpl")] static extern IntPtr BluetoothFindFirstRadio(ref BT_FIND_RADIO p, out IntPtr hRadio);
        [DllImport("bthprops.cpl")] static extern bool BluetoothFindNextRadio(IntPtr hFind, out IntPtr hRadio);
        [DllImport("bthprops.cpl")] static extern bool BluetoothFindRadioClose(IntPtr hFind);
        [DllImport("irprops.cpl")] static extern IntPtr BluetoothFindFirstDevice(ref BT_SEARCH p, ref BT_DEVICE_INFO info);
        [DllImport("irprops.cpl")] static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BT_DEVICE_INFO info);
        [DllImport("irprops.cpl")] static extern bool BluetoothFindDeviceClose(IntPtr hFind);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool DeviceIoControl(IntPtr h, uint code, ref ulong ib, uint il, IntPtr ob, uint ol, out uint ret, IntPtr ov);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("bthprops.cpl")] static extern uint BluetoothEnumerateInstalledServices(IntPtr hRadio, ref BT_DEVICE_INFO dev, ref uint count, [In, Out] Guid[] guids);
        /// <summary>启用设备服务（EM037 实测本机只有 irprops.cpl 的非 Ex 版；Ex 是 EntryPointNotFound）。</summary>
        [DllImport("irprops.cpl")] static extern uint BluetoothSetServiceState(IntPtr hRadio, ref BT_DEVICE_INFO dev, ref Guid svc, uint flags);

        /// <summary>音频类服务 GUID——连接耳机时把没启用的逐个启用（启用=连上该配置文件）。</summary>
        static readonly Guid[] BT_AUDIO_SVCS = {
            new Guid("0000110B-0000-1000-8000-00805F9B34FB"), // AudioSink A2DP 立体声
            new Guid("0000111E-0000-1000-8000-00805F9B34FB"), // Handsfree HFP 通话
            new Guid("00001108-0000-1000-8000-00805F9B34FB"), // Headset HSP
            new Guid("0000110A-0000-1000-8000-00805F9B34FB"), // AudioSource
        };
        const uint IOCTL_DISCONNECT = 0x41000C, IOCTL_CONNECT = 0x411818;

        public struct BtDevice { public string Name; public ulong Addr; public bool Connected; }

        /// <summary>枚举全部无线电 × 全部配对设备（fRem=1 只要「记得的」）。</summary>
        public static System.Collections.Generic.List<BtDevice> ListBtDevices()
        {
            var list = new System.Collections.Generic.List<BtDevice>();
            var frp = new BT_FIND_RADIO { dwSize = (uint)Marshal.SizeOf<BT_FIND_RADIO>() };
            IntPtr hFind = BluetoothFindFirstRadio(ref frp, out IntPtr hRadio);
            while (hFind != IntPtr.Zero)
            {
                var sp = new BT_SEARCH
                {
                    dwSize = (uint)Marshal.SizeOf<BT_SEARCH>(),
                    fRem = 1, hRadio = hRadio,
                };
                var di = new BT_DEVICE_INFO { dwSize = (uint)Marshal.SizeOf<BT_DEVICE_INFO>() };
                IntPtr hDev = BluetoothFindFirstDevice(ref sp, ref di);
                while (hDev != IntPtr.Zero)
                {
                    if (di.Remembered != 0 && !string.IsNullOrEmpty(di.Name))
                        list.Add(new BtDevice { Name = di.Name, Addr = di.Address, Connected = di.Connected != 0 });
                    if (!BluetoothFindNextDevice(hDev, ref di)) break;
                }
                if (hDev != IntPtr.Zero) BluetoothFindDeviceClose(hDev);
                CloseHandle(hRadio);
                if (!BluetoothFindNextRadio(hFind, out hRadio)) break;
            }
            if (hFind != IntPtr.Zero) BluetoothFindRadioClose(hFind);
            return list;
        }

        /// <summary>找配对的蓝牙设备：addr!=0 按地址精确匹配；否则按名字包含匹配。
        /// 返回 (radio句柄, info)；句柄用完要 CloseHandle。</summary>
        static IntPtr FindBtDevice(string nameFilter, ulong addr, out BT_DEVICE_INFO info)
        {
            info = default;
            var frp = new BT_FIND_RADIO { dwSize = (uint)Marshal.SizeOf<BT_FIND_RADIO>() };
            IntPtr hFind = BluetoothFindFirstRadio(ref frp, out IntPtr hRadio);
            while (hFind != IntPtr.Zero)
            {
                var sp = new BT_SEARCH
                {
                    dwSize = (uint)Marshal.SizeOf<BT_SEARCH>(),
                    fAuth = 1, fRem = 1, fConn = 1, hRadio = hRadio,
                };
                var di = new BT_DEVICE_INFO { dwSize = (uint)Marshal.SizeOf<BT_DEVICE_INFO>() };
                IntPtr hDev = BluetoothFindFirstDevice(ref sp, ref di);
                bool picked = false;
                while (hDev != IntPtr.Zero)
                {
                    if ((addr != 0 && di.Address == addr)
                        || (addr == 0 && !string.IsNullOrEmpty(nameFilter)
                            && (di.Name ?? "").IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0))
                    { picked = true; break; }
                    if (!BluetoothFindNextDevice(hDev, ref di)) break;
                }
                if (hDev != IntPtr.Zero) BluetoothFindDeviceClose(hDev);
                if (picked) { BluetoothFindRadioClose(hFind); info = di; return hRadio; }
                CloseHandle(hRadio);
                if (!BluetoothFindNextRadio(hFind, out hRadio)) break;
            }
            if (hFind != IntPtr.Zero) BluetoothFindRadioClose(hFind);
            return IntPtr.Zero;
        }

        /// <summary>查询蓝牙状态：配了名字查那台；没配返回 配对设备数 + 有无已连。</summary>
        public static object BtHeadsetStatus(string nameFilter)
        {
            if (string.IsNullOrEmpty(nameFilter))
            {
                var l = ListBtDevices();
                bool any = false;
                foreach (var d in l) if (d.Connected) { any = true; break; }
                return new { found = l.Count > 0, connected = any, name = "蓝牙设备" };
            }
            var h = FindBtDevice(nameFilter, 0, out var info);
            if (h == IntPtr.Zero) return new { found = false, connected = false, name = nameFilter };
            CloseHandle(h);
            return new { found = true, connected = info.Connected != 0, name = info.Name ?? "" };
        }

        /// <summary>按地址切一台设备的连/断：已连→DISCONNECT 链路；未连→CONNECT 链路 +
        /// 逐个启用音频服务（A2DP/HFP，光连链路不开服务音频不会真的连上）。</summary>
        public static void ToggleBtDevice(ulong addr)
        {
            var h = FindBtDevice(null, addr, out var info);
            if (h == IntPtr.Zero) { Log.Warn("蓝牙设备未找到 " + addr); return; }
            try
            {
                if (info.Connected != 0)
                {
                    if (!DeviceIoControl(h, IOCTL_DISCONNECT, ref addr, 8, IntPtr.Zero, 0, out _, IntPtr.Zero))
                        Log.Warn("蓝牙断开失败 " + info.Name, new System.ComponentModel.Win32Exception());
                    return;
                }
                if (!DeviceIoControl(h, IOCTL_CONNECT, ref addr, 8, IntPtr.Zero, 0, out _, IntPtr.Zero))
                    Log.Warn("蓝牙链路连接失败 " + info.Name, new System.ComponentModel.Win32Exception());
                // 列出已启用服务，缺的音频服务逐个启用（真正连上耳机）
                uint cnt = 0;
                BluetoothEnumerateInstalledServices(h, ref info, ref cnt, null);
                var installed = new System.Collections.Generic.HashSet<Guid>();
                if (cnt > 0)
                {
                    var guids = new Guid[cnt];
                    BluetoothEnumerateInstalledServices(h, ref info, ref cnt, guids);
                    foreach (var g in guids) installed.Add(g);
                }
                foreach (var svc in BT_AUDIO_SVCS)
                {
                    if (installed.Contains(svc)) continue;
                    var g = svc;
                    uint r = BluetoothSetServiceState(h, ref info, ref g, 1 /*ENABLE*/);
                    if (r != 0) Log.Warn("蓝牙服务启用失败 " + info.Name + " " + svc + " r=" + r);
                }
            }
            finally { CloseHandle(h); }
        }

        /// <summary>连上→断开，断开→连接。返回 {found, connected, name}。</summary>
        public static object ToggleBtHeadset(string nameFilter)
        {
            var h = FindBtDevice(nameFilter, 0, out var info);
            if (h == IntPtr.Zero) return new { found = false, connected = false, name = nameFilter ?? "" };
            CloseHandle(h);
            ToggleBtDevice(info.Address);
            System.Threading.Thread.Sleep(700);
            return BtHeadsetStatus(nameFilter);
        }

        /// <summary>给窗体上 Acrylic 毛玻璃底（ACCENT_ACRYLICBLURBEHIND，非公开 API，Win10 1809+ 稳定）：
        /// WebView2 透明区会露出它 → 条底半透明随背景变；窗体对鼠标仍是不透明窗，
        /// 点击全收、按钮不透明——镂空/Opacity 两条路的坑全避开。</summary>
        public static void ApplyBlurBehind(IntPtr hwnd)
        {
            try
            {
                var accent = new AccentPolicy { AccentState = 4 /*ACRYLIC*/, AccentFlags = 0, GradientColor = 0x40FFFFFF };
                var size = Marshal.SizeOf(accent);
                var ptr = Marshal.AllocHGlobal(size);
                Marshal.StructureToPtr(accent, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = 19 /*WCA_ACCENT_POLICY*/, Data = ptr, SizeOfData = size };
                SetWindowCompositionAttribute(hwnd, ref data);
                Marshal.FreeHGlobal(ptr);
            }
            catch { /* 不支持就当普通不透明窗，页面底色兜底 */ }
        }

        /// <summary>前台窗口是否全屏铺满主屏（游戏/全屏视频）。壳窗口（桌面/任务栏）、
        /// 本进程自己的窗体、被 cloaked 的 UWP 窗口都不算；最大化窗口因工作区留了任务栏位，
        /// 够不着屏幕底边，天然不误判。</summary>
        public static bool ForegroundFullscreenOnPrimary()
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return false;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == CurrentPid) return false;
            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, 64);
            var name = cls.ToString();
            if (name == "Progman" || name == "WorkerW" || name == "Shell_TrayWnd") return false;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return false;
            if (!GetWindowRect(hwnd, out RECT r)) return false;
            foreach (var s in ScreenBounds())
            {
                if (!s.Primary) continue;
                var b = s.Bounds;
                return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
            }
            return false;
        }

        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        const int GWL_STYLE = -16;
        const int WS_CAPTION = 0x00C00000; // WS_BORDER|WS_DLGFRAME：有标题栏的正常窗都带，
                                           // Edge 全屏视频/游戏全屏没有（最大化窗有）

        /// <summary>最近一次 ScreenCoveredByFullscreen 判「盖住」时记下的肇事窗（诊断用）。</summary>
        public static string LastCoveringWindow;

        /// <summary>全屏窗四边距屏边界的容差（物理像素）。判定是「≈等于单屏」而不是「包含屏」：
        /// QQ 截图遮罩是一扇窗横跨全部屏幕（0,0-4480,1440），比单屏宽出一整块副屏，
        /// 按「包含」会误判成全屏内容把条挪走；正经全屏窗与屏边界只差几个像素。</summary>
        const int FullscreenEdgeTolPx = 8;

        /// <summary>Config.FullscreenIgnoreProcesses 归一化成 exe 名集合（小写、带 .exe）。</summary>
        static System.Collections.Generic.HashSet<string> FullscreenIgnoreExeSet()
        {
            var set = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = AppContext.Current?.Config?.FullscreenIgnoreProcesses;
            if (list != null)
                foreach (var n in list)
                {
                    var k = (n ?? "").Trim();
                    if (k.Length == 0) continue;
                    if (!k.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) k += ".exe";
                    set.Add(k);
                }
            return set;
        }

        /// <summary>屏上 Z 序最靠前的正经窗口是否铺满整屏（全屏视频/游戏）。看的是落在该屏的
        /// 第一扇窗而不是前台：焦点挪去副屏时主屏的全屏窗仍是主屏最靠前 → 仍算盖住；
        /// 用户在该屏切到普通窗 → 那扇窗最靠前且不铺满 → 不算盖住。
        /// 铺满之外还要求无 WS_CAPTION：最大化窗盖满屏 ≠ 全屏内容（副屏没有工作区
        /// 预留时最大化窗矩形恰好整屏），Edge 全屏视频保留 WS_MAXIMIZE 但没有标题栏，
        /// 按标题栏区分最稳。
        /// 截图遮罩两类排除：① 窗矩形明显超出单屏（跨屏一整窗，见 FullscreenEdgeTolPx）；
        /// ② 属于 FullscreenIgnoreProcesses 名单（单屏上遮罩恰好等于屏，靠 exe 名认）——
        /// 命中的窗跳过继续枚举：遮罩盖着全屏视频时仍能认出视频算盖住。</summary>
        public static bool ScreenCoveredByFullscreen(System.Drawing.Rectangle b)
        {
            bool covered = false;
            var ignore = FullscreenIgnoreExeSet();
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || IsIconic(h)) return true;
                if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return true;
                if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
                GetWindowThreadProcessId(h, out var pid);
                if (pid == CurrentPid) return true;
                var cls = new StringBuilder(64);
                GetClassName(h, cls, 64);
                var name = cls.ToString();
                if (name == "Progman" || name == "WorkerW" || name == "Shell_TrayWnd"
                    || name == "Shell_SecondaryTrayWnd" || name == "Dwm") return true;
                if (!GetWindowRect(h, out RECT r)) return true;
                // 归属按窗口中心点：跨屏窗（中心在副屏、边缘探进主屏几像素）不算主屏的窗，
                // 否则点它时它成了全局最前，会被当成主屏最靠前窗误判「没盖住」。
                int cx = (r.Left + r.Right) / 2, cy = (r.Top + r.Bottom) / 2;
                if (cx < b.Left || cx >= b.Right || cy < b.Top || cy >= b.Bottom)
                    return true; // 主窗面不在这块屏上
                bool covers = (GetWindowLong(h, GWL_STYLE) & WS_CAPTION) == 0
                    && Math.Abs(r.Left - b.Left) <= FullscreenEdgeTolPx
                    && Math.Abs(r.Top - b.Top) <= FullscreenEdgeTolPx
                    && Math.Abs(r.Right - b.Right) <= FullscreenEdgeTolPx
                    && Math.Abs(r.Bottom - b.Bottom) <= FullscreenEdgeTolPx;
                if (!covers) return false; // 该屏最靠前的窗不铺满 → 没盖住，停
                string exe = "";
                try { exe = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
                if (ignore.Contains(exe + ".exe")) return true; // 截图遮罩，跳过看后面一扇
                covered = true;
                var t = new StringBuilder(128);
                GetWindowText(h, t, 128);
                LastCoveringWindow = $"cls={name} exe={exe} pid={pid} rect={r.Left},{r.Top}-{r.Right},{r.Bottom} title={t}";
                return false; // 该屏最靠前的窗已定，停
            }, IntPtr.Zero);
            return covered;
        }

        /// <summary>主屏最靠前的窗是否铺满全屏（不看前台，副屏操作不打断）。</summary>
        public static bool FullscreenWindowOnPrimary()
        {
            foreach (var s in ScreenBounds())
                if (s.Primary) return ScreenCoveredByFullscreen(s.Bounds);
            return ScreenCoveredByFullscreen(PrimaryScreenBounds());
        }

        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder cls, int nMax);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int nMax);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        public const uint SWP_NOACTIVATE = 0x0010;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x80;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        /// <summary>解析窗口助手 `fg` 输出："pid hwnd exe"。</summary>
        public static (uint pid, string hwnd, string exe)? ParseForegroundLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            var parts = line.Trim().Split(' ');
            if (parts.Length != 3 || !uint.TryParse(parts[0], out var pid)) return null;
            return (pid, parts[1], parts[2]);
        }

        // ---------- 一键熄屏：关显示器 + 保持 ----------

        const uint WM_SYSCOMMAND = 0x0112;
        const int SC_MONITORPOWER = 0xF170;
        const int MONITOR_OFF = 2;
        static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        const uint SMTO_ABORTIFHUNG = 0x0002;

        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [StructLayout(LayoutKind.Sequential)]
        struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

        [DllImport("user32.dll")]
        static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [DllImport("user32.dll")]
        static extern bool LockWorkStation();

        /// <summary>距最后一次鼠标/键盘输入过去的毫秒数；查询失败返回 0（当作刚有输入）。
        /// 合成输入（SendInput）也会刷新这个值，没法和真人输入区分。</summary>
        public static uint LastInputIdleMs()
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            if (!GetLastInputInfo(ref info)) return 0;
            return unchecked((uint)Environment.TickCount - info.dwTime);
        }

        /// <summary>广播关掉所有显示器（SC_MONITORPOWER）。只管灭这一次，有应用重新点亮或
        /// 周期性输入（手柄摇杆漂移、鼠标抖动）会再亮，配合熄屏保持巡检用。</summary>
        public static void TurnOffMonitors()
        {
            SendMessageTimeout(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)MONITOR_OFF,
                SMTO_ABORTIFHUNG, 2000, out _);
        }

        /// <summary>锁定工作站（Win+L 等效）。原来的「广播启动屏保」在本机没配屏保时是无效动作，
        /// 且屏保一旦启动会立刻把刚关掉的显示器再点亮，改成需要锁定时直接 LockWorkStation。</summary>
        public static bool LockNow() => LockWorkStation();

        // ---------- 熄屏保持：输入钩子 + 显示器电源通知 + 防睡 ----------

        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;
        public const uint LLKHF_INJECTED = 0x10; // KBDLLHOOKSTRUCT.flags：SendInput 注入的按键
        public const uint LLMHF_INJECTED = 0x01; // MSLLHOOKSTRUCT.flags：SendInput 注入的鼠标
        public const int WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104;
        public const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204,
            WM_MBUTTONDOWN = 0x0207, WM_MOUSEWHEEL = 0x020A, WM_XBUTTONDOWN = 0x020B, WM_MOUSEHWHEEL = 0x020E;
        public const int WM_NCLBUTTONDOWN = 0x00A1, WM_NCRBUTTONDOWN = 0x00A4,
            WM_NCMBUTTONDOWN = 0x00A7, WM_NCXBUTTONDOWN = 0x00AB;
        public const int WM_POWERBROADCAST = 0x0218;
        public const int PBT_POWERSETTINGCHANGE = 0x8013;

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string lpModuleName);

        /// <summary>显示器物理电源状态变化通知（亮/灭/变暗）。RegisterPowerSettingNotification 用。</summary>
        public static Guid GUID_MONITOR_POWER_ON = new Guid("02731015-4510-4526-99e6-e5a17ebd1aea");

        /// <summary>WM_POWERBROADCAST + PBT_POWERSETTINGCHANGE 的 lParam 头部：GUID(16) + 数据长度(4) + 数据。</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct POWERBROADCAST_SETTING { public Guid PowerSetting; public uint DataLength; public byte Data; }

        [DllImport("user32.dll")] public static extern IntPtr RegisterPowerSettingNotification(IntPtr hWnd, ref Guid powerSettingGuid, uint flags);
        [DllImport("user32.dll")] public static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint esFlags);
        public const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;

        // ---------- 触摸键盘：ITipInvocation.Toggle ----------

        [ComImport, Guid("4ce576fa-83dc-4F88-951c-9d0782b4e376")]
        class UIHostNoLaunch { }

        [ComImport, Guid("37c994e7-432b-4834-a2f7-dce1f13b834b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITipInvocation { void Toggle(IntPtr hwnd); }

        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        const int SW_RESTORE = 9;
        const uint SWP_SHOWWINDOW = 0x0040;

        static Process FindOnScreenKeyboard()
        {
            foreach (var process in Process.GetProcessesByName("osk"))
            {
                process.Refresh();
                if (!process.HasExited && process.MainWindowHandle != IntPtr.Zero) return process;
                process.Dispose();
            }
            return null;
        }

        static void SizeOnScreenKeyboard(IntPtr hWnd)
        {
            var screen = PrimaryScreenBounds();
            var width = Math.Max(760, screen.Width * 84 / 100);
            var height = Math.Max(300, screen.Height * 44 / 100);
            width = Math.Min(width, Math.Max(320, screen.Width - 24));
            height = Math.Min(height, Math.Max(240, screen.Height - 88));
            var x = screen.Left + (screen.Width - width) / 2;
            var y = screen.Bottom - height - 48;
            if (y < screen.Top + 8) y = screen.Top + 8;
            ShowWindow(hWnd, SW_RESTORE);
            SetWindowPos(hWnd, IntPtr.Zero, x, y, width, height, SWP_SHOWWINDOW);
        }

        public static void ToggleTouchKeyboard()
        {
            var existing = FindOnScreenKeyboard();
            if (existing != null)
            {
                var existingWnd = existing.MainWindowHandle;
                if (existingWnd != IntPtr.Zero)
                {
                    if (IsWindowVisible(existingWnd) && !IsIconic(existingWnd)) existing.CloseMainWindow();
                    else SizeOnScreenKeyboard(existingWnd);
                    existing.Dispose();
                    return;
                }
                existing.Dispose();
            }

            Process process = null;
            try { process = Process.Start(new ProcessStartInfo("osk.exe") { UseShellExecute = true }); }
            catch { }
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < 3000)
            {
                if (process != null)
                {
                    process.Refresh();
                    if (process.MainWindowHandle != IntPtr.Zero) break;
                }
                var found = FindOnScreenKeyboard();
                if (found != null)
                {
                    if (process != null && process.Id != found.Id) process.Dispose();
                    process = found;
                    break;
                }
                System.Threading.Thread.Sleep(100);
            }
            if (process != null && process.MainWindowHandle != IntPtr.Zero)
            {
                SizeOnScreenKeyboard(process.MainWindowHandle);
                process.Dispose();
                return;
            }
            if (process != null) process.Dispose();

            var host = new UIHostNoLaunch();
            try { ((ITipInvocation)host).Toggle(GetDesktopWindow()); }
            finally { Marshal.ReleaseComObject(host); }
        }
    }

    public static class Log
    {
        static readonly string Path = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "work-project-flow", "taskbar-host.log");

        public static void Info(string msg) => Write("INFO", msg, null);
        public static void Warn(string msg, Exception ex = null) => Write("WARN", msg, ex);

        static void Write(string level, string msg, Exception ex)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {msg}{(ex == null ? "" : " :: " + ex)}\r\n");
            }
            catch { }
        }
    }

    /// <summary>配置文件：exe 旁边 taskbar-host.json，缺省值适合本仓库 dev 环境。</summary>
    public class Config
    {
        public string Url { get; set; } = "http://localhost:5173/?shell=taskbar";
        public int BarHeight { get; set; } = 40;
        /// <summary>相对 exe 目录；仓库根的 desktop_subtitle.py。</summary>
        public string SubtitleScript { get; set; } = "..\\desktop_subtitle.py";
        /// <summary>bar = 显示 WebView2 任务栏条（默认）；launcher = 只用默认浏览器开一次主页（10-04 的行为）。</summary>
        public string Mode { get; set; } = "bar";
        /// <summary>bar 模式下是否隐藏 Windows 原生任务栏并接管工作区（退出时恢复）。</summary>
        public bool TakeOverSystemTaskbar { get; set; } = true;
        /// <summary>前台窗口全屏铺满主屏（游戏/全屏视频）时，条挪到副屏（有副屏才挪）；退出全屏回主屏。</summary>
        public bool FullscreenToSecondary { get; set; } = true;
        /// <summary>游戏进程名单（exe 名，大小写不敏感，可带 .exe）：任一在跑条就挪副屏（窗口化/切出桌面也算），全退回主屏。空数组 = 只按全屏判断。</summary>
        public string[] GameProcesses { get; set; } =
            { "GTA5.exe", "GTA5_Enhanced.exe", "FiveM.exe", "left4dead2.exe", "MonsterHunterWorld.exe" };
        /// <summary>全屏判定忽略的进程名单（截图工具的全屏遮罩窗不算全屏内容）：exe 名，大小写不敏感，
        /// 可带 .exe。副作用：这些进程真有铺满单屏的无标题栏窗（如 QQ 内看视频全屏）也不会挪条。</summary>
        public string[] FullscreenIgnoreProcesses { get; set; } =
            { "QQ.exe", "TIM.exe", "WeChat.exe", "Weixin.exe", "Snipaste.exe" };
        /// <summary>熄屏保持时长：-1 = 直到真实输入为止（默认）；0 = 只灭一次不保持；>0 = 到点撤岗。</summary>
        public int ScreenOffEnforceSeconds { get; set; } = -1;
        /// <summary>一键熄屏同时锁定工作站（Win+L 等效）。屏会灭，回来要解锁。</summary>
        public bool ScreenOffLock { get; set; } = false;
        /// <summary>原生托盘条带（物理像素）：>0 时接管状态不整片藏 Shell_TrayWnd，裁成右边 N px 常显——
        /// 真托盘图标（含时钟），QQ/微信这类收托盘就销毁窗口的应用只有真图标能点。条宽相应左缩 N px。
        /// 条挪副屏（游戏/全屏）时条带一起藏。0 = 关闭。</summary>
        public int TrayStripPx { get; set; } = 0;

        /// <summary>蓝牙耳机名（配对设备名字包含匹配，如 "WH-1000"）。空 = 取第一个配对设备。</summary>
        public string BtDeviceName { get; set; } = "";

        public bool IsLauncherMode => string.Equals(Mode, "launcher", StringComparison.OrdinalIgnoreCase);

        public static Config Load()
        {
            var path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "taskbar-host.json");
            try
            {
                if (File.Exists(path))
                {
                    var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
                    var map = ser.Deserialize<System.Collections.Generic.Dictionary<string, object>>(File.ReadAllText(path));
                    var cfg = new Config();
                    if (map != null)
                    {
                        if (map.ContainsKey("url") && map["url"] is string u && u.Trim().Length > 0) cfg.Url = u.Trim();
                        if (map.ContainsKey("barHeight") && map["barHeight"] is int h && h > 0) cfg.BarHeight = h;
                        if (map.ContainsKey("subtitleScript") && map["subtitleScript"] is string s && s.Trim().Length > 0) cfg.SubtitleScript = s.Trim();
                        if (map.ContainsKey("mode") && map["mode"] is string m && m.Trim().Length > 0) cfg.Mode = m.Trim();
                        if (map.ContainsKey("takeOverSystemTaskbar") && map["takeOverSystemTaskbar"] is bool t) cfg.TakeOverSystemTaskbar = t;
                        if (map.ContainsKey("fullscreenToSecondary") && map["fullscreenToSecondary"] is bool f) cfg.FullscreenToSecondary = f;
                        if (map.ContainsKey("gameProcesses") && map["gameProcesses"] is System.Collections.ArrayList arr)
                        {
                            var names = new System.Collections.Generic.List<string>();
                            foreach (var a in arr)
                                if (a is string gs && gs.Trim().Length > 0) names.Add(gs.Trim());
                            if (names.Count > 0) cfg.GameProcesses = names.ToArray();
                        }
                        if (map.ContainsKey("fullscreenIgnoreProcesses") && map["fullscreenIgnoreProcesses"] is System.Collections.ArrayList ignoreArr)
                        {
                            var names = new System.Collections.Generic.List<string>();
                            foreach (var a in ignoreArr)
                                if (a is string gs && gs.Trim().Length > 0) names.Add(gs.Trim());
                            cfg.FullscreenIgnoreProcesses = names.ToArray(); // 空数组也认：显式关掉忽略
                        }
                        if (map.ContainsKey("screenOffEnforceSeconds") && map["screenOffEnforceSeconds"] is int e && e >= -1) cfg.ScreenOffEnforceSeconds = e;
                        if (map.ContainsKey("screenOffLock") && map["screenOffLock"] is bool l) cfg.ScreenOffLock = l;
                        if (map.ContainsKey("trayStripPx") && map["trayStripPx"] is int tp && tp >= 0) cfg.TrayStripPx = tp;
                        if (map.ContainsKey("btDeviceName") && map["btDeviceName"] is string bdn) cfg.BtDeviceName = bdn;
                    }
                    return cfg;
                }
            }
            catch (Exception ex) { Log.Warn("读配置失败，用默认值", ex); }
            return new Config();
        }
    }

    public static class HelperPaths
    {
        static string BaseDir => AppDomain.CurrentDomain.BaseDirectory;
        public static string TaskbarHelperScript => System.IO.Path.Combine(BaseDir, "helpers", "win-taskbar-helper.ps1");
        public static string WindowHelperScript => System.IO.Path.Combine(BaseDir, "helpers", "win-window-helper.ps1");

        /// <summary>与 Electron/助手共用 %APPDATA%\work-project-flow（qq-park.txt 在这里）。</summary>
        public static string AppDataDir => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "work-project-flow");

        public static string NativeTaskbarHiddenMark => System.IO.Path.Combine(AppDataDir, "native-taskbar-hidden.txt");
    }
}
