using System.Collections.ObjectModel;
using System.Windows.Threading;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 进程级日志缓冲：订阅 ILogService.OnLogReceived，按 200ms 批量刷新到 ObservableCollection（cap 200）。
    /// 只在确实有待刷新日志时启动 DispatcherTimer，空闲时不产生 5Hz 的常驻 UI 定时器空转。
    /// </summary>
    public sealed class LogBufferService : ILogBufferService, IDisposable
    {
        private const int MaxLines = 200;
        private const int MaxPendingLines = 1000;
        private readonly ILogService _log;
        private readonly object _gate = new();
        private readonly Queue<string> _pending = new();
        private readonly DispatcherTimer _timer;
        private int _wakePosted;
        private volatile bool _timerRunning;
        private bool _disposed;

        public ObservableCollection<string> Logs { get; } = new();

        public LogBufferService(ILogService log)
        {
            _log = log;
            _log.OnLogReceived += OnLogReceived;

            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _timer.Tick += OnTimerTick;
        }

        private void OnLogReceived(string line)
        {
            // 共享缓冲只保存普通日志，抓包 PKT 不进入，避免高频报文把启动/报错等 INFO 全部挤掉
            if (line.Contains("] [PKT]", StringComparison.Ordinal)) return;
            lock (_gate)
            {
                if (_pending.Count >= MaxPendingLines) _pending.Dequeue();
                _pending.Enqueue(line);
            }

            if (_timerRunning) return;
            if (Interlocked.Exchange(ref _wakePosted, 1) != 0) return;
            var dispatcher = _timer.Dispatcher;
            try
            {
                dispatcher.BeginInvoke(new Action(EnsureTimerStarted));
            }
            catch
            {
                Interlocked.Exchange(ref _wakePosted, 0);
            }
        }

        private void EnsureTimerStarted()
        {
            Interlocked.Exchange(ref _wakePosted, 0);
            if (_disposed) return;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
            }
            if (_timer.IsEnabled) return;
            _timerRunning = true;
            _timer.Start();
        }

        private void OnTimerTick(object? sender, EventArgs e)
        {
            FlushLogs();
            if (_disposed) return;
            lock (_gate)
            {
                if (_pending.Count > 0) return;
                _timerRunning = false;
                _timer.Stop();
            }
        }

        private void FlushLogs()
        {
            string[] batch;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
                batch = _pending.ToArray();
                _pending.Clear();
            }

            // 只保留本批末尾不超过上限的行，先移除旧行再一次性添加，避免先加再逐条 RemoveAt(0) 造成多余通知。
            int skip = Math.Max(0, batch.Length - MaxLines);
            int incoming = batch.Length - skip;
            int overflow = Logs.Count + incoming - MaxLines;
            for (int i = 0; i < overflow && Logs.Count > 0; i++)
                Logs.RemoveAt(0);
            for (int i = skip; i < batch.Length; i++)
                Logs.Add(batch[i]);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _log.OnLogReceived -= OnLogReceived;
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _timerRunning = false;
            lock (_gate) _pending.Clear();
        }
    }
}