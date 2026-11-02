# AGENTS.md — taskbar-host

- 仓库职责：C# WinForms + WebView2 桌面任务栏宿主，页面是 ts-assistant 的 `http://localhost:5173/?shell=taskbar`
  （`src/DesktopTaskbar.tsx`），原生能力（隐藏系统任务栏/工作区、窗口列表、托盘、音量、电量）走 `helpers/*.ps1`。
- 构建：`node build.mjs`（Roslyn csc + WebView2 net462 DLL 首次自动下载到 `tools/`，无需 dotnet SDK）。
  产物 `TaskbarHost.exe` 已 gitignore，**改完源码必须重新 build，开机脚本只认编译好的 exe**。
- 配置 `taskbar-host.json`（exe 旁边，gitignore；样例 `taskbar-host.example.json`）：
  - `mode`：`bar`（默认，2026-11-02 恢复）= 显示任务栏条 + 托盘；`launcher` = 10-04 的行为，只用默认浏览器开一次主页，不显示条。
  - `takeOverSystemTaskbar`：`true`（默认）隐藏 Windows 原生任务栏并缩工作区，退出（托盘「退出」/条上「退出」）恢复；`false` 只显示我们的条，底部会和系统任务栏重叠。
- 开机：由 ts-assistant `start-on-boot.ps1` 的 `Start-TaskbarHost` 在 5173 就绪后拉起（exe 不存在 → 记 boot-status.log 跳过；已在跑 → 跳过）。单实例靠 `Program.cs` 的 Mutex。
- 日志 `%APPDATA%\work-project-flow\taskbar-host.log`（启动模式、助手进程、接管工作区）。
- 条上「AI看摄像头」倒计时是 ts-assistant 页面的事（`IdleCamBadge`，读 chat-proxy `/api/game-buddy/idle-cam`），本仓库不参与。
- 截图自检坑：非 DPI 感知进程里 `CopyFromScreen` 抓的是物理屏左上角一块（本机 2560×1440 → 只抓到 1707×960），看不到底部的条；要先 `SetProcessDPIAware()`。
