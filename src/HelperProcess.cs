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
    /// 写入走后台单写者队列，带 5 秒写超时，绝不在锁里阻塞写——管道写满后拿锁线程会永久冻结、
    /// 所有调用方无超时排队饿死（2026-11-04「点退出无效」的根因）。连续 3 次命令超时或写超时
    /// 都判助手卡死，杀掉后下次调用自动重开；Dispose 直接杀，绝不等待。
    /// </summary>
    public class HelperProcess : IDisposable
    {
        class Slot
        {
            public bool Done;
            public readonly TaskCompletionSource<string> Tcs =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>待写命令（FIFO 配对要求按序写），连带自己的槽以便失败时报对地方。</summary>
        class OutItem { public string Line; public Slot Slot; }

        readonly string _script;
        readonly object _gate = new();
        readonly List<Slot> _slots = new();
        readonly Queue<OutItem> _outbox = new();
        Process _proc;
        bool _pumping;       // 后台写任务在跑（单写者，保 FIFO）
        int _timeoutStreak;  // 连续超时数：卡死检测，任意回话清零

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
                _outbox.Enqueue(new OutItem { Line = line, Slot = slot });
            }
            PumpOutbox();

            var timeout = new CancellationTokenSource(timeoutMs);
            timeout.Token.Register(() =>
            {
                bool removed;
                lock (_gate) removed = _slots.Remove(slot);
                if (removed)
                {
                    slot.Done = true;
                    var strike = Interlocked.Increment(ref _timeoutStreak);
                    if (strike >= 3) KillWedged(strike);
                    slot.Tcs.TrySetException(new Exception("助手命令超时: " + line));
                }
            });
            return slot.Tcs.Task;
        }

        /// <summary>单写者泵：逐条取队首命令写到当前助手 stdin（锁外写，最多 5 秒）。
        /// 写超时/管道断 = 助手卡死，就地处决，本条报错，后续调用自动重开新助手。</summary>
        void PumpOutbox()
        {
            lock (_gate)
            {
                if (_pumping || _outbox.Count == 0) return;
                _pumping = true;
            }
            _ = Task.Run(() =>
            {
                while (true)
                {
                    OutItem item;
                    Process proc;
                    lock (_gate)
                    {
                        if (_outbox.Count == 0) { _pumping = false; return; }
                        item = _outbox.Dequeue();
                        proc = _proc;
                    }
                    var err = WriteWithTimeout(proc, item.Line);
                    if (err == null) continue;
                    lock (_gate)
                    {
                        if (err.StartsWith("写超时")) TryKillLocked(); // 不读管道，就地正法
                        _slots.Remove(item.Slot);
                        item.Slot.Done = true;
                    }
                    item.Slot.Tcs.TrySetException(new Exception("助手" + err));
                }
            });
        }

        /// <summary>返回 null = 已写入；否则给失败原因。绝不阻塞超过 5 秒。</summary>
        static string WriteWithTimeout(Process proc, string line)
        {
            if (proc == null) return "未启动";
            try
            {
                var write = proc.StandardInput.WriteLineAsync(line);
                if (Task.WaitAny(new[] { write }, 5000) == -1)
                {
                    write.ContinueWith(t => _ = t.Exception, TaskScheduler.Default); // 吸掉迟到的失败
                    return "写超时（助手卡死不读管道）";
                }
                if (write.IsFaulted) return "管道已关闭: " + write.Exception?.GetBaseException()?.Message;
                return null;
            }
            catch (Exception ex) { return "管道已关闭: " + ex.Message; }
        }

        /// <summary>连续超时视为卡死：杀掉，下次 SendLineAsync 自动 Spawn 新助手。</summary>
        void KillWedged(int strike)
        {
            lock (_gate)
            {
                if (_proc == null) return;
                Log.Info("助手连续超时 " + strike + " 次 → 判卡死杀掉，下次调用重开 " + Path.GetFileName(_script));
                _timeoutStreak = 0;
                TryKillLocked();
            }
        }

        /// <summary>严格 FIFO：响应行交给最早未完成的槽。</summary>
        void OnLine(string line)
        {
            Slot target = null;
            lock (_gate)
            {
                _timeoutStreak = 0; // 有回话就是活的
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
            var proc = _proc;
            _ = Task.Run(() =>
            {
                try
                {
                    string line;
                    while ((line = proc.StandardOutput.ReadLine()) != null) OnLine(line.Trim('\r'));
                }
                catch { /* 进程退出 */ }
                bool current;
                lock (_gate)
                {
                    // 旧读循环晚一步收尾时 _proc 可能已是重开的新助手：只许清掉自己这个进程。
                    // 无条件置空会让新进程的 Process 对象失去引用，GC 收掉句柄后新助手
                    // stdin 断开跟着退出（2026-11-12「助手进程退出」死循环的根因）。
                    current = ReferenceEquals(_proc, proc);
                    if (current) _proc = null;
                }
                try { if (!proc.HasExited) proc.Kill(); } catch { }
                try { proc.Dispose(); } catch { }
                if (current) FaultAll("助手进程退出");
            });
            // stderr 重定向了但没人读：助手写满 4K 管道缓冲就永久卡死（表现为连续超时），后台吸掉。
            _ = Task.Run(() =>
            {
                try { while (proc.StandardError.ReadLine() != null) { } } catch { }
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
            // 直接杀，不解释不等待。以前的阻塞 WriteLine("exit") 会让 AppContext.Quit 永远挂死（退出无效）。
            lock (_gate) TryKillLocked();
            FaultAll("助手已停止");
        }
    }
}
