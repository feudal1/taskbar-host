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
    /// 关键实测（2026-11-22）：这个匿名管道几乎没有缓冲——子进程不读时第一条 WriteLineAsync
    /// 就阻塞，不是写满才堵。所以协议必须是严格一问一答：上一条响应到了才写下一条，
    /// 写动作永远落在正在 ReadLine 的管道上、永不阻塞；并且助手就绪前先不发——
    /// 脚本就绪时 stdout 先发一行 "ready"。否则新 PowerShell 启动花几秒（重负载下更久），
    /// 第一条写必然超时 → 误判卡死杀掉 → 重开又超时 → 死亡螺旋（「动不动没按钮」的根因）。
    /// 绝不在锁里阻塞写——管道堵了拿锁线程会永久冻结、所有调用方排队饿死（2026-11-04）。
    /// 已写出的命令超时才整体重置（响应会错配），待发队列里超时只摘掉不重置。
    /// </summary>
    public class HelperProcess : IDisposable
    {
        class Slot
        {
            public bool Done;
            public readonly TaskCompletionSource<string> Tcs =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>待写命令（FIFO 配对要求按序写），连带自己的槽以便失败时报对地方。
        /// 用 List 而不是 Queue：超时的槽要能把自己的命令从待发队列里精准摘掉，
        /// 否则它仍会被写进助手 stdin——响应回来时被错配给下一个调用方，整个 FIFO
        /// 永久串线（2026-11-20「开着的窗口按钮全没了」的根因：apps 拿到 fg 的回话，
        /// 解析成空列表静默吞掉，条上只剩固定快捷方式）。</summary>
        class OutItem { public string Line; public Slot Slot; }

        readonly string _script;
        readonly object _gate = new();
        readonly List<Slot> _slots = new();
        readonly List<OutItem> _outbox = new();
        Process _proc;
        Slot _inflight;      // 已写出等响应的槽：严格一问一答，同时最多一个
        bool _procReady;     // 助手 stdout 已报 "ready"（进入 ReadLine 循环）才许写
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
            var item = new OutItem { Line = line, Slot = slot };
            lock (_gate)
            {
                if (_proc == null) Spawn();
                _slots.Add(slot);
                _outbox.Add(item);
            }
            PumpOutbox();

            var timeout = new CancellationTokenSource(timeoutMs);
            timeout.Token.Register(() => OnTimeout(slot, item, line));
            return slot.Tcs.Task;
        }

        /// <summary>超时两分支：命令还在待发队列 → 摘掉即可，协议没脏；
        /// 已写出（在飞）→ 它未来的响应会被错配给下一个调用方（FIFO 永久串线），
        /// helper 协议没有回执可配对，唯一能保住一致性的办法是重置整个助手。
        /// 助手还没 ready 时的排队超时不计卡死——启动慢不是病。</summary>
        void OnTimeout(Slot slot, OutItem item, string line)
        {
            bool contaminated;
            int strike;
            bool ready;
            lock (_gate)
            {
                if (!_slots.Remove(slot)) return; // 已回话或已被失败
                slot.Done = true;
                contaminated = !_outbox.Remove(item); // 不在待发队列 = 已上管道/在飞
                ready = _procReady;
                if (contaminated) ResetLocked("命令已写出但响应迟到，重置防串线: " + line);
                strike = ready ? Interlocked.Increment(ref _timeoutStreak) : 0;
            }
            slot.Tcs.TrySetException(new Exception("助手命令超时: " + line));
            if (!contaminated && ready && strike >= 3) KillWedged(strike);
        }

        /// <summary>单写者泵：严格一问一答——助手没 ready 或上一条还在飞就歇着，
        /// 由 ready/响应/超时事件重新触发。写动作只落在正在 ReadLine 的管道上，正常永不阻塞；
        /// 万一仍写超时/管道断 = 助手卡死，就地处决，本条报错，后续调用自动重开新助手。</summary>
        void PumpOutbox()
        {
            lock (_gate)
            {
                if (_pumping || _outbox.Count == 0 || !_procReady || _inflight != null) return;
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
                        while (_outbox.Count > 0 && _outbox[0].Slot.Done) _outbox.RemoveAt(0);
                        if (_outbox.Count == 0 || !_procReady || _inflight != null)
                        {
                            _pumping = false;
                            return;
                        }
                        item = _outbox[0];
                        _outbox.RemoveAt(0);
                        _inflight = item.Slot;
                        proc = _proc;
                    }
                    var err = WriteWithTimeout(proc, item.Line);
                    if (err == null) continue;
                    lock (_gate)
                    {
                        _inflight = null;
                        if (err.StartsWith("写超时"))
                            ResetLocked("助手写超时（卡死不读管道），已重置");
                        else
                        {
                            _slots.Remove(item.Slot);
                            item.Slot.Done = true;
                        }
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

        /// <summary>连续超时视为卡死：整体重置（杀 + 清待发 + 失败挂起调用），
        /// 下次 SendLineAsync 自动 Spawn 新助手。</summary>
        void KillWedged(int strike)
        {
            lock (_gate)
            {
                _timeoutStreak = 0;
                if (_proc == null && _outbox.Count == 0 && _slots.Count == 0) return;
                Log.Info("助手连续超时 " + strike + " 次 → 判卡死重置 " + Path.GetFileName(_script));
                ResetLocked("助手连续超时 " + strike + " 次，已重置");
            }
        }

        /// <summary>整体重置（调用方必须持有 _gate）：杀进程 + 清待发 + 失败全部挂起调用。
        /// 杀进程不清 _outbox 的话，旧命令会被写进重开的新助手，响应全部串线。</summary>
        void ResetLocked(string reason)
        {
            TryKillLocked();
            _outbox.Clear();
            _inflight = null;
            var pending = new List<Slot>(_slots);
            _slots.Clear();
            foreach (var s in pending)
            {
                s.Done = true;
                s.Tcs.TrySetException(new Exception(reason));
            }
        }

        /// <summary>严格一问一答：响应只交给在飞槽。"ready" 是助手的就绪报文，
        /// 收到才放行写泵；旧进程的迟到行按来源丢弃，不许错配给新助手的在飞命令。</summary>
        void OnLine(Process from, string line)
        {
            if (line == "ready")
            {
                lock (_gate)
                {
                    if (!ReferenceEquals(_proc, from)) return;
                    _procReady = true;
                }
                PumpOutbox();
                return;
            }
            Slot target = null;
            lock (_gate)
            {
                _timeoutStreak = 0; // 有回话就是活的
                if (_inflight != null && !_inflight.Done && ReferenceEquals(_proc, from))
                {
                    target = _inflight;
                    _slots.Remove(target);
                    target.Done = true;
                }
                _inflight = null;
            }
            target?.Tcs.TrySetResult(line);
            PumpOutbox();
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
            _procReady = false;
            var proc = _proc;
            _ = Task.Run(() =>
            {
                try
                {
                    string line;
                    while ((line = proc.StandardOutput.ReadLine()) != null) OnLine(proc, line.Trim('\r'));
                }
                catch { /* 进程退出 */ }
                bool current;
                lock (_gate)
                {
                    // 旧读循环晚一步收尾时 _proc 可能已是重开的新助手：只许清掉自己这个进程。
                    // 无条件置空会让新进程的 Process 对象失去引用，GC 收掉句柄后新助手
                    // stdin 断开跟着退出（2026-11-12「助手进程退出」死循环的根因）。
                    current = ReferenceEquals(_proc, proc);
                    if (current) { _proc = null; _procReady = false; }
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
                _outbox.Clear(); // 进程已死，待发命令不许漏进重开的新助手（串线）
                _inflight = null;
                foreach (var s in pending) s.Done = true;
            }
            foreach (var s in pending) s.Tcs.TrySetException(new Exception(reason));
        }

        void TryKillLocked()
        {
            try { if (_proc != null && !_proc.HasExited) _proc.Kill(); } catch { }
            try { _proc?.Dispose(); } catch { }
            _proc = null;
            _procReady = false;
        }

        public void Dispose()
        {
            // 直接杀，不解释不等待。以前的阻塞 WriteLine("exit") 会让 AppContext.Quit 永远挂死（退出无效）。
            lock (_gate) ResetLocked("助手已停止");
        }
    }
}
