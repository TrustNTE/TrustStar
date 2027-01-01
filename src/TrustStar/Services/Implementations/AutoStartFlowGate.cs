using System.Diagnostics;

namespace TrustStar.Services.Implementations
{
    /// <summary>自动启动流程闸门的进入结果。</summary>
    public enum AutoStartEnterOutcome
    {
        /// <summary>成功占用，调用方可以开始本轮流程。</summary>
        Acquired,
        /// <summary>上一轮流程仍在正常运行（未被取消），本次按重复触发跳过。</summary>
        RejectedRunning,
        /// <summary>上一轮流程已取消或正在收尾，但在等待上限内没有退出，本次跳过。</summary>
        RejectedTakeoverTimeout
    }

    /// <summary>自动启动流程闸门的进入结果详情。</summary>
    public sealed class AutoStartEnterResult
    {
        public AutoStartEnterResult(AutoStartEnterOutcome outcome, CancellationToken token, bool waitedForPrevious)
        {
            Outcome = outcome;
            Token = token;
            WaitedForPrevious = waitedForPrevious;
        }

        /// <summary>进入结果。</summary>
        public AutoStartEnterOutcome Outcome { get; }

        /// <summary>占用成功时本轮流程实际使用的取消令牌（已关联调用方传入的令牌）；未占用时为 None。</summary>
        public CancellationToken Token { get; }

        /// <summary>本次进入前是否等待过上一轮流程收尾。</summary>
        public bool WaitedForPrevious { get; }
    }

    /// <summary>
    /// 自动启动流程的单飞闸门：同一时刻只允许一轮流程占用。
    /// 与单纯的原子标志相比，这里额外记录本轮流程自己的取消令牌与退出信号：
    /// - 上一轮正常运行时，后到的调用直接按重复触发跳过，保持原有的防重入语义；
    /// - 上一轮已被取消或正在收尾时，后到的调用会短暂等待旧流程退出后接管执行，避免旧流程卡在释放阶段导致之后再也不能自动启动；
    /// - 流程退出时通过 MarkStopping 标记收尾、通过 CompleteExit 释放占用并唤醒等待方，两者之间新来的调用会等待而不是并发抢占。
    /// </summary>
    public sealed class AutoStartFlowGate
    {
        private readonly object _lock = new();
        // 当前占用流程是否仍在正常运行（进入收尾阶段后为 false，直到 CompleteExit 释放）
        private bool _running;
        // 当前占用流程的取消令牌，用于判断旧流程是否已被取消
        private CancellationTokenSource? _activeCts;
        // 当前占用流程独立的令牌源（与调用方令牌关联），由本闸门在退出时释放
        private CancellationTokenSource? _activeLeaseCts;
        // 当前占用流程的退出信号；非空表示闸门被占用（包含“正在收尾、尚未释放”的阶段）
        private TaskCompletionSource<bool>? _activeDone;

        /// <summary>当前是否有流程处于正常运行阶段。</summary>
        public bool IsRunning
        {
            get { lock (_lock) return _running; }
        }

        /// <summary>
        /// 尝试占用闸门。上一轮正常运行时立即返回 RejectedRunning；
        /// 上一轮已取消或正在收尾时最多等待 takeoverWaitMs 毫秒，旧流程退出后接管。
        /// </summary>
        public async Task<AutoStartEnterResult> TryEnterAsync(CancellationToken callerToken, int takeoverWaitMs)
        {
            if (takeoverWaitMs < 0) throw new ArgumentOutOfRangeException(nameof(takeoverWaitMs));

            bool waitedForPrevious = false;
            while (true)
            {
                TaskCompletionSource<bool>? waitDone;
                lock (_lock)
                {
                    if (_activeDone == null)
                        return AcquireLocked(callerToken, waitedForPrevious);

                    // 有人占用：只有旧流程已被取消或已进入收尾阶段，才值得等它退出后接管
                    bool finishing = !_running || (_activeCts?.IsCancellationRequested ?? true);
                    if (!finishing)
                        return new AutoStartEnterResult(AutoStartEnterOutcome.RejectedRunning, CancellationToken.None, waitedForPrevious);
                    waitDone = _activeDone;
                }

                waitedForPrevious = true;
                Task finished = await Task.WhenAny(waitDone.Task, Task.Delay(takeoverWaitMs)).ConfigureAwait(false);
                if (!ReferenceEquals(finished, waitDone.Task))
                    return new AutoStartEnterResult(AutoStartEnterOutcome.RejectedTakeoverTimeout, CancellationToken.None, true);

                // 旧流程已释放占用，回到循环开头重新抢占；若此时被其他调用抢先占用，会按新的状态重新判定
            }
        }

        private AutoStartEnterResult AcquireLocked(CancellationToken callerToken, bool waitedForPrevious)
        {
            var leaseCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _running = true;
            _activeCts = leaseCts;
            _activeLeaseCts = leaseCts;
            _activeDone = done;
            return new AutoStartEnterResult(AutoStartEnterOutcome.Acquired, leaseCts.Token, waitedForPrevious);
        }

        /// <summary>流程进入收尾阶段（已取消或即将释放资源）：此后新来的调用会等待本流程退出后接管。</summary>
        public void MarkStopping()
        {
            lock (_lock)
            {
                _running = false;
                _activeCts = null;
            }
        }

        /// <summary>流程已完全退出：释放占用、释放本轮令牌源并唤醒所有等待接管的调用。</summary>
        public void CompleteExit()
        {
            TaskCompletionSource<bool>? done;
            CancellationTokenSource? lease;
            lock (_lock)
            {
                _running = false;
                _activeCts = null;
                done = _activeDone;
                lease = _activeLeaseCts;
                _activeDone = null;
                _activeLeaseCts = null;
            }

            if (lease != null)
            {
                try { lease.Dispose(); }
                catch (Exception ex) { Debug.WriteLine($"[自动启动] 释放流程取消令牌异常：{ex.Message}"); }
            }
            done?.TrySetResult(true);
        }
    }
}
