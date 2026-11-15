using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace TaskbarHost
{
    /// <summary>承载任务栏/弹窗页的 WebView2 无边框窗体：置顶、不进任务栏与 Alt-Tab。</summary>
    public class WebViewForm : Form
    {
        protected readonly AppContext Ctx;
        protected readonly Microsoft.Web.WebView2.WinForms.WebView2 Web = new() { Dock = DockStyle.Fill };
        protected CoreWebView2 WebView;
        Timer _retry;
        readonly string _url;
        readonly int _retryMs;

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
            Controls.Add(Web);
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
            try
            {
                var dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "work-project-flow", "TaskbarHostWebView2");
                Directory.CreateDirectory(dir);
                var env = await CoreWebView2Environment.CreateAsync(null, dir);
                await Web.EnsureCoreWebView2Async(env);
                WebView = Web.CoreWebView2;
                WebView.Settings.AreDefaultContextMenusEnabled = false;
                WebView.Settings.IsZoomControlEnabled = false;
                WebView.Settings.IsStatusBarEnabled = false;
                _ = WebView.AddScriptToExecuteOnDocumentCreatedAsync(Shim.Script);
                WebView.WebMessageReceived += OnWebMessage;
                WebView.NavigationCompleted += OnNavCompleted;
                WebView.WindowCloseRequested += (s, e) => Close();
                WebView.Navigate(_url);
            }
            catch (Exception ex)
            {
                Log.Warn("WebView2 初始化失败: " + ex.Message);
                if (_retryMs > 0) ScheduleRetry();
            }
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
                try { WebView?.Navigate(_url); } catch { }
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

        protected static float DpiScale()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }
    }

    /// <summary>主任务栏：主屏底部整宽一条。</summary>
    public class TaskbarForm : WebViewForm
    {
        public TaskbarForm(AppContext ctx) : base(ctx, ctx.Config.Url, retryMs: 3000)
        {
            Bounds = ExpectedBounds();
            // Acrylic 毛玻璃条底：WebView2 透明区透出模糊背景（半透明随背景变），
            // 窗体本身不透明 → 点击全收、按钮不透明。不支持时退回纯色底。
            Web.DefaultBackgroundColor = Color.Transparent;
            BackColor = Color.FromArgb(233, 239, 247);
            Native.ApplyBlurBehind(Handle);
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
            if (Bounds == want) return false;
            Log.Info($"任务栏条归位: {Bounds} → {want}");
            Bounds = want;
            return true;
        }

        /// <summary>主任务栏关不掉（Alt-F4 当隐藏），只能从托盘/退出按钮走 Quit。</summary>
        protected override void WndProc(ref Message m)
        {
            const int WM_CLOSE = 0x10;
            if (m.Msg == WM_CLOSE) { Hide(); return; }
            base.WndProc(ref m);
        }
    }

    /// <summary>音量小弹窗（?volume=1），屏幕居中（右下角被挡住看不见）。
    /// 尺寸沿用 Electron 版（320x480），页面 CSS 的竖滑条按此设计。
    /// 三个弹窗都定位在条当前所在屏（游戏全屏时条在副屏，弹窗也去副屏）。</summary>
    public class VolumePopupForm : WebViewForm
    {
        public VolumePopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "volume"))
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale();
            var w = (int)Math.Round(320 * scale);
            var h = (int)Math.Round(480 * scale);
            Bounds = new Rectangle(b.Left + (b.Width - w) / 2, b.Top + (b.Height - h) / 2, w, h);
        }
    }

    /// <summary>页面菜单弹窗（?menu=1），任务栏左端上方。</summary>
    public class MenuPopupForm : WebViewForm
    {
        public MenuPopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "menu"))
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale();
            var w = (int)Math.Round(380 * scale);
            var h = (int)Math.Round(620 * scale);
            Bounds = new Rectangle(b.Left + (int)(6 * scale),
                b.Bottom - ctx.BarPhysicalHeight() - h - (int)(4 * scale), w, h);
        }
    }

    /// <summary>活跃度挡位弹窗（?activity=1），任务栏右端上方（活跃度徽章/时钟一带）。</summary>
    public class ActivityPopupForm : WebViewForm
    {
        public ActivityPopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "activity"))
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale();
            var w = (int)Math.Round(300 * scale);
            var h = (int)Math.Round(320 * scale);
            Bounds = new Rectangle(b.Right - w - (int)(8 * scale),
                b.Bottom - ctx.BarPhysicalHeight() - h - (int)(4 * scale), w, h);
        }
    }

    /// <summary>提示队列弹窗（?notify=1），任务栏右端上方（铃铛键一带）。</summary>
    public class NotifyPopupForm : WebViewForm
    {
        public NotifyPopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "notify"))
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale();
            var w = (int)Math.Round(360 * scale);
            var h = (int)Math.Round(420 * scale);
            Bounds = new Rectangle(b.Right - w - (int)(8 * scale),
                b.Bottom - ctx.BarPhysicalHeight() - h - (int)(4 * scale), w, h);
        }
    }

    /// <summary>日程表弹窗（?schedule=1），任务栏右端上方一块大窗（日程键一带），贴屏边收 8px。</summary>
    public class SchedulePopupForm : WebViewForm
    {
        public SchedulePopupForm(AppContext ctx) : base(ctx, Urls.Popup(ctx, "schedule"))
        {
            var b = ctx.BarTargetScreenBounds();
            var scale = DpiScale();
            var margin = (int)(8 * scale);
            var w = Math.Min((int)Math.Round(780 * scale), b.Width - 2 * margin);
            var h = Math.Min((int)Math.Round(820 * scale), b.Height - ctx.BarPhysicalHeight() - 2 * margin);
            Bounds = new Rectangle(b.Right - w - margin,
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
}
