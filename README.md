# taskbar-host（桌面任务栏宿主）

C# WinForms + WebView2 桌面宿主（原 `csharp_taskbar`，从 `code` 单体仓库拆分，保留 git 历史）。
承载工作助手的任务栏页面；2026-11-02 起恢复随工作助手开机拉起（ts-assistant `start-on-boot.ps1`），
条上时钟旁显示「AI看摄像头」倒计时（game-buddy 闲时看一眼下次时间，点一下立刻看）。

- 构建：`node build.mjs`（Roslyn csc + WebView2 net462 DLL 自动下载到 tools/，无需 dotnet SDK/管理员）
- 源码 `src/*.cs`；原生能力（隐藏任务栏/工作区、窗口切换、音量、电量、托盘）复用 `helpers/*.ps1`
  （`node extract-helpers.mjs` 重新生成）；页面侧经注入的 `window.electronAPI` shim 兼容旧 Electron 代码
- 页面地址默认 `http://localhost:5173`（ts-assistant 的 Vite dev server），加载失败每 3 秒重试
- 配置 `taskbar-host.json`（exe 旁，见 `taskbar-host.example.json`）：`mode` = `bar`（默认，显示条）/ `launcher`（只开浏览器不显示条）；
  `takeOverSystemTaskbar` = `true`（默认，隐藏系统任务栏，退出恢复）/ `false`
