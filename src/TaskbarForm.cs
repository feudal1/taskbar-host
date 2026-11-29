using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace TaskbarHost
{
    /// <summary>承载任务栏/弹窗页的 WebView2 无边框窗体：置顶、不进任务栏与 Alt-Tab。</summary>
    public class WebViewForm : Form
    {
        static readonly FieldInfo WebViewControllerField = typeof(Microsoft.Web.WebView2.WinForms.WebView2)
            .GetField("_coreWebView2Controller", BindingFlags.Instance | BindingFlags.NonPublic);

        protected readonly AppContext Ctx;
        protected Microsoft.Web.WebView2.WinForms.WebView2 Web;
        protected CoreWebView2 WebView;
        Timer _retry;
        bool _initInFlight;
        readonly string _url;
        readonly int _retryMs;

        /// <summary>WebView2 用户数据目录名。弹窗与主条分开（见 PopupForm）：
        /// 远控/分辨率切换后主条所属浏览器进程组的 COM 通道会坏掉（RPC_E_DISCONNECTED），
        /// 同组里新建弹窗 webview 必败；换目录 = 换独立浏览器进程组，不受牵连。</summary>
        protected virtual string UserDataFolderName => "TaskbarHostWebView2";
        /// <summary>初始化失败是否计入自动重启统计（只有弹窗计，主条不计——主条失败多半是没有运行时，重启无用还会循环）。</summary>
        protected virtual bool CountInitFailureForRestart => false;

        public WebViewForm(AppContext ctx, string url, int retryMs = 0)
        {
            Ctx = ctx;
            _url = url;
            _retryMs = retryMs;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(27, 27, 27);
            Text = "TaskbarHost";
            Web = CreateWeb();
            Controls.Add(Web);
        }

        /// <summary>子类可在此配置新控件（主条要透明底）。每次重建控件都会走这里。</summary>
        protected virtual void ConfigureWeb(Microsoft.Web.WebView2.WinForms.WebView2 w) { }

        Microsoft.Web.WebView2.WinForms.WebView2 CreateWeb()
        {
            var w = new Microsoft.Web.WebView2.WinForms.WebView2 { Dock = DockStyle.Fill };
            ConfigureWeb(w);
            return w;
        }

        /// <summary>远控/Windows App 切换会话缩放后，WebView2 常保留旧 rasterization scale
        ///（150% 的条里仍按 250% 画，按钮直接撑满/超出）。自动检测在这条链路不可靠，
        /// 每次布局按目标显示器实测 DPI 显式校正，并通知父窗位置变化触发内部重算。</summary>
        public void SyncWebViewRasterScale()
        {
            if (Web == null || Web.IsDisposed || WebViewControllerField == null) return;
            CoreWebView2Controller controller = null;
            try { controller = WebViewControllerField.GetValue(Web) as CoreWebView2Controller; }
            catch { }
            if (controller == null) return;
            var scale = Native.ScaleForBounds(Bounds);
            try
            {
                controller.ShouldDetectMonitorScaleChanges = false;
                var old = controller.RasterizationScale;
                if (Math.Abs(old - scale) > 0.01)
                {
                    controller.RasterizationScale = scale;
                    Log.Info($"WebView2 缩放校正: {old:0.##} → {scale:0.##}");
                }
            }
            catch (Exception ex) { Log.Warn("WebView2 缩放校正失败", ex); }
            try { controller.NotifyParentWindowPositionChanged(); } catch { }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _ = InitWebviewAsync();
        }

        async System.Threading.Tasks.Task InitWebviewAsync()
        {
            if (_initInFlight) return;
            _initInFlight = true;
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "work-project-flow", UserDataFolderName);
                Directory.CreateDirectory(dir);
                // 每次都用新的 environment + 新控件：Ensure 失败的控件/通道状态不可信，
                // 复用只会把同一错误再播一遍（旧版重试只 Navigate，WebView 为 null 时等于没重试，
                // 弹窗永久黑窗——2026-11-27 远控切换后 RPC_E_DISCONNECTED 即此因）。
                var env = await CoreWebView2Environment.CreateAsync(null, dir);
                await Web.EnsureCoreWebView2Async(env);
                WebView = Web.CoreWebView2;
                SyncWebViewRasterScale();
                WebView.Settings.AreDefaultContextMenusEnabled = false;
                WebView.Settings.IsZoomControlEnabled = false;
                WebView.Settings.IsStatusBarEnabled = false;
                _ = WebView.AddScriptToExecuteOnDocumentCreatedAsync(Shim.Script);
                WebView.WebMessageReceived += OnWebMessage;
                WebView.NavigationCompleted += OnNavCompleted;
                WebView.WindowCloseRequested += (s, e) => Close();
                WebView.Navigate(_url);
                WebView2InitGuard.ReportSuccess();
            }
            catch (Exception ex)
            {
                Log.Warn("WebView2 初始化失败: " + ex.Message);
                if (CountInitFailureForRestart) WebView2InitGuard.ReportPopupInitFailure();
                if (_retryMs > 0) ScheduleRetry();
            }
            finally { _initInFlight = false; }
        }

        void OnNavCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess || _retryMs <= 0) return;
            ScheduleRetry();
        }

        void ScheduleRetry()
        {
            if (_retry != null) return;
            _retry = new Timer { Interval = _retryMs };
            _retry.Tick += (s, e) =>
            {
                _retry.Stop();
                _retry.Dispose();
                _retry = null;
                if (IsDisposed || Disposing) return;
                if (WebView != null)
                {
                    // webview 已初始化只是页面没加载出来：重导航即可
                    try { WebView.Navigate(_url); } catch { }
                    return;
                }
                if (_initInFlight) { ScheduleRetry(); return; }
                // 初始化没成：旧控件可能带着失败的初始化状态，整体换掉再全量重试
                try
                {
                    Controls.Remove(Web);
                    Web.Dispose();
                    Web = CreateWeb();
                    Controls.Add(Web);
                }
                catch { }
                _ = InitWebviewAsync();
            };
            _retry.Start();
        }

        protected virtual void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            // 所有承载 shim 页面的窗体（主栏/菜单/音量弹窗）都走同一桥接，
            // 否则弹窗页里的按钮调用会被静默丢弃（表现为点了没反应）。
            Shim.Handle(this, Ctx.Bridge, e.WebMessageAsJson);
        }

        /// <summary>给页面回包：{id, result} 或 {id, error}。</summary>
        public void PostReply(long id, object result, string error = null)
        {
            if (WebView == null) return;
            var ser = new System.Web.Script.Serialization.JavaScriptSerializer();
            object payload = error != null ? new { id, error } : new { id, result };
            try { WebView.PostWebMessageAsJson(ser.Serialize(payload)); }
            catch (Exception ex) { Log.Warn("PostWebMessage 失败", ex); }
        }

        /// <summary>不抢焦点地显示（Win+D 之类的窗口隐藏后兜底）。</summary>
        public void KeepVisible()
        {
            if (Visible || Ctx.BarSuppressed) return; // 全屏盖住所有屏时保持隐藏，不复活到视频上
            Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0,
                Native.SWP_NOACTIVATE | 0x0001 | 0x0002 | 0x0040);
        }

        protected static float DpiScale(Rectangle bounds) => Native.ScaleForBounds(bounds);
    }

    /// <summary>主任务栏：主屏底部整宽一条。</summary>
    public class TaskbarForm : WebViewForm
    {
        public TaskbarForm(AppContext ctx) : base(ctx, ctx.Config.Url, retryMs: 3000)
        {
            Bounds = ExpectedBounds();
            BackColor = Color.FromArgb(233, 239, 247);
            Native.ApplyBlurBehind(Handle);
        }

        /// <summary>Acrylic 毛玻璃条底：WebView2 透明区透出模糊背景（半透明随背景变），
        /// 窗体本身不透明 → 点击全收、按钮不透明。不支持时退回纯色底。
        /// 注意控件重试时会整体重建，所以透明底必须在 ConfigureWeb 里设，不能只设一次。</summary>
        protected override void ConfigureWeb(Microsoft.Web.WebView2.WinForms.WebView2 w)
        {
            w.DefaultBackgroundColor = Color.Transparent;
        }

        /// <summary>条应在的位置：目标屏（平时主屏，游戏全屏时副屏）底部整宽，高 = 配置条高（物理像素）。
        /// 原生托盘条带开着且条在主屏时，右端给条带让出 trayStripPx。</summary>
        /// <summary>点击不抢键盘焦点/输入法上下文——和原生任务栏一致（之前抢焦点会表现为
        /// 「点了任务栏中文输入法没了」，2026-11-09 反馈）。</summary>
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000; // WS_EX_NOACTIVATE
                return cp;
            }
        }

        Rectangle ExpectedBounds()
        {
            var b = Ctx.BarTargetScreenBounds();
            var h = Ctx.BarPhysicalHeight();
            int w = b.Width;
            if (Ctx.Config.TrayStripPx > 0 && b == Native.PrimaryScreenBounds())
            {
                // 实测宽没回来前先用配置值估，回来后右缘贴着真实托盘区走
                var strip = Ctx.CurrentStripPx > 0 ? Ctx.CurrentStripPx : Ctx.Config.TrayStripPx;
                w -= strip;
            }
            return new Rectangle(b.X, b.Bottom - h, w, h);
        }

        /// <summary>按当前主屏重摆（远程桌面换分辨率/重连后条会停在旧分辨率的位置）。UI 线程调用，返回是否挪了。</summary>
        public bool Relayout()
        {
            var want = ExpectedBounds();
            var moved = Bounds != want;
            if (moved)
            {
                Log.Info($"任务栏条归位: {Bounds} → {want}");
                Bounds = want;
            }
            SyncWebViewRasterScale();
            return moved;
        }

        /// <summary>主任务栏关不掉（Alt-F4 当隐藏），只能从托盘/退出按钮走 Quit。</summary>
        protected override void WndProc(ref Message m)
        {
            const int WM_CLOSE = 0x10;
            if (m.Msg == WM_CLOSE) { Hide(); return; }
            base.WndProc(ref m);
        }
    }

    /// <summary>任务栏弹窗基类：点窗外 / 失焦自动关。
    /// 「点外面」靠全屏鼠标钩子（WH_MOUSE_LL）不能只用 Deactivate——条是 WS_EX_NOACTIVATE，
    /// 点它弹窗不失焦，必须让钩子在按下瞬间看落点。
    /// 关闭走 ~200ms 延时是关键（Electron 版用 blur→160ms setTimeout 躲的同一个坑）：
    /// 点条上开关按钮（铃铛/音量…）那次按下也落窗外，若立刻 Close，随后 mouseup→click→
    /// toggle*Popup 看到窗已关会当成「要开」把它重开。延时内窗还开着，toggle 正常走「关」
    /// 分支；定时器到点窗已关就空跑。按在窗内则取消挂起的关闭（快速点外面又点回来不关）。</summary>
    public class PopupForm : WebViewForm
    {
        Timer _outsideCloseTimer;

        /// <summary>弹窗用独立用户数据目录 = 独立浏览器进程组：远控/分辨率切换会把主条那组的
        /// 跨进程 COM 通道搞坏（新 webview 初始化 RPC_E_DISCONNECTED、弹窗永久黑窗，2026-11-27 实测），
        /// 进程组一换就不受那边牵连。副作用：本地存储/缓存与主条不共享（弹窗页都是拉 chat-proxy 接口，不依赖）。</summary>
        protected override string UserDataFolderName => "TaskbarHostWebView2Popups";
        protected override bool CountInitFailureForRestart => true;

        public PopupForm(AppContext ctx, string url, int retryMs = 0) : base(ctx, url, retryMs) { }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            PopupClickHook.Register(this);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            PopupClickHook.Unregister(this);
            _outsideCloseTimer?.Dispose();
            _outsideCloseTimer = null;
            base.OnFormClosed(e);
        }

        /// <summary>失焦也走延时关：Alt-Tab / 点其他窗口这些钩子按不到的路。</summary>
        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            ScheduleOutsideClose();
        }

        internal void ScheduleOutsideClose()
        {
            if (IsDisposed || Disposing) return;
            if (_outsideCloseTimer == null)
            {
                _outsideCloseTimer = new Timer { Interval = 200 };
                _outsideCloseTimer.Tick += (s, e) =>
                {
                    _outsideCloseTimer.Stop();
                    if (!IsDisposed && !Disposing) Close();
                };
            }
            _outsideCloseTimer.Stop();
            _outsideCloseTimer.Start();
        }

        internal void CancelPendingClose() => _outsideCloseTimer?.Stop();
    }

    /// <summary>全屏鼠标按下钩子：开着 PopupForm 时按下落点在窗外 → 延时关；窗内 → 取消挂起的关闭。
    /// 第一个弹窗 Register 时装钩，最后一个 Unregister 卸。注册/回调全走 UI 线程（弹窗都在那里创建）。</summary>
    static class PopupClickHook
    {
        static readonly List<PopupForm> _popups = new List<PopupForm>();
        static IntPtr _hook;
        static Native.HookProc _proc; // 字段持有防 GC 收掉委托

        public static void Register(PopupForm f)
        {
            if (!_popups.Contains(f)) _popups.Add(f);
            if (_hook == IntPtr.Zero)
            {
                _proc ??= Hook;
                _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _proc, Native.GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero)
                    Log.Warn("弹窗点外关闭：鼠标钩子装不上，退化为只失焦关");
            }
        }

        public static void Unregister(PopupForm f)
        {
            _popups.Remove(f);
            if (_popups.Count == 0 && _hook != IntPtr.Zero)
            {
                Native.UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        static IntPtr Hook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                switch (wParam.ToInt32())
                {
                    case Native.WM_LBUTTONDOWN:
                    case Native.WM_RBUTTONDOWN:
                    case Native.WM_MBUTTONDOWN:
                    case Native.WM_XBUTTONDOWN:
                    case Native.WM_NCLBUTTONDOWN:
                    case Native.WM_NCRBUTTONDOWN:
                    case Native.WM_NCMBUTTONDOWN:
                    case Native.WM_NCXBUTTONDOWN:
                        var s = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                        var pt = new Point(s.pt.X, s.pt.Y);
                        foreach (var p in _popups.ToArray())
                        {
                            if (p.IsDisposed) continue;
                            if (p.Bounds.Contains(pt)) p.CancelPendingClose();
                            else p.ScheduleOutsideClose();
                        }
                        break;
                }
            }
            return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        }
    }

    /// <summary>音量小弹窗（?volume=1），屏幕居中（右下角被挡住看不见）。
    /// 尺寸沿用 Electron 版（320x480），页面 CSS 的竖滑条按此设计。
    /// 三个弹窗都定位在条当前所在屏（游戏全屏时条在副屏，弹窗也去副屏）。</summary>
    public class VolumePopupForm : PopupForm
    {
        public VolumePopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "volume"), retryMs: 3000)
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale(b);
            var w = (int)Math.Round(320 * scale);
            var h = (int)Math.Round(480 * scale);
            Bounds = new Rectangle(b.Left + (b.Width - w) / 2, b.Top + (b.Height - h) / 2, w, h);
        }
    }

    /// <summary>页面菜单弹窗（?menu=1），任务栏左端上方。</summary>
    public class MenuPopupForm : PopupForm
    {
        public MenuPopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "menu"), retryMs: 3000)
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale(b);
            var w = (int)Math.Round(380 * scale);
            var h = (int)Math.Round(620 * scale);
            Bounds = new Rectangle(b.Left + (int)(6 * scale),
                b.Bottom - ctx.BarPhysicalHeight() - h - (int)(4 * scale), w, h);
        }
    }

    /// <summary>活跃度挡位弹窗（?activity=1），任务栏右端上方（活跃度徽章/时钟一带）。</summary>
    public class ActivityPopupForm : PopupForm
    {
        public ActivityPopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "activity"), retryMs: 3000)
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale(b);
            var w = (int)Math.Round(300 * scale);
            var h = (int)Math.Round(320 * scale);
            Bounds = new Rectangle(b.Right - w - (int)(8 * scale),
                b.Bottom - ctx.BarPhysicalHeight() - h - (int)(4 * scale), w, h);
        }
    }

    /// <summary>提示队列弹窗（?notify=1），任务栏右端上方（铃铛键一带）。</summary>
    public class NotifyPopupForm : PopupForm
    {
        public NotifyPopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "notify"), retryMs: 3000)
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale(b);
            var w = (int)Math.Round(360 * scale);
            var h = (int)Math.Round(420 * scale);
            Bounds = new Rectangle(b.Right - w - (int)(8 * scale),
                b.Bottom - ctx.BarPhysicalHeight() - h - (int)(4 * scale), w, h);
        }
    }

    /// <summary>日程表精简弹窗（?schedule=1），任务栏右端上方（日程键一带），课程表式周网格。</summary>
    public class SchedulePopupForm : PopupForm
    {
        public SchedulePopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "schedule"), retryMs: 3000)
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale(b);
            var w = (int)Math.Round(720 * scale);
            var h = (int)Math.Round(620 * scale);
            Bounds = new Rectangle(b.Right - w - (int)(8 * scale),
                b.Bottom - ctx.BarPhysicalHeight() - h - (int)(4 * scale), w, h);
        }
    }

    /// <summary>弹窗地址：在应用 URL 的 query 前面加 flag（volume/menu/pad 由页面自行识别）。</summary>
    public static class Urls
    {
        public static string Popup(AppContext ctx, string flag)
        {
            var query = new Uri(ctx.Config.Url).Query; // 形如 "?shell=taskbar"
            var originAndPath = ctx.Config.Url.Substring(0, ctx.Config.Url.Length - query.Length);
            return originAndPath + "?" + flag + "=1&" + query.Substring(1);
        }
    }

    /// <summary>弹窗 WebView2 初始化失败的最后兜底：进程内 WebView2 状态一旦坏掉（远控/分辨率切换后
    /// 新 webview 初始化 RPC_E_DISCONNECTED，能连坏几十分钟不重愈），窗内重试也救不回来；
    /// 而新进程建 webview 实测正常——连续失败几次就直接重启自己，比永久黑窗强。
    /// 10 分钟内最多重启一次，防运行时整体坏掉时每次点弹窗都重启。</summary>
    static class WebView2InitGuard
    {
        static int _consecutiveFailures;
        static DateTime _lastRestart = DateTime.MinValue;
        const int RestartThreshold = 3;

        public static void ReportSuccess() => _consecutiveFailures = 0;

        public static void ReportPopupInitFailure()
        {
            _consecutiveFailures++;
            if (_consecutiveFailures < RestartThreshold) return;
            if ((DateTime.Now - _lastRestart).TotalMinutes < 10) return;
            _lastRestart = DateTime.Now;
            Log.Warn("弹窗 WebView2 连续初始化失败 " + _consecutiveFailures + " 次，自动重启恢复");
            try
            {
                // 延迟 5s 拉起新实例：本进程 Quit 要先把原生任务栏/工作区恢复完（正常 1-2s）。
                // 万一 Quit 卡住，新实例靠 mutex 排队等（Program.Main 的 WaitOne）也能接上。
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = "/c timeout /t 5 /nobreak >nul & start \"\" \"" + Application.ExecutablePath + "\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden,
                };
                System.Diagnostics.Process.Start(psi);
            }
            catch (Exception ex) { Log.Warn("自动重启拉起失败", ex); }
            try { AppContext.Current?.Quit(); } catch { }
        }
    }
}
