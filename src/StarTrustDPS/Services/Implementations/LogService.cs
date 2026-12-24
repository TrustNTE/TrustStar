using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 日志服务：INFO / DEBUG / TRACE / WARN / ERROR 分级；DEBUG、TRACE 各自有总闸。
    /// 连发折叠（2 秒内相同级别+消息只落第一条，收尾补 ×N）避免高频日志刷屏；文件按 20MB/14 份轮转。
    /// </summary>
    public sealed class LogService : ILogService
    {
        public event Action<string>? OnLogReceived;

        public bool IsEnabled { get; set; } = true;
        public bool VerboseEnabled { get; set; }
        public bool TraceEnabled { get; set; }

        private readonly string _logDir;
        private readonly ConcurrentQueue<string> _fileQueue = new();
        private readonly object _fileLock = new();
        private const long MaxFileSize = 20 * 1024 * 1024;
        private const int MaxFileCount = 14;

        private const int RepeatWindowSeconds = 2;
        private readonly object _dedupeLock = new();
        private string? _lastKey;
        private string _lastMessage = string.Empty;
        private string _lastLevel = "INFO";
        private int _repeatCount;
        private DateTime _lastRepeatUtc;

        private static readonly Regex UserPathRegex = new(@"C:\\Users\\[^\\]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public LogService()
        {
            _logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
            if (!Directory.Exists(_logDir)) Directory.CreateDirectory(_logDir);
            _ = Task.Run(ProcessFileQueueAsync);
        }

        public void LogInfo(string message) => WriteLog("INFO", message, true);
        public void LogWarning(string message) => WriteLog("WARN", message, true);
        public void LogError(string message) => WriteLog("ERROR", message, true);

        public void LogDebug(string message)
        {
            if (!VerboseEnabled) return;
            WriteLog("DEBUG", message, true);
        }

        /// <summary>TRACE 通道：逐包报告，绕过连发折叠，避免与 INFO 的折叠状态机互相干扰。</summary>
        public void LogTrace(string message)
        {
            if (!IsEnabled || !TraceEnabled) return;
            Emit("TRACE", UserPathRegex.Replace(message, @"C:\Users\***"), true);
        }

        private void WriteLog(string level, string message, bool pushToUi)
        {
            if (!IsEnabled) return;
            string safeMessage = UserPathRegex.Replace(message, @"C:\Users\***");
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
            _fileQueue.Enqueue($"[{time}] [{level}] {safeMessage}");
            if (pushToUi)
                OnLogReceived?.Invoke($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {safeMessage}");
        }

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

        private async Task ProcessFileQueueAsync()
        {
            while (true)
            {
                try
                {
                    if (!_fileQueue.IsEmpty) WriteQueueToFile();
                    FlushExpiredRepeat();
                }
                catch { }
                await Task.Delay(3000);
            }
        }

        public int ClearLogFiles()
        {
            lock (_fileLock)
            {
                while (_fileQueue.TryDequeue(out _)) { }
                lock (_dedupeLock)
                {
                    _lastKey = null;
                    _lastMessage = string.Empty;
                    _lastLevel = "INFO";
                    _repeatCount = 0;
                    _lastRepeatUtc = DateTime.UtcNow;
                }

                int deleted = 0;
                foreach (string file in Directory.GetFiles(_logDir, "Log_*.txt"))
                {
                    try { File.Delete(file); deleted++; } catch { }
                }
                return deleted;
            }
        }

        public void Flush()
        {
            try { WriteQueueToFile(); } catch { }
        }

        private void WriteQueueToFile()
        {
            lock (_fileLock)
            {
                string currentFile = GetCurrentLogFile();
                using var sw = new StreamWriter(currentFile, true);
                while (_fileQueue.TryDequeue(out var line)) sw.WriteLine(line);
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
                        try { File.Delete(allFiles[i]); } catch { }
            }
            catch { }
        }
    }
}