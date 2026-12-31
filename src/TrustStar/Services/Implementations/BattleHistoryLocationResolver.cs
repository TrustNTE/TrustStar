using System.Text.RegularExpressions;
using TrustStar.Models;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 把玩家状态里的场景 ID/场景名解析成历史记录需要的场地 ID、副本名与 Boss 名：
    /// 优先按 auto_场景ID 匹配副本方案，其次按场景名/别名匹配（覆盖 qianhun_rest 这类非自动方案）。
    /// </summary>
    public static class BattleHistoryLocationResolver
    {
        private static readonly Regex ChannelSuffixRegex = new(
            @"\s*(?:第)?\d+\s*(?:线|[xX]|频道|分线)$",
            RegexOptions.Compiled);

        public static BattleHistoryLocationInfo Resolve(
            int sceneId,
            string? sceneName,
            string? rawSceneName,
            IReadOnlyList<DungeonProfile>? profiles,
            ISceneCatalogService? sceneCatalog)
        {
            string strippedRaw = StripChannelSuffix(rawSceneName);
            SceneCatalogEntry? entry = null;
            if (sceneId > 0)
                entry = sceneCatalog?.FindById(sceneId);
            else
            {
                string lookupName = !string.IsNullOrWhiteSpace(sceneName) ? sceneName : strippedRaw;
                if (!string.IsNullOrWhiteSpace(lookupName) && lookupName != "未知场景")
                    entry = sceneCatalog?.FindByName(lookupName);
                if (entry != null) sceneId = entry.Id;
            }

            string resolvedSceneName = FirstNonEmpty(entry?.Name, sceneName, strippedRaw, "未知场景");
            var candidates = BuildNameCandidates(resolvedSceneName, sceneName, strippedRaw, entry);

            DungeonProfile? profile = null;
            if (sceneId > 0 && profiles is { Count: > 0 })
            {
                string autoId = $"auto_{sceneId}";
                foreach (var item in profiles)
                {
                    if (item != null && string.Equals(item.Id, autoId, StringComparison.OrdinalIgnoreCase))
                    {
                        profile = item;
                        break;
                    }
                }
            }

            if (profile == null && profiles is { Count: > 0 })
                profile = MatchByName(candidates, profiles);

            if (profile == null)
            {
                return new BattleHistoryLocationInfo(
                    sceneId,
                    resolvedSceneName,
                    resolvedSceneName,
                    "—",
                    string.Empty);
            }

            string dungeonName = FirstNonEmpty(profile.DungeonName, profile.Name, resolvedSceneName);
            string bossName = string.IsNullOrWhiteSpace(profile.BossName) ? "—" : profile.BossName.Trim();
            return new BattleHistoryLocationInfo(
                sceneId,
                resolvedSceneName,
                dungeonName,
                bossName,
                profile.Id ?? string.Empty);
        }

        private static List<string> BuildNameCandidates(
            string resolvedSceneName,
            string? sceneName,
            string strippedRaw,
            SceneCatalogEntry? entry)
        {
            var candidates = new List<string>(6);
            AddCandidate(candidates, resolvedSceneName);
            AddCandidate(candidates, sceneName);
            AddCandidate(candidates, strippedRaw);
            if (entry != null)
            {
                AddCandidate(candidates, entry.Name);
                if (entry.Aliases != null)
                {
                    foreach (string alias in entry.Aliases)
                        AddCandidate(candidates, alias);
                }
            }
            return candidates;
        }

        private static void AddCandidate(List<string> candidates, string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string normalized = StripChannelSuffix(name).Trim();
            if (normalized.Length == 0 || normalized == "未知场景") return;
            if (!candidates.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                candidates.Add(normalized);
        }

        private static DungeonProfile? MatchByName(List<string> candidates, IReadOnlyList<DungeonProfile> profiles)
        {
            if (candidates.Count == 0) return null;
            DungeonProfile? best = null;
            int bestScore = 0;
            int bestLength = 0;
            foreach (var profile in profiles)
            {
                if (profile == null) continue;
                string dungeonName = (profile.DungeonName ?? string.Empty).Trim();
                string displayName = (profile.Name ?? string.Empty).Trim();
                foreach (string candidate in candidates)
                {
                    int score = 0;
                    if (dungeonName.Length > 0 && string.Equals(candidate, dungeonName, StringComparison.OrdinalIgnoreCase))
                        score = 3;
                    else if (displayName.Length > 0 && string.Equals(candidate, displayName, StringComparison.OrdinalIgnoreCase))
                        score = 2;
                    else if (dungeonName.Length >= 2 && candidate.Contains(dungeonName, StringComparison.OrdinalIgnoreCase))
                        score = 1;
                    else if (dungeonName.Length >= 2 && dungeonName.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                        score = 1;
                    if (score > bestScore || (score == bestScore && score > 0 && dungeonName.Length > bestLength))
                    {
                        best = profile;
                        bestScore = score;
                        bestLength = dungeonName.Length;
                    }
                }
            }
            return best;
        }

        private static string StripChannelSuffix(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            return ChannelSuffixRegex.Replace(name.Trim(), string.Empty).Trim();
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            foreach (string? value in values)
            {
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
            return string.Empty;
        }
    }
}
