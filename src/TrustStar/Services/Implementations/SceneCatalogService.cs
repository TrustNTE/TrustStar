using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 读取 Assets\Data\SceneCatalog\scene_catalog.json：
    /// 由 SceneTable.json 与副本总目录.csv 合并生成的 813 个场景（大世界地图、副本、家园/协会等）。
    /// </summary>
    public sealed class SceneCatalogService : ISceneCatalogService
    {
        private const string RelativePath = @"Assets\Data\SceneCatalog\scene_catalog.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly Regex ChannelSuffixRegex = new(
            @"^(?<base>.+?)(?:\s*(?:第)?\d+\s*(?:线|[xX]|频道|分线))$",
            RegexOptions.Compiled);

        private readonly ILogService _log;
        private readonly object _lock = new();
        private Dictionary<int, SceneCatalogEntry> _byId = new();
        private Dictionary<string, SceneCatalogEntry> _byName = new(StringComparer.OrdinalIgnoreCase);

        public int Count
        {
            get { lock (_lock) return _byId.Count; }
        }

        public SceneCatalogService(ILogService log)
        {
            _log = log;
            LoadCore();
        }

        private static string CatalogPath => Path.Combine(AppContext.BaseDirectory, RelativePath);

        private void LoadCore()
        {
            lock (_lock)
            {
                string path = CatalogPath;
                if (!File.Exists(path))
                {
                    _log.LogWarning("[玩家状态] 场景目录缺失，只能保留服务端下发的场景名，无法按 ID 解析地图/副本名");
            _log.LogDebug($"[玩家状态] 场景目录路径：{path}");
                    return;
                }

                try
                {
                    string json = File.ReadAllText(path);
                    var file = JsonSerializer.Deserialize<SceneCatalogFile>(json, JsonOptions);
                    var byId = new Dictionary<int, SceneCatalogEntry>();
                    var byName = new Dictionary<string, SceneCatalogEntry>(StringComparer.OrdinalIgnoreCase);

                    foreach (var entry in file?.Scenes ?? new List<SceneCatalogEntry>())
                    {
                        if (entry == null || entry.Id <= 0 || string.IsNullOrWhiteSpace(entry.Name)) continue;
                        if (!byId.TryAdd(entry.Id, entry)) continue;

                        // 同名场景（例如大世界「阿斯特里斯」与室内子场景）以场景表里 ID 更小的为主，
                        // 大世界地图在最前面，按名称反查时优先命中大世界。
                        byName.TryAdd(entry.Name.Trim(), entry);
                        if (entry.Aliases != null)
                        {
                            foreach (var alias in entry.Aliases)
                            {
                                if (!string.IsNullOrWhiteSpace(alias)) byName.TryAdd(alias.Trim(), entry);
                            }
                        }
                    }

                    _byId = byId;
                    _byName = byName;
                    _log.LogDebug($"[玩家状态] 场景目录已加载：{byId.Count} 个场景");
                }
                catch (Exception ex)
                {
                    _byId = new Dictionary<int, SceneCatalogEntry>();
                    _byName = new Dictionary<string, SceneCatalogEntry>(StringComparer.OrdinalIgnoreCase);
                    _log.LogError($"[玩家状态] 场景目录解析失败：{ex.Message}");
                }
            }
        }

        public SceneCatalogEntry? FindById(int sceneId)
        {
            if (sceneId <= 0) return null;
            lock (_lock)
                return _byId.TryGetValue(sceneId, out var entry) ? entry : null;
        }

        public SceneCatalogEntry? FindByName(string sceneName)
        {
            if (string.IsNullOrWhiteSpace(sceneName)) return null;
            string trimmed = sceneName.Trim().TrimEnd('\0').Trim();

            lock (_lock)
            {
                if (_byName.TryGetValue(trimmed, out var entry)) return entry;

                var match = ChannelSuffixRegex.Match(trimmed);
                if (match.Success && _byName.TryGetValue(match.Groups["base"].Value.Trim(), out entry))
                    return entry;
            }
            return null;
        }
    }
}