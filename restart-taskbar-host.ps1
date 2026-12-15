# 桌面「任务栏宿主」快捷方式：先结束再拉起 TaskbarHost（5173 未就绪会短时等待）
$ErrorActionPreference = 'Continue'
Set-Location -LiteralPath $PSScriptRoot
$exe = Join-Path $PSScriptRoot 'TaskbarHost.exe'
$logDir = Join-Path $env:APPDATA 'work-project-flow'
$stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'

if (-not (Test-Path -LiteralPath $exe)) {
  "[$stamp] restart skipped: TaskbarHost.exe missing" | Out-File -FilePath (Join-Path $logDir 'taskbar-restart.log') -Append -Encoding utf8
  exit 1
}

function Test-Port([int]$Port) {
  $t = New-Object Net.Sockets.TcpClient
  try { return $t.ConnectAsync('127.0.0.1', $Port).Wait(500) } catch { return $false } finally { $t.Close() }
}

Get-Process -Name TaskbarHost -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2

if (-not (Test-Port 5173)) {
  for ($i = 0; $i -lt 120 -and -not (Test-Port 5173); $i++) { Start-Sleep -Milliseconds 500 }
}

# 沙箱（DSH/Codex）可能把 E:\code 连带 exe 标成 Low/Medium 完整性标签，从这种目录起的进程会被
# Windows 降级运行，写不了 %APPDATA%/%LOCALAPPDATA%：日志静默丢失 + WebView2 E_ACCESSDENIED
# （条在但没有任何按钮）。启动前把 exe 的标签提到 High，保证按当前用户令牌运行；失败也不挡启动。
& icacls.exe $exe /setintegritylevel High 2>$null | Out-Null

Start-Process -FilePath $exe -WorkingDirectory $PSScriptRoot | Out-Null
"[$stamp] TaskbarHost restarted via shortcut" | Out-File -FilePath (Join-Path $logDir 'taskbar-restart.log') -Append -Encoding utf8