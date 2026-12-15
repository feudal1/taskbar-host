# AGENTS.md — taskbar-host

- 仓库职责：C# WinForms + WebView2 桌面任务栏宿主，页面是 ts-assistant 的 `http://localhost:5173/?shell=taskbar`
  （`src/DesktopTaskbar.tsx`），原生能力（隐藏系统任务栏/工作区、窗口列表、托盘、音量、电量）走 `helpers/*.ps1`。
- 浏览器按标签页展开（2026-11-20 加，**2026-11-23 默认关闭**：用户要求不拆，一个窗口一个按钮；`win-window-helper.ps1` 里 `ExpandBrowserTabs` 常量改 true 即恢复，main.ts 内嵌副本同步）：Chromium 系（Edge/Chrome/Brave/Opera/Vivaldi）窗在 `apps` 里展开成每标签一行——合成负数句柄 `-(hwnd*1000+idx)`，行字段 6 个（句柄/标记/exe/图标b64/是否选中页/标题，老行 4 个），Bridge 按字段数分流；act=min+选页（UIA SelectionItem）、close=Invoke 标签自带关闭按钮（固定标签无关闭钮时选中后 Ctrl+W）、min/alive 解回真实窗。favicon = 按标签 BoundingRectangle `CopyFromScreen` 裁图标区（普通标签在左 ~0.45h、窄固定标签居中），抓前有 WindowFromPoint 遮挡检查——窗被盖住/最小化抓不到就回落 exe 图标，**只缓存成功抓到的**（缓存空结果会永久黑掉）。标签名尾巴的 Edge 状态链（` - 已固定 - 睡眠 - 内存使用率 - xx MB`）用正则截掉。UIA `FindAll(TabItem)` 会把**网页 DOM 里的 TabItem** 也抓回来（新标签页频道切换、B 站分 P 等页面内标签 → 条上冒一堆假按钮，2026-11-21 修）：`InPageDom` 沿祖先链查 `ControlType.Document`，在页面内容里的剔除，只留浏览器标签条上的页（页面 TabItem 也带 IsSelected，不过滤会同时多个 sel=1 打乱 active 判定）。**ps1 无 BOM 会被 PowerShell 按 ANSI(GBK) 读，C# 源码里的 CJK 字面量全部乱码——正则/字符串里的中文一律写 `\uXXXX` 转义**（编译期转义是 ASCII 不受影响）；另外 helper stdout 是 UTF8，客户端用 GBK 读会把 `0x1E` 行分隔符当尾随字节吞掉（Bridge 用 UTF8Encoding 无此坑）。
- **弹窗黑窗根因与防线（2026-11-27）**：远控/分辨率切换后，主条所属 WebView2 浏览器进程组的跨进程 COM 通道会坏，
  之后新建弹窗 webview 初始化必败 `RPC_E_DISCONNECTED`（日志连刷），且**不会自愈**（实测连坏 10+ 分钟）；
  但全新进程同会话建 webview 正常。防线三层：① 弹窗用独立用户数据目录 `TaskbarHostWebView2Popups`（独立浏览器进程组，
  不受主条那组牵连；代价是 localStorage/缓存与主条不共享，弹窗页都走 chat-proxy 接口不依赖）；② 初始化失败的重试是
  **全量重试**——旧控件 Dispose 重建 + 新 environment 重跑 Ensure（旧版重试只 `Navigate`，WebView 为 null 等于没重试，
  弹窗永久黑窗）；③ `WebView2InitGuard`：弹窗初始化连续失败 3 次自动重启进程（cmd 延时 5s 拉起新实例再 Quit；
  10 分钟最多一次防循环；主条失败不计——主条失败多半是没运行时，重启无用还循环）。配套：单实例 mutex 改为
  `WaitOne(60s)` 排队而不是直接退，否则重启时旧实例清理慢一拍新实例直接退出、任务栏就没了。
