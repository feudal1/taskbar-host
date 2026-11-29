using System;
using System.Drawing;
using System.Windows.Forms;

namespace TaskbarHost
{
    /// <summary>
    /// 任务栏小弹窗（替代 window.confirm / 消息栏）：深色置顶小窗，
    /// alert 只有「关闭」，confirm 有「取消/确定」，返回用户选择。
    /// </summary>
    public class TaskbarDialogForm : Form
    {
        /// <param name="barBounds">条当前所在屏的矩形——弹窗定位到那块屏右下（之前写死主屏，条在副屏时确认框弹到看不见的地方）。</param>
        public TaskbarDialogForm(string message, bool confirm, int barHeightPx, Rectangle barBounds)
        {
            var scale = Native.ScaleForBounds(barBounds);
            var w = (int)(400 * scale);
            var h = (int)(176 * scale);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.FromArgb(24, 26, 32);
            var bar = barBounds;
            Location = new Point(
                bar.Right - w - (int)(16 * scale),
                bar.Bottom - barHeightPx - h - (int)(10 * scale));
            Size = new Size(w, h);
            Text = "TaskbarHost";

            // 顶部 3px 蓝色点缀条
            Controls.Add(new Panel
            {
                Dock = DockStyle.Top,
                Height = (int)(3 * scale),
                BackColor = Color.FromArgb(59, 130, 246),
            });

            var label = new Label
            {
                Text = message,
                ForeColor = Color.FromArgb(226, 232, 240),
                BackColor = Color.Transparent,
                Font = new Font("Microsoft YaHei UI", 10f),
                Bounds = new Rectangle((int)(18 * scale), (int)(20 * scale), w - (int)(36 * scale), h - (int)(86 * scale)),
            };
            Controls.Add(label);

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Bounds = new Rectangle(0, h - (int)(58 * scale), w, (int)(48 * scale)),
                Padding = new Padding(0, 0, (int)(14 * scale), 0),
                BackColor = Color.Transparent,
            };
            var ok = MakeButton(confirm ? "确定" : "关闭", DialogResult.OK, scale);
            buttons.Controls.Add(ok);
            Button cancel = null;
            if (confirm)
            {
                cancel = MakeButton("取消", DialogResult.Cancel, scale);
                buttons.Controls.Add(cancel);
            }
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        static Button MakeButton(string text, DialogResult dr, float scale)
        {
            var b = new Button
            {
                Text = text,
                DialogResult = dr,
                Width = (int)(88 * scale),
                Height = (int)(34 * scale),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(51, 65, 85),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9f),
                Margin = new Padding((int)(8 * scale), (int)(6 * scale), 0, 0),
            };
            b.FlatAppearance.BorderSize = 0;
            return b;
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

        protected override bool ProcessDialogKey(Keys keyData)
        {
            // 无边框窗体 Esc 默认不关，手动映射到 CancelButton
            if (keyData == Keys.Escape && CancelButton != null)
            {
                CancelButton.PerformClick();
                return true;
            }
            return base.ProcessDialogKey(keyData);
        }
    }
}
