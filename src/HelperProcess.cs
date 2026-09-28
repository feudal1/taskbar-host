using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TaskbarHost
{
    /// <summary>
    /// 常驻 PowerShell 助手（win-window-helper / win-taskbar-helper）。
    /// 与 Electron 端同一协议：stdin 写命令行，stdout 按行回一答，FIFO 配对，8 秒超时。
    /// </summary>
    public class HelperProcess : IDisposable
    {
        class Slot
        {
            public bool Done;
            public readonly TaskCompletionSource<string> Tcs =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        readonly string _script;
        readonly object _gate = new();
        readonly List<Slot> _slots = new();
        Process _proc;

        public HelperProcess(string script)
        {
            _script = script;
            if (!File.Exists(script)) throw new FileNotFoundException("找不到助手脚本", script);
        }

        public Task<string> SendLineAsync(string line, int timeoutMs = 8000)
        {
            var slot = new Slot();
            lock (_gate)
            {
                if (_proc == null) Spawn();
                _slots.Add(slot);
                try
                {
                    _proc.StandardInput.WriteLine(line);
                    _proc.StandardInput.Flush();
                }
                catch (Exception ex)
                {
                    _slots.Remove(slot);
                    slot.Done = true;
                    TryKillLocked();
                    slot.Tcs.SetException(new Exception("助手管道已关闭: " + ex.Message));
                    return slot.Tcs.Task;
                }
            }

            var timeout = new CancellationTokenSource(timeoutMs);
            timeout.Token.Register(() =>
            {
                bool removed;
                lock (_gate) removed = _slots.Remove(slot);
                if (removed)
                {
                    slot.Done = true;
                    slot.Tcs.TrySetException(new Exception("助手命令超时: " + line));
                }
            });
            return slot.Tcs.Task;
        }

        /// <summary>严格 FIFO：响应行交给最早未完成的槽。</summary>
        void OnLine(string line)
        {
            Slot target = null;
            lock (_gate)
            {
                for (int i = 0; i < _slots.Count; i++)
                {
                    if (_slots[i].Done) continue;
                    target = _slots[i];
                    _slots.RemoveAt(i);
                    target.Done = true;
                    break;
                }
            }
            target?.Tcs.TrySetResult(line);
        }

        void Spawn()
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + _script + "\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            _proc = Process.Start(psi);
            _ = Task.Run(() =>
            {
                try
                {
                    string line;
                    while ((line = _proc.StandardOutput.ReadLine()) != null) OnLine(line.Trim('\r'));
                }
                catch { /* 进程退出 */ }
                FaultAll("助手进程退出");
                lock (_gate)
                {
                    try { if (_proc != null && _proc.HasExited) _proc.Dispose(); } catch { }
                    _proc = null;
                }
            });
            Log.Info("助手已启动 " + Path.GetFileName(_script));
        }

        void FaultAll(string reason)
        {
            List<Slot> pending;
            lock (_gate)
            {
                pending = new List<Slot>(_slots);
                _slots.Clear();
                foreach (var s in pending) s.Done = true;
            }
            foreach (var s in pending) s.Tcs.TrySetException(new Exception(reason));
        }

        void TryKillLocked()
        {
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
            try { _proc?.Dispose(); } catch { }
            _proc = null;
        }

        public void Dispose()
        {
            try { _proc?.StandardInput.WriteLine("exit"); } catch { }
            lock (_gate) TryKillLocked();
            FaultAll("助手已停止");
        }
    }
}
