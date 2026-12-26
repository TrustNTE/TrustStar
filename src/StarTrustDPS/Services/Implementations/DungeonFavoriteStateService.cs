using System.IO;
using System.Text.Json;
using StarTrustDPS.Models.DungeonMonitor;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>副本卡片上的收藏 / 喜欢状态：按副本 profile Id 存到 UserData\DungeonMonitor\DungeonFavoriteState.json。</summary>
    public sealed class DungeonFavoriteStateService : IDungeonFavoriteStateService
    {
        private static readonly string StateDir =
            Path.Combine(AppContext.BaseDirectory, "UserData", "DungeonMonitor");

        private static readonly string StatePath = Path.Combine(StateDir, "DungeonFavoriteState.json");
        private static readonly string BadPath = StatePath + ".bad";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };

        private readonly ILogService _log;
        private readonly object _lock = new();
        private readonly HashSet<string> _favorites = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _likes = new(StringComparer.OrdinalIgnoreCase);

        public event EventHandler? StateChanged;

        public DungeonFavoriteStateService(ILogService log)
        {
            _log = log;
            LoadCore();
        }

        public bool IsFavorite(string profileId) =>
            !string.IsNullOrWhiteSpace(profileId) && _favorites.Contains(profileId);

        public bool IsLiked(string profileId) =>
            !string.IsNullOrWhiteSpace(profileId) && _likes.Contains(profileId);

        public bool ToggleFavorite(string profileId) => Toggle(_favorites, profileId, "收藏");

        public bool ToggleLike(string profileId) => Toggle(_likes, profileId, "喜欢");

        private bool Toggle(HashSet<string> set, string profileId, string kind)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return false;
            lock (_lock)
            {
                bool now;
                if (set.Remove(profileId)) now = false;
                else { set.Add(profileId); now = true; }

                SaveCore();
                _log.Log($"[副本监控] {kind} {profileId} → {(now ? "开" : "关")}");
                StateChanged?.Invoke(this, EventArgs.Empty);
                return now;
            }
        }

        private void LoadCore()
        {
            lock (_lock)
            {
                try
                {
                    if (!File.Exists(StatePath)) return;
                    var state = JsonSerializer.Deserialize<DungeonFavoriteState>(File.ReadAllText(StatePath), JsonOptions);
                    if (state == null) return;
                    foreach (var id in state.Favorites)
                        if (!string.IsNullOrWhiteSpace(id)) _favorites.Add(id);
                    foreach (var id in state.Likes)
                        if (!string.IsNullOrWhiteSpace(id)) _likes.Add(id);
                }
                catch (Exception ex)
                {
                    TryBackupBad();
                    _favorites.Clear();
                    _likes.Clear();
                    _log.LogWarning($"[DUNGEON] 收藏/喜欢状态文件损坏，已重建默认: {ex.Message}");
                }
            }
        }

        private void SaveCore()
        {
            try
            {
                Directory.CreateDirectory(StateDir);
                var snapshot = new DungeonFavoriteState
                {
                    Favorites = _favorites.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                    Likes = _likes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
                };
                string tmp = StatePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, JsonOptions));
                File.Move(tmp, StatePath, overwrite: true);
            }
            catch (Exception ex)
            {
                _log.LogError($"[DUNGEON] 收藏/喜欢状态保存失败: {ex.Message}");
            }
        }

        private void TryBackupBad()
        {
            try
            {
                if (File.Exists(StatePath))
                {
                    File.Copy(StatePath, BadPath, overwrite: true);
                    _log.LogWarning($"[DUNGEON] 损坏的状态文件已备份为 {Path.GetFileName(BadPath)}");
                }
            }
            catch (Exception ex)
            {
                _log.LogError($"[DUNGEON] 损坏的状态文件备份失败: {ex.Message}");
            }
        }
    }
}