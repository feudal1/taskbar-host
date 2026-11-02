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
