using System.Text.RegularExpressions;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 副本方案自动识别：先用场景 ID 精确匹配 auto_&lt;场景ID&gt; 方案，再用场景表名称匹配副本显示名。
    /// 名称匹配兼容「不稳定空间·蚀·巨塔遗迹」这类带难度/玩法前缀的正式场景名（取「·」后的核心副本名并做后缀匹配）。
    /// 索引只在首次识别时按已加载的副本方案构建一次。
    /// </summary>
    public sealed class DungeonAutoIdentifyService : IDungeonAutoIdentifyService
    {
        private static readonly Regex AutoIdRegex = new(@"^auto_(\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IDungeonMonitorService _monitor;
        private readonly ISceneCatalogService _sceneCatalog;
        private readonly IDungeonSeasonCatalogService _seasonCatalog;

        private readonly object _indexGate = new();
        private Index? _index;

        public DungeonAutoIdentifyService(
            IDungeonMonitorService monitor,
            ISceneCatalogService sceneCatalog,
            IDungeonSeasonCatalogService seasonCatalog)
        {
            _monitor = monitor;
            _sceneCatalog = sceneCatalog;
            _seasonCatalog = seasonCatalog;
        }

        public DungeonIdentificationResult? Identify(PlayerStateSnapshot state)
        {
            if (!state.HasSceneInfo) return null;

            SceneCatalogEntry? entry = state.SceneId > 0 ? _sceneCatalog.FindById(state.SceneId) : null;
            entry ??= !string.IsNullOrWhiteSpace(state.SceneName) ? _sceneCatalog.FindByName(state.SceneName) : null;

            // 只有副本类场景参与自动识别；大世界/家园/协会等直接忽略
            if (entry != null && entry.Category != SceneCategory.Dungeon) return null;

            string sceneName = entry?.Name ?? state.SceneName ?? string.Empty;
            Index index = GetIndex();

            if (state.SceneId > 0 && index.BySceneId.TryGetValue(state.SceneId, out var byId))
            {
                return new DungeonIdentificationResult
                {
                    Profile = byId,
                    SceneId = state.SceneId,
                    SceneName = sceneName,
                    MatchReason = $"场景ID {state.SceneId} 匹配方案 {byId.Id}"
                };
            }

            string normalizedScene = NormalizeName(sceneName);
            if (normalizedScene.Length == 0) return null;

            if (index.ByFullName.TryGetValue(normalizedScene, out var exact))
            {
                return new DungeonIdentificationResult
                {
                    Profile = exact,
                    SceneId = state.SceneId,
                    SceneName = sceneName,
                    MatchReason = $"场景名「{sceneName}」精确匹配方案 {exact.Id}"
                };
            }

            // 正式场景名常带玩法/难度前缀（不稳定空间·蚀·xxx）；用核心副本名做后缀匹配，最长核心名优先
            DungeonProfile? suffixMatch = null;
            string suffixCore = string.Empty;
            foreach (var candidate in index.CoreNames)
            {
                if (candidate.Core.Length < 2) continue;
                bool hit = normalizedScene == candidate.Core || normalizedScene.EndsWith(candidate.Core, StringComparison.Ordinal);
                if (!hit || candidate.Core.Length <= suffixCore.Length) continue;
                suffixMatch = candidate.Profile;
                suffixCore = candidate.Core;
            }
            if (suffixMatch != null)
            {
                return new DungeonIdentificationResult
                {
                    Profile = suffixMatch,
                    SceneId = state.SceneId,
                    SceneName = sceneName,
                    MatchReason = $"场景名「{sceneName}」按核心副本名「{suffixCore}」匹配方案 {suffixMatch.Id}"
                };
            }

            return null;
        }

        private Index GetIndex()
        {
            lock (_indexGate)
            {
                return _index ??= BuildIndex();
            }
        }

        private Index BuildIndex()
        {
            var index = new Index();

            // 赛季目录里的正式名作为别名（如「不稳定空间·弥妄·巨龙爪痕」与 profile.DungeonName 不完全一致时兜底）
            var seasonAliases = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var season in _seasonCatalog.Seasons)
            {
                foreach (var entry in season.Dungeons)
                {
                    if (string.IsNullOrWhiteSpace(entry.ProfileId) || string.IsNullOrWhiteSpace(entry.Name)) continue;
                    if (!seasonAliases.TryGetValue(entry.ProfileId, out var names))
                    {
                        names = new List<string>();
                        seasonAliases[entry.ProfileId] = names;
                    }
                    names.Add(entry.Name);
                }
            }

            foreach (var profile in _monitor.AvailableProfiles)
            {
                if (profile == null || string.IsNullOrWhiteSpace(profile.Id)) continue;

                var idMatch = AutoIdRegex.Match(profile.Id.Trim());
                if (idMatch.Success && int.TryParse(idMatch.Groups[1].Value, out int sceneId) && sceneId > 0)
                    index.BySceneId[sceneId] = profile;

                var names = new List<string?> { profile.DungeonName, SplitBeforeDot(profile.Name) };
                if (seasonAliases.TryGetValue(profile.Id, out var aliases)) names.AddRange(aliases);
                foreach (string? raw in names)
                {
                    string full = NormalizeName(raw);
                    if (full.Length > 0 && !index.ByFullName.ContainsKey(full)) index.ByFullName[full] = profile;
                    string core = CoreName(raw);
                    if (core.Length > 0) index.CoreNames.Add((core, profile));
                }
            }

            // 去重：同一核心名可能来自同一副本的多个别名
            var seen = new HashSet<string>(StringComparer.Ordinal);
            index.CoreNames = index.CoreNames
                .GroupBy(x => x.Core + "|" + x.Profile.Id, StringComparer.Ordinal)
                .Select(g => g.First())
                .OrderByDescending(x => x.Core.Length)
                .ToList();
            return index;
        }

        private static string? SplitBeforeDot(string? profileName)
        {
            if (string.IsNullOrWhiteSpace(profileName)) return null;
            int idx = profileName.IndexOf(" · ", StringComparison.Ordinal);
            return idx > 0 ? profileName[..idx] : profileName;
        }

        private static string CoreName(string? name)
        {
            string normalized = NormalizeName(name);
            if (normalized.Length == 0) return string.Empty;
            int idx = normalized.LastIndexOf('·');
            return idx >= 0 && idx < normalized.Length - 1 ? normalized[(idx + 1)..] : normalized;
        }

        private static string NormalizeName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            return name.Trim().Replace(" ", string.Empty);
        }

        private sealed class Index
        {
            public Dictionary<int, DungeonProfile> BySceneId { get; } = new();
            public Dictionary<string, DungeonProfile> ByFullName { get; } = new(StringComparer.Ordinal);
            public List<(string Core, DungeonProfile Profile)> CoreNames { get; set; } = new();
        }
    }
}