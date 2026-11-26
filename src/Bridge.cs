using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TaskbarHost
{
    /// <summary>
    /// electronAPI 兼容层的原生实现。方法名与 preload 暴露给任务栏页的一致，
    /// 返回值结构与 src/electronApiTypes.ts 对应类型对齐。
    /// </summary>
    public class Bridge
    {
        readonly AppContext _ctx;
        readonly Dictionary<string, string> _iconCache = new();
        VolumePopupForm _volumePopup;
        MenuPopupForm _menuPopup;
        ActivityPopupForm _activityPopup;
        NotifyPopupForm _notifyPopup;
        SchedulePopupForm _schedulePopup;

        public Bridge(AppContext ctx) { _ctx = ctx; }

        public void Dispatch(WebViewForm source, long id, string method, object[] args)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var result = await Invoke(method, args ?? new object[0]);
                    BeginOnUi(source, () => source.PostReply(id, result));
                }
                catch (Exception ex)
                {
                    Log.Warn($"bridge {method} 失败", ex);
                    BeginOnUi(source, () => source.PostReply(id, null, ex.Message));
                }
            });
        }

        static void BeginOnUi(Control target, Action action)
        {
            // 任务栏窗体不再创建时，依赖它的弹窗调用直接跳过，避免空引用。
            if (target == null || target.IsDisposed) return;
            try { target.BeginInvoke(action); }
            catch (ObjectDisposedException) { }
        }

        static string Str(object[] args, int i) =>
            args.Length > i && args[i] != null ? args[i].ToString() : "";

        static int Num(object[] args, int i) =>
            args.Length > i && int.TryParse(args[i]?.ToString(), out var n) ? n : 0;

        static bool Bool(object[] args, int i) =>
            args.Length > i && args[i] is bool b && b;

        async Task<object> Invoke(string method, object[] args)
        {
            var win = _ctx.WindowHelper;
            switch (method)
            {
                case "listTaskbarShortcuts": return await ListTaskbarShortcuts();
                case "launchTaskbarShortcut": return ShellOpen(Str(args, 0));
                case "removeTaskbarShortcut": return RemoveTaskbarShortcut(Str(args, 0));
                case "listOpenWindows": return await ListOpenWindows();
                case "toggleOpenWindow": return await ToggleOpenWindow(Str(args, 0));
                case "closeOpenWindow": return await CloseOpenWindow(Str(args, 0));
                case "openWindowMenu": return await OpenWindowMenu(Bool(args, 0), Bool(args, 1));
                case "pinTaskbarShortcut": return PinTaskbarShortcut(Str(args, 0));
                case "launchExePath": return LaunchExePath(Str(args, 0));
                case "listTrayIcons": return await ListTrayIcons();
                case "barInfo": return BarInfo();
                case "clickTrayIcon": return await ClickTrayIcon(Str(args, 0));
                case "trayIconMenu": return await TrayIconMenu();
                case "closeTrayApp": return await CloseTrayApp(Str(args, 0));
                case "getTaskbarBattery": return await GetBattery();
                case "getTaskbarMemory": return Native.MemoryStatus();
                case "getTaskbarVolume": return ParseVolume(await win.SendLineAsync("vol"));
                case "setTaskbarVolume": return ParseVolume(await win.SendLineAsync("volset " + Num(args, 0)));
                case "toggleTaskbarMute": return ParseVolume(await win.SendLineAsync("volmute"));
                case "toggleVolumePopup": return ToggleVolumePopup();
                case "togglePageMenu": return ToggleMenuPopup();
                case "toggleActivityPopup": return ToggleActivityPopup();
            case "toggleNotifyPopup": return ToggleNotifyPopup();
                case "toggleSchedulePopup": return ToggleSchedulePopup();
                case "openAppPage": return OpenAppPage(Str(args, 0));
                case "openExternalUrl": return ShellOpen(Str(args, 0));
                case "openTaskManager": return ShellOpen("taskmgr");
                case "openBluetoothSettings": return ShellOpen("ms-settings:bluetooth");
                case "btHeadsetStatus": return Native.BtHeadsetStatus(_ctx.Config.BtDeviceName);
                case "toggleBtHeadset": return Native.ToggleBtHeadset(_ctx.Config.BtDeviceName);
                case "btHeadsetMenu": return await BtHeadsetMenu();
                case "showDesktopSubtitle": return await ShowDesktopSubtitle(Str(args, 0));
                case "toggleTouchKeyboard": return ToggleTouchKeyboard();
                case "sleepDisplay": return SleepDisplay();
                case "toggleVirtualTouchpad":
                    return new { success = false, message = "虚拟触摸板还没迁移到 C# 宿主", open = false };
                case "sendVirtualTouchpad":
                    return new { success = false, message = "虚拟触摸板还没迁移到 C# 宿主" };
                case "taskbarAlert": return await ShowTaskbarDialog(Str(args, 0), confirm: false);
                case "taskbarConfirm": return await ShowTaskbarDialog(Str(args, 0), confirm: true);
                case "quitDesktopApp":
                    // 退出不依赖任务栏窗体或托盘；Quit 本身也不会恢复系统任务栏。
                    _ctx.Quit();
                    return new { success = true, message = "" };
                default:
                    throw new Exception("未知方法: " + method);
            }
        }

        // ---------- 快捷方式 ----------

        static string PinnedDir() => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar");

        async Task<object> ListTaskbarShortcuts()
        {
            var dir = PinnedDir();
            var result = await Task.Run(() =>
            {
                var rows = new List<object>();
                if (!Directory.Exists(dir)) return rows;
                var files = Directory.GetFiles(dir, "*.lnk")
                    .OrderBy(f => f, StringComparer.CurrentCulture);
                foreach (var lnk in files)
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    var icon = "";
                    var target = LnkTarget(lnk);
                    foreach (var candidate in LnkIconCandidates(lnk, target))
                    {
                        icon = FileIconDataUrl(candidate);
                        if (icon.Length > 0) break;
                    }
                    rows.Add(new { name, lnkPath = lnk, iconDataUrl = icon, target });
                }
                return rows;
            });
            return result;
        }

        /// <summary>读 .lnk 的目标与图标路径（WScript.Shell，与 Electron shell.readShortcutLink 等价）。</summary>
        static string LnkTarget(string lnkPath)        {
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic wsh = Activator.CreateInstance(t);
                try
                {
                    dynamic lnk = wsh.CreateShortcut(lnkPath);
                    var target = (lnk.TargetPath as string) ?? "";
                    return Environment.ExpandEnvironmentVariables(target);
                }
                finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(wsh); }
            }
            catch { return ""; }
        }

        /// <summary>右键移除固定快捷方式：只允许删 Quick Launch\User Pinned\TaskBar 内的 .lnk。</summary>
        static object RemoveTaskbarShortcut(string lnkPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(lnkPath)) return new { success = false, message = "路径为空" };
                var pinned = Path.GetFullPath(PinnedDir());
                var full = Path.GetFullPath(lnkPath);
                if (!full.StartsWith(pinned, StringComparison.OrdinalIgnoreCase)
                    || !full.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    return new { success = false, message = "只能删除任务栏固定快捷方式" };
                }
                if (!File.Exists(full)) return new { success = true, message = "快捷方式已不存在" };
                File.Delete(full);
                Log.Info("已删除任务栏快捷方式 " + full);
                return new { success = true, message = "" };
            }
            catch (Exception ex)
            {
                return new { success = false, message = ex.Message };
            }
        }

        static IEnumerable<string> LnkIconCandidates(string lnkPath, string target)
        {
            var icon = "";
            try
            {
                var t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic wsh = Activator.CreateInstance(t);
                try
                {
                    dynamic lnk = wsh.CreateShortcut(lnkPath);
                    var raw = (lnk.IconLocation as string) ?? "";
                    icon = Environment.ExpandEnvironmentVariables(raw.Split(',')[0].Trim());
                }
                finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(wsh); }
            }
            catch { }
            if (icon.Length > 0) yield return icon;
            if (target.Length > 0) yield return target;
            yield return lnkPath;
        }

        /// <summary>文件图标 → 32px PNG dataURL（exe 用关联图标，图片直接缩放）。</summary>
        string FileIconDataUrl(string file)
        {
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) return "";
            if (_iconCache.TryGetValue(file, out var cached)) return cached;
            var dataUrl = "";
            try
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                using var ms = new MemoryStream();
                if (ext is ".ico" or ".png" or ".bmp")
                {
                    using var img = Image.FromFile(file);
                    using var bmp = new Bitmap(32, 32);
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(img, 0, 0, 32, 32);
                    }
                    bmp.Save(ms, ImageFormat.Png);
                    dataUrl = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
                }
                else
                {
                    using var icon = Icon.ExtractAssociatedIcon(file);
                    if (icon != null)
                    {
                        using var bmp = new Bitmap(32, 32);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawIcon(icon, new Rectangle(0, 0, 32, 32));
                        }
                        bmp.Save(ms, ImageFormat.Png);
                        dataUrl = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
                    }
                }
            }
            catch { dataUrl = ""; }
            _iconCache[file] = dataUrl;
            return dataUrl;
        }

        // ---------- 窗口列表与切换 ----------

        /// <summary>窗口 id 校验：普通窗 hwnd 是纯数字；浏览器标签页行是 -(hwnd*1000+idx) 负数。</summary>
        static bool IsHwndId(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            var s = id[0] == '-' ? id.Substring(1) : id;
            return s.Length > 0 && s.All(char.IsDigit);
        }

        /// <summary>标签页行（负数 id）解码出真实窗口 hwnd；普通行原样返回。</summary>
        static string ParentHwndOf(string id)
        {
            if (id[0] != '-' || !long.TryParse(id, out var v)) return id;
            return (-v / 1000).ToString();
        }

        async Task<object> ListOpenWindows()
        {
            var line = await _ctx.WindowHelper.SendLineAsync($"apps {Native.CurrentPid}");
            if (string.IsNullOrEmpty(line) || line == "none" || line.StartsWith("err")) return Array.Empty<object>();
            var rows = new List<object>();
            foreach (var row in line.Split('\u001e'))
            {
                var parts = row.Split('\t');
                if (parts.Length < 4 || !long.TryParse(parts[0], out var hwnd)) continue;
                var minimized = parts[1] == "m";
                var exePath = parts[2];
                if (parts.Length >= 6)
                {
                    // 浏览器标签页行：合成负数句柄 | 标记 | exe | 图标b64 | 是否选中页 | 标题
                    var icon = parts[3].Length > 0 ? "data:image/png;base64," + parts[3] : FileIconDataUrl(exePath);
                    var title = string.Join("\t", parts, 5, parts.Length - 5);
                    var active = !minimized && parts[4] == "1" && _ctx.LastExternalForegroundHwnd == ParentHwndOf(parts[0]);
                    rows.Add(new { hwnd = hwnd.ToString(), title, minimized, active, exePath, iconDataUrl = icon });
                    continue;
                }
                var wtitle = string.Join("\t", parts, 3, parts.Length - 3);
                var wicon = FileIconDataUrl(exePath);
                var wactive = !minimized && _ctx.LastExternalForegroundHwnd == hwnd.ToString();
                rows.Add(new { hwnd = hwnd.ToString(), title = wtitle, minimized, active = wactive, exePath, iconDataUrl = wicon });
            }
            return rows;
        }

        async Task<object> ToggleOpenWindow(string hwnd)
        {
            if (!IsHwndId(hwnd))
                return new { success = false, message = "窗口无效" };
            var line = await _ctx.WindowHelper.SendLineAsync("apps " + Native.CurrentPid);
            if (string.IsNullOrEmpty(line) || line == "none" || line.StartsWith("err"))
                return new { success = false, message = "窗口已关闭" };
            string flag = null, sel = "0";
            foreach (var row in line.Split('\u001e'))
            {
                var parts = row.Split('\t');
                if (parts.Length >= 2 && parts[0] == hwnd) { flag = parts[1]; if (parts.Length >= 6) sel = parts[4]; break; }
            }
            if (flag == null) return new { success = false, message = "窗口已关闭" };
            _ctx.SuppressForegroundTracking = true;
            try
            {
                // 标签页行：只有「窗口已在前台且点的就是当前选中页」才最小化，点别的页走 act 切页
                var front = flag == "v" && _ctx.LastExternalForegroundHwnd == ParentHwndOf(hwnd)
                    && (hwnd[0] != '-' || sel == "1");
                var cmd = front ? "min " + hwnd : "act " + hwnd;
                var reply = await _ctx.WindowHelper.SendLineAsync(cmd);
                if (reply != "ok") return new { success = false, message = string.IsNullOrEmpty(reply) ? "切换窗口失败" : reply };
                return new { success = true, message = "" };
            }
            finally { _ctx.SuppressForegroundTracking = false; }
        }

        /// <summary>右键关闭窗口：发 WM_CLOSE，程序走正常退出流程（可能弹保存确认）。</summary>
        async Task<object> CloseOpenWindow(string hwnd)
        {
            if (!IsHwndId(hwnd))
                return new { success = false, message = "窗口无效" };
            var reply = await _ctx.WindowHelper.SendLineAsync("close " + hwnd);
            if (reply != "ok")
                return new { success = false, message = reply == "err no window" ? "窗口已关闭" : string.IsNullOrEmpty(reply) ? "关闭窗口失败" : reply };
            return new { success = true, message = "" };
        }

        /// <summary>窗口按钮右键菜单：原生弹「固定在任务栏 / 打开新窗口 / 关闭窗口」，返回用户选的动作（取消为空串）。
        /// canPin=false 时「固定在任务栏」「打开新窗口」置灰（窗口没有可固定的 exe 路径）。
        /// pinned=true 时首项变「取消固定」（action=unpin，删 lnk 不需要 exe 路径，不看 canPin）。菜单出现在鼠标位置。</summary>
        Task<object> OpenWindowMenu(bool canPin, bool pinned)
        {
            if (_ctx.Bar == null || _ctx.Bar.IsDisposed)
                return Task.FromResult<object>(new { success = false, message = "没有任务栏窗体", action = "" });
            var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginOnUi(_ctx.Bar, () =>
            {
                ContextMenuStrip menu = null;
                try
                {
                    var chosen = "";
                    menu = new ContextMenuStrip();
                    var pinItem = menu.Items.Add(pinned ? "取消固定" : "固定在任务栏", null, (s, e) => chosen = pinned ? "unpin" : "pin");
                    pinItem.Enabled = canPin || pinned;
                    var newItem = menu.Items.Add("打开新窗口", null, (s, e) => chosen = "new");
                    newItem.Enabled = canPin;
                    menu.Items.Add("关闭窗口", null, (s, e) => chosen = "close");
                    menu.Closed += (s, e) =>
                    {
                        try { tcs.TrySetResult(new { success = true, message = "", action = chosen }); }
                        // 菜单关闭后 ModalMenuFilter 处理激活变化还会碰它，立刻 Dispose 会抛
                        // ObjectDisposedException 把进程带走（2026-11-09 实测）。延一轮消息泵再释放。
                        finally { _ctx.Bar?.BeginInvoke((Action)(() => { try { menu.Dispose(); } catch { } })); }
                    };
                    // 无参 Show() 落在屏幕左上角，必须显式给鼠标位置（2026-11-09 实测）
                    menu.Show(Cursor.Position);
                }
                catch (Exception ex)
                {
                    Log.Warn("窗口菜单失败", ex);
                    menu?.Dispose();
                    tcs.TrySetResult(new { success = false, message = ex.Message, action = "" });
                }
            });
            return tcs.Task;
        }

        /// <summary>把窗口的 exe 固定到任务栏快捷方式区：在 Quick Launch\User Pinned\TaskBar 建 .lnk。
        /// 已有指向同一 exe 的快捷方式时不重复建。</summary>
        /// <summary>蓝牙键菜单：列出全部配对设备（已连的打勾），点哪台切哪台的连/断，选完才返回。</summary>
        Task<object> BtHeadsetMenu()
        {
            if (_ctx.Bar == null || _ctx.Bar.IsDisposed)
                return Task.FromResult<object>(new { success = false });
            var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginOnUi(_ctx.Bar, () =>
            {
                ContextMenuStrip menu = null;
                try
                {
                    ulong sel = 0;
                    var devices = Native.ListBtDevices();
                    menu = new ContextMenuStrip();
                    if (devices.Count == 0) { var none = menu.Items.Add("（没有配对设备）"); none.Enabled = false; }
                    foreach (var d in devices)
                    {
                        var dd = d;
                        var item = (ToolStripMenuItem)menu.Items.Add(dd.Name + (dd.Connected ? "（已连接）" : ""));
                        item.Checked = dd.Connected;
                        item.Click += (s, e) => sel = dd.Addr;
                    }
                    menu.Closed += (s, e) =>
                    {
                        try
                        {
                            if (sel != 0) { try { Native.ToggleBtDevice(sel); } catch { } }
                            tcs.TrySetResult(new { success = true });
                        }
                        finally { _ctx.Bar?.BeginInvoke((Action)(() => { try { menu.Dispose(); } catch { } })); }
                    };
                    menu.Show(Cursor.Position);
                }
                catch (Exception ex)
                {
                    Log.Warn("蓝牙菜单失败", ex);
                    menu?.Dispose();
                    tcs.TrySetResult(new { success = false, message = ex.Message });
                }
            });
            return tcs.Task;
        }

        /// <summary>按 exe 路径启动一个新实例（窗口菜单「打开新窗口」）。路径合法性由 ShellOpen 兜。</summary>
        static object LaunchExePath(string exePath)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return new { success = false, message = "没有可启动的程序路径" };
            return ShellOpen(exePath);
        }

        static object PinTaskbarShortcut(string exePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    return new { success = false, message = "找不到这个窗口的程序文件" };
                var dir = PinnedDir();
                Directory.CreateDirectory(dir);
                foreach (var existing in Directory.GetFiles(dir, "*.lnk"))
                {
                    if (LnkTarget(existing).Equals(exePath, StringComparison.OrdinalIgnoreCase))
                        return new { success = false, message = Path.GetFileNameWithoutExtension(existing) + " 已经固定过了" };
                }
                var name = Path.GetFileNameWithoutExtension(exePath);
                var lnkPath = Path.Combine(dir, name + ".lnk");
                var t = Type.GetTypeFromProgID("WScript.Shell");
                dynamic wsh = Activator.CreateInstance(t);
                try
                {
                    dynamic lnk = wsh.CreateShortcut(lnkPath);
                    lnk.TargetPath = exePath;
                    lnk.Save();
                }
                finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(wsh); }
                Log.Info("已固定任务栏快捷方式 " + lnkPath);
                return new { success = true, message = "" };
            }
            catch (Exception ex)
            {
                return new { success = false, message = ex.Message };
            }
        }

        // ---------- 托盘图标 ----------

        /// <summary>条当前形态：strip = 原生托盘条带正露着（条在主屏且 trayStripPx>0），
        /// 页面据此藏自己的假托盘图标和时钟，免得和真条带重复。</summary>
        object BarInfo()
        {
            var strip = _ctx.Config.TrayStripPx > 0
                && _ctx.BarTargetScreenBounds() == Native.PrimaryScreenBounds();
            return new { success = true, strip };
        }

        async Task<object> ListTrayIcons()
        {
            var line = await _ctx.WindowHelper.SendLineAsync("nicons");
            if (string.IsNullOrEmpty(line) || line == "none" || line.StartsWith("err")) return Array.Empty<object>();
            var rows = new List<object>();
            foreach (var row in line.Split('\u001e'))
            {
                var parts = row.Split('\t');
                if (parts.Length < 2 || !parts[0].All(char.IsDigit)) continue;
                if (parts[1]?.IndexOf("onedrive", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                var name = string.IsNullOrEmpty(parts[1]) ? "托盘" : parts[1];
                var b64 = parts.Length >= 3 ? parts[2] : "";
                rows.Add(new
                {
                    id = parts[0],
                    name,
                    iconDataUrl = string.IsNullOrEmpty(b64) ? "" : "data:image/png;base64," + b64,
                });
            }
            return rows;
        }

        async Task<object> ClickTrayIcon(string id)
        {
            if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit))
                return new { success = false, message = "托盘图标无效" };
            var line = await _ctx.WindowHelper.SendLineAsync("nclick " + id);
            if (line != "ok") return new { success = false, message = line == null || line.Length == 0 ? "打不开托盘图标" : line };
            return new { success = true, message = "" };
        }

        /// <summary>托盘图标右键菜单：原生弹「打开 / 关闭应用」，返回用户选的动作（取消为空串）。
        /// 菜单出现在鼠标位置；选完或点掉后 promise 才返回。</summary>
        Task<object> TrayIconMenu()
        {
            if (_ctx.Bar == null || _ctx.Bar.IsDisposed)
                return Task.FromResult<object>(new { success = false, message = "没有任务栏窗体", action = "" });
            var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginOnUi(_ctx.Bar, () =>
            {
                ContextMenuStrip menu = null;
                try
                {
                    var chosen = "";
                    menu = new ContextMenuStrip();
                    menu.Items.Add("打开", null, (s, e) => chosen = "open");
                    menu.Items.Add("关闭应用", null, (s, e) => chosen = "close");
                    menu.Closed += (s, e) =>
                    {
                        try { tcs.TrySetResult(new { success = true, message = "", action = chosen }); }
                        // 同 OpenWindowMenu：立刻 Dispose 会让 ModalMenuFilter 的激活处理崩进程，延一轮再释放
                        finally { _ctx.Bar?.BeginInvoke((Action)(() => { try { menu.Dispose(); } catch { } })); }
                    };
                    menu.Show(Cursor.Position);
                }
                catch (Exception ex)
                {
                    Log.Warn("托盘菜单失败", ex);
                    menu?.Dispose();
                    tcs.TrySetResult(new { success = false, message = ex.Message, action = "" });
                }
            });
            return tcs.Task;
        }

        /// <summary>右键「关闭应用」：结束该托盘图标对应 exe 的全部进程
        ///（helper 先对有主窗口的进程发 WM_CLOSE 宽限，没退的再强杀）。</summary>
        async Task<object> CloseTrayApp(string id)
        {
            if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit))
                return new { success = false, message = "托盘图标无效" };
            var line = await _ctx.WindowHelper.SendLineAsync("nkill " + id);
            if (line == null || line.StartsWith("err"))
                return new { success = false, message = line == null || line.Length == 0 ? "关闭失败" : line };
            return new { success = true, message = "" };
        }

        // ---------- 电量 / 音量 ----------

        async Task<object> GetBattery()
        {
            var line = await _ctx.WindowHelper.SendLineAsync("battery");
            var parts = (line ?? "").Trim().Split(' ');
            if (parts.Length < 3 || !int.TryParse(parts[0], out var percent)) return null;
            return new { percent, charging = parts[1] == "1", ac = parts[2] == "1" };
        }

        static object ParseVolume(string line)
        {
            var parts = (line ?? "").Trim().Split(' ');
            if (parts.Length < 2 || parts[0] == "none" || parts[0] == "err") return null;
            if (!int.TryParse(parts[0], out var percent) || percent < 0 || percent > 100) return null;
            return new { percent, muted = parts[1] == "1" };
        }

        // ---------- 弹窗 / 打开页面 ----------

        object ToggleVolumePopup()
        {
            BeginOnUi(_ctx.Bar, () =>
            {
                if (_volumePopup != null && !_volumePopup.IsDisposed)
                {
                    _volumePopup.Close();
                    _volumePopup = null;
                    return;
                }
                _volumePopup = new VolumePopupForm(_ctx);
                _volumePopup.Closed += (s, e) => _volumePopup = null;
                _volumePopup.Show();
            });
            return new { success = true, message = "" };
        }

        object ToggleMenuPopup()
        {
            BeginOnUi(_ctx.Bar, () =>
            {
                if (_menuPopup != null && !_menuPopup.IsDisposed)
                {
                    _menuPopup.Close();
                    _menuPopup = null;
                    return;
                }
                _menuPopup = new MenuPopupForm(_ctx);
                _menuPopup.Closed += (s, e) => _menuPopup = null;
                _menuPopup.Show();
            });
            return new { success = true, message = "" };
        }

        object ToggleNotifyPopup()
        {
            BeginOnUi(_ctx.Bar, () =>
            {
                if (_notifyPopup != null && !_notifyPopup.IsDisposed)
                {
                    _notifyPopup.Close();
                    _notifyPopup = null;
                    return;
                }
                _notifyPopup = new NotifyPopupForm(_ctx);
                _notifyPopup.Closed += (s, e) => _notifyPopup = null;
                _notifyPopup.Show();
            });
            return new { success = true, message = "" };
        }

        object ToggleSchedulePopup()
        {
            BeginOnUi(_ctx.Bar, () =>
            {
                if (_schedulePopup != null && !_schedulePopup.IsDisposed)
                {
                    _schedulePopup.Close();
                    _schedulePopup = null;
                    return;
                }
                _schedulePopup = new SchedulePopupForm(_ctx);
                _schedulePopup.Closed += (s, e) => _schedulePopup = null;
                _schedulePopup.Show();
            });
            return new { success = true, message = "" };
        }

        object ToggleActivityPopup()
        {
            BeginOnUi(_ctx.Bar, () =>
            {
                if (_activityPopup != null && !_activityPopup.IsDisposed)
                {
                    _activityPopup.Close();
                    _activityPopup = null;
                    return;
                }
                _activityPopup = new ActivityPopupForm(_ctx);
                _activityPopup.Closed += (s, e) => _activityPopup = null;
                _activityPopup.Show();
            });
            return new { success = true, message = "" };
        }

        object OpenAppPage(string tab)
        {
            var query = new Uri(_ctx.Config.Url).Query; // "?shell=taskbar"
            var basePart = _ctx.Config.Url.Substring(0, _ctx.Config.Url.Length - query.Length);
            var url = string.IsNullOrEmpty(tab) ? basePart : basePart + "?initialTab=" + Uri.EscapeDataString(tab);
            return ShellOpen(url);
        }

        /// <summary>用系统默认处理方式打开目标。http/https 会交给默认浏览器，不进 WebView。</summary>
        public static object ShellOpen(string target)
        {
            if (!TryShellOpen(target, out var error))
                return new { success = false, message = error };
            return new { success = true, message = "" };
        }

        public static bool TryShellOpen(string target, out string error)
        {
            error = "";
            try
            {
                if (string.IsNullOrWhiteSpace(target))
                {
                    error = "目标为空";
                    return false;
                }
                Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // ---------- 桌面字幕（python 常驻进程，TCP 8795） ----------

        async Task<object> ShowDesktopSubtitle(string text)
        {
            var body = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\s+", " ").Trim();
            if (body.Length == 0) return new { success = false, message = "字幕内容为空" };
            if (await PushSubtitle(body)) return new { success = true, message = "" };
            var preview = body.Length > 1500 ? body.Substring(0, 1500) + "…" : body;
            var err = LaunchSubtitle(preview);
            if (err != null) return new { success = false, message = err };
            return new { success = true, message = "" };
        }

        static async Task<bool> PushSubtitle(string text)
        {
            try
            {
                using var client = new TcpClient();
                var connect = client.ConnectAsync("127.0.0.1", 8795);
                if (await Task.WhenAny(connect, Task.Delay(1000)) != connect) return false;
                using var stream = client.GetStream();
                var bytes = Encoding.UTF8.GetBytes(text);
                await stream.WriteAsync(bytes, 0, bytes.Length);
                return true;
            }
            catch { return false; }
        }

        static string LaunchSubtitle(string text)
        {
            var script = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, AppContext.Current.Config.SubtitleScript));
            if (!File.Exists(script)) return "找不到字幕脚本：" + script;
            foreach (var exe in new[] { "pythonw", "pyw", "python" })
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = "\"" + script + "\" \"" + text + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    Process.Start(psi);
                    return null;
                }
                catch { /* 换下一个解释器 */ }
            }
            return "找不到可用的 Python 解释器";
        }

        /// <summary>原生小弹窗（替代 window.confirm——WebView2 的脚本对话框会被全屏窗口挡住）。
        /// 在 UI 线程 ShowDialog，用户点按钮后把选择回给页面。</summary>
        Task<object> ShowTaskbarDialog(string message, bool confirm)
        {
            if (_ctx.Bar == null || _ctx.Bar.IsDisposed)
                return Task.FromResult<object>(new { success = false, ok = false, message = "没有任务栏窗体" });
            var tcs = new System.Threading.Tasks.TaskCompletionSource<object>(
                System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            BeginOnUi(_ctx.Bar, () =>
            {
                try
                {
                    using var form = new TaskbarDialogForm(message, confirm, _ctx.BarPhysicalHeight(), _ctx.BarTargetScreenBounds());
                    var dr = form.ShowDialog(_ctx.Bar);
                    tcs.TrySetResult(new { success = true, ok = dr == DialogResult.OK, message = "" });
                }
                catch (Exception ex)
                {
                    Log.Warn("弹窗失败", ex);
                    tcs.TrySetResult(new { success = false, ok = false, message = ex.Message });
                }
            });
            return tcs.Task;
        }

        // ---------- 触摸键盘 ----------

        static object ToggleTouchKeyboard()
        {
            try
            {
                Native.ToggleTouchKeyboard();
                return new { success = true, message = "" };
            }
            catch (Exception ex)
            {
                return new { success = false, message = "唤起虚拟键盘失败: " + ex.Message };
            }
        }

        // ---------- 一键熄屏（关显示器 + 保持到真实输入，见 ScreenOffKeeper） ----------

        static object SleepDisplay()
        {
            try
            {
                ScreenOffKeeper.Start(AppContext.Current.Config.ScreenOffLock);
                return new { success = true, message = "" };
            }
            catch (Exception ex)
            {
                return new { success = false, message = "熄屏失败: " + ex.Message };
            }
        }
    }
}
