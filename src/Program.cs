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
            // 单实例排队而不是直接退：自动重启（WebView2InitGuard）会先拉新实例再退旧实例，
            // 旧实例退出清理慢一点时新实例必须等 mutex 释放，直接 return 就把任务栏弄丢了。
            using (var mutex = new Mutex(false, "work-project-flow-taskbar-host"))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(60)); }
                catch (AbandonedMutexException) { acquired = true; } // 上个实例被杀，mutex 已归我们
                if (!acquired) return;
                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.ThreadException += (s, e) => Log.Warn("UI 异常", e.Exception);
                    AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Warn("未处理异常", e.ExceptionObject as Exception);
                    Application.Run(new AppContext(args));
                }
                finally
                {
                    try { mutex.ReleaseMutex(); } catch { }
                }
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
        System.Threading.Timer _relayoutDebounce; // 显示变化事件去抖：连着来一串只摆一次
        System.Threading.Timer _gameWatch;        // 每秒轮询：游戏进程在跑或前台全屏 → 条挪副屏，都没有 → 回主屏
        volatile bool _gameMode;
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
            // 5 秒：Win+D 后补显示 + 巡检位置（漏掉显示变化事件也能在 5 秒内归位）
            _keepVisibleTimer = new System.Threading.Timer(_ =>
            {
                Bar?.KeepVisible();
                OnUi(() => Relayout(displayChanged: false));
            }, null, 5000, 5000);
            _relayoutDebounce = new System.Threading.Timer(_ => OnUi(() => Relayout(displayChanged: true)),
                                                            null, Timeout.Infinite, Timeout.Infinite);
            if (Config.FullscreenToSecondary)
                _gameWatch = new System.Threading.Timer(_ => WatchGameOrFullscreen(), null, 1000, 1000);

            Bar = new TaskbarForm(this);
            Bar.Show();
            _tray = new TrayIconController(this);
            if (Config.TakeOverSystemTaskbar)
            {
                _nativeTaskbar.TakeOver();
                // 5 分钟补藏：原来 5 秒一轮的 traystrip/hide 会把 ShowWindow+SetWindowRgn
                // 高频打到原生任务栏上；放宽到 5 分钟，Win+D/系统请回原生任务栏最迟 5 分钟收掉。
                _rehideTimer = new System.Threading.Timer(_ => _nativeTaskbar.RehideIfNeeded(), null, 300000, 300000);
            }
            // 远程桌面换分辨率/重连/解锁：条和工作区都按当前屏幕重摆（否则条停在旧分辨率的位置）
            try
            {
                Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, e) => ScheduleRelayout("显示设置变化");
                Microsoft.Win32.SystemEvents.SessionSwitch += (s, e) =>
                {
                    if (e.Reason == Microsoft.Win32.SessionSwitchReason.RemoteConnect
                        || e.Reason == Microsoft.Win32.SessionSwitchReason.ConsoleConnect
                        || e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
                        ScheduleRelayout("会话 " + e.Reason);
                };
            }
            catch (Exception ex) { Log.Warn("无法订阅显示变化", ex); }
        }

        void ScheduleRelayout(string reason)
        {
            Log.Info("显示变化: " + reason + " → " + Native.PrimaryScreenBounds().Size);
            _relayoutDebounce?.Change(800, Timeout.Infinite);
        }

        /// <summary>游戏进程在跑（名单命中，窗口化/切出桌面也算）或前台全屏铺满主屏 → 条挪副屏；
        /// 都没有 → 回主屏。只在状态翻转时动手，1 秒轮询，不过助手进程。
        /// 前台全屏信号要连续 3 秒才算：截图遮罩（Snipping）之类一闪而过的全屏不挪条——
        /// 它会把条在 1-2 秒内搬个来回，还顺路把原生任务栏的隐藏/显示折腾一遍。</summary>
        const int FullscreenEnterTicks = 3;
        const int FullscreenExitTicks = 3; // 退出同样要连续未命中才回：单次抖动不把条弹回全屏内容上
        int _fullscreenStreak;
        int _fullscreenMissStreak;
        volatile bool _barSuppressed; // 每块屏都被全屏盖住 → 条整体隐藏
        public bool BarSuppressed => _barSuppressed;

        void WatchGameOrFullscreen()
        {
            var games = GameProcessesRunning();
            // 看「主屏最靠前的窗是否铺满全屏」，不看前台：去副屏点窗时前台变了，
            // 但主屏全屏视频还在放——按前台判会立刻把条弹回去盖视频。
            bool coveredNow = games.Count == 0 && Native.FullscreenWindowOnPrimary();
            if (coveredNow) { _fullscreenStreak++; _fullscreenMissStreak = 0; }
            else { _fullscreenMissStreak++; _fullscreenStreak = 0; }
            bool now = games.Count > 0
                || (_gameMode ? _fullscreenMissStreak < FullscreenExitTicks
                              : _fullscreenStreak >= FullscreenEnterTicks);
            bool suppress = false;
            if (now)
            {
                suppress = true;
                foreach (var s in Native.ScreenBounds())
                    if (!Native.ScreenCoveredByFullscreen(s.Bounds)) { suppress = false; break; }
            }
            if (now == _gameMode && suppress == _barSuppressed) return;
            bool entered = now && !_gameMode;
            _gameMode = now;
            _barSuppressed = suppress;
            if (entered)
            {
                var why = games.Count > 0 ? "游戏进程 " + string.Join("/", games) : "主屏全屏窗（游戏/全屏视频）";
                if (games.Count > 0 && coveredNow) why += " + 全屏窗";
                Log.Info(why + (suppress ? " → 所有屏都被盖，条隐藏" : " → 条挪副屏"));
                if (!string.IsNullOrEmpty(Native.LastCoveringWindow))
                    Log.Info("  盖屏窗: " + Native.LastCoveringWindow);
            }
            else if (!now) Log.Info("全屏窗消失且游戏退出 → 条回主屏");
            else Log.Info(suppress ? "副屏也被全屏盖住 → 条隐藏" : "有可放的屏 → 条恢复显示");
            OnUi(() => Relayout(displayChanged: false));
        }

        /// <summary>名单里哪些游戏进程在跑（比较 exe 名，大小写不敏感）。</summary>
        System.Collections.Generic.List<string> GameProcessesRunning()
        {
            var want = new System.Collections.Generic.HashSet<string>();
            foreach (var n in Config.GameProcesses)
            {
                var k = n.Trim().ToLowerInvariant();
                if (k.Length == 0) continue;
                if (!k.EndsWith(".exe")) k += ".exe";
                want.Add(k);
            }
            var hit = new System.Collections.Generic.List<string>();
            if (want.Count == 0) return hit;
            foreach (var p in System.Diagnostics.Process.GetProcesses())
            {
                try
                {
                    var exe = p.ProcessName.ToLowerInvariant() + ".exe";
                    if (want.Contains(exe) && !hit.Contains(exe)) hit.Add(exe);
                }
                catch { }
                p.Dispose();
            }
            return hit;
        }

        /// <summary>条的目标屏：游戏进程在跑或前台全屏期间优先副屏（没有副屏留在主屏），平时主屏。
        /// 实时枚举，副屏中途拔掉下一轮 Relayout 自动回主屏。</summary>
        public System.Drawing.Rectangle BarTargetScreenBounds()
        {
            var screens = Native.ScreenBounds();
            if (_gameMode)
                foreach (var s in screens)
                    if (!s.Primary && !Native.ScreenCoveredByFullscreen(s.Bounds)) return s.Bounds;
            foreach (var s in screens)
                if (s.Primary) return s.Bounds;
            return Native.PrimaryScreenBounds(); // 枚举失败兜底
        }

        /// <summary>条窗体线程上执行（timer/SystemEvents 线程来的调用）；退出中或窗体没了就跳过。</summary>
        void OnUi(Action action)
        {
            var bar = Bar;
            if (bar == null || bar.IsDisposed || !bar.IsHandleCreated || Volatile.Read(ref _quitting) == 1) return;
            try { bar.BeginInvoke(action); }
            catch (InvalidOperationException) { } // 含 ObjectDisposedException：窗体正在销毁
        }

        /// <summary>按当前主屏重摆条；显示变化（或条刚被挪回来）时接管着原生任务栏就补藏 + 重设工作区。UI 线程。</summary>
        void Relayout(bool displayChanged)
        {
            if (Bar == null || Bar.IsDisposed) return;
            if (_barSuppressed)
            {
                if (Bar.Visible) Bar.Hide();
                _nativeTaskbar?.RetakeOver(); // 抑制态连原生副屏任务栏也要藏（StripOrHide 会回 hide）
                return;
            }
            if (!Bar.Visible) Bar.Show();
            var moved = Bar.Relayout();
            if ((displayChanged || moved) && Config.TakeOverSystemTaskbar) _nativeTaskbar?.RetakeOver();
        }

        /// <summary>launcher 模式：打开一次配置里的主页（原样，不改 query），走系统默认浏览器。</summary>
        void OpenConfiguredHomepage()
        {
            if (!TaskbarHost.Bridge.TryShellOpen(Config.Url, out var error))
                Log.Warn("打开主页失败: " + error);
            else
                Log.Info("已用默认浏览器打开主页");
        }

        volatile bool _fgInFlight; // 助手慢时 fg 命令会无上限堆积，把 FIFO 挤满——限一个在飞

        /// <summary>记录用户正在用的外部前台窗口（与 Electron 端同一协议，400ms 轮询）。</summary>
        void WatchForeground()
        {
            if (SuppressForegroundTracking || _fgInFlight) return;
            _fgInFlight = true;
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
            finally { _fgInFlight = false; }
        }

        /// <summary>任务栏条高的物理像素（配置 40 是逻辑像素）。按目标屏实时 DPI 算，
        /// 远程桌面换缩放后不能沿用进程启动时的系统 DPI。</summary>
        public int BarPhysicalHeight()
        {
            var scale = Native.ScaleForBounds(BarTargetScreenBounds());
            return Math.Max(1, (int)Math.Round(Config.BarHeight * scale));
        }

        /// <summary>当前原生托盘条带实测宽（0 = 没露条带/条在副屏）。TaskbarForm 据此给右端让位。</summary>
        public int CurrentStripPx => _nativeTaskbar?.CurrentStripPx ?? 0;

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
                _relayoutDebounce?.Dispose(); _gameWatch?.Dispose();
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
