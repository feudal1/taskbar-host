$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Console]::InputEncoding = New-Object System.Text.UTF8Encoding $false
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
$src = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using Microsoft.Win32;
[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVolDeviceEnumerator {
  void EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
  void GetDefaultAudioEndpoint(int dataFlow, int role, out IVolDevice ppEndpoint);
}
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVolDevice {
  void Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
}
[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IVolEndpoint {
  void RegisterControlChangeNotify(IntPtr pNotify);
  void UnregisterControlChangeNotify(IntPtr pNotify);
  void GetChannelCount(out uint pnChannelCount);
  void SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
  void SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
  void GetMasterVolumeLevel(out float pfLevelDB);
  void GetMasterVolumeLevelScalar(out float pfLevel);
  void SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
  void SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
  void GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
  void GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
  void SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
  void GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
}
[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
public class VolDeviceEnumerator { }
public static class WinAct {
  public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
  static EnumProc keep;
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc lpEnumFunc, IntPtr lParam);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern int GetWindowTextLength(IntPtr hWnd);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int nMax);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
  [DllImport("user32.dll")] public static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
  public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll", SetLastError=true)] public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
  [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
  [DllImport("user32.dll")] public static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
  [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG msg);
  [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG msg);
  [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT pt);
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }
  [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public POINT pt; }
  [StructLayout(LayoutKind.Sequential)] public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr extra; }
  [StructLayout(LayoutKind.Sequential)] public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr extra; }
  static HookProc mouseProc;
  static HookProc keyProc;
  static IntPtr mouseHook;
  static IntPtr keyHook;
  static RECT[] qqCloseRects = new RECT[0];
  static EnumProc qqKeep;
  static int qqGuardStarted;
  static Dictionary<long, WINDOWPLACEMENT> qqPark = new Dictionary<long, WINDOWPLACEMENT>();
  static object qqParkGate = new object();
  static int qqParkStarted;
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
  [DllImport("user32.dll")] public static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT place);
  [DllImport("user32.dll")] public static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT place);
  [DllImport("user32.dll")] public static extern int GetDpiForWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool SetProp(IntPtr hWnd, string name, IntPtr data);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr GetProp(IntPtr hWnd, string name);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr RemoveProp(IntPtr hWnd, string name);
  [StructLayout(LayoutKind.Sequential)] public struct MONITORINFO { public int cbSize; public RECT rcMonitor; public RECT rcWork; public int dwFlags; }
  [StructLayout(LayoutKind.Sequential)] public struct WINDOWPLACEMENT { public int length, flags, showCmd; public POINT ptMinPosition, ptMaxPosition; public RECT rcNormalPosition; }
  [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
  [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder cls, int nMax);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rc);
  [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
  [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder exe, ref int size);
  [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll")] public static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr addr, uint size, uint type, uint protect);
  [DllImport("kernel32.dll")] public static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr addr, uint size, uint type);
  [DllImport("kernel32.dll")] public static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr addr, byte[] buf, int size, out int written);
  [DllImport("kernel32.dll")] public static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr addr, byte[] buf, int size, out int read);
  [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
  [StructLayout(LayoutKind.Sequential)] public struct POWERSTATUS { public byte ACLineStatus; public byte BatteryFlag; public byte BatteryLifePercent; public byte SystemStatusFlag; public int BatteryLifeTime; public int BatteryFullLifeTime; }
  [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out POWERSTATUS status);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; }
  public static string ExePath(IntPtr hWnd, out uint pid) {
    pid = 0; GetWindowThreadProcessId(hWnd, out pid); if (pid == 0) return "";
    IntPtr h = OpenProcess(0x1000, false, pid); if (h == IntPtr.Zero) return "";
    try { var sb = new StringBuilder(1024); int n = sb.Capacity;
      if (!QueryFullProcessImageName(h, 0, sb, ref n)) return "";
      return sb.ToString();
    } finally { CloseHandle(h); }
  }
  public static string ExeOf(IntPtr hWnd, out uint pid) {
    string path = ExePath(hWnd, out pid);
    return path.Length == 0 ? "" : System.IO.Path.GetFileName(path);
  }
  public static bool IsTaskButton(IntPtr hWnd, uint selfPid) {
    // 正常最小化的窗口仍带 WS_VISIBLE（IsWindowVisible=true）；!visible 只命中被应用
    // 藏进托盘的窗（关到托盘：先最小化再隐藏）——它们在原生任务栏也没有按钮。
    if (!IsWindowVisible(hWnd)) return false;
    if ((GetWindowLong(hWnd, -20) & 0x80) != 0) return false;
    int cloaked; DwmGetWindowAttribute(hWnd, 14, out cloaked, 4); if (cloaked != 0 && !IsIconic(hWnd)) return false;
    RECT rc; if (!GetWindowRect(hWnd, out rc)) return false;
    if (!IsIconic(hWnd) && (rc.right - rc.left < 80 || rc.bottom - rc.top < 80)) return false;
    if (GetWindowTextLength(hWnd) <= 0) return false;
    uint pid; string path = ExePath(hWnd, out pid);
    if (pid == 0 || pid == selfPid) return false;
    string exe = System.IO.Path.GetFileName(path);
    var cls = new StringBuilder(256); GetClassName(hWnd, cls, cls.Capacity);
    string c = cls.ToString();
    if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd" || c == "Dwm") return false;
    if (exe.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase)) return false;
    if (exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) && c != "CabinetWClass") return false;
    if (exe.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase)) return false;
    if (exe.Equals("StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase)) return false;
    if (exe.Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase)) return false;
    if (exe.Equals("TextInputHost.exe", StringComparison.OrdinalIgnoreCase)) return false;
    return true;
  }
  static string San(string s) {
    return s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ").Replace("", " ");
  }
  // ---------- 浏览器按标签页展开（Chromium 系：UIA TabItem） ----------
  static readonly string[] BrowserExes = { "msedge.exe", "chrome.exe", "brave.exe", "opera.exe", "vivaldi.exe" };
  /// <summary>浏览器是否按标签页展开（2026-11-23 用户要求不拆：一个窗口一个按钮）。UIA 展开代码保留，改 true 即恢复。</summary>
  static readonly bool ExpandBrowserTabs = false;
  static bool IsBrowserExe(string exe) {
    foreach (var b in BrowserExes) if (exe.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
    return false;
  }
  /// <summary>标签页行的合成句柄 = -(真实 hwnd * 1000 + 标签序号)。负数 = 标签页行。</summary>
  static long TabHwnd(IntPtr hwnd, int idx) { return -(hwnd.ToInt64() * 1000 + idx); }
  static bool DecodeTabHwnd(long id, out long hwnd, out int idx) {
    hwnd = 0; idx = 0;
    if (id >= 0) return false;
    long v = -id; hwnd = v / 1000; idx = (int)(v % 1000);
    return true;
  }
  /// <summary>元素在网页 DOM 里 = 祖先链上有 Document。网页自己的标签页
  /// （新标签页频道切换、B站分P等页面内 TabItem）不是浏览器标签条上的页，要剔除。</summary>
  static bool InPageDom(AutomationElement el) {
    try {
      var w = TreeWalker.RawViewWalker;
      var p = w.GetParent(el);
      for (int i = 0; p != null && i < 40; i++) {
        if (p.Current.ControlType == ControlType.Document) return true;
        p = w.GetParent(p);
      }
    } catch { }
    return false;
  }
  /// <summary>浏览器窗口的全部标签页（UIA TabItem，名字非空且不在页面 DOM 里才算）。</summary>
  static List<AutomationElement> BrowserTabs(IntPtr hwnd) {
    var tabs = new List<AutomationElement>();
    try {
      var root = AutomationElement.FromHandle(hwnd);
      var all = root.FindAll(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
      foreach (AutomationElement t in all) {
        try { if (!string.IsNullOrEmpty(t.Current.Name) && !InPageDom(t)) tabs.Add(t); } catch { }
      }
    } catch { }
    return tabs;
  }
  /// <summary>UIA 调用限时跑：FindAll/祖先链/属性读全是跨进程 COM，浏览器窗口忙/挂起时
  /// 一次调用能卡几十秒——助手单线程 FIFO，一条命令堵住 stdin 就积满，客户端写超时
  /// 连环杀助手重开，条上所有 bridge 数据全空（「动不动没按钮」的根因）。
  /// 后台线程执行 + 硬时限内没出结果返回 null 丢弃 + 同时只许一个在飞：
  /// 真卡住时后续 UIA 调用直接落空走回退，绝不堵管道；卡住的线程跑完自清标志。
  /// 调用方拿到的 null = 超时/在飞冲突/内部异常三者之一，统一按「不可用」回退。</summary>
  static int _uiaBusy;
  /// <summary>上次超时后冷却期（UtcTicks）：全屏游戏压着时浏览器 UIA 会变迟钝，
  /// 每次 apps 都顶满预算的话每秒轮询仍在管道上排队；卡过一回就冷却 30s，
  /// 期间一律回退，让 FIFO 恢复畅通（浏览器降级成单窗行，按钮不丢）。</summary>
  static long _uiaStuckUntil;
  static T UiaBounded<T>(Func<T> work, int budgetMs) where T : class {
    if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _uiaStuckUntil)) return null;
    if (Interlocked.CompareExchange(ref _uiaBusy, 1, 0) != 0) return null;
    T result = null;
    var done = new ManualResetEventSlim(false);
    var th = new Thread(() => {
      try { result = work(); } catch { result = null; }
      finally { done.Set(); Interlocked.Exchange(ref _uiaBusy, 0); }
    });
    th.IsBackground = true;
    th.Start();
    if (done.Wait(budgetMs)) return result;
    Interlocked.Exchange(ref _uiaStuckUntil, DateTime.UtcNow.AddSeconds(30).Ticks);
    return null;
  }
  static bool UiaBoundedBool(Func<bool> work, int budgetMs) {
    return UiaBounded<object>(() => work() ? (object)true : null, budgetMs) != null;
  }
  /// <summary>BrowserTabs 限时版：超时/在飞冲突返回 null（调用方回退），正常返回可能是空列表。</summary>
  static List<AutomationElement> BrowserTabsBounded(IntPtr hwnd, int budgetMs) {
    return UiaBounded(() => BrowserTabs(hwnd), budgetMs);
  }
  /// <summary>Edge/Chrome 在标签名尾巴拼状态（已固定/睡眠/内存使用/视频正在播放…，中英双语），从首个状态词截断。</summary>
  static string CleanTabName(string raw) {
    if (string.IsNullOrEmpty(raw)) return "";
    // 状态词用 \uXXXX 写：本 ps1 无 BOM，PowerShell 按 ANSI 读，字面 CJK 会乱码
    string cut = System.Text.RegularExpressions.Regex.Replace(raw,
      "\\s+-\\s+(\u5df2\u56fa\u5b9a|\u7761\u7720|\u5185\u5b58\u4f7f\u7528|\u89c6\u9891\u6b63\u5728\u64ad\u653e|\u6b63\u5728\u64ad\u653e\u97f3\u9891|\u97f3\u9891\u6b63\u5728\u64ad\u653e|\u5df2\u9759\u97f3|\u5df2\u51bb\u7ed3|Pinned|Sleeping|Memory usage|Video playing|Audio playing|Muted|Unmuted).*$", "");
    return cut.Trim();
  }
  /// <summary>标签页 favicon：从屏幕按标签的 BoundingRectangle 裁图标区。
  /// 最小化/被遮挡（全屏游戏盖住）时抓不到 → 返回空串，上层回落 exe 图标。</summary>
  static string CaptureTabIcon(IntPtr hwnd, AutomationElement tab) {
    try {
      if (IsIconic(hwnd)) return "";
      System.Windows.Rect r = tab.Current.BoundingRectangle;
      if (r.IsEmpty || r.Width < 20 || r.Height < 16) return "";
      // 图标可能出现的区域：普通标签在左 ~0.30h..1.0h 处；窄固定标签取整宽
      bool narrow = r.Width < r.Height * 1.6;
      int x = (int)Math.Round(narrow ? r.Left : r.Left + r.Height * 0.30);
      int w = Math.Max(8, (int)Math.Round(narrow ? r.Width : r.Height * 0.70));
      int y = (int)Math.Round(r.Top + r.Height * 0.05);
      int h = Math.Max(8, (int)Math.Round(r.Height * 0.90));
      // 遮挡检查：图标区中点的窗口根必须回本窗，否则会抓到盖在上面的窗的像素
      POINT pt; pt.x = x + w / 2; pt.y = y + h / 2;
      IntPtr hit = WindowFromPoint(pt); if (hit == IntPtr.Zero) return "";
      IntPtr root = GetAncestor(hit, 2); if (root == IntPtr.Zero) root = hit;
      if (root != hwnd) return "";
      using (var bmp = new System.Drawing.Bitmap(w, h))
      using (var g = System.Drawing.Graphics.FromImage(bmp)) {
        g.CopyFromScreen(x, y, 0, 0, bmp.Size);
        // 按左上角背景色自动去边，取图标内容的包围盒（标签底色均匀，图标颜色不同）
        var bg = bmp.GetPixel(0, 0);
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int py = 0; py < h; py++)
          for (int px = 0; px < w; px++) {
            var c = bmp.GetPixel(px, py);
            if (Math.Abs(c.R - bg.R) + Math.Abs(c.G - bg.G) + Math.Abs(c.B - bg.B) < 40) continue;
            if (px < minX) minX = px; if (px > maxX) maxX = px;
            if (py < minY) minY = py; if (py > maxY) maxY = py;
          }
        if (maxX < 0) return ""; // 整块都是背景 → 没图标
        int cw = maxX - minX + 1, ch = maxY - minY + 1;
        int outSize = 32;
        using (var icon = new System.Drawing.Bitmap(outSize, outSize))
        using (var ig = System.Drawing.Graphics.FromImage(icon))
        using (var ms = new System.IO.MemoryStream()) {
          ig.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
          float scale = Math.Min((float)outSize / cw, (float)outSize / ch);
          float dw = cw * scale, dh = ch * scale;
          ig.DrawImage(bmp, new System.Drawing.RectangleF((outSize - dw) / 2, (outSize - dh) / 2, dw, dh),
            new System.Drawing.RectangleF(minX, minY, cw, ch), System.Drawing.GraphicsUnit.Pixel);
          icon.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
          return Convert.ToBase64String(ms.ToArray());
        }
      }
    } catch { return ""; }
  }
  // ---------- 真实 favicon：读浏览器 History/Favicons SQLite（winsqlite3 系统自带） ----------
  // 链路：标签标题 → History.urls 查最近匹配的 url → Favicons.icon_mapping 取最大尺寸原图。
  // 不依赖窗口可见/最小化，比屏幕裁剪清晰；查不到才回落屏幕裁剪。
  [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2(byte[] f, out IntPtr db, int flags, IntPtr v);
  [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
  [DllImport("winsqlite3.dll")] static extern int sqlite3_prepare_v2(IntPtr db, byte[] s, int n, out IntPtr st, IntPtr t);
  [DllImport("winsqlite3.dll")] static extern int sqlite3_step(IntPtr st);
  [DllImport("winsqlite3.dll")] static extern int sqlite3_finalize(IntPtr st);
  [DllImport("winsqlite3.dll")] static extern int sqlite3_column_bytes(IntPtr st, int c);
  [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_blob(IntPtr st, int c);
  [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_text(IntPtr st, int c);
  static string SqlText(IntPtr st, int c) {
    IntPtr p = sqlite3_column_text(st, c);
    int n = p == IntPtr.Zero ? 0 : sqlite3_column_bytes(st, c);
    if (n <= 0) return "";
    var b = new byte[n]; Marshal.Copy(p, b, 0, n);
    return Encoding.UTF8.GetString(b);
  }
  static string SqlEsc(string s) { return s.Replace("'", "''"); }
  static List<string[]> SqlQuery(string file, string sql, int cols) {
    var rows = new List<string[]>();
    IntPtr db;
    if (sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out db, 1, IntPtr.Zero) != 0) return rows;
    try {
      IntPtr st;
      if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out st, IntPtr.Zero) != 0) return rows;
      try { while (sqlite3_step(st) == 100) { var r = new string[cols]; for (int i = 0; i < cols; i++) r[i] = SqlText(st, i); rows.Add(r); } }
      finally { sqlite3_finalize(st); }
    } finally { sqlite3_close(db); }
    return rows;
  }
  static byte[] SqlBlob1(string file, string sql) {
    IntPtr db;
    if (sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out db, 1, IntPtr.Zero) != 0) return null;
    try {
      IntPtr st;
      if (sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out st, IntPtr.Zero) != 0) return null;
      try {
        if (sqlite3_step(st) != 100) return null;
        int n = sqlite3_column_bytes(st, 0); if (n <= 0) return null;
        var b = new byte[n]; Marshal.Copy(sqlite3_column_blob(st, 0), b, 0, n);
        return b;
      } finally { sqlite3_finalize(st); }
    } finally { sqlite3_close(db); }
  }
  static string BrowserProfileDir(string exe) {
    string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    string e = exe.ToLowerInvariant();
    if (e == "msedge.exe") return System.IO.Path.Combine(la, "Microsoft", "Edge", "User Data", "Default");
    if (e == "chrome.exe") return System.IO.Path.Combine(la, "Google", "Chrome", "User Data", "Default");
    if (e == "brave.exe") return System.IO.Path.Combine(la, "BraveSoftware", "Brave-Browser", "User Data", "Default");
    if (e == "opera.exe") return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Opera Software", "Opera Stable");
    if (e == "vivaldi.exe") return System.IO.Path.Combine(la, "Vivaldi", "User Data", "Default");
    return null;
  }
  static DateTime FavDbCopied = DateTime.MinValue;
  static string FavDbTmp;
  /// <summary>库文件被浏览器独占，整组（含 wal/shm/journal）拷到临时目录再读。</summary>
  static void CopyFavDbs(string profile, string exe) {
    string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tb-favdb-" + exe.ToLowerInvariant().Replace(".exe", ""));
    System.IO.Directory.CreateDirectory(tmp);
    foreach (var nm in new[] { "History", "Favicons" })
      foreach (var sx in new[] { "", "-wal", "-shm", "-journal" }) {
        string s = System.IO.Path.Combine(profile, nm + sx), d = System.IO.Path.Combine(tmp, nm + sx);
        try { if (System.IO.File.Exists(s)) System.IO.File.Copy(s, d, true); else if (System.IO.File.Exists(d)) System.IO.File.Delete(d); } catch { }
      }
    FavDbTmp = tmp; FavDbCopied = DateTime.UtcNow;
  }
  static string ToPngB64(byte[] data) {
    if (data == null || data.Length < 8) return null;
    if (data[0] == 0x89 && data[1] == 0x50) return Convert.ToBase64String(data); // PNG 直接过
    try {
      System.Drawing.Bitmap bmp;
      if (data[0] == 0 && data[1] == 0 && data[2] == 1 && data[3] == 0)
        bmp = new System.Drawing.Icon(new System.IO.MemoryStream(data)).ToBitmap();
      else
        bmp = new System.Drawing.Bitmap(new System.IO.MemoryStream(data));
      using (bmp) using (var ms = new System.IO.MemoryStream()) {
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return Convert.ToBase64String(ms.ToArray());
      }
    } catch { return null; }
  }
  static string DbIconLookup(string title) {
    if (FavDbTmp == null) return null;
    string hist = System.IO.Path.Combine(FavDbTmp, "History"), fav = System.IO.Path.Combine(FavDbTmp, "Favicons");
    if (!System.IO.File.Exists(hist) || !System.IO.File.Exists(fav)) return null;
    var rows = SqlQuery(hist,
      "SELECT url FROM urls WHERE title='" + SqlEsc(title) + "' ORDER BY last_visit_time DESC LIMIT 1", 1);
    if (rows.Count == 0 && title.Length > 12) {
      string pre = title.Substring(0, Math.Min(24, title.Length));
      rows = SqlQuery(hist,
        "SELECT url,title FROM urls WHERE title LIKE '" + SqlEsc(pre) + "%' ORDER BY last_visit_time DESC LIMIT 3", 1);
    }
    if (rows.Count == 0) return null;
    byte[] data = SqlBlob1(fav,
      "SELECT image_data FROM favicon_bitmaps WHERE icon_id IN (" +
      "SELECT icon_id FROM icon_mapping WHERE page_url='" + SqlEsc(rows[0][0]) + "') ORDER BY width DESC LIMIT 1");
    return ToPngB64(data);
  }
  static readonly Dictionary<string, string> DbIconCache = new Dictionary<string, string>();
  static readonly Dictionary<string, DateTime> DbIconMiss = new Dictionary<string, DateTime>();
  /// <summary>按干净标签名查真 favicon；查不到返回 ""。命中永久缓存，没查到 60s 内不重复查。</summary>
  static string DbTabIcon(string exe, string cleanTitle) {
    if (cleanTitle.Length == 0) return "";
    string key = exe + "|" + cleanTitle;
    string hit;
    if (DbIconCache.TryGetValue(key, out hit)) return hit;
    DateTime missAt;
    if (DbIconMiss.TryGetValue(key, out missAt) && (DateTime.UtcNow - missAt).TotalSeconds < 60) return "";
    string profile = BrowserProfileDir(exe);
    string png = null;
    try {
      if (profile != null && System.IO.Directory.Exists(profile)) {
        if (FavDbTmp == null || (DateTime.UtcNow - FavDbCopied).TotalSeconds > 10) CopyFavDbs(profile, exe);
        png = DbIconLookup(cleanTitle);
        if (png == null && (DateTime.UtcNow - FavDbCopied).TotalSeconds > 10) { CopyFavDbs(profile, exe); png = DbIconLookup(cleanTitle); }
      }
    } catch { }
    if (png == null) { DbIconMiss[key] = DateTime.UtcNow; return ""; }
    if (DbIconCache.Count > 400) DbIconCache.Clear();
    DbIconCache[key] = png;
    return png;
  }
  /// <summary>favicon 按「窗口+原始标签名」缓存——同页不换图标，换页名字变即自动失效。</summary>
  static readonly Dictionary<string, string> TabIconCache = new Dictionary<string, string>();
  static string TabIcon(IntPtr hwnd, AutomationElement tab, string rawName) {
    string key = hwnd.ToInt64() + "|" + rawName;
    string cached;
    if (TabIconCache.TryGetValue(key, out cached)) return cached;
    string png = CaptureTabIcon(hwnd, tab);
    if (png.Length == 0) return ""; // 抓不到（被盖/最小化）不缓存，窗口露出来时再试
    if (TabIconCache.Count > 400) TabIconCache.Clear();
    TabIconCache[key] = png;
    return png;
  }
  /// <summary>选中窗口里的第 idx 个标签页（UIA SelectionItem）。无界版，只许在已限时的线程上跑。</summary>
  static bool SelectBrowserTabRaw(IntPtr hwnd, int idx) {
    var tabs = BrowserTabs(hwnd);
    if (idx < 0 || idx >= tabs.Count) return false;
    try {
      object p;
      if (tabs[idx].TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) {
        ((SelectionItemPattern)p).Select();
        return true;
      }
    } catch { }
    return false;
  }
  static bool SelectBrowserTab(IntPtr hwnd, int idx) {
    return UiaBoundedBool(() => SelectBrowserTabRaw(hwnd, idx), 2000);
  }
  static bool CloseBrowserTab(IntPtr hwnd, int idx) {
    return UiaBoundedBool(() => CloseBrowserTabRaw(hwnd, idx), 4000);
  }
  /// <summary>关第 idx 个标签页：优先 Invoke 标签自己的「关闭标签页」按钮；
  /// 固定标签没有关闭按钮时，选中后 Ctrl+W 关当前页。绝不 WM_CLOSE（那会关整个窗口）。
  /// 无界版：内部 BrowserTabs/FindAll 全由外层 UiaBounded 兜底。</summary>
  static bool CloseBrowserTabRaw(IntPtr hwnd, int idx) {
    var tabs = BrowserTabs(hwnd);
    if (idx < 0 || idx >= tabs.Count) return false;
    try {
      var btns = tabs[idx].FindAll(TreeScope.Descendants,
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
      foreach (AutomationElement b in btns) {
        string n; try { n = b.Current.Name ?? ""; } catch { continue; }
        if (n.IndexOf("\u5173\u95ed", StringComparison.Ordinal) >= 0
            || n.IndexOf("Close", StringComparison.OrdinalIgnoreCase) >= 0) {
          object ip;
          if (b.TryGetCurrentPattern(InvokePattern.Pattern, out ip)) {
            ((InvokePattern)ip).Invoke();
            return true;
          }
        }
      }
      if (SelectBrowserTabRaw(hwnd, idx)) {
        System.Threading.Thread.Sleep(120);
        keybd_event(0x11, 0, 0, UIntPtr.Zero);   // Ctrl
        keybd_event(0x57, 0, 0, UIntPtr.Zero);   // W
        keybd_event(0x57, 0, 2, UIntPtr.Zero);
        keybd_event(0x11, 0, 2, UIntPtr.Zero);
        return true;
      }
    } catch { }
    return false;
  }
  /// <summary>浏览器窗口展开成「每个标签页一行」的实际计算，在 UiaBounded 限时线程里跑。
  /// 返回 null = 没有标签页/出错；行格式 6 字段：合成句柄 标记 exe 图标b64 是否选中页 标题。</summary>
  static List<string> BrowserTabRows(IntPtr h, string path, bool min) {
    var tabs = BrowserTabs(h);
    if (tabs.Count == 0) return null;
    var rows = new List<string>();
    for (int i = 0; i < tabs.Count; i++) {
      string raw; try { raw = tabs[i].Current.Name; } catch { raw = ""; }
      string sel = "0";
      try {
        object sp;
        if (tabs[i].TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp)
            && ((SelectionItemPattern)sp).Current.IsSelected) sel = "1";
      } catch { }
      string clean = San(CleanTabName(raw));
      string icon = DbTabIcon(System.IO.Path.GetFileName(path), clean);
      if (icon.Length == 0 && !min) icon = TabIcon(h, tabs[i], raw); // 库没有 → 屏幕裁剪兜底
      rows.Add(TabHwnd(h, i) + "\t" + (min ? "m" : "v") + "\t" + path + "\t" + icon + "\t" + sel + "\t" + clean);
    }
    return rows;
  }
  /// <summary>限时展开：返回 true = 已展开；超时/无标签页/在飞冲突 → false 回退普通窗口行。
  /// budgetMs 由 Apps 按整条命令的总时限分，保证 apps 不会拖到客户端超时。</summary>
  static bool EmitBrowserTabs(IntPtr h, string path, bool min, List<string> list, int budgetMs) {
    var rows = UiaBounded(() => BrowserTabRows(h, path, min), budgetMs);
    if (rows == null) return false;
    list.AddRange(rows);
    return true;
  }
  public static string Apps(uint selfPid) {
    var list = new List<string>();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    keep = (h, l) => {
      if (!IsTaskButton(h, selfPid)) return true;
      uint pid; string path = ExePath(h, out pid);
      var title = new StringBuilder(512); GetWindowText(h, title, title.Capacity);
      string text = title.ToString().Replace("\t", " ").Replace("\r", " ").Replace("\n", " ").Replace("\u001e", " ");
      string exe = System.IO.Path.GetFileName(path);
      bool min = IsParked(h) || IsIconic(h);
      // 总时限：客户端槽超时 8s，留枚举/拼接余量，浏览器展开每窗分剩余预算，超了回退普通行。
      if (ExpandBrowserTabs && IsBrowserExe(exe)
          && EmitBrowserTabs(h, path, min, list, (int)Math.Max(300, 5000 - sw.ElapsedMilliseconds)))
        return true;
      list.Add(h.ToInt64() + "\t" + (min ? "m" : "v") + "\t" + path + "\t" + text);
      return true;
    };
    EnumWindows(keep, IntPtr.Zero);
    return list.Count == 0 ? "none" : string.Join("\u001e", list.ToArray());
  }
  public static bool IsUsable(IntPtr hWnd, string exe) {
    if (!IsWindowVisible(hWnd)) return false;
    if ((GetWindowLong(hWnd, -20) & 0x80) != 0) return false;
    int cloaked; DwmGetWindowAttribute(hWnd, 14, out cloaked, 4); if (cloaked != 0 && !IsIconic(hWnd)) return false;
    RECT rc; if (!GetWindowRect(hWnd, out rc)) return false;
    if (!IsIconic(hWnd) && (rc.right - rc.left < 80 || rc.bottom - rc.top < 80)) return false;
    uint pid; string name = ExeOf(hWnd, out pid);
    if (!name.Equals(exe, StringComparison.OrdinalIgnoreCase)) return false;
    var cls = new StringBuilder(256); GetClassName(hWnd, cls, cls.Capacity);
    if (exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase)) return cls.ToString() == "CabinetWClass";
    return GetWindowTextLength(hWnd) > 0;
  }
  public static string Foreground() {
    IntPtr h = GetForegroundWindow(); if (h == IntPtr.Zero) return "none";
    IntPtr root = GetAncestor(h, 2); if (root != IntPtr.Zero) h = root;
    uint pid; string exe = ExeOf(h, out pid); if (exe.Length == 0) return "none";
    return pid + " " + h.ToInt64() + " " + exe;
  }
  public static string List(string exe) {
    var list = new List<string>();
    keep = (h, l) => { if (IsUsable(h, exe)) list.Add(h.ToInt64() + (IsParked(h) || IsIconic(h) ? " m" : " v")); return true; };
    EnumWindows(keep, IntPtr.Zero);
    return list.Count == 0 ? "none" : string.Join("|", list.ToArray());
  }
  public static string Alive(long hwnd) {
    long rawH; int tabI;
    if (DecodeTabHwnd(hwnd, out rawH, out tabI)) {
      IntPtr w = new IntPtr(rawH);
      if (!IsWindow(w)) return "no";
      var tt = BrowserTabsBounded(w, 1500);
      if (tt == null) return "yes"; // UIA 卡住证不了死，保留按钮
      if (tabI < 0 || tabI >= tt.Count) return "no";
      return IsIconic(w) ? "min" : "yes";
    }
    IntPtr h = new IntPtr(hwnd);
    if (!IsWindow(h)) return "no";
    if (IsParked(h)) return "min";
    if (!IsWindowVisible(h) && !IsIconic(h)) return "no";
    if (!IsIconic(h)) { int cloaked; DwmGetWindowAttribute(h, 14, out cloaked, 4); if (cloaked != 0) return "no"; }
    return IsIconic(h) ? "min" : "yes";
  }
  static bool IsParked(IntPtr h) {
    lock (qqParkGate) { return qqPark.ContainsKey(h.ToInt64()); }
  }
  static string ParkPath() {
    string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "work-project-flow");
    try { System.IO.Directory.CreateDirectory(dir); } catch { }
    return System.IO.Path.Combine(dir, "qq-park.txt");
  }
  static void SaveParkLocked() {
    var lines = new List<string>();
    foreach (var kv in qqPark) {
      WINDOWPLACEMENT wp = kv.Value;
      lines.Add(kv.Key + "|" + wp.flags + "|" + wp.showCmd + "|" + wp.ptMinPosition.x + "|" + wp.ptMinPosition.y + "|" + wp.ptMaxPosition.x + "|" + wp.ptMaxPosition.y + "|" + wp.rcNormalPosition.left + "|" + wp.rcNormalPosition.top + "|" + wp.rcNormalPosition.right + "|" + wp.rcNormalPosition.bottom);
    }
    try { System.IO.File.WriteAllLines(ParkPath(), lines.ToArray()); } catch { }
  }
  static void LoadPark() {
    string path = ParkPath();
    if (!System.IO.File.Exists(path)) return;
    string[] lines; try { lines = System.IO.File.ReadAllLines(path); } catch { return; }
    lock (qqParkGate) {
      foreach (string line in lines) {
        string[] p = line.Split('|');
        if (p.Length != 11) continue;
        try {
          long hwnd = long.Parse(p[0]);
          IntPtr win = new IntPtr(hwnd);
          if (!IsWindow(win) || GetProp(win, "MyQqPark") == IntPtr.Zero) continue;
          WINDOWPLACEMENT wp = new WINDOWPLACEMENT();
          wp.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
          wp.flags = int.Parse(p[1]); wp.showCmd = int.Parse(p[2]);
          wp.ptMinPosition.x = int.Parse(p[3]); wp.ptMinPosition.y = int.Parse(p[4]);
          wp.ptMaxPosition.x = int.Parse(p[5]); wp.ptMaxPosition.y = int.Parse(p[6]);
          wp.rcNormalPosition.left = int.Parse(p[7]); wp.rcNormalPosition.top = int.Parse(p[8]);
          wp.rcNormalPosition.right = int.Parse(p[9]); wp.rcNormalPosition.bottom = int.Parse(p[10]);
          qqPark[hwnd] = wp;
        } catch { }
      }
      SaveParkLocked();
    }
  }
  static void Unpark(IntPtr h) {
    WINDOWPLACEMENT wp = new WINDOWPLACEMENT();
    lock (qqParkGate) {
      long key = h.ToInt64();
      if (!qqPark.ContainsKey(key)) return;
      wp = qqPark[key];
      qqPark.Remove(key);
      SaveParkLocked();
    }
    RemoveProp(h, "MyQqPark");
    wp.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
    SetWindowPlacement(h, ref wp);
  }
  static void MinimizeHwnd(IntPtr h) {
    if (!IsWindow(h)) return;
    if (IsParked(h)) Unpark(h);
    if (IsIconic(h)) return;
    ShowWindow(h, 6);
  }
  public static void Minimize(long hwnd) {
    long rawH; int tabI;
    if (DecodeTabHwnd(hwnd, out rawH, out tabI)) hwnd = rawH; // 标签页行最小化整个窗口
    MinimizeHwnd(new IntPtr(hwnd));
  }
  public static string Close(long hwnd) {
    long rawH; int tabI;
    if (DecodeTabHwnd(hwnd, out rawH, out tabI)) {
      IntPtr w = new IntPtr(rawH);
      if (!IsWindow(w)) return "err no window";
      return CloseBrowserTab(w, tabI) ? "ok" : "err tab";
    }
    IntPtr h = new IntPtr(hwnd);
    if (!IsWindow(h)) return "err no window";
    Unpark(h);
    if (!PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero)) return "err post";
    return "ok";
  }
  public static void Activate(long hwnd) {
    long rawH; int tabI;
    if (DecodeTabHwnd(hwnd, out rawH, out tabI)) {
      IntPtr w = new IntPtr(rawH);
      if (!IsWindow(w)) return;
      Activate(rawH);                          // 先恢复并前置窗口
      System.Threading.Thread.Sleep(80);       // 等窗口起来再选标签页
      SelectBrowserTab(w, tabI);
      return;
    }
    IntPtr h = new IntPtr(hwnd);
    if (!IsWindow(h)) return;
    Unpark(h);
    IntPtr fg = GetForegroundWindow();
    uint fgPid;
    uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out fgPid);
    uint pid;
    uint targetThread = GetWindowThreadProcessId(h, out pid);
    uint currentThread = GetCurrentThreadId();
    bool fgAttached = fgThread != 0 && fgThread != currentThread && AttachThreadInput(currentThread, fgThread, true);
    bool targetAttached = targetThread != 0 && targetThread != currentThread && targetThread != fgThread && AttachThreadInput(currentThread, targetThread, true);
    try {
      if (IsIconic(h)) ShowWindow(h, 9); else ShowWindow(h, 5);
      BringWindowToTop(h);
      SetForegroundWindow(h);
    } finally {
      if (targetAttached) AttachThreadInput(currentThread, targetThread, false);
      if (fgAttached) AttachThreadInput(currentThread, fgThread, false);
    }
  }
  static bool IsQqMain(IntPtr h) {
    if (!IsWindowVisible(h) || IsIconic(h)) return false;
    uint pid; string exe = ExeOf(h, out pid);
    if (!exe.Equals("QQ.exe", StringComparison.OrdinalIgnoreCase)) return false;
    var cls = new StringBuilder(256); GetClassName(h, cls, cls.Capacity);
    if (cls.ToString() != "Chrome_WidgetWin_1") return false;
    var title = new StringBuilder(64); GetWindowText(h, title, title.Capacity);
    return title.ToString() == "QQ";
  }
  static void RefreshQqCloseRects() {
    var list = new List<RECT>();
    qqKeep = (h, l) => {
      if (!IsQqMain(h)) return true;
      RECT rc; if (!GetWindowRect(h, out rc)) return true;
      int w = rc.right - rc.left; int ht = rc.bottom - rc.top;
      if (w < 200 || ht < 120) return true;
      list.Add(new RECT { left = rc.right - 80, top = rc.top, right = rc.right - 8, bottom = rc.top + 64 });
      return true;
    };
    EnumWindows(qqKeep, IntPtr.Zero);
    qqCloseRects = list.ToArray();
  }
  static bool ForegroundIsQq() {
    IntPtr h = GetForegroundWindow(); if (h == IntPtr.Zero) return false;
    IntPtr root = GetAncestor(h, 2); if (root != IntPtr.Zero) h = root;
    return IsQqMain(h);
  }
  static IntPtr OnQqMouse(int nCode, IntPtr wParam, IntPtr lParam) {
    if (nCode >= 0) {
      long msg = wParam.ToInt64();
      if (msg == 0x201 || msg == 0x202 || msg == 0x204) {
        MSLLHOOKSTRUCT hs = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
        RECT[] rects = qqCloseRects;
        for (int i = 0; i < rects.Length; i++) {
          RECT r = rects[i];
          if (hs.pt.x >= r.left && hs.pt.x < r.right && hs.pt.y >= r.top && hs.pt.y < r.bottom) return (IntPtr)1;
        }
      }
    }
    return CallNextHookEx(mouseHook, nCode, wParam, lParam);
  }
  static IntPtr OnQqKey(int nCode, IntPtr wParam, IntPtr lParam) {
    if (nCode >= 0) {
      long msg = wParam.ToInt64();
      if (msg == 0x100 || msg == 0x104) {
        KBDLLHOOKSTRUCT kb = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
        bool alt = (kb.flags & 0x20) != 0 || (GetAsyncKeyState(0x12) & 0x8000) != 0;
        if (kb.vkCode == 0x73 && alt && ForegroundIsQq()) return (IntPtr)1;
      }
    }
    return CallNextHookEx(keyHook, nCode, wParam, lParam);
  }
  public static void EnsureQqGuard() {
    if (System.Threading.Interlocked.Exchange(ref qqGuardStarted, 1) != 0) return;
    try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
    var thread = new Thread(() => {
      mouseProc = OnQqMouse;
      keyProc = OnQqKey;
      mouseHook = SetWindowsHookEx(14, mouseProc, IntPtr.Zero, 0);
      keyHook = SetWindowsHookEx(13, keyProc, IntPtr.Zero, 0);
      var timer = new System.Threading.Timer(_ => { try { RefreshQqCloseRects(); } catch { } }, null, 0, 400);
      MSG msg;
      while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) {
        TranslateMessage(ref msg);
        DispatchMessage(ref msg);
      }
      timer.Dispose();
    });
    thread.IsBackground = true;
    thread.Start();
  }
  public static string TrayRect() {
    IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
    if (taskbar == IntPtr.Zero) return "none";
    ShowWindow(taskbar, 5);
    IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
    if (tray == IntPtr.Zero) return "none";
    RECT rc; if (!GetWindowRect(tray, out rc)) return "none";
    int w = rc.right - rc.left; int h = rc.bottom - rc.top;
    if (w < 40 || h < 20) return "none";
    return rc.left + " " + rc.top + " " + w + " " + h;
  }
  public static string Battery() {
    POWERSTATUS s;
    if (!GetSystemPowerStatus(out s)) return "none";
    if (s.BatteryFlag == 128 || s.BatteryLifePercent > 100) return "none";
    int charging = (s.BatteryFlag & 8) != 0 ? 1 : 0;
    int ac = s.ACLineStatus == 1 ? 1 : 0;
    return s.BatteryLifePercent + " " + ac + " " + charging;
  }
  static IVolEndpoint MasterVolume() {
    var en = (IVolDeviceEnumerator)new VolDeviceEnumerator();
    IVolDevice dev;
    en.GetDefaultAudioEndpoint(0, 0, out dev);
    Guid iid = typeof(IVolEndpoint).GUID;
    object obj;
    dev.Activate(ref iid, 23, IntPtr.Zero, out obj);
    return (IVolEndpoint)obj;
  }
  static string FormatVolume(IVolEndpoint vol) {
    float level; bool mute; Guid ctx = Guid.Empty;
    vol.GetMasterVolumeLevelScalar(out level);
    vol.GetMute(out mute);
    int pct = (int)Math.Round(level * 100f);
    if (pct < 0) pct = 0; if (pct > 100) pct = 100;
    return pct + " " + (mute ? "1" : "0");
  }
  public static string Volume() {
    try { return FormatVolume(MasterVolume()); } catch { return "none"; }
  }
  public static string VolumeSet(int pct) {
    if (pct < 0) pct = 0; if (pct > 100) pct = 100;
    var vol = MasterVolume();
    Guid ctx = Guid.Empty;
    vol.SetMasterVolumeLevelScalar(pct / 100f, ref ctx);
    bool mute; vol.GetMute(out mute);
    if (mute && pct > 0) vol.SetMute(false, ref ctx);
    return FormatVolume(vol);
  }
  public static string VolumeMute() {
    var vol = MasterVolume();
    Guid ctx = Guid.Empty;
    bool mute; vol.GetMute(out mute);
    vol.SetMute(!mute, ref ctx);
    return FormatVolume(vol);
  }
  static IntPtr OnQqParkMouse(int nCode, IntPtr wParam, IntPtr lParam) {
    if (nCode >= 0 && wParam.ToInt64() == 0x201) {
      MSLLHOOKSTRUCT hs = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
      IntPtr hit = WindowFromPoint(hs.pt);
      if (hit != IntPtr.Zero) {
        IntPtr root = GetAncestor(hit, 2); if (root != IntPtr.Zero) hit = root;
        if (IsQqMain(hit)) {
          RECT rc;
          if (GetWindowRect(hit, out rc)) {
            int dpi = GetDpiForWindow(hit); if (dpi < 96) dpi = 96;
            int btn = dpi * 46 / 96; int cap = dpi * 36 / 96;
            int minL = rc.right - btn * 3; int minR = rc.right - btn * 2;
            if (hs.pt.x >= minL && hs.pt.x < minR && hs.pt.y >= rc.top && hs.pt.y < rc.top + cap) {
              IntPtr target = hit;
              System.Threading.ThreadPool.QueueUserWorkItem(delegate(object state) {
                try { MinimizeHwnd((IntPtr)state); } catch { }
              }, target);
              return (IntPtr)1;
            }
          }
        }
      }
    }
    return CallNextHookEx(mouseHook, nCode, wParam, lParam);
  }
  public static void EnsureQqPark() {
    if (System.Threading.Interlocked.Exchange(ref qqParkStarted, 1) != 0) return;
    try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
    LoadPark();
    long[] parked;
    lock (qqParkGate) {
      parked = new long[qqPark.Count];
      qqPark.Keys.CopyTo(parked, 0);
    }
    for (int i = 0; i < parked.Length; i++) {
      try { MinimizeHwnd(new IntPtr(parked[i])); } catch { }
    }
    var thread = new Thread(() => {
      mouseProc = OnQqParkMouse;
      mouseHook = SetWindowsHookEx(14, mouseProc, IntPtr.Zero, 0);
      MSG msg;
      while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) {
        TranslateMessage(ref msg);
        DispatchMessage(ref msg);
      }
    });
    thread.IsBackground = true;
    thread.Start();
  }
  [DllImport("shell32.dll", CharSet=CharSet.Unicode)] public static extern int SHGetKnownFolderPath(ref Guid id, int flags, IntPtr token, out IntPtr path);
  static string ResolveExe(string raw) {
    if (string.IsNullOrEmpty(raw)) return "";
    if (!raw.StartsWith("{")) return raw;
    int end = raw.IndexOf('}');
    Guid id;
    if (end < 2 || !Guid.TryParse(raw.Substring(1, end - 1), out id)) return raw;
    IntPtr ptr;
    if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out ptr) != 0 || ptr == IntPtr.Zero) return "";
    string root = Marshal.PtrToStringUni(ptr);
    Marshal.FreeCoTaskMem(ptr);
    string rest = raw.Substring(end + 1).TrimStart('\\');
    return string.IsNullOrEmpty(rest) ? root : System.IO.Path.Combine(root, rest);
  }
  static IntPtr FindExeWindow(string exeName) {
    IntPtr hidden = IntPtr.Zero;
    IntPtr visible = IntPtr.Zero;
    int bestVis = -1;
    int bestHid = -1;
    keep = (h, l) => {
      uint pid; string exe = ExeOf(h, out pid);
      if (!exe.Equals(exeName, StringComparison.OrdinalIgnoreCase)) return true;
      // 不要按标题过滤：QQ 收进托盘后主窗口（Chrome_WidgetWin_0）隐藏且无标题，
      // 但面积最大——按面积挑它就是主面板（2026-11-09 实测 SW_SHOW 可唤醒）。
      if ((GetWindowLong(h, -20) & 0x80) != 0) return true;
      RECT rc; if (!GetWindowRect(h, out rc)) return true;
      int area = Math.Abs((rc.right - rc.left) * (rc.bottom - rc.top));
      if (area < 6400) return true;
      if (IsWindowVisible(h)) { if (area >= bestVis) { visible = h; bestVis = area; } }
      else if (area >= bestHid) { hidden = h; bestHid = area; }
      return true;
    };
    EnumWindows(keep, IntPtr.Zero);
    return visible != IntPtr.Zero ? visible : hidden;
  }
  static IntPtr FindNotifyHost(string exeName) {
    IntPtr found = IntPtr.Zero;
    keep = (h, l) => {
      var cls = new StringBuilder(180); GetClassName(h, cls, cls.Capacity);
      string c = cls.ToString();
      if (c != "Electron_NotifyIconHostWindow" && c.IndexOf("TrayIcon") < 0) return true;
      uint pid; string exe = ExeOf(h, out pid);
      if (!exe.Equals(exeName, StringComparison.OrdinalIgnoreCase)) return true;
      found = h;
      return false;
    };
    EnumWindows(keep, IntPtr.Zero);
    return found;
  }
  static bool ClickNotifyHost(string exeName, int uid) {
    IntPtr host = FindNotifyHost(exeName);
    if (host == IntPtr.Zero) return false;
    PostMessage(host, 0x8001, (IntPtr)uid, (IntPtr)0x201);
    return true;
  }
  /// <summary>在隐藏的 Shell_TrayWnd / 溢出区 的托盘工具栏里按 NID uID 找图标按钮并双击：
  /// 与点真任务栏图标同一条链路（explorer 转发回调给图标所属进程，由它自己弹主窗口），
  /// QQ/微信这类收托盘后主窗口销毁、没有可激活窗口的应用只能靠这个唤回（2026-11-09）。</summary>
  static bool TrayToolbarDblClick(int uid) {
    IntPtr shell = FindWindow("Shell_TrayWnd", null);
    IntPtr tray = shell == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(shell, IntPtr.Zero, "TrayNotifyWnd", null);
    IntPtr pager = tray == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(tray, IntPtr.Zero, "SysPager", null);
    IntPtr tb1 = pager == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(pager, IntPtr.Zero, "ToolbarWindow32", null);
    IntPtr ovHost = FindWindow("NotifyIconOverflowWindow", null);
    IntPtr tb2 = ovHost == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(ovHost, IntPtr.Zero, "ToolbarWindow32", null);
    return TrayToolbarDblClickOn(tb1, uid) || TrayToolbarDblClickOn(tb2, uid);
  }
  static bool TrayToolbarDblClickOn(IntPtr toolbar, int uid) {
    if (toolbar == IntPtr.Zero) return false;
    uint pid; GetWindowThreadProcessId(toolbar, out pid);
    IntPtr proc = OpenProcess(0x38, false, pid); // VM_OPERATION|VM_READ|VM_WRITE
    if (proc == IntPtr.Zero) return false;
    IntPtr mem = IntPtr.Zero;
    try {
      mem = VirtualAllocEx(proc, IntPtr.Zero, 1024, 0x3000, 0x04);
      if (mem == IntPtr.Zero) return false;
      int count = (int)SendMessage(toolbar, 0x418, IntPtr.Zero, IntPtr.Zero); // TB_BUTTONCOUNT
      for (int i = 0; i < count && i < 64; i++) {
        SendMessage(toolbar, 0x417, (IntPtr)i, mem); // TB_GETBUTTON → TBBUTTON(32B)
        var tb = new byte[32]; int nr;
        if (!ReadProcessMemory(proc, mem, tb, 32, out nr) || nr < 32) continue;
        IntPtr dwData = (IntPtr)BitConverter.ToInt64(tb, 16); // → TRAYDATA{hwnd,uID,...}
        if (dwData == IntPtr.Zero) continue;
        var td = new byte[16];
        if (!ReadProcessMemory(proc, dwData, td, 16, out nr) || nr < 16) continue;
        if (BitConverter.ToInt32(td, 8) != uid) continue;
        SendMessage(toolbar, 0x41D, (IntPtr)i, mem); // TB_GETITEMRECT → RECT(16B)
        var rc = new byte[16];
        if (!ReadProcessMemory(proc, mem, rc, 16, out nr) || nr < 16) continue;
        int x = (BitConverter.ToInt32(rc, 0) + BitConverter.ToInt32(rc, 8)) / 2;
        int y = (BitConverter.ToInt32(rc, 4) + BitConverter.ToInt32(rc, 12)) / 2;
        IntPtr lp = (IntPtr)((y << 16) | (x & 0xffff));
        PostMessage(toolbar, 0x201, (IntPtr)1, lp); // DOWN
        PostMessage(toolbar, 0x202, (IntPtr)0, lp); // UP
        PostMessage(toolbar, 0x203, (IntPtr)1, lp); // DBLCLK
        PostMessage(toolbar, 0x202, (IntPtr)0, lp); // UP
        return true;
      }
      return false;
    } catch { return false; }
    finally {
      if (mem != IntPtr.Zero) VirtualFreeEx(proc, mem, 0, 0x8000);
      CloseHandle(proc);
    }
  }
  public static string NotifyIcons() {
    var list = new List<string>();
    RegistryKey root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
    if (root == null) return "none";
    foreach (string name in root.GetSubKeyNames()) {
      if (list.Count >= 16) break;
      RegistryKey sub = root.OpenSubKey(name);
      if (sub == null) continue;
      try {
        object promoted = sub.GetValue("IsPromoted");
        if (!(promoted is int) || (int)promoted != 1) continue;
        string exe = ResolveExe(Convert.ToString(sub.GetValue("ExecutablePath")));
        if (exe.Length == 0 || !System.IO.File.Exists(exe)) continue;
        string baseName = System.IO.Path.GetFileNameWithoutExtension(exe);
        if (baseName.Equals("OneDrive", StringComparison.OrdinalIgnoreCase)) continue;
        if (Process.GetProcessesByName(baseName).Length == 0) continue;
        byte[] png = sub.GetValue("IconSnapshot") as byte[];
        string b64 = png == null || png.Length == 0 ? "" : Convert.ToBase64String(png);
        string label = baseName.Replace("\t", " ").Replace("\u001e", " ");
        list.Add(name + "\t" + label + "\t" + b64);
      } catch { }
      finally { sub.Close(); }
    }
    root.Close();
    return list.Count == 0 ? "none" : string.Join("\u001e", list.ToArray());
  }
  public static string NotifyExeOf(string id) {
    if (id.Length == 0) return "";
    for (int i = 0; i < id.Length; i++) { if (id[i] < '0' || id[i] > '9') return ""; }
    RegistryKey sub = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings\" + id);
    if (sub == null) return "";
    try { return ResolveExe(Convert.ToString(sub.GetValue("ExecutablePath"))); }
    finally { sub.Close(); }
  }
  public static string NotifyClick(string id) {
    if (id.Length == 0) return "err id";
    for (int i = 0; i < id.Length; i++) { if (id[i] < '0' || id[i] > '9') return "err id"; }
    RegistryKey sub = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings\" + id);
    if (sub == null) return "err missing";
    string exe; int uid = 0;
    try {
      exe = ResolveExe(Convert.ToString(sub.GetValue("ExecutablePath")));
      object uidObj = sub.GetValue("UID");
      if (uidObj is int) uid = (int)uidObj;
    } finally { sub.Close(); }
    if (exe.Length == 0) return "err path";
    string baseName = System.IO.Path.GetFileName(exe);
    if (ClickNotifyHost(baseName, uid)) return "ok";
    if (TrayToolbarDblClick(uid)) return "ok";
    IntPtr h = FindExeWindow(baseName);
    if (h == IntPtr.Zero) {
      // 进程已在跑但没可激活窗口时不再二次启动——二次启动只会多开一个登录页实例（2026-11-09 QQ 实测）。
      if (Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(exe)).Length > 0)
        return "err no-window";
      try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); return "ok"; }
      catch (Exception ex) { return "err " + ex.Message.Replace("\r", " ").Replace("\n", " "); }
    }
    Unpark(h);
    Activate(h.ToInt64());
    return "ok";
  }
  public static void Search() {
    keybd_event(0x5B, 0, 0, UIntPtr.Zero);
    keybd_event(0x53, 0, 0, UIntPtr.Zero);
    keybd_event(0x53, 0, 2, UIntPtr.Zero);
    keybd_event(0x5B, 0, 2, UIntPtr.Zero);
  }
}
'@
Add-Type -TypeDefinition $src -Language CSharp -ReferencedAssemblies UIAutomationClient,UIAutomationTypes,WindowsBase,System.Drawing
[WinAct]::EnsureQqPark()
# 就绪报文：host 收到 ready 才往 stdin 写（管道几乎没缓冲，启动期间写必超时误判卡死）
[Console]::Out.WriteLine('ready')
[Console]::Out.Flush()
while ($true) {
  $line = [Console]::In.ReadLine()
  if ($null -eq $line) { break }
  $line = $line.Trim()
  if ($line -eq '') { continue }
  try {
    if ($line -eq 'search') { [WinAct]::Search(); [Console]::Out.WriteLine('ok') }
    elseif ($line -eq 'tray') { [Console]::Out.WriteLine([WinAct]::TrayRect()) }
    elseif ($line -eq 'fg') { [Console]::Out.WriteLine([WinAct]::Foreground()) }
    elseif ($line -eq 'battery') { [Console]::Out.WriteLine([WinAct]::Battery()) }
    elseif ($line -eq 'vol') { [Console]::Out.WriteLine([WinAct]::Volume()) }
    elseif ($line -eq 'volmute') { [Console]::Out.WriteLine([WinAct]::VolumeMute()) }
    elseif ($line.StartsWith('volset ')) { [Console]::Out.WriteLine([WinAct]::VolumeSet([int]$line.Substring(7))) }
    elseif ($line.StartsWith('apps ')) { [Console]::Out.WriteLine([WinAct]::Apps([uint32]$line.Substring(5))) }
    elseif ($line -eq 'nicons') { [Console]::Out.WriteLine([WinAct]::NotifyIcons()) }
    elseif ($line.StartsWith('nclick ')) { [Console]::Out.WriteLine([WinAct]::NotifyClick($line.Substring(7).Trim())) }
    elseif ($line.StartsWith('nkill ')) {
      $id = $line.Substring(6).Trim()
      $exe = [WinAct]::NotifyExeOf($id)
      if ([string]::IsNullOrEmpty($exe) -or -not (Test-Path -LiteralPath $exe)) {
        [Console]::Out.WriteLine('err path')
      } else {
        $target = [System.IO.Path]::GetFullPath($exe)
        $hits = @()
        foreach ($w in (Get-CimInstance Win32_Process)) {
          $ep = $w.ExecutablePath
          if ([string]::IsNullOrEmpty($ep)) { continue }
          try { if ([System.IO.Path]::GetFullPath($ep) -ieq $target) { $hits += $w } } catch { }
        }
        if ($hits.Count -eq 0) {
          [Console]::Out.WriteLine('err no-process')
        } else {
          foreach ($h in $hits) {
            try {
              $pr = Get-Process -Id $h.ProcessId -ErrorAction Stop
              if ($pr.MainWindowHandle -ne [IntPtr]::Zero) { [void]$pr.CloseMainWindow() }
            } catch { }
          }
          Start-Sleep -Milliseconds 600
          foreach ($h in $hits) { try { Stop-Process -Id $h.ProcessId -Force -ErrorAction Stop } catch { } }
          Start-Sleep -Milliseconds 200
          $alive = 0
          foreach ($h in $hits) { if (Get-Process -Id $h.ProcessId -ErrorAction SilentlyContinue) { $alive++ } }
          $ended = $hits.Count - $alive
          if ($ended -gt 0) { [Console]::Out.WriteLine("ok $ended") } else { [Console]::Out.WriteLine('err no-process') }
        }
      }
    }
    elseif ($line.StartsWith('alive ')) { [Console]::Out.WriteLine([WinAct]::Alive([int64]$line.Substring(6))) }
    elseif ($line.StartsWith('list ')) { [Console]::Out.WriteLine([WinAct]::List($line.Substring(5))) }
    elseif ($line.StartsWith('min ')) { [WinAct]::Minimize([int64]$line.Substring(4)); [Console]::Out.WriteLine('ok') }
    elseif ($line.StartsWith('act ')) { [WinAct]::Activate([int64]$line.Substring(4)); [Console]::Out.WriteLine('ok') }
    elseif ($line.StartsWith('close ')) { [Console]::Out.WriteLine([WinAct]::Close([int64]$line.Substring(6))) }
    else { [Console]::Out.WriteLine('err unknown') }
  } catch { [Console]::Out.WriteLine('err ' + $_.Exception.Message) }
  [Console]::Out.Flush()
}

