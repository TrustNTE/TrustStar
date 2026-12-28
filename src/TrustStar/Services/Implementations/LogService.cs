using System.IO;
using System.Text.RegularExpressions;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// TrustStar 运行日志服务：
    /// INFO / DEBUG / TRACE / WARN / ERROR / CAPTURE 分级；DEBUG、TRACE 各自有总闸；
    /// 2 秒连发折叠 + 定时巡检补「（连续 ×N）」；C:\Users\xxx 隐私脱敏；
    /// 文件按 Log_yyyyMMdd_HHmmss.txt 命名、20MB / 14 份轮转；
    /// 副本监控高频事件走 DUNGEON 专用通道，单独写 Logs\Dungeon\Dungeon_yyyyMMdd_HHmmss.txt，不进主日志和界面。
    /// 文件写入队列有界并后台落盘，磁盘异常时保留待写日志重试而不是在内存中无限堆积。
    /// </summary>
    public sealed class LogService : ILogService, IDisposable
    {
        public event Action<string>? OnLogReceived;

        public bool IsEnabled { get; set; } = true;

        /// <summary>开发者模式总闸：由日志窗口开关推送，App 启动时按配置初始化。</summary>
        public bool VerboseEnabled { get; set; }
        /// <summary>抓包日志总闸：由配置 EnablePacketLog 初始化。</summary>
        public bool PacketEnabled { get; set; } = true;

        private readonly string _logDir;
        private readonly string _dungeonLogDir;
        private readonly object _fileQueueLock = new();
        private readonly Queue<string> _fileQueue = new();
        private readonly object _dungeonQueueLock = new();
        private readonly Queue<string> _dungeonQueue = new();
        private readonly object _fileLock = new();
        private readonly object _dungeonFileLock = new();
        private readonly CancellationTokenSource _backgroundCts = new();
        private readonly Task _backgroundTask;
        private long _droppedFileLines;
        private long _droppedDungeonLines;
        private bool _disposed;

        private const long MaxFileSize = 20 * 1024 * 1024;
        private const int MaxFileCount = 14;
        private const int MaxFileQueueLines = 20_000;
        private const int MaxDungeonQueueLines = 10_000;
        private const int FileFlushIntervalMilliseconds = 1000;

        // 连发折叠：2 秒内连续相同的（级别+消息）只打第一条，收尾补 ×N 统计
        private const int RepeatWindowSeconds = 2;
        private readonly object _dedupeLock = new();
        private string? _lastKey;
        private string _lastMessage = "";
        private string _lastLevel = "INFO";
        private int _repeatCount;
        private DateTime _lastRepeatUtc;

        // 隐私脱敏：C:\Users\ 用户名打码
        private static readonly Regex UserPathRegex = new(@"C:\\Users\\[^\\]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public LogService()
        {
            _logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
            _dungeonLogDir = Path.Combine(_logDir, "Dungeon");
            if (!Directory.Exists(_logDir)) Directory.CreateDirectory(_logDir);
            if (!Directory.Exists(_dungeonLogDir)) Directory.CreateDirectory(_dungeonLogDir);
            // 后台落盘任务带取消令牌并随 Dispose 结束，避免进程退出/服务重建时遗留永不停止的循环。
            _backgroundTask = Task.Run(() => ProcessFileQueueAsync(_backgroundCts.Token));
        }

        public void Log(string message) => LogInfo(message);

        // 开发者模式开关驱动（原 Debugger.IsAttached 门控已弃用——玩家双击 exe 也必须能开）
        public void LogDebug(string message)
        {
            if (!VerboseEnabled) return;
            WriteLog("DEBUG", message, true);
        }

        public void LogInfo(string message) => WriteLog("INFO", message, true);
        public void LogWarning(string message) => WriteLog("WARN", message, true);
        public void LogError(string message) => WriteLog("ERROR", message, true);

        /// <summary>
        /// 抓包 PKT 通道：承载全部游戏协议报文摘要与解析诊断，独立总闸 PacketEnabled。
        /// 直接走 Emit 绕过连发折叠——逐包日志不能被 2 秒 ×N 合并，也不污染 INFO 的折叠状态机。
        /// </summary>
        public void LogPacket(string message)
        {
            if (!IsEnabled || !PacketEnabled) return;
            string safeMessage = UserPathRegex.Replace(message, @"C:\Users\***");
            Emit("PKT", safeMessage, true);
        }

        /// <summary>
        /// 截图诊断通道：不受 VerboseEnabled / PacketEnabled 门控，玩家双击 exe 也能看到。
        /// 与 TRACE 同理直接走 Emit 绕过连发折叠——不污染 INFO 的折叠状态机。
        /// </summary>
        public void LogCapture(string message)
        {
            if (!IsEnabled) return;
            Emit("CAPTURE", UserPathRegex.Replace(message, @"C:\Users\***"), true);
        }

        /// <summary>
        /// 副本监控专用通道：Boss 读条 / 技能预告 / 敌方 Debuff / 队友告警 / 队伍名单更新等高频事件
        /// 只写独立文件 Logs\Dungeon\Dungeon_yyyyMMdd_HHmmss.txt，不进主日志队列、不推送到日志窗口和游戏内遮罩。
        /// </summary>
        public void LogDungeon(string message)
        {
            if (!IsEnabled) return;
            string safeMessage = UserPathRegex.Replace(message, @"C:\Users\***");
            const string prefix = "[DUNGEON] ";
            if (safeMessage.StartsWith(prefix, StringComparison.Ordinal))
                safeMessage = safeMessage.Substring(prefix.Length);
            string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            EnqueueBounded(_dungeonQueue, _dungeonQueueLock, $"[{time}] [DUNGEON] {safeMessage}", MaxDungeonQueueLines, ref _droppedDungeonLines);
        }

        private void WriteLog(string level, string message, bool pushToUi)
        {
            if (!IsEnabled) return;
            // 1. 隐私脱敏
            string safeMessage = UserPathRegex.Replace(message, @"C:\Users\***");
            // 2. 连发折叠（锁内只做纯判定，不做 IO/事件回调，防重入死锁）
            string? pendingSummary = null;
            string summaryLevel = "INFO";
            bool suppressed = false;
            lock (_dedupeLock)
            {
                string key = level + "|" + safeMessage;
                DateTime nowUtc = DateTime.UtcNow;
                if (key == _lastKey && (nowUtc - _lastRepeatUtc).TotalSeconds < RepeatWindowSeconds)
                {
                    _repeatCount++;
                    _lastRepeatUtc = nowUtc;
                    suppressed = true;
                }
                else
                {
                    if (_repeatCount > 1)
                    {
                        pendingSummary = $"{_lastMessage}（连续 ×{_repeatCount}）";
                        summaryLevel = _lastLevel;
                    }
                    _lastKey = key;
                    _lastMessage = safeMessage;
                    _lastLevel = level;
                    _repeatCount = 1;
                    _lastRepeatUtc = nowUtc;
                }
            }
            if (suppressed) return;
            if (pendingSummary != null) Emit(summaryLevel, pendingSummary, pushToUi);
            Emit(level, safeMessage, pushToUi);
        }

        private void Emit(string level, string safeMessage, bool pushToUi)
        {
            string time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            EnqueueBounded(_fileQueue, _fileQueueLock, $"[{time}] [{level}] {safeMessage}", MaxFileQueueLines, ref _droppedFileLines);
            if (pushToUi)
                RaiseLogReceived($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {safeMessage}");
        }

        private static void EnqueueBounded(
            Queue<string> queue,
            object gate,
            string line,
            int capacity,
            ref long droppedCounter)
        {
            lock (gate)
            {
                if (queue.Count >= capacity)
                {
                    queue.Dequeue();
                    Interlocked.Increment(ref droppedCounter);
                }
                queue.Enqueue(line);
            }
        }

        private void RaiseLogReceived(string line)
        {
            var handlers = OnLogReceived;
            if (handlers is null) return;
            // 单个订阅方异常不能中断日志写入或其它订阅方（例如日志窗口/遮罩异常不应影响抓包线程）。
            foreach (Action<string> handler in handlers.GetInvocationList())
            {
                try { handler(line); }
                catch { }
            }
        }

        // 定时巡检：连发停止后兜底补 ×N（级别必须在锁内捕获，防止结算期被新话题覆盖）
        private void FlushExpiredRepeat()
        {
            string? summary = null;
            string level = "INFO";
            lock (_dedupeLock)
            {
                if (_repeatCount > 1 && (DateTime.UtcNow - _lastRepeatUtc).TotalSeconds >= RepeatWindowSeconds)
                {
                    summary = $"{_lastMessage}（连续 ×{_repeatCount}）";
                    level = _lastLevel;
                    _repeatCount = 1;
                }
            }
            if (summary != null) Emit(level, summary, true);
        }

        private async Task ProcessFileQueueAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (QueueHasItems(_fileQueue, _fileQueueLock)) WriteQueueToFile();
                    if (QueueHasItems(_dungeonQueue, _dungeonQueueLock)) WriteDungeonQueueToFile();
                    FlushExpiredRepeat();
                }
                catch
                {
                    // 文件可能被杀毒/更新程序短暂占用，保持后台循环并等下一次重试；队列有界，不会拖垮内存。
                }

                try
                {
                    await Task.Delay(FileFlushIntervalMilliseconds, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        private static bool QueueHasItems(Queue<string> queue, object gate)
        {
            lock (gate) return queue.Count > 0;
        }

        /// <summary>
        /// 清空产出的日志文件。与后台写文件线程共用 _fileLock：删除期间不会有并发写入，
        /// 先从队列里丢弃尚未落盘的行，再删文件，避免旧日志被回写进新文件。
        /// 连发折叠状态一并重置，防止清空后补出一条 ×N 摘要。
        /// 写文件走 GetCurrentLogFile()，删完下一批日志会自动新建一份空文件。
        /// </summary>
        public int ClearLogFiles()
        {
            lock (_fileLock)
            {
                lock (_fileQueueLock)
                {
                    _fileQueue.Clear();
                    Interlocked.Exchange(ref _droppedFileLines, 0);
                }
                lock (_dedupeLock)
                {
                    _lastKey = null;
                    _lastMessage = "";
                    _lastLevel = "INFO";
                    _repeatCount = 0;
                    _lastRepeatUtc = DateTime.UtcNow;
                }

                int deleted = 0;
                foreach (string file in Directory.GetFiles(_logDir, "Log_*.txt"))
                {
                    File.Delete(file);
                    deleted++;
                }
                lock (_dungeonFileLock)
                {
                    lock (_dungeonQueueLock)
                    {
                        _dungeonQueue.Clear();
                        Interlocked.Exchange(ref _droppedDungeonLines, 0);
                    }
                    foreach (string file in Directory.GetFiles(_dungeonLogDir, "Dungeon_*.txt"))
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                return deleted;
            }
        }

        public void Flush()
        {
            try { WriteQueueToFile(); } catch { }
            try { WriteDungeonQueueToFile(); } catch { }
        }

        private void WriteDungeonQueueToFile()
        {
            lock (_dungeonFileLock)
            {
                List<string>? batch = null;
                long dropped;
                lock (_dungeonQueueLock)
                {
                    if (_dungeonQueue.Count > 0)
                    {
                        batch = new List<string>(_dungeonQueue);
                        _dungeonQueue.Clear();
                    }
                    dropped = Interlocked.Exchange(ref _droppedDungeonLines, 0);
                }
                if (batch is null && dropped == 0) return;
                batch ??= new List<string>();
                if (dropped > 0)
                {
                    batch.Insert(0, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [DUNGEON] 日志队列积压，已丢弃最早的 {dropped} 条");
                }

                try
                {
                    string currentFile = GetCurrentDungeonLogFile();
                    using var sw = new StreamWriter(currentFile, true);
                    foreach (string line in batch) sw.WriteLine(line);
                }
                catch
                {
                    RequeueFailedBatch(batch, _dungeonQueue, _dungeonQueueLock, MaxDungeonQueueLines, ref _droppedDungeonLines);
                }
            }
        }

        private string GetCurrentDungeonLogFile()
        {
            string dateStr = DateTime.Now.ToString("yyyyMMdd");
            var files = Directory.GetFiles(_dungeonLogDir, $"Dungeon_{dateStr}_*.txt").OrderByDescending(f => f).ToList();
            string? currentFile = files.FirstOrDefault();
            if (currentFile == null || new FileInfo(currentFile).Length > MaxFileSize)
            {
                currentFile = Path.Combine(_dungeonLogDir, $"Dungeon_{dateStr}_{DateTime.Now:HHmmss}.txt");
                CleanOldDungeonLogs();
            }
            return currentFile;
        }

        private void CleanOldDungeonLogs()
        {
            try
            {
                var allFiles = Directory.GetFiles(_dungeonLogDir, "Dungeon_*.txt").OrderByDescending(f => f).ToList();
                if (allFiles.Count > MaxFileCount)
                    for (int i = MaxFileCount; i < allFiles.Count; i++)
                        File.Delete(allFiles[i]);
            }
            catch { }
        }

        private void WriteQueueToFile()
        {
            lock (_fileLock)
            {
                List<string>? batch = null;
                long dropped;
                lock (_fileQueueLock)
                {
                    if (_fileQueue.Count > 0)
                    {
                        batch = new List<string>(_fileQueue);
                        _fileQueue.Clear();
                    }
                    dropped = Interlocked.Exchange(ref _droppedFileLines, 0);
                }
                if (batch is null && dropped == 0) return;
                batch ??= new List<string>();
                if (dropped > 0)
                {
                    batch.Insert(0, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [WARN] 日志写入队列积压，已丢弃最早的 {dropped} 条日志");
                }

                try
                {
                    string currentFile = GetCurrentLogFile();
                    using var sw = new StreamWriter(currentFile, true);
                    foreach (string line in batch) sw.WriteLine(line);
                }
                catch
                {
                    RequeueFailedBatch(batch, _fileQueue, _fileQueueLock, MaxFileQueueLines, ref _droppedFileLines);
                }
            }
        }

        /// <summary>
        /// 写盘失败时把本批日志放回队列头部等待下次重试；队列总量仍受上限约束，
        /// 超出部分只保留更新的日志并累计丢弃数量，防止磁盘持续不可写时内存无界增长。
        /// </summary>
        private static void RequeueFailedBatch(
            List<string> failedBatch,
            Queue<string> queue,
            object gate,
            int capacity,
            ref long droppedCounter)
        {
            lock (gate)
            {
                var pendingNew = new List<string>(queue);
                queue.Clear();

                var combined = new List<string>(failedBatch.Count + pendingNew.Count);
                combined.AddRange(failedBatch);
                combined.AddRange(pendingNew);
                int skip = Math.Max(0, combined.Count - capacity);
                for (int i = skip; i < combined.Count; i++)
                    queue.Enqueue(combined[i]);
                if (skip > 0)
                    Interlocked.Add(ref droppedCounter, skip);
            }
        }

        private string GetCurrentLogFile()
        {
            string dateStr = DateTime.Now.ToString("yyyyMMdd");
            var files = Directory.GetFiles(_logDir, $"Log_{dateStr}_*.txt").OrderByDescending(f => f).ToList();
            string? currentFile = files.FirstOrDefault();
            if (currentFile == null || new FileInfo(currentFile).Length > MaxFileSize)
            {
                currentFile = Path.Combine(_logDir, $"Log_{dateStr}_{DateTime.Now:HHmmss}.txt");
                CleanOldLogs();
            }
            return currentFile;
        }

        private void CleanOldLogs()
        {
            try
            {
                var allFiles = Directory.GetFiles(_logDir, "Log_*.txt").OrderByDescending(f => f).ToList();
                if (allFiles.Count > MaxFileCount)
                    for (int i = MaxFileCount; i < allFiles.Count; i++)
                        File.Delete(allFiles[i]);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _backgroundCts.Cancel(); } catch { }
            try { _backgroundTask.Wait(1000); } catch { }
            // 退出时把仍在队列里的日志做最后一次同步落盘。
            Flush();
            _backgroundCts.Dispose();
        }
    }
}