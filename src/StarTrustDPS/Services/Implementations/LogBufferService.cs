using System.Collections.ObjectModel;
using System.Windows.Threading;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 进程级日志缓冲：订阅 ILogService.OnLogReceived，按 200ms 批量刷新到 ObservableCollection（cap 200）。
    /// 与 TrustSP StartPageViewModel 的日志数据链路一致，但独立封装为单例服务，方便日志窗口/遮罩共享。
    /// </summary>
    public sealed class LogBufferService : ILogBufferService, IDisposable
    {
        private const int MaxLines = 200;
        private readonly ILogService _log;
        private readonly object _gate = new();
        private readonly List<string> _pending = new();
        private readonly DispatcherTimer _timer;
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
            _timer.Tick += (_, _) => FlushLogs();
            _timer.Start();
        }

        private void OnLogReceived(string line)
        {
            lock (_gate)
            {
                _pending.Add(line);
                if (_pending.Count > 1000) _pending.RemoveAt(0);
            }
        }

        private void FlushLogs()
        {
            List<string>? batch = null;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
                batch = new List<string>(_pending);
                _pending.Clear();
            }

            foreach (string line in batch)
                Logs.Add(line);
            while (Logs.Count > MaxLines)
                Logs.RemoveAt(0);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _log.OnLogReceived -= OnLogReceived;
            _timer.Stop();
        }
    }
}