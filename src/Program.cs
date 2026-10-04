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
    /// 应用生命周期：后台留着，启动时用系统默认浏览器打开一次配置主页。
    /// 不再创建任务栏 WebView、托盘，也不接管或隐藏 Windows 原生任务栏。
    /// </summary>
    public class AppContext : ApplicationContext
    {
        public static AppContext Current { get; private set; }
        public Config Config { get; private set; }
        public HelperProcess WindowHelper { get; private set; }
        public HelperProcess TaskbarHelper { get; private set; }
        public Bridge Bridge { get; private set; }
        public TaskbarForm Bar { get; private set; }

        public volatile string LastExternalForegroundHwnd = "";
        public volatile bool SuppressForegroundTracking;
        int _quitting;

        public AppContext(string[] args)
        {
            Current = this;
            Config = Config.Load();
            Log.Info("TaskbarHost 启动 url=" + Config.Url);
            Bridge = new Bridge(this);
            try { Microsoft.Win32.SystemEvents.SessionEnding += (s, e) => Quit(); }
            catch (Exception ex) { Log.Warn("无法订阅会话结束", ex); }
            OpenConfiguredHomepage();
        }

        /// <summary>启动时打开一次配置里的主页（原样，不改 query），走系统默认浏览器。</summary>
        void OpenConfiguredHomepage()
        {
            if (!TaskbarHost.Bridge.TryShellOpen(Config.Url, out var error))
                Log.Warn("打开主页失败: " + error);
            else
                Log.Info("已用默认浏览器打开主页");
        }

        /// <summary>任务栏条高的物理像素（配置 40 是逻辑像素）。</summary>
        public int BarPhysicalHeight()
        {
            using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                return Math.Max(1, (int)Math.Round(Config.BarHeight * g.DpiX / 96f));
        }

        /// <summary>
        /// 退出。不隐藏任务栏窗体（本来就没显示），也不恢复系统任务栏（启动时没有改过它）。
        /// </summary>
        public void Quit()
        {
            if (Interlocked.Exchange(ref _quitting, 1) == 1) return;
            try { WindowHelper?.Dispose(); TaskbarHelper?.Dispose(); }
            catch (Exception ex) { Log.Warn("退出清理失败", ex); }
            try { Application.Exit(); } catch { }
            Environment.Exit(0);
        }
    }
}
