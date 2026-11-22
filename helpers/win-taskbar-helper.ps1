$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::InputEncoding = New-Object System.Text.UTF8Encoding $false
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
$taskbarSource = @'
using System;
using System.Runtime.InteropServices;
public static class WinTaskbarCtrl {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  public static extern IntPtr FindWindow(string lpClassName, string lpWindowName);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string className, string windowName);
  [DllImport("user32.dll")]
  public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
  [DllImport("user32.dll")]
  public static extern bool IsWindowVisible(IntPtr hWnd);
  [DllImport("user32.dll")]
  public static extern bool GetClientRect(IntPtr hWnd, out RECT rc);
  [DllImport("user32.dll")]
  public static extern bool GetWindowRect(IntPtr hWnd, out RECT rc);
  [DllImport("user32.dll")]
  public static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool redraw);
  [DllImport("gdi32.dll")]
  public static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
  [DllImport("user32.dll")]
  public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
  [DllImport("user32.dll", SetLastError = true)]
  public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, ref RECT pvParam, uint fWinIni);
  [StructLayout(LayoutKind.Sequential)]
  public struct RECT { public int left, top, right, bottom; }
  /// <summary>自动宽度版 traystrip：量 TrayNotifyWnd 真实位置，条带刚好从图标区左边开始。</summary>
  public static string ShowTrayStripAuto() {
    try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
    IntPtr h = FindWindow("Shell_TrayWnd", null);
    if (h == IntPtr.Zero) return "none";
    IntPtr after = IntPtr.Zero;
    for (int i = 0; i < 8; i++) {
      IntPtr s = FindWindowEx(IntPtr.Zero, after, "Shell_SecondaryTrayWnd", null);
      if (s == IntPtr.Zero) break;
      ShowWindow(s, 0);
      after = s;
    }
    ShowWindow(h, 5);
    RECT rc;
    if (!GetClientRect(h, out rc)) return "none";
    int w = rc.right - rc.left;
    int ht = rc.bottom - rc.top;
    if (w < 80 || ht < 8) return "none";
    int trayPx = 640;
    IntPtr tray = FindWindowEx(h, IntPtr.Zero, "TrayNotifyWnd", null);
    if (tray != IntPtr.Zero) {
      RECT tr, sr;
      if (GetWindowRect(tray, out tr) && GetWindowRect(h, out sr) && tr.right > tr.left)
        trayPx = (sr.right - tr.left) + 8; // 图标区左侧留点边距
    }
    if (trayPx < 160) trayPx = 160;
    if (trayPx > w - 120) trayPx = w / 3;
    IntPtr rgn = CreateRectRgn(w - trayPx, 0, w, ht);
    if (SetWindowRgn(h, rgn, true) == 0) return "none";
    return trayPx.ToString();
  }
  public static string ShowTrayStrip(int trayPx) {
    try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
    IntPtr h = FindWindow("Shell_TrayWnd", null);
    if (h == IntPtr.Zero) return "none";
    // 副屏任务栏保持隐藏（Win+D 会把它们请回来，traystrip 就是接管状态下的常显形态）
    IntPtr after = IntPtr.Zero;
    for (int i = 0; i < 8; i++) {
      IntPtr s = FindWindowEx(IntPtr.Zero, after, "Shell_SecondaryTrayWnd", null);
      if (s == IntPtr.Zero) break;
      ShowWindow(s, 0);
      after = s;
    }
    ShowWindow(h, 5);
    RECT rc;
    if (!GetClientRect(h, out rc)) return "none";
    int w = rc.right - rc.left;
    int ht = rc.bottom - rc.top;
    if (w < 80 || ht < 8) return "none";
    if (trayPx < 160) trayPx = 160;
    if (trayPx > w - 120) trayPx = w / 3;
    IntPtr rgn = CreateRectRgn(w - trayPx, 0, w, ht);
    if (SetWindowRgn(h, rgn, true) == 0) return "none";
    return trayPx.ToString();
  }
  public static void ClearRgn() {
    IntPtr h = FindWindow("Shell_TrayWnd", null);
    if (h == IntPtr.Zero) return;
    SetWindowRgn(h, IntPtr.Zero, true);
  }
  public static int Apply(int cmd) {
    int n = 0;
    IntPtr h = FindWindow("Shell_TrayWnd", null);
    if (h != IntPtr.Zero && ShowWindow(h, cmd)) n++;
    IntPtr after = IntPtr.Zero;
    for (int i = 0; i < 8; i++) {
      IntPtr s = FindWindowEx(IntPtr.Zero, after, "Shell_SecondaryTrayWnd", null);
      if (s == IntPtr.Zero) break;
      if (ShowWindow(s, cmd)) n++;
      after = s;
    }
    return n;
  }
  [DllImport("user32.dll", SetLastError = true)]
  public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
  static void Reveal(IntPtr h) {
    if (h == IntPtr.Zero) return;
    ShowWindow(h, 5);
    ShowWindow(h, 9);
    SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0040 | 0x0001 | 0x0002 | 0x0020);
  }
  public static string ShowAll() {
    ClearRgn();
    IntPtr h = FindWindow("Shell_TrayWnd", null);
    Reveal(h);
    IntPtr after = IntPtr.Zero;
    for (int i = 0; i < 8; i++) {
      IntPtr s = FindWindowEx(IntPtr.Zero, after, "Shell_SecondaryTrayWnd", null);
      if (s == IntPtr.Zero) break;
      Reveal(s);
      after = s;
    }
    if (h == IntPtr.Zero) return "none";
    if (!IsWindowVisible(h)) Reveal(h);
    return IsWindowVisible(h) ? "ok" : "hidden";
  }
  public static string GetWorkArea() {
    RECT rc = new RECT();
    if (!SystemParametersInfo(0x0030, 0, ref rc, 0)) return "err get";
    return rc.left + " " + rc.top + " " + rc.right + " " + rc.bottom;
  }
  public static bool SetWorkArea(int l, int t, int r, int b) {
    RECT rc = new RECT { left = l, top = t, right = r, bottom = b };
    return SystemParametersInfo(0x002F, 0, ref rc, 0x02);
  }
  public static string HideDwmNotify() {
    IntPtr h = FindWindow("Dwm", "DWM Notification Window");
    if (h == IntPtr.Zero) return "none";
    if (!IsWindowVisible(h)) return "hidden";
    ShowWindow(h, 0);
    return "ok";
  }
}
'@
Add-Type -TypeDefinition $taskbarSource -Language CSharp
# 就绪报文：host 收到 ready 才往 stdin 写（管道几乎没缓冲，启动期间写必超时误判卡死）
[Console]::Out.WriteLine('ready')
[Console]::Out.Flush()
while ($true) {
  $line = [Console]::In.ReadLine()
  if ($null -eq $line) { break }
  $line = $line.Trim()
  if ($line -eq '') { continue }
  try {
    if ($line -eq 'hide') { [WinTaskbarCtrl]::ClearRgn(); [void][WinTaskbarCtrl]::Apply(0); [Console]::Out.WriteLine('ok') }
    elseif ($line -eq 'traystrip auto') { [Console]::Out.WriteLine([WinTaskbarCtrl]::ShowTrayStripAuto()) }
    elseif ($line.StartsWith('traystrip ')) { [Console]::Out.WriteLine([WinTaskbarCtrl]::ShowTrayStrip([int]$line.Substring(10))) }
    elseif ($line -eq 'show') { [Console]::Out.WriteLine([WinTaskbarCtrl]::ShowAll()) }
    elseif ($line -eq 'hidedwm') { [Console]::Out.WriteLine([WinTaskbarCtrl]::HideDwmNotify()) }
    elseif ($line -eq 'getworkarea') { [Console]::Out.WriteLine([WinTaskbarCtrl]::GetWorkArea()) }
    elseif ($line.StartsWith('setworkarea ')) {
      $p = $line.Substring(12).Split(' ')
      if (-not [WinTaskbarCtrl]::SetWorkArea([int]$p[0],[int]$p[1],[int]$p[2],[int]$p[3])) { throw 'setworkarea failed' }
      [Console]::Out.WriteLine('ok')
    } else { [Console]::Out.WriteLine('err unknown') }
  } catch {
    [Console]::Out.WriteLine('err ' + $_.Exception.Message)
  }
  [Console]::Out.Flush()
}

