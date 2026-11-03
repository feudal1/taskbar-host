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

        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder cls, int nMax);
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

        // ---------- 一键熄屏：屏保 + 关显示器 ----------

        const uint WM_SYSCOMMAND = 0x0112;
        const int SC_SCREENSAVE = 0xF140;
        const int SC_MONITORPOWER = 0xF170;
        const int MONITOR_OFF = 2;
        static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        const uint SMTO_ABORTIFHUNG = 0x0002;

        [DllImport("user32.dll")]
        static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        /// <summary>一键熄屏：先广播启动屏保（配置了屏保就走屏保，可带锁定），再关掉所有显示器；
        /// 动鼠标/键盘即恢复。超时/挂起窗口直接放弃（SMTO_ABORTIFHUNG），不卡调用线程。</summary>
        public static void ScreensaverAndSleepDisplay()
        {
            PostMessage(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_SCREENSAVE, IntPtr.Zero);
            SendMessageTimeout(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)MONITOR_OFF,
                SMTO_ABORTIFHUNG, 2000, out _);
        }

        // ---------- 触摸键盘：ITipInvocation.Toggle ----------

        [ComImport, Guid("4ce576fa-83dc-4F88-951c-9d0782b4e376")]
        class UIHostNoLaunch { }

        [ComImport, Guid("37c994e7-432b-4834-a2f7-dce1f13b834b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITipInvocation { void Toggle(IntPtr hwnd); }

        [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();

        public static void ToggleTouchKeyboard()
        {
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
            { "GTA5_Enhanced.exe", "FiveM.exe", "left4dead2.exe", "MonsterHunterWorld.exe" };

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
