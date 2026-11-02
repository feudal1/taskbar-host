using System;
using System.Diagnostics;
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

        /// <summary>退出时恢复原生任务栏与工作区（先回存 setworkarea 再 show）。
        /// 助手进程不可用时兜底：一次性新起助手进程跑同样的命令，保证退出必定复原。
        /// 所有 await 不回 UI 线程（Quit 里会阻塞等它完成）。</summary>
        public async Task RestoreAsync()
        {
            var saved = _savedWorkArea;
            try
            {
                if (saved != null)
                {
                    var w = saved.Value;
                    var line = await _helper.SendLineAsync($"setworkarea {w.l} {w.t} {w.r} {w.b}", 3000).ConfigureAwait(false);
                    Log.Info("恢复工作区: " + line);
                }
                var show = await _helper.SendLineAsync("show", 3000).ConfigureAwait(false);
                Log.Info("恢复原生任务栏: " + show);
            }
            catch (Exception ex)
            {
                Log.Warn("助手恢复失败，改用一次性助手兜底", ex);
                try { OneShotRestore(saved); }
                catch (Exception ex2) { Log.Warn("一次性助手兜底恢复也失败", ex2); }
            }
            try { File.Delete(HelperPaths.NativeTaskbarHiddenMark); } catch { }
        }

        /// <summary>兜底：新起一个 win-taskbar-helper.ps1 进程，灌入 setworkarea+show 后等它跑完（含 Add-Type 编译，约几秒）。</summary>
        static void OneShotRestore((int l, int t, int r, int b)? saved)
        {
            var script = HelperPaths.TaskbarHelperScript;
            if (!File.Exists(script)) throw new Exception("找不到助手脚本 " + script);
            var cmd = new StringBuilder();
            if (saved != null)
            {
                var w = saved.Value;
                cmd.AppendLine($"setworkarea {w.l} {w.t} {w.r} {w.b}");
            }
            cmd.Append("show");
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            using var p = Process.Start(psi);
            p.StandardInput.Write(cmd.ToString());
            p.StandardInput.Close();
            var reply = p.StandardOutput.ReadToEnd().Trim();
            if (!p.WaitForExit(15000))
            {
                try { p.Kill(); } catch { }
                throw new Exception("一次性助手超时");
            }
            Log.Info("一次性助手恢复完成: " + (reply.Length == 0 ? "(无输出)" : reply.Replace("\r", " ").Replace("\n", " ")));
        }
    }
}