- **`extract-helpers.mjs` 已不能直接跑**：helpers 下的 ps1 领先 ts-assistant `electron/main.ts`
  （2026-11-09 的 TrayToolbarDblClick / NotifyExeOf / nkill / FindExeWindow 改进只进了 ps1，没回写 main.ts），
  regen 会把这些弄丢。改窗口/托盘行为直接改 `helpers/*.ps1`，同步把同样改动写进 main.ts 里对应字符串。
- 构建：`node build.mjs`（Roslyn csc + WebView2 net462 DLL 首次自动下载到 `tools/`，无需 dotnet SDK）。
  产物 `TaskbarHost.exe` 已 gitignore，**改完源码必须重新 build，开机脚本只认编译好的 exe**。
- **工作区完整性标签坑（2026-12-15）**：DSH/Codex 沙箱可能在 `E:\code` 留下 `Low Mandatory Label`（`icacls E:\code` 可见；`icacls E:\code /setintegritylevel ...` 设置后会影响整棵子树）。从被标低的工作区启动的 exe 会被 Windows 降级运行（High 父进程起 Low/Medium 标签的 exe → 进程就是 Low/Medium），低完整性进程写不了 `%APPDATA%`/`%LOCALAPPDATA%`：`Log.Write` 的异常被 catch 吞掉（日志停更、连启动行都没有）、WebView2 控制器创建 `E_ACCESSDENIED` 初始化失败 → **条在（或被全屏遮住）但没有任何按钮**；修法 `icacls E:\code /setintegritylevel (OI)(CI)High` / 清标签（清后可按父进程 High 运行）。`restart-taskbar-host.ps1` 和 ts-assistant `start-on-boot.ps1` 的 `Start-TaskbarHost` 启动前都会 `icacls TaskbarHost.exe /setintegritylevel High` 兜底，防再次复发；清标签后高频启动注意 `icacls` 递归大目录会阻塞约 2 分钟。
- 配置 `taskbar-host.json`（exe 旁边，gitignore；样例 `taskbar-host.example.json`）：
  - `mode`：`bar`（默认，2026-11-02 恢复）= 显示任务栏条 + 托盘；`launcher` = 10-04 的行为，只用默认浏览器开一次主页，不显示条。
  - `takeOverSystemTaskbar`：`true`（默认）隐藏 Windows 原生任务栏并缩工作区，退出（托盘「退出」/条上「退出」）恢复；`false` 只显示我们的条，底部会和系统任务栏重叠。
- 开机：由 ts-assistant `start-on-boot.ps1` 的 `Start-TaskbarHost` 在 5173 就绪后拉起（exe 不存在 → 记 boot-status.log 跳过；已在跑 → 跳过）。单实例靠 `Program.cs` 的 Mutex。
- 日志 `%APPDATA%\work-project-flow\taskbar-host.log`（启动模式、助手进程、接管工作区）。
- 条上「AI陪玩 开/关」+「AI看摄像头」倒计时是 ts-assistant 页面的事（`GameBuddyBadges`，读 chat-proxy `/api/game-buddy/idle-cam`），本仓库不参与。
- 条上「内存占用」徽章（2026-11-25）：页面 5s 轮询 `getTaskbarMemory` → Bridge 走 `Native.MemoryStatus()`（GlobalMemoryStatusEx，本地直读不占 helper 管道），返回 `dwMemoryLoad` 百分比 + used/total GB；≥85% 橙色。同类本地指标照此加，别塞 helper FIFO。
- 条上「虚拟键盘」（2026-11-29 放大）：用户嫌 Windows 触摸键盘太小，`toggleTouchKeyboard` 首选 `osk.exe` 屏幕键盘；已开且可见时再点关闭，最小化/未开时恢复并按主屏约 84% 宽、44% 高摆到底部。`ITipInvocation` 只作 osk 启动失败兜底；系统触摸键盘缩放本机已设 `HKCU\Software\Microsoft\TabletTip\1.7\UserKeyboardScalingFactor=160`。
- 截图自检坑：非 DPI 感知进程里 `CopyFromScreen` 抓的是物理屏左上角一块（本机 2560×1440 → 只抓到 1707×960），看不到底部的条；要先 `SetProcessDPIAware()`。远程桌面**断开**时截屏直接失败（句柄无效），`query session` 看状态。
- 远程桌面换分辨率（用户从不同设备远控，2560×1440 / 1920×1080 / 断开时虚拟屏 3096×2064@250% 来回变）：
  `SystemEvents.DisplaySettingsChanged` / `SessionSwitch`(RemoteConnect/ConsoleConnect/Unlock) → 800ms 去抖 → `TaskbarForm.Relayout()` 按当前主屏重摆 + `NativeTaskbar.RetakeOver()` 补藏原生任务栏（5s 节流但命中不丢，排队补跑——直接丢会把「回主屏」的恢复吞掉，托盘条带留在隐藏态）；另有 5s 巡检（`_keepVisibleTimer`）条不在应在的位置就拉回。屏幕尺寸用 `Native.PrimaryScreenBounds()`（GetSystemMetrics），别用 `Screen.PrimaryScreen`（有缓存）。
  DPI 也不能用 `Graphics.FromHwnd(0)`：Windows App/远控切会话后它可能还拿旧系统缩放（2026-11-29 实测 250% 会话被算成 150%，条只有 72px 而页面按钮仍按 250% 画，按钮撑满/超高）。条高用 `Native.ScaleForBounds(BarTargetScreenBounds())` 按目标显示器 `GetDpiForMonitor` 现值算；`TaskbarForm.Relayout()` 同时 `SyncWebViewRasterScale()`（反射拿 WinForms 私有 `_coreWebView2Controller`，关自动监测、显式设 `RasterizationScale` + `NotifyParentWindowPositionChanged`），因为 WebView2 在 RDP/Windows App DPI 切换后自动缩放检测不可靠。
