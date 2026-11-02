using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TaskbarHost
{
    /// <summary>系统托盘图标（bar 模式创建）。打开工作台走默认浏览器；退出由 AppContext.Quit 统一恢复系统任务栏。</summary>
    public class TrayIconController : IDisposable
    {
        readonly AppContext _ctx;
        readonly NotifyIcon _icon;

        public TrayIconController(AppContext ctx)
        {
            _ctx = ctx;
            _icon = new NotifyIcon
            {
                Icon = BuildIcon(),
                Text = "工作项目助手任务栏 (C# 宿主)",
                Visible = true,
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开工作台", null, (s, e) => OpenApp());
            menu.Items.Add("显示/隐藏任务栏", null, (s, e) => ToggleBar());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => ctx.Quit());
            _icon.ContextMenuStrip = menu;
            _icon.DoubleClick += (s, e) => OpenApp();
        }

        static Icon BuildIcon()
        {
            using var bmp = new Bitmap(16, 16);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var brush = new LinearGradientBrush(new Rectangle(0, 0, 16, 16),
                    Color.FromArgb(59, 130, 246), Color.FromArgb(124, 58, 237), 45f);
                g.FillEllipse(brush, 1, 1, 14, 14);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        void OpenApp()
        {
            if (!Bridge.TryShellOpen(_ctx.Config.Url, out var error))
                Log.Warn("打开工作台失败: " + error);
        }

        void ToggleBar()
        {
            var bar = _ctx.Bar;
            if (bar == null || bar.IsDisposed) return;
            if (bar.Visible) bar.Hide();
            else bar.KeepVisible();
        }

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
    }
}
