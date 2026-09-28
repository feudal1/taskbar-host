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

    /// <summary>应用生命周期：助手进程、原生任务栏接管、主任务栏窗体、托盘。</summary>
    public class AppContext : ApplicationContext
    {
        public static AppContext Current { get; private set; }
        public Config Config { get; private set; }
        public HelperProcess WindowHelper { get; private set; }
        public HelperProcess TaskbarHelper { get; private set; }
        public Bridge Bridge { get; private set; }
        public TaskbarForm Bar { get; private set; }

        private NativeTaskbar _nativeTaskbar;
        private TrayIconController _tray;
        private System.Threading.Timer _foregroundWatch;
        private System.Threading.Timer _rehideTimer;
        private System.Threading.Timer _keepVisibleTimer;
        public volatile string LastExternalForegroundHwnd = "";
        public volatile bool SuppressForegroundTracking;

        public AppContext(string[] args)
        {
            Current = this;
            Config = Config.Load();
            Log.Info("TaskbarHost 启动 url=" + Config.Url);

            WindowHelper = new HelperProcess(HelperPaths.WindowHelperScript);
            TaskbarHelper = new HelperProcess(HelperPaths.TaskbarHelperScript);
            _nativeTaskbar = new NativeTaskbar(TaskbarHelper);
            Bridge = new Bridge(this);

            _foregroundWatch = new System.Threading.Timer(_ => WatchForeground(), null, 400, 400);
            _rehideTimer = new System.Threading.Timer(_ => _nativeTaskbar.RehideIfNeeded(), null, 5000, 5000);
            _keepVisibleTimer = new System.Threading.Timer(_ => Bar?.KeepVisible(), null, 5000, 5000);

            Bar = new TaskbarForm(this);
            Bar.Show();
            _tray = new TrayIconController(this);
            _nativeTaskbar.TakeOver();
        }

        /// <summary>记录用户正在用的外部前台窗口（与 Electron 端同一协议，400ms 轮询）。</summary>
        private void WatchForeground()
        {
            if (SuppressForegroundTracking) return;
            _ = WatchForegroundAsync();
        }

        private async System.Threading.Tasks.Task WatchForegroundAsync()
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

        /// <summary>退出：恢复原生任务栏与工作区，停掉助手，结束程序。</summary>
        public void Quit()        {
            try
            {
                _tray?.Dispose();
                Bar?.Hide();
                _nativeTaskbar.Restore();
            }
            catch (Exception ex) { Log.Warn("恢复任务栏失败", ex); }
            try { WindowHelper.Dispose(); TaskbarHelper.Dispose(); } catch { }
            Application.Exit();
            Environment.Exit(0);
        }
    }
}
