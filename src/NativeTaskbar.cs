using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TaskbarHost
{
    /// <summary>
    /// 原生 Windows 任务栏的接管与恢复，命令与 Electron 端一致：
    /// getworkarea 存底 → hide → setworkarea(主屏物理区域减去任务栏条高) → hidedwm，
    /// 5 秒补 hide（Win+D 会把原生任务栏请回来），退出时 setworkarea 回存 + show。
    /// </summary>
    public class NativeTaskbar
    {
        readonly HelperProcess _helper;
        (int l, int t, int r, int b)? _savedWorkArea;
        string _lastAppliedKey = "";

        public NativeTaskbar(HelperProcess helper) { _helper = helper; }

        int BarPhysicalPx()
        {
            var cfg = AppContext.Current.Config;
            float dpi;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX;
            return Math.Max(1, (int)Math.Round(cfg.BarHeight * dpi / 96f));
        }

        public async void TakeOver()
        {
            try
            {
                var saved = await _helper.SendLineAsync("getworkarea");
                _savedWorkArea = ParseRect(saved);
                await _helper.SendLineAsync("hide");
                await ApplyCustomWorkArea();
                _ = _helper.SendLineAsync("hidedwm");
                File.WriteAllText(HelperPaths.NativeTaskbarHiddenMark,
                    DateTimeOffset.Now.ToUnixTimeSeconds().ToString(), Encoding.ASCII);
                Log.Info($"原生任务栏已接管 workArea={_lastAppliedKey}");
            }
            catch (Exception ex) { Log.Warn("接管原生任务栏失败", ex); }
        }

        public void RehideIfNeeded()
        {
            if (!File.Exists(HelperPaths.NativeTaskbarHiddenMark)) return;
            _ = _helper.SendLineAsync("hide");
        }

        /// <summary>
        /// 自定义工作区，坐标用任务栏助手的坐标系。该助手（WinTaskbarCtrl）没有声明 DPI 感知，
        /// SystemParametersInfo 走 96-dpi 虚拟坐标（本机 125% 缩放下虚拟屏 1536x864），
        /// 而本进程是 Per-Monitor 感知（物理 1920x1080），要除回缩放系数。
        /// 条高 40 是逻辑像素，在虚拟坐标系里正好也是 40。
        /// </summary>
        (int l, int t, int r, int b)? CustomWorkArea()
        {
            var scale = DpiScale();
            var phys = Screen.PrimaryScreen.Bounds;
            if (scale <= 0) return null;
            var l = (int)Math.Round(phys.X / scale);
            var t = (int)Math.Round(phys.Y / scale);
            var r = l + (int)Math.Round(phys.Width / scale);
            var b = t + (int)Math.Round(phys.Height / scale) - AppContext.Current.Config.BarHeight;
            if (r <= l || b <= t) return null;
            return (l, t, r, b);
        }

        static float DpiScale()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }

        async Task ApplyCustomWorkArea()
        {
            var rect = CustomWorkArea();
            if (rect == null) return;
            var key = $"{rect.Value.l} {rect.Value.t} {rect.Value.r} {rect.Value.b}";
            if (key == _lastAppliedKey) return;
            var line = await _helper.SendLineAsync($"setworkarea {key}");
            if (line != "ok") throw new Exception(string.IsNullOrEmpty(line) ? "setworkarea 无响应" : line);
            _lastAppliedKey = key;
        }

        static (int l, int t, int r, int b)? ParseRect(string line)
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            var parts = line.Trim().Split(' ');
            if (parts.Length != 4
                || !int.TryParse(parts[0], out var l) || !int.TryParse(parts[1], out var t)
                || !int.TryParse(parts[2], out var r) || !int.TryParse(parts[3], out var b)) return null;
            return (l, t, r, b);
        }

        /// <summary>退出时恢复原生任务栏与工作区（先回存 setworkarea 再 show）。</summary>
        public async void Restore()
        {
            try
            {
                if (_savedWorkArea != null)
                {
                    var w = _savedWorkArea.Value;
                    var line = await _helper.SendLineAsync($"setworkarea {w.l} {w.t} {w.r} {w.b}", 4000);
                    Log.Info("恢复工作区: " + line);
                }
                var show = await _helper.SendLineAsync("show", 4000);
                Log.Info("恢复原生任务栏: " + show);
            }
            catch (Exception ex) { Log.Warn("恢复原生任务栏失败", ex); }
            try { File.Delete(HelperPaths.NativeTaskbarHiddenMark); } catch { }
        }
    }
}