- 游戏/全屏挪副屏（2026-11-03，`fullscreenToSecondary` 默认开；2026-11-11 改判定）：`_gameWatch` 每秒轮询两个信号，任一命中翻转 → 条挪副屏（`BarTargetScreenBounds()`：取第一块**没被全屏盖住**的非主屏；全被盖住 → `_barSuppressed` 条整体隐藏，原生副屏任务栏一并藏），全退 → 回主屏。① 游戏进程在跑：`gameProcesses` 名单（默认 GTA5（传承版）/GTA5_Enhanced/FiveM/left4dead2/MonsterHunterWorld，exe 名大小写不敏感，窗口化/切出桌面也算，空数组=关掉这条路）；② 全屏：`Native.FullscreenWindowOnPrimary()` = 主屏 Z 序最靠前的正经窗铺满整屏且无 WS_CAPTION（**不看前台**——去副屏点窗不会把条弹回主屏盖视频；最大化窗盖满屏也不算，Edge 全屏视频无标题栏但带 WS_MAXIMIZE，按标题栏区分）。进/出都要连续 3 秒命中/未命中才翻转（截屏遮罩、播放器 OSD 一闪不挪条）。
  「铺满」是 **≈等于单屏边界（±8px）不是「包含屏」**（2026-11-13）：QQ 截图遮罩是一窗横跨全部屏（0,0-4480,1440），按包含判会把条挪副屏再弹回、还把条顶到遮罩上吃掉底条选区。另 `fullscreenIgnoreProcesses` 名单（默认 QQ/TIM/WeChat/Weixin/Snipaste，exe 名）里的窗铺满单屏也不算——单屏上遮罩恰好等于屏只能靠 exe 名认；命中的窗跳过继续枚举，遮罩下压着全屏视频仍能认出。副作用：名单内进程真全屏（如 QQ 里看视频全屏）不挪条。音量/菜单/活跃度三个弹窗构造时按 `BarTargetScreenBounds()` 定位，跟着条所在屏走。远控全屏/全屏视频也会触发，属预期。
