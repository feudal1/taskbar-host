# AGENTS.md — taskbar-host

- 仓库职责：C# WinForms + WebView2 桌面任务栏宿主，页面是 ts-assistant 的 `http://localhost:5173/?shell=taskbar`
  （`src/DesktopTaskbar.tsx`），原生能力（隐藏系统任务栏/工作区、窗口列表、托盘、音量、电量）走 `helpers/*.ps1`。
- **`extract-helpers.mjs` 已不能直接跑**：helpers 下的 ps1 领先 ts-assistant `electron/main.ts`
  （2026-11-09 的 TrayToolbarDblClick / NotifyExeOf / nkill / FindExeWindow 改进只进了 ps1，没回写 main.ts），
  regen 会把这些弄丢。改窗口/托盘行为直接改 `helpers/*.ps1`，同步把同样改动写进 main.ts 里对应字符串。
- 构建：`node build.mjs`（Roslyn csc + WebView2 net462 DLL 首次自动下载到 `tools/`，无需 dotnet SDK）。
  产物 `TaskbarHost.exe` 已 gitignore，**改完源码必须重新 build，开机脚本只认编译好的 exe**。
- 配置 `taskbar-host.json`（exe 旁边，gitignore；样例 `taskbar-host.example.json`）：
  - `mode`：`bar`（默认，2026-11-02 恢复）= 显示任务栏条 + 托盘；`launcher` = 10-04 的行为，只用默认浏览器开一次主页，不显示条。
  - `takeOverSystemTaskbar`：`true`（默认）隐藏 Windows 原生任务栏并缩工作区，退出（托盘「退出」/条上「退出」）恢复；`false` 只显示我们的条，底部会和系统任务栏重叠。
- 开机：由 ts-assistant `start-on-boot.ps1` 的 `Start-TaskbarHost` 在 5173 就绪后拉起（exe 不存在 → 记 boot-status.log 跳过；已在跑 → 跳过）。单实例靠 `Program.cs` 的 Mutex。
- 日志 `%APPDATA%\work-project-flow\taskbar-host.log`（启动模式、助手进程、接管工作区）。
- 条上「AI陪玩 开/关」+「AI看摄像头」倒计时是 ts-assistant 页面的事（`GameBuddyBadges`，读 chat-proxy `/api/game-buddy/idle-cam`），本仓库不参与。
- 截图自检坑：非 DPI 感知进程里 `CopyFromScreen` 抓的是物理屏左上角一块（本机 2560×1440 → 只抓到 1707×960），看不到底部的条；要先 `SetProcessDPIAware()`。远程桌面**断开**时截屏直接失败（句柄无效），`query session` 看状态。
- 远程桌面换分辨率（用户从不同设备远控，2560×1440 / 1920×1080 / 断开时虚拟屏 3096×2064@250% 来回变）：
  `SystemEvents.DisplaySettingsChanged` / `SessionSwitch`(RemoteConnect/ConsoleConnect/Unlock) → 800ms 去抖 → `TaskbarForm.Relayout()` 按当前主屏重摆 + `NativeTaskbar.RetakeOver()` 补藏原生任务栏（5s 节流但命中不丢，排队补跑——直接丢会把「回主屏」的恢复吞掉，托盘条带留在隐藏态）；另有 5s 巡检（`_keepVisibleTimer`）条不在应在的位置就拉回。屏幕尺寸用 `Native.PrimaryScreenBounds()`（GetSystemMetrics），别用 `Screen.PrimaryScreen`（有缓存）。
- 游戏/全屏挪副屏（2026-11-03，`fullscreenToSecondary` 默认开）：`_gameWatch` 每秒轮询两个信号，任一命中翻转 → 条挪副屏（`BarTargetScreenBounds()`：`ScreenBounds()` 实时枚举取第一块非主屏，没有副屏留主屏），全退 → 回主屏。① 游戏进程在跑：`gameProcesses` 名单（默认 GTA5（传承版）/GTA5_Enhanced/FiveM/left4dead2/MonsterHunterWorld，exe 名大小写不敏感，窗口化/切出桌面也算，空数组=关掉这条路）；② 前台全屏：`Native.ForegroundFullscreenOnPrimary()` 纯 P/Invoke（前台 rect 盖满主屏 = 游戏/全屏视频；Progman/WorkerW/Shell_TrayWnd、自己进程、cloaked UWP 不算；最大化窗口因工作区离底 48px 天然不误判；进程命中时不再问全屏；**需连续命中 3 秒才翻转**——截图遮罩（Snipping）这类一闪而过的全屏不挪条，2026-11-10 实测它会 1-2 秒内把条搬个来回并把原生任务栏 hide/show 折腾一遍）。音量/菜单/活跃度三个弹窗构造时按 `BarTargetScreenBounds()` 定位，跟着条所在屏走。远控全屏/全屏视频也会触发，属预期。
- 工作区：助手 `setworkarea`（SPIF_SENDCHANGE）回 ok 但会被原生任务栏 appbar 的 48 保留区立刻盖回，实际工作区 = 原生默认（最大化窗口离底 48，我们 40 高的条放得下）。**别加工作区自愈巡检**——争不过系统，只会每轮刷日志（2026-11-02 试过已删）。
- 退出恢复工作区：接管时记原生工作区相对屏幕四边的缩进，退出时套到**当前**屏幕（换过分辨率也对）；启动时标记文件 `native-taskbar-hidden.txt` 还在 = 上一个实例没恢复就被杀，存底不可信，底边按 Win11 默认 48。改代码要重新 build 时先停掉在跑的实例（DLL 被锁），可先用临时 `-out` 跑一遍 csc 确认能编译再停。
- ContextMenuStrip 右键菜单两个坑（2026-11-09 实测）：① `menu.Closed` 里立刻 `Dispose()` 会崩进程——
  ModalMenuFilter 在随后的激活变化处理里还会碰它，ObjectDisposedException 直接带走进程；延一轮消息泵
  `Bar.BeginInvoke(() => menu.Dispose())` 再释放。② 无参 `menu.Show()` 落在屏幕左上角，必须 `menu.Show(Cursor.Position)`。
- 一键熄屏（2026-11-04 重做）：`Native.TurnOffMonitors()` 广播 `SC_MONITORPOWER` 只灭一次，应用重新点亮或周期性合成输入（手柄摇杆漂移等）会把屏再亮。所以 `Bridge.SleepDisplay` 灭屏后起一个保持巡检（`screenOffEnforceSeconds`，默认 300s）：每秒查 `GetLastInputInfo`，**空闲毫秒 + 熄屏时基线 < 已流逝时间 = 出现过新输入（用户回来了）→ 立刻停手**；否则把再亮的屏按回去，到点停。合成输入没法和真人区分，息屏时别开会注入输入的东西。`screenOffLock`（默认 false）熄屏同时 `LockWorkStation`；旧的「广播启动屏保」已删——没配屏保是无效动作，配了反而会启动屏保把刚灭的屏点亮。
