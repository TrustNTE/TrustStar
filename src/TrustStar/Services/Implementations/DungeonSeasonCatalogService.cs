using System.IO;
using System.Text.Json;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>读取 Assets\Data\DungeonMonitor\dungeon_seasons.json：每个赛季一份副本清单，从上到下按 S5 → S1 排序。</summary>
    public sealed class DungeonSeasonCatalogService : IDungeonSeasonCatalogService
    {
        private const string FileName = "dungeon_seasons.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        private readonly ILogService _log;
        private readonly object _lock = new();
        private List<DungeonSeasonInfo> _seasons = new();

        public IReadOnlyList<DungeonSeasonInfo> Seasons => _seasons;

        public DungeonSeasonCatalogService(ILogService log)
        {
            _log = log;
            LoadCore();
        }

        private static string CatalogPath =>
            Path.Combine(AppContext.BaseDirectory, "Assets", "Data", "DungeonMonitor", FileName);

        private void LoadCore()
        {
            lock (_lock)
            {
                string path = CatalogPath;
                if (!File.Exists(path))
                {
                    _log.LogWarning("[DUNGEON] 赛季副本目录缺失，副本监控页将没有赛季分类");
            _log.LogDebug($"[DUNGEON] 赛季副本目录路径：{path}");
                    _seasons = new List<DungeonSeasonInfo>();
                    return;
                }

                try
                {
                    var catalog = JsonSerializer.Deserialize<DungeonSeasonCatalog>(File.ReadAllText(path), JsonOptions);
                    string current = catalog?.CurrentSeason ?? string.Empty;
                    var list = new List<DungeonSeasonInfo>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var season in catalog?.Seasons ?? new List<DungeonSeasonInfo>())
                    {
                        if (season == null || string.IsNullOrWhiteSpace(season.Id)) continue;
                        if (!seen.Add(season.Id)) continue;

                        season.Dungeons = (season.Dungeons ?? new List<DungeonSeasonDungeon>())
                            .Where(d => d != null && !string.IsNullOrWhiteSpace(d.ProfileId))
                            .ToList();
                        season.IsCurrentSeason = string.Equals(season.Id, current, StringComparison.OrdinalIgnoreCase);
                        list.Add(season);
                    }

                    list.Sort((a, b) => SeasonOrder(b.Id).CompareTo(SeasonOrder(a.Id)));
                    _seasons = list;
                }
                catch (Exception ex)
                {
                    _log.LogError($"[DUNGEON] 赛季副本目录解析失败: {ex.Message}");
                    _seasons = new List<DungeonSeasonInfo>();
                }
            }
        }

        /// <summary>把赛季 Id（S1~S5）换成可比较的序号，保证左栏从上到下是 S5 → S1。</summary>
        private static int SeasonOrder(string id)
        {
            if (!string.IsNullOrEmpty(id) && id.Length > 1 && (id[0] == 'S' || id[0] == 's')
                && int.TryParse(id[1..], out int number))
            {
                return number;
            }
            return 0;
        }
    }
}