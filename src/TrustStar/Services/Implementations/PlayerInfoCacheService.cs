using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 玩家资料缓存：启动时加载 PlayerInfoCache.json；首次运行没有缓存文件时从历史日志里恢复已识别过的玩家名。
    /// 资料变化后防抖写盘，退出时由 DI 容器 Dispose 兜底落盘。
    /// </summary>
    public sealed class PlayerInfoCacheService : IPlayerInfoCacheService, IDisposable
    {
        private const int MaxEntries = 5000;
        private const int SaveDebounceMs = 1500;

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static readonly Regex LogNameRegex = new(
            @"识别玩家名：(.+?)（UID (\d+)）", RegexOptions.Compiled);

        private readonly object _lock = new();
        private readonly object _saveLock = new();
        private readonly Dictionary<string, PlayerInfoCacheEntry> _entries = new(StringComparer.Ordinal);
        private readonly string _cachePath;
        private readonly ILogService _log;
        private Timer? _saveTimer;
        private bool _dirty;
        private bool _disposed;

        public PlayerInfoCacheService(ILogService log)
        {
            _log = log;
            _cachePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "PlayerInfoCache.json");
            Load();
        }

        private void Load()
        {
            try
            {
                if (File.Exists(_cachePath))
                {
                    var loaded = JsonSerializer.Deserialize<List<PlayerInfoCacheEntry>>(File.ReadAllText(_cachePath), JsonOptions);
                    if (loaded != null)
                    {
                        foreach (var entry in loaded)
                        {
                            if (entry == null || string.IsNullOrWhiteSpace(entry.Uid)) continue;
                            _entries[entry.Uid] = entry;
                        }
                    }
                    _log.LogDebug($"[CACHE] 已加载玩家资料缓存 {_entries.Count} 条");
                    return;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[CACHE] 读取 PlayerInfoCache.json 失败，改为从历史日志恢复：{ex.Message}");
            }

            int seeded = SeedFromLogs();
            if (seeded > 0)
            {
                _dirty = true;
                _log.LogDebug($"[CACHE] 首次启动，已从历史日志恢复 {seeded} 条玩家名缓存");
                Save();
            }
        }

        /// <summary>首次启动兼容：旧版本没有缓存文件，从 Logs 目录的历史日志中把已识别过的玩家名捞回来。</summary>
        private int SeedFromLogs()
        {
            try
            {
                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");
                if (!Directory.Exists(logDir)) return 0;

                int seeded = 0;
                foreach (string file in Directory.EnumerateFiles(logDir, "*.txt"))
                {
                    try
                    {
                        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var sr = new StreamReader(fs);
                        // 逐行读取而不是 ReadToEnd().Split：历史日志可能很大，流式读取避免启动瞬间分配整份文件加行数组。
                        while (sr.ReadLine() is { } line)
                        {
                            var match = LogNameRegex.Match(line);
                            if (!match.Success) continue;
                            string name = match.Groups[1].Value.Trim();
                            string uid = match.Groups[2].Value;
                            if (name.Length == 0 || uid.Length == 0) continue;

                            if (!_entries.TryGetValue(uid, out var entry))
                            {
                                entry = new PlayerInfoCacheEntry { Uid = uid };
                                _entries[uid] = entry;
                                seeded++;
                            }
                            entry.Name = name;
                            entry.UpdatedAtUtcTicks = DateTime.UtcNow.Ticks;
                        }
                    }
                    catch
                    {
                        continue;
                    }
                }
                return seeded;
            }
            catch
            {
                return 0;
            }
        }

        public bool TryGet(string uid, out PlayerInfoCacheEntry entry)
        {
            lock (_lock)
            {
                if (_entries.TryGetValue(uid, out var found))
                {
                    entry = found.Clone();
                    return true;
                }
            }
            entry = null!;
            return false;
        }

        public IReadOnlyList<PlayerInfoCacheEntry> GetAll()
        {
            lock (_lock)
            {
                return _entries.Values.Select(e => e.Clone()).ToList();
            }
        }

        public void Remember(PlayerInfoCacheEntry entry)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Uid)) return;
            bool hasData = !string.IsNullOrWhiteSpace(entry.Name)
                           || entry.ProfessionId > 0
                           || entry.SeasonStrength > 0
                           || entry.FightPoint > 0
                           || entry.RoleLevel > 0
                           || entry.SeasonLevel > 0
                           || !string.IsNullOrWhiteSpace(entry.SchoolName);
            if (!hasData) return;

            lock (_lock)
            {
                if (_disposed) return;
                entry.UpdatedAtUtcTicks = DateTime.UtcNow.Ticks;
                _entries[entry.Uid] = entry.Clone();

                if (_entries.Count > MaxEntries)
                {
                    foreach (var old in _entries.Values.OrderBy(e => e.UpdatedAtUtcTicks).Take(_entries.Count - MaxEntries).ToList())
                        _entries.Remove(old.Uid);
                }

                _dirty = true;
                _saveTimer ??= new Timer(_ => Save(), null, SaveDebounceMs, Timeout.Infinite);
                try { _saveTimer.Change(SaveDebounceMs, Timeout.Infinite); } catch { }
            }
        }

        public void Save()
        {
            // 防抖计时器与退出 Dispose 可能同时进入 Save：串行化写盘，避免两者写同一个 .tmp 互相覆盖或抛共享冲突。
            lock (_saveLock)
            {
                List<PlayerInfoCacheEntry> snapshot;
                lock (_lock)
                {
                    if (!_dirty) return;
                    _dirty = false;
                    snapshot = _entries.Values.Select(e => e.Clone()).OrderBy(e => e.Uid).ToList();
                }

                try
                {
                    string tmpPath = _cachePath + ".tmp";
                    File.WriteAllText(tmpPath, JsonSerializer.Serialize(snapshot, JsonOptions));
                    File.Move(tmpPath, _cachePath, overwrite: true);
                }
                catch (Exception ex)
                {
                    // 写盘失败时恢复脏标记，下一次防抖/退出时还会重试，不能提前清掉导致数据永久丢失。
                    lock (_lock) _dirty = true;
                    _log.LogWarning($"[CACHE] 保存 PlayerInfoCache.json 失败：{ex.Message}");
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                _saveTimer?.Dispose();
                _saveTimer = null;
            }
            Save();
        }
    }
}