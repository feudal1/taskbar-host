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
    /// 5 分钟补 hide（Win+D 会把原生任务栏请回来），退出时 setworkarea 回存 + show。
    /// 远程桌面换分辨率：RetakeOver 按当前屏幕补藏 + 重设工作区；退出回存用接管时的四边缩进套到当前屏幕。
    /// </summary>
    public class NativeTaskbar
    {
        /// <summary>Win11 原生任务栏高（逻辑像素）；接管前工作区不可信时（上次没恢复就被杀）按它恢复。</summary>
        const int NativeBarHeight = 48;

        readonly HelperProcess _helper;
        (int l, int t, int r, int b)? _savedWorkArea;
        (int l, int t, int r, int b)? _savedInsets; // 原生工作区相对屏幕四边的缩进（助手虚拟坐标）
        string _lastAppliedKey = "";
        volatile bool _active; // 接管成功后 true，恢复时 false
        DateTime _lastRetakeAt = DateTime.MinValue; // 显示变化触发的重设（5 秒节流）
        int _retakeQueued; // 节流命中的补跑只排一个

        public NativeTaskbar(HelperProcess helper) { _helper = helper; }

        /// <summary>条带当前实际宽度（traystrip auto 量出来的托盘区宽，0 = 没露条带）。
        /// TaskbarForm.ExpectedBounds 按它给条带让位——托盘图标增减条带宽跟着变。</summary>
        public volatile int CurrentStripPx;
        /// <summary>实测宽死区（px）：托盘布局回流会让 auto 量出来的宽按一条图标列（48px）来回抖，
        /// 直接采用 → 条宽跟着反复变 → Relayout 每轮都判「挪了」→ RetakeOver 强设工作区广播
        /// WM_SETTINGCHANGE，死循环且把最大化窗口（Edge 等）反复重排到掉 maximized。
        /// 小变化要连续两次读到同一新值才采用；≥死区的变化当真实增减直接采用。</summary>
        const int StripDeadbandPx = 96;
        int _lastStripMeasured;

        /// <summary>接管状态下原生任务栏该有的样子：条带开着且条在主屏 → traystrip auto（量 TrayNotifyWnd
        /// 实际位置裁成右端托盘条带常显），否则 → hide（整片藏，含副屏）。
        /// traystrip 自己也会藏副屏任务栏，一条命令等价 hide+露条带。</summary>
        string StripOrHide()
        {
            if (AppContext.Current.Config.TrayStripPx > 0
                && !AppContext.Current.BarSuppressed // 全屏盖住所有屏时连托盘条带也藏，别露在视频上
                && AppContext.Current.BarTargetScreenBounds() == Native.PrimaryScreenBounds())
                return "traystrip auto";
            return "hide";
        }

        /// <summary>发 StripOrHide 并把条带实测宽记到 CurrentStripPx（hide/none/失败 → 0），按死区+重复确认防抖。</summary>
        async Task ApplyStripOrHide()
        {
            var reply = await _helper.SendLineAsync(StripOrHide());
            var px = int.TryParse(reply, out var v) ? v : 0;
            if (px != CurrentStripPx
                && (px == _lastStripMeasured || Math.Abs(px - CurrentStripPx) >= StripDeadbandPx))
                CurrentStripPx = px;
            _lastStripMeasured = px;
        }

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
                // 标记还在 = 上一个实例没恢复就退了（被杀/崩溃），此刻的工作区是它设的，不能当原生值存底
                var staleMark = File.Exists(HelperPaths.NativeTaskbarHiddenMark);
                var saved = await _helper.SendLineAsync("getworkarea");
                _savedWorkArea = ParseRect(saved);
                _savedInsets = WorkAreaInsets(_savedWorkArea, staleMark);
                await ApplyCustomWorkArea();
                await ApplyStripOrHide();
                _ = _helper.SendLineAsync("hidedwm");
                File.WriteAllText(HelperPaths.NativeTaskbarHiddenMark,
                    DateTimeOffset.Now.ToUnixTimeSeconds().ToString(), Encoding.ASCII);
                _active = true;
                await Task.Delay(1200); // setworkarea 广播可能异步唤醒原生任务栏，延迟补藏
                await ApplyStripOrHide();
                Log.Info($"原生任务栏已接管 workArea={_lastAppliedKey} 原生缩进={InsetsKey(_savedInsets)}"
                         + (staleMark ? "（上次没恢复，按默认条高）" : ""));
            }
            catch (Exception ex) { Log.Warn("接管原生任务栏失败", ex); }
        }

        /// <summary>屏幕变了（远程桌面换分辨率/重连）：按当前屏幕重设工作区，原生任务栏被系统请回来就补藏。
        /// 5 秒节流，但命中节流不丢——排一个节流窗口后的补跑取最后一刻状态：
        /// 截图遮罩这类一闪而过的全屏会让条 1-2 秒内「挪副屏→回主屏」，回主屏的恢复被节流吞掉
        /// 的话 traystrip 就留在隐藏态（右下角条带没了，要等下个补藏巡检）。fire-and-forget。</summary>
        public void RetakeOver()
        {
            if (!_active) return;
            var now = DateTime.UtcNow;
            var wait = 5000 - (now - _lastRetakeAt).TotalMilliseconds;
            if (wait <= 0)
            {
                _lastRetakeAt = now;
                _ = RetakeOverAsync();
                return;
            }
            if (System.Threading.Interlocked.Exchange(ref _retakeQueued, 1) == 1) return;
            _ = DelayedRetakeAsync(wait);
        }

        async Task DelayedRetakeAsync(double waitMs)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(waitMs + 300)).ConfigureAwait(false);
                if (!_active) return;
                _lastRetakeAt = DateTime.UtcNow;
                await RetakeOverAsync().ConfigureAwait(false);
            }
            catch { }
            finally { System.Threading.Volatile.Write(ref _retakeQueued, 0); }
        }

        async Task RetakeOverAsync()
        {
            // helper 恰好在重置/重开时整轮失败的话坏工作区会一直挂到下次显示变化
            //（2026-11-21 实测：全屏游戏退出瞬间 helper 死着，工作区卡在旧分辨率的小矩形，
            // 最大化窗口铺不满）。失败有界重试，助手重开 ~2s 就能接上。
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    // 先重设工作区再藏任务栏：setworkarea 的 WM_SETTINGCHANGE 广播会让
                    // explorer 把副屏任务栏请回来，先广播后藏才盖得住；再补一发延迟重藏挡异步回弹。
                    await ApplyCustomWorkArea(force: true).ConfigureAwait(false);
                    await ApplyStripOrHide().ConfigureAwait(false);
                    Log.Info($"显示变化后工作区已重设 workArea={_lastAppliedKey}");
                    await Task.Delay(1200).ConfigureAwait(false);
                    if (_active) await ApplyStripOrHide().ConfigureAwait(false);
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt >= 3 || !_active) { Log.Warn("重设工作区失败", ex); return; }
                    Log.Info("重设工作区失败，8s 后重试: " + ex.Message);
                    await Task.Delay(8000).ConfigureAwait(false);
                }
            }
        }

        public void RehideIfNeeded()
        {
            if (!File.Exists(HelperPaths.NativeTaskbarHiddenMark)) return;
            _ = ApplyStripOrHide();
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
            var phys = Native.PrimaryScreenBounds();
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

        async Task ApplyCustomWorkArea(bool force = false)
        {
            var rect = CustomWorkArea();
            if (rect == null) return;
            var key = $"{rect.Value.l} {rect.Value.t} {rect.Value.r} {rect.Value.b}";
            if (!force && key == _lastAppliedKey) return;
            var line = await _helper.SendLineAsync($"setworkarea {key}");
            if (line != "ok") throw new Exception(string.IsNullOrEmpty(line) ? "setworkarea 无响应" : line);
            _lastAppliedKey = key;
        }

        /// <summary>原生工作区相对屏幕四边的缩进（助手虚拟坐标）。存底不可信（上次没恢复）或底边贴屏幕
        /// （原生任务栏本来就藏着）时，底边按 Win11 默认条高。</summary>
        static (int l, int t, int r, int b)? WorkAreaInsets((int l, int t, int r, int b)? saved, bool distrust)
        {
            var scale = DpiScale();
            if (scale <= 0) return null;
            var phys = Native.PrimaryScreenBounds();
            int sl = (int)Math.Round(phys.Left / scale), st = (int)Math.Round(phys.Top / scale);
            int sr = (int)Math.Round(phys.Right / scale), sb = (int)Math.Round(phys.Bottom / scale);
            if (saved == null || distrust) return (0, 0, 0, NativeBarHeight);
            var w = saved.Value;
            int l = w.l - sl, t = w.t - st, r = sr - w.r, b = sb - w.b;
            if (b <= 0) b = NativeBarHeight;
            return (l, t, r, b);
        }

        static string InsetsKey((int l, int t, int r, int b)? insets) =>
            insets == null ? "none" : $"{insets.Value.l} {insets.Value.t} {insets.Value.r} {insets.Value.b}";

        /// <summary>接管时记下的原生工作区缩进套到当前屏幕（远程桌面换分辨率后按比例回原状，而不是回到旧分辨率的全屏值）。</summary>
        (int l, int t, int r, int b)? RestoreWorkAreaForCurrentScreen()
        {
            if (_savedInsets == null) return _savedWorkArea;
            var scale = DpiScale();
            var phys = Native.PrimaryScreenBounds();
            if (scale <= 0) return _savedWorkArea;
            int sl = (int)Math.Round(phys.Left / scale), st = (int)Math.Round(phys.Top / scale);
            int sr = (int)Math.Round(phys.Right / scale), sb = (int)Math.Round(phys.Bottom / scale);
            var i = _savedInsets.Value;
            return (sl + i.l, st + i.t, sr - i.r, sb - i.b);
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
            _active = false; // 恢复期间别让巡检再把工作区设回自定义值
            var saved = RestoreWorkAreaForCurrentScreen();
            try
            {
                if (saved != null)
                {
                    var w = saved.Value;
                    var line = await _helper.SendLineAsync($"setworkarea {w.l} {w.t} {w.r} {w.b}", 3000).ConfigureAwait(false);
                    Log.Info($"恢复工作区 {w.l} {w.t} {w.r} {w.b}: " + line);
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