- 藏原生任务栏的顺序坑（2026-11-11）：`setworkarea` 的 WM_SETTINGCHANGE 广播会让 explorer 把**副屏任务栏**请回来——`RetakeOverAsync`/`TakeOver` 必须先 ApplyCustomWorkArea 再 ApplyStripOrHide，并在 ~1.2s 后补一发 ApplyStripOrHide 挡异步回弹，否则副屏原生条带会压在我们的条上面。
- 工作区：助手 `setworkarea`（SPIF_SENDCHANGE）回 ok 但会被原生任务栏 appbar 的 48 保留区立刻盖回，实际工作区 = 原生默认（最大化窗口离底 48，我们 40 高的条放得下）。**别加工作区自愈巡检**——争不过系统，只会每轮刷日志（2026-11-02 试过已删）。
- 退出恢复工作区：接管时记原生工作区相对屏幕四边的缩进，退出时套到**当前**屏幕（换过分辨率也对）；启动时标记文件 `native-taskbar-hidden.txt` 还在 = 上一个实例没恢复就被杀，存底不可信，底边按 Win11 默认 48。改代码要重新 build 时先停掉在跑的实例（DLL 被锁），可先用临时 `-out` 跑一遍 csc 确认能编译再停。
- **stdin 管道几乎没缓冲（2026-11-22 实测，协议级修复）**：子进程不读时**第一条** WriteLineAsync 就阻塞，
  不是写满才堵——助手执行任何 >5s 的命令、或新 PowerShell 启动没到 ReadLine，写泵就「写超时」误判卡死，
  杀掉重开启动又超时 → 死亡螺旋（「动不动没按钮」最大根因）。修复：`HelperProcess` 改**严格一问一答**
  （`_inflight` 同时在飞只一条，响应到才写下一条，写动作永远落在正在读的空管道上）+ **ready 就绪门**
  （两个 ps1 进读循环前 `WriteLine('ready')`，host 收到才放泵；启动再慢也只是待发排队、不杀进程）。
  排队超时（未写出）只摘掉不重置、ready 前不计卡死连击；在飞命令 >8s 超时才 `ResetLocked`。
  **注意 main.ts 内嵌脚本不同步 'ready' 行**——Electron 端读循环没有就绪门，加了会让首个响应错配；
  内嵌副本保持 Electron 协议版（仅同步了 UiaBounded 这类脚本内部改动）。
- **UIA 调用必须限时（2026-11-21）**：`apps` 的浏览器标签展开（FindAll/InPageDom 祖先链/
  属性读）全是跨进程 COM，浏览器忙或挂起时一次调用能卡几十秒——助手单线程 FIFO，stdin 积满 → 客户端写超时
  → `ResetLocked` 杀助手 → 新 PowerShell 启动 ~2s 里又积 → 连环死亡螺旋几分钟，条上 bridge 数据全空。
  `UiaBounded<T>`：后台线程跑 + 硬时限丢弃 + 全局只许一个在飞，超时回退普通窗口行绝不堵管道；
  超时后 `_uiaStuckUntil` 冷却 30s 一律回退（全屏游戏压着时浏览器 UIA 变迟钝，不冷却每秒轮询照样顶满
  预算堵管道）。`apps` 总预算 5s 分给各浏览器窗（`EmitBrowserTabs` 带 budgetMs），`act`/`close`/`alive` 的标签分支同走限时。
  前端 `DesktopTaskbar.tsx` 兜底：listOpenWindows 失败保留上次列表，连续 10 次才清空（托盘 6 次）。
- **工作区坏值滞留（2026-11-21，全屏游戏退出后最大化铺不满）**：`RetakeOverAsync` 碰上 helper 死亡窗口会
  整轮失败，旧分辨率的小工作区一直挂到下次显示变化。已加有界重试（8s×3 次，助手重开 ~2s 能接上）。
- HelperProcess 读循环必须用局部变量捕获进程、退出收尾先 `ReferenceEquals` 再清 `_proc`（2026-11-12 修）：
  旧助手被杀后其读循环晚一步跑 `_proc = null`，会把刚重开的新助手 Process 对象置成无引用——GC 收掉句柄后
  新助手 stdin 断开跟着退出，陷入「spawn → GC 收 → 助手进程退出」死循环，条上所有 bridge 数据全空。
  另：stderr 重定向了必须有人读，否则助手写满 4K 管道缓冲永久卡死（表现为连续超时）。
