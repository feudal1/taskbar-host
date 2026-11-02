using System;
using System.Threading;
using System.Windows.Forms;

namespace TaskbarHost
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Native.EnablePerMonitorDpiAwareness();
            bool createdNew;
            using (var mutex = new Mutex(true, "work-project-flow-taskbar-host", out createdNew))
            {
                if (!createdNew) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log.Warn("UI 异常", e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Warn("未处理异常", e.ExceptionObject as Exception);
                Application.Run(new AppContext(args));
            }
        }
    }

    /// <summary>
    /// 应用生命周期。mode=bar（默认，2026-11-02 恢复）：助手进程 + WebView2 任务栏条 + 托盘，
    /// takeOverSystemTaskbar=true 时接管隐藏 Windows 原生任务栏（退出恢复）。
    /// mode=launcher：10-04 的行为——后台留着，只用系统默认浏览器开一次主页，不显示条。
    /// </summary>
    public class AppContext : ApplicationContext
    {
        public static AppContext Current { get; private set; }
        public Config Config { get; private set; }
        public HelperProcess WindowHelper { get; private set; }
        public HelperProcess TaskbarHelper { get; private set; }
        public Bridge Bridge { get; private set; }
        public TaskbarForm Bar { get; private set; }

        NativeTaskbar _nativeTaskbar;
        TrayIconController _tray;
        System.Threading.Timer _foregroundWatch;
        System.Threading.Timer _rehideTimer;
        System.Threading.Timer _keepVisibleTimer;
        public volatile string LastExternalForegroundHwnd = "";
        public volatile bool SuppressForegroundTracking;
        int _quitting;

        public AppContext(string[] args)
        {
            Current = this;
            Config = Config.Load();
            Log.Info("TaskbarHost 启动 url=" + Config.Url + " mode=" + Config.Mode
                     + " takeOverSystemTaskbar=" + Config.TakeOverSystemTaskbar);
            Bridge = new Bridge(this);
            try { Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => Quit(); }
            catch (Exception ex) { Log.Warn("无法订阅会话结束", ex); }

            if (Config.IsLauncherMode)
            {
                OpenConfiguredHomepage();
                return;
            }

            WindowHelper = new HelperProcess(HelperPaths.WindowHelperScript);
            TaskbarHelper = new HelperProcess(HelperPaths.TaskbarHelperScript);
            _nativeTaskbar = new NativeTaskbar(TaskbarHelper);
            _foregroundWatch = new System.Threading.Timer(_ => WatchForeground(), null, 400, 400);
            _keepVisibleTimer = new System.Threading.Timer(_ => Bar?.KeepVisible(), null, 5000, 5000);

            Bar = new TaskbarForm(this);
            Bar.Show();
            _tray = new TrayIconController(this);
            if (Config.TakeOverSystemTaskbar)
            {
                _nativeTaskbar.TakeOver();
                _rehideTimer = new System.Threading.Timer(_ => _nativeTaskbar.RehideIfNeeded(), null, 5000, 5000);
            }
        }

        /// <summary>launcher 模式：打开一次配置里的主页（原样，不改 query），走系统默认浏览器。</summary>
        void OpenConfiguredHomepage()
        {
            if (!TaskbarHost.Bridge.TryShellOpen(Config.Url, out var error))
                Log.Warn("打开主页失败: " + error);
            else
                Log.Info("已用默认浏览器打开主页");
        }

        /// <summary>记录用户正在用的外部前台窗口（与 Electron 端同一协议，400ms 轮询）。</summary>
        void WatchForeground()
        {
            if (SuppressForegroundTracking) return;
            _ = WatchForegroundAsync();
        }

        async System.Threading.Tasks.Task WatchForegroundAsync()
        {
            try
            {
                var line = await WindowHelper.SendLineAsync("fg");
                var m = Native.ParseForegroundLine(line);
                if (m == null) return;
                if (m.Value.pid == Native.CurrentPid) return;
                LastExternalForegroundHwnd = m.Value.hwnd;
            }
            catch
            {
                // 下一次轮询再记
            }
        }

        /// <summary>任务栏条高的物理像素（配置 40 是逻辑像素）。</summary>
        public int BarPhysicalHeight()
        {
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                return Math.Max(1, (int)Math.Round(Config.BarHeight * g.DpiX / 96f));
        }

        /// <summary>退出：接管过就恢复原生任务栏与工作区，停掉助手，结束程序。
        /// 恢复必须等完成再退（RestoreAsync 的 await 不回 UI 线程，这里阻塞等待不会死锁）：
        /// 以前 Restore 火后不管、立刻 Dispose 助手 + Exit，恢复 show 命令被掐死，
        /// 原生任务栏留在隐藏状态（2026-11-02「退出不复原」即此因）。</summary>
        public void Quit()
        {
            if (Interlocked.Exchange(ref _quitting, 1) == 1) return;
            try
            {
                _foregroundWatch?.Dispose(); _rehideTimer?.Dispose(); _keepVisibleTimer?.Dispose();
                _tray?.Dispose();
                Bar?.Hide();
                if (Config.TakeOverSystemTaskbar) _nativeTaskbar?.RestoreAsync()?.Wait(20000);
            }
            catch (Exception ex) { Log.Warn("恢复任务栏失败", ex); }
            try { WindowHelper?.Dispose(); TaskbarHelper?.Dispose(); }
            catch (Exception ex) { Log.Warn("退出清理失败", ex); }
            try { Application.Exit(); } catch { }
            Environment.Exit(0);
        }
    }
}
