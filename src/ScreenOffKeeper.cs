using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TaskbarHost
{
    /// <summary>
    /// 熄屏保持器。SC_MONITORPOWER 只灭一次，再亮事件（远控连接、显示器重新枚举、应用点亮、
    /// 合成/真实输入）随时会来——旧版 300s 到点撤岗后就没人按回去了（2026-11-11 日志实锤：
    /// 巡检刚结束 8 秒远控一连屏就亮）。所以保持到「真实输入」才撤，三层手段：
    ///  1) 低层键鼠钩子区分真实 vs 注入输入（SendInput 带 LLKHF/LLMHF_INJECTED 标志）——
    ///     只有真实按键/点击/明显移动（位移超阈值）算「用户回来了」，合成输入和鼠标微抖不撤岗；
    ///  2) GUID_MONITOR_POWER_ON 电源通知——屏一被点亮立刻按回去，不等下一轮 1s 巡检；
    ///  3) ES_SYSTEM_REQUIRED——保持期间防 SC_MONITORPOWER 把 Modern Standby 机器拖进睡眠。
    /// 钩子必须在带消息泵的线程上装，全部走 UI 线程（Bar.BeginInvoke）；装不上回退
    /// GetLastInputInfo 旧判据（那样注入输入也会撤岗）。
    /// </summary>
    static class ScreenOffKeeper
    {
        static System.Threading.Timer _timer;
        static int _startTick;
        static int _totalMs;                // <=0 = 不限时，直到真实输入
        static uint _baseIdleMs;            // 钩子装不上时回退的 GetLastInputInfo 基线
        static volatile bool _hooksOk;
        static volatile int _realInputTick; // 钩子看到的最近一次真实输入时刻（0 = 没有）

        static IntPtr _kbHook, _mouseHook;
        static Native.HookProc _kbProc, _mouseProc; // 字段持有防 GC 收掉委托
        static PowerWindow _powerWin;
        static IntPtr _powerNotify;

        static bool _anchorSet;
        static int _anchorX, _anchorY;
        const int MoveThresholdPx = 15; // 真实鼠标移动阈值：累计位移超过才算人回来了

        public static bool Active => _timer != null;

        /// <summary>开始保持：灭屏 + 起 1s 巡检 + UI 线程装钩子/电源通知。任意线程可调。</summary>
        public static void Start(bool lockSession)
        {
            Stop(null);
            if (lockSession) Native.LockNow();
            int secs = AppContext.Current.Config.ScreenOffEnforceSeconds;
            if (secs == 0)
            {
                Native.TurnOffMonitors();
                Log.Info("一键熄屏：已关屏（screenOffEnforceSeconds=0，不保持）");
                return;
            }
            _realInputTick = 0;
            _anchorSet = false;
            _hooksOk = false;
            _baseIdleMs = Native.LastInputIdleMs();
            _startTick = Environment.TickCount;
            _totalMs = secs < 0 ? 0 : secs * 1000; // -1 = 直到真实输入
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED);
            Native.TurnOffMonitors();
            _timer = new System.Threading.Timer(Tick, null, 1000, 1000);
            var bar = AppContext.Current.Bar;
            if (bar != null && !bar.IsDisposed && bar.IsHandleCreated)
                try { bar.BeginInvoke((Action)InstallUiParts); } catch { }
            Log.Info($"一键熄屏：已关屏，锁定={lockSession}，保持={(_totalMs <= 0 ? "直到真实输入" : _totalMs / 1000 + "s")}");
        }

        /// <summary>撤岗：停巡检、放执行状态、UI 线程卸钩子/电源窗。</summary>
        public static void Stop(string reason)
        {
            bool was = _timer != null;
            _timer?.Dispose();
            _timer = null;
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            var bar = AppContext.Current.Bar;
            if (bar != null && !bar.IsDisposed && bar.IsHandleCreated)
                try { bar.BeginInvoke((Action)RemoveUiParts); } catch { }
            else RemoveUiParts();
            if (was && reason != null) Log.Info("熄屏保持结束：" + reason);
        }

        static void Tick(object _)
        {
            try
            {
                if (_realInputTick != 0) { Stop("检测到真实输入，交还控制"); return; }
                int elapsed = unchecked(Environment.TickCount - _startTick);
                if (_totalMs > 0 && elapsed >= _totalMs) { Stop("到点"); return; }
                if (!_hooksOk)
                {
                    uint idle = Native.LastInputIdleMs();
                    if (idle + _baseIdleMs < (uint)elapsed)
                    {
                        Stop($"检测到新输入（空闲 {idle}ms，钩子未装按旧判据）");
                        return;
                    }
                }
                Native.TurnOffMonitors();
            }
            catch (Exception ex)
            {
                Log.Warn("熄屏保持巡检失败", ex);
                Stop("巡检异常");
            }
        }

        /// <summary>电源通知：显示器被点亮（灭=0 不管，亮/变暗都按回去）。</summary>
        static void OnMonitorPoweredOn()
        {
            if (!Active) return;
            ThreadPool.QueueUserWorkItem(_ => { try { Native.TurnOffMonitors(); } catch { } });
        }

        // ---------- UI 线程上的部件：低层钩子 + 电源通知窗 ----------

        static void InstallUiParts()
        {
            try
            {
                if (_powerWin == null)
                {
                    _powerWin = new PowerWindow();
                    var g = Native.GUID_MONITOR_POWER_ON;
                    _powerNotify = Native.RegisterPowerSettingNotification(_powerWin.Handle, ref g, 0);
                }
                if (_kbProc == null) { _kbProc = KeyboardHook; _mouseProc = MouseHook; }
                var hMod = Native.GetModuleHandle(null);
                _kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, hMod, 0);
                _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, hMod, 0);
                _hooksOk = _kbHook != IntPtr.Zero && _mouseHook != IntPtr.Zero;
                if (!_hooksOk)
                    Log.Warn("熄屏保持：输入钩子装不上，回退 GetLastInputInfo 判据（注入输入也会撤岗）");
            }
            catch (Exception ex) { Log.Warn("熄屏保持部件安装失败", ex); }
        }

        static void RemoveUiParts()
        {
            try
            {
                if (_kbHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
                if (_mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
                if (_powerNotify != IntPtr.Zero) { Native.UnregisterPowerSettingNotification(_powerNotify); _powerNotify = IntPtr.Zero; }
                if (_powerWin != null) { _powerWin.DestroyHandle(); _powerWin = null; }
                _hooksOk = false;
            }
            catch (Exception ex) { Log.Warn("熄屏保持部件卸载失败", ex); }
        }

        static IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                int msg = wParam.ToInt32();
                if (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN)
                {
                    var s = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                    if ((s.flags & Native.LLKHF_INJECTED) == 0) _realInputTick = Environment.TickCount;
                }
            }
            return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        static IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var s = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
                if ((s.flags & Native.LLMHF_INJECTED) == 0)
                {
                    int msg = wParam.ToInt32();
                    if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_RBUTTONDOWN
                        || msg == Native.WM_MBUTTONDOWN || msg == Native.WM_XBUTTONDOWN
                        || msg == Native.WM_MOUSEWHEEL || msg == Native.WM_MOUSEHWHEEL)
                        _realInputTick = Environment.TickCount;
                    else if (msg == Native.WM_MOUSEMOVE)
                    {
                        if (!_anchorSet) { _anchorX = s.pt.X; _anchorY = s.pt.Y; _anchorSet = true; }
                        else if (Math.Abs(s.pt.X - _anchorX) + Math.Abs(s.pt.Y - _anchorY) > MoveThresholdPx)
                            _realInputTick = Environment.TickCount;
                    }
                }
            }
            return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        /// <summary>message-only 窗收 WM_POWERBROADCAST；注册过 GUID_MONITOR_POWER_ON 后
        /// 显示器电源状态变化会送到这里。</summary>
        class PowerWindow : NativeWindow
        {
            public PowerWindow()
            {
                CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_POWERBROADCAST
                    && m.WParam.ToInt32() == Native.PBT_POWERSETTINGCHANGE)
                {
                    var s = Marshal.PtrToStructure<Native.POWERBROADCAST_SETTING>(m.LParam);
                    if (s.PowerSetting == Native.GUID_MONITOR_POWER_ON && s.DataLength >= 4
                        && Marshal.ReadInt32(m.LParam, 20) != 0) // 16 GUID + 4 len 之后是 DWORD 状态，非 0 = 亮/变暗
                        OnMonitorPoweredOn();
                }
                base.WndProc(ref m);
            }
        }
    }
}