- FIFO 串线坑（2026-11-20 修）：槽超时只把它从 `_slots` 摘掉是不够的——命令若已写出，
  迟到的响应会被错配给下一个调用方（apps 拿到 fg 的回话→解析成空列表→条上窗口按钮全没，
  且**不刷任何 WARN**，因为调用"成功"了）。规则：① 超时槽的命令还在 `_outbox` → 摘掉；
  已上管道 → `ResetLocked` 整体重置（杀进程+清待发+失败全部挂起，新助手起来必然干净）；
  ② 泵写出前跳过 `Slot.Done` 的项；③ 任何 kill/退出路径都要清 `_outbox`；
  ④ `fg` 轮询限一个在飞（`_fgInFlight`），助手慢时命令不堆积。
- 窗口按钮右键「取消固定」（2026-11-26）：固定快捷方式与其运行中窗口合并成一个按钮时，前端给 `openWindowMenu` 传 `pinned=true`，菜单首项变「取消固定」（action=unpin，前端再调 removeTaskbarShortcut 删 lnk）；未固定的运行窗口仍显示「固定在任务栏」。
- ContextMenuStrip 右键菜单两个坑（2026-11-09 实测）：① `menu.Closed` 里立刻 `Dispose()` 会崩进程——
  ModalMenuFilter 在随后的激活变化处理里还会碰它，ObjectDisposedException 直接带走进程；延一轮消息泵
  `Bar.BeginInvoke(() => menu.Dispose())` 再释放。② 无参 `menu.Show()` 落在屏幕左上角，必须 `menu.Show(Cursor.Position)`。
- 弹窗「点外面关闭」（2026-11-20）：五个弹窗统一继承 `PopupForm`（TaskbarForm.cs）——WH_MOUSE_LL 钩子看按下落点
  在窗外就 `ScheduleOutsideClose` 延时 ~200ms 关，`Deactivate`（Alt-Tab/点别的窗口）同路。**不能立刻关也不能只用
  Deactivate**：条是 WS_EX_NOACTIVATE，点它弹窗不失焦（所以必须钩子）；而点条上开关按钮那次按下也落窗外，
  立刻关的话随后的 click→`toggle*Popup` 看到窗已关会把它重开——延时让 toggle 先走「开→关」分支（Electron
  版用 blur→160ms setTimeout 躲的同一个坑）。按在窗内取消挂起关闭。钩子第一个弹窗装、最后一个卸。
- 一键熄屏（2026-11-11 三改）：`Native.TurnOffMonitors()` 广播 `SC_MONITORPOWER` 只灭一次，再亮事件（远控连接、显示器重枚举、应用点亮、合成/真实输入）随时会来——旧版 300s 到点撤岗后就没人按回去了（当天日志：巡检结束 8s 后远控一连屏就亮）。现在 `ScreenOffKeeper`（src/ScreenOffKeeper.cs）默认保持**直到真实输入**（`screenOffEnforceSeconds`：-1=默认不限时，0=只灭一次不保持，>0=到点撤岗）：① 1s 巡检照按不误；② UI 线程装 WH_KEYBOARD_LL/WH_MOUSE_LL 钩子，靠 `LLKHF_INJECTED`/`LLMHF_INJECTED` 标志区分真实 vs SendInput 合成输入——只有真实按键/点击/鼠标位移 >15px 才撤岗，合成输入和鼠标微抖不再提前停手（这是相对 GetLastInputInfo 旧判据的关键改进，后者见输入就撤）；③ message-only 窗注册 `GUID_MONITOR_POWER_ON` 通知，屏一亮立刻按回去不等巡检；④ 保持期间持 `ES_SYSTEM_REQUIRED`（S0 Modern Standby 机器上 SC_MONITORPOWER 会拖系统进睡眠）。钩子装不上回退 GetLastInputInfo 判据。`screenOffLock`（默认 false）熄屏同时 `LockWorkStation`。注意：无法阻止屏被点亮（硬件输入/唤醒事件无解），只能尽快按回去。
