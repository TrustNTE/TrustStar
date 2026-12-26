using System.Diagnostics;
using System.IO;
using System.Text.Json;
using StarTrustDPS.Models.VersionActivity;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    public sealed class VersionActivityCatalogService : IVersionActivityCatalogService
    {
        private const string OfficialFileName = "activities.json";
        private const string TestFileName = "activities.test.json";

        private static readonly string CatalogDir =
            Path.Combine(AppContext.BaseDirectory, "UserData", "VersionActivities");

        internal static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
        };

        private readonly ILogService _log;
        private readonly IConfigService _config;
        private readonly object _lock = new();
        private List<VersionActivityInfo> _activities = new();

        public event EventHandler? CatalogChanged;

        public IReadOnlyList<VersionActivityInfo> Activities => _activities;

        public VersionActivityCatalogService(ILogService log, IConfigService config)
        {
            _log = log;
            _config = config;
            LoadCore();
        }

        public VersionActivityInfo? FindById(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (_lock)
                return _activities.FirstOrDefault(a =>
                    string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        public void Reload()
        {
            LoadCore();
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }

        private void LoadCore()
        {
            lock (_lock)
            {
                var list = new List<VersionActivityInfo>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                AppendFile(Path.Combine(CatalogDir, OfficialFileName), seen, list, official: true);

                var cfg = _config.Current;
                if (cfg.IsDeveloperMode || Debugger.IsAttached)
                    AppendFile(Path.Combine(CatalogDir, TestFileName), seen, list, official: false);

                _activities = list
                    .OrderByDescending(a => a.StageKind == VersionStage.Current)
                    .ThenByDescending(a => a, VersionComparer.Instance)
                    .ThenBy(a => a.SortOrder)
                    .ThenBy(a => a.Title, StringComparer.CurrentCulture)
                    .ToList();
            }
        }

        private void AppendFile(string path, HashSet<string> seen, List<VersionActivityInfo> sink, bool official)
        {
            string file = Path.GetFileName(path);
            if (!File.Exists(path))
            {
                _log.LogWarning(official
                    ? $"[版本活动] 官方目录缺失: {path}（页面将显示空态）"
                    : $"[版本活动] 测试目录不存在，跳过: {path}");
                return;
            }

            VersionActivityCatalog? catalog;
            try
            {
                catalog = JsonSerializer.Deserialize<VersionActivityCatalog>(File.ReadAllText(path), JsonOptions);
            }
            catch (Exception ex)
            {
                _log.LogError($"[版本活动] 目录解析失败({file}): {ex.Message}");
                return;
            }

            if (catalog?.Activities == null) return;

            foreach (var info in catalog.Activities)
            {
                if (!Validate(info, seen, official, file)) continue;
                sink.Add(info);
            }

            var currentItems = catalog.Activities
                .Where(a => a.Enabled &&
                            string.Equals(a.Stage, nameof(VersionStage.Current), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (currentItems.Count > 0 &&
                !string.IsNullOrEmpty(catalog.CurrentVersion) &&
                currentItems.Any(a => !string.Equals(a.Version, catalog.CurrentVersion, StringComparison.OrdinalIgnoreCase)))
            {
                _log.LogWarning(
                    $"[版本活动] {file}: currentVersion({catalog.CurrentVersion}) 与部分 Current 条目的 version 不一致，分类一律以 stage 为准。");
            }
        }

        private bool Validate(VersionActivityInfo info, HashSet<string> seen, bool official, string file)
        {
            string src = official ? "官方" : "测试";
            if (info == null) return false;

            if (string.IsNullOrWhiteSpace(info.Id))
            {
                _log.LogWarning($"[版本活动] {src}目录({file}) 存在空 Id 条目，已跳过");
                return false;
            }
            if (!seen.Add(info.Id))
            {
                _log.LogWarning($"[版本活动] {src}目录({file}) Id 重复: {info.Id}，已跳过后出现的条目");
                return false;
            }
            if (string.IsNullOrWhiteSpace(info.Title) || string.IsNullOrWhiteSpace(info.Version))
            {
                _log.LogWarning($"[版本活动] {src}目录({file}) 条目 {info.Id} 缺少 Title/Version，已跳过");
                return false;
            }
            if (!Enum.TryParse<VersionStage>(info.Stage, ignoreCase: true, out var stage) ||
                (stage != VersionStage.Current && stage != VersionStage.History))
            {
                _log.LogWarning(
                    $"[版本活动] {src}目录({file}) 条目 {info.Id} stage 非法: \"{info.Stage}\"（仅允许 Current/History），已跳过");
                return false;
            }
            if (!info.Enabled) return false;

            info.StageKind = stage;
            return true;
        }

        private sealed class VersionComparer : IComparer<VersionActivityInfo>
        {
            public static readonly VersionComparer Instance = new();

            public int Compare(VersionActivityInfo? x, VersionActivityInfo? y)
            {
                var vx = Version.TryParse(x?.Version, out var a) ? a : null;
                var vy = Version.TryParse(y?.Version, out var b) ? b : null;
                if (vx != null && vy != null) return vy.CompareTo(vx);
                return string.Compare(y?.Version, x?.Version, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}