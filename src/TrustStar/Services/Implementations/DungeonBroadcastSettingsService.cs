using System.IO;
using System.Text.Json;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 智能播报勾选状态：按副本 profile Id 与条目键存到 UserData\DungeonMonitor\DungeonBroadcastSettings.json。
    /// 缺失条目默认开启，只有用户取消勾选/重新勾选后才落盘，避免副本方案新增技能时被旧配置误关。
    /// </summary>
    public sealed class DungeonBroadcastSettingsService : IDungeonBroadcastSettingsService
    {
        private static readonly string StateDir = Path.Combine(AppContext.BaseDirectory, "UserData", "DungeonMonitor");
        private static readonly string StatePath = Path.Combine(StateDir, "DungeonBroadcastSettings.json");
        private static readonly string BadPath = StatePath + ".bad";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };

        private readonly ILogService _log;
        private readonly object _lock = new();
        private readonly Dictionary<string, Dictionary<string, bool>> _profiles = new(StringComparer.OrdinalIgnoreCase);

        public event Action? Changed;

        public DungeonBroadcastSettingsService(ILogService log)
        {
            _log = log;
            LoadCore();
        }

        public bool IsEnabled(string? profileId, string? itemKey)
        {
            if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(itemKey)) return true;
            lock (_lock)
            {
                if (!_profiles.TryGetValue(profileId, out var items)) return true;
                return !items.TryGetValue(itemKey, out bool enabled) || enabled;
            }
        }

        public void SetEnabled(string profileId, string itemKey, bool enabled)
        {
            if (string.IsNullOrWhiteSpace(profileId) || string.IsNullOrWhiteSpace(itemKey)) return;
            lock (_lock)
            {
                if (!_profiles.TryGetValue(profileId, out var items))
                {
                    items = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    _profiles[profileId] = items;
                }
                if (items.TryGetValue(itemKey, out bool existing) && existing == enabled) return;
                items[itemKey] = enabled;
                SaveCore();
                _log.LogDebug($"[DUNGEON-SMART] 播报勾选变更：{profileId}/{itemKey} → {(enabled ? "播报" : "关闭")}");
            }
            Changed?.Invoke();
        }

        private void LoadCore()
        {
            lock (_lock)
            {
                try
                {
                    if (!File.Exists(StatePath)) return;
                    var state = JsonSerializer.Deserialize<DungeonBroadcastSettings>(File.ReadAllText(StatePath), JsonOptions);
                    if (state?.Profiles == null) return;
                    foreach (var kv in state.Profiles)
                    {
                        if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
                        var items = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                        foreach (var item in kv.Value)
                        {
                            if (!string.IsNullOrWhiteSpace(item.Key)) items[item.Key] = item.Value;
                        }
                        _profiles[kv.Key] = items;
                    }
                }
                catch (Exception ex)
                {
                    TryBackupBad();
                    _profiles.Clear();
                    _log.LogWarning($"[DUNGEON-SMART] 播报勾选配置损坏，已重建默认（全部勾选）: {ex.Message}");
                }
            }
        }

        private void SaveCore()
        {
            try
            {
                Directory.CreateDirectory(StateDir);
                var snapshot = new DungeonBroadcastSettings
                {
                    Profiles = _profiles.ToDictionary(
                        kv => kv.Key,
                        kv => kv.Value.ToDictionary(i => i.Key, i => i.Value),
                        StringComparer.OrdinalIgnoreCase),
                };
                string tmp = StatePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions));
                File.Move(tmp, StatePath, overwrite: true);
            }
            catch (Exception ex)
            {
                _log.LogError($"[DUNGEON-SMART] 播报勾选配置保存失败: {ex.Message}");
            }
        }

        private void TryBackupBad()
        {
            try
            {
                if (!File.Exists(StatePath)) return;
                File.Copy(StatePath, BadPath, overwrite: true);
                _log.LogWarning($"[DUNGEON-SMART] 损坏的播报勾选配置已备份为 {Path.GetFileName(BadPath)}");
            }
            catch (Exception ex)
            {
                _log.LogError($"[DUNGEON-SMART] 损坏的播报勾选配置备份失败: {ex.Message}");
            }
        }
    }
}