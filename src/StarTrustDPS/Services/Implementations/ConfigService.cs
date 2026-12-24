using System.IO;
using System.Text.Json;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    public sealed class ConfigService : IConfigService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _configPath;
        private readonly ILogService _log;

        public AppConfig Current { get; private set; } = new();

        public ConfigService(ILogService log)
        {
            _log = log;
            _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
            Load();
        }

        public void Load()
        {
            try
            {
                if (File.Exists(_configPath))
                {
                    var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(_configPath), JsonOptions);
                    if (cfg != null) Current = cfg;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[CONFIG] 读取 config.json 失败，使用默认配置：{ex.Message}");
                Current = new AppConfig();
            }

            // 旧仓库地址迁移：历史配置里若还是旧默认更新源，切换到 TrustStar 仓库
            if (string.Equals(Current.UpdateFeedUrl?.Trim(),
                    "https://raw.githubusercontent.com/StarTrustDPS/StarTrustDPS/main/notice.json",
                    StringComparison.OrdinalIgnoreCase))
                Current.UpdateFeedUrl = AppConfig.DefaultUpdateFeedUrl;

            // 打桩计时兜底：非法值回到默认 3 分钟
            if (Current.DummyTimerSeconds < 10 || Current.DummyTimerSeconds > 7200)
                Current.DummyTimerSeconds = 180;
            Current.CaptureIntervalMs = Math.Clamp(Current.CaptureIntervalMs <= 0 ? 50 : Current.CaptureIntervalMs, 10, 5000);
            Current.PipPosition = Math.Clamp(Current.PipPosition, 0, 3);
            if (string.IsNullOrWhiteSpace(Current.CaptureMode)) Current.CaptureMode = "① WGC";

            // 软弹弹问答：坐标/半径/遮罩位置非法值回到默认值
            Current.SoftballQuizOverlayAnchor = OverlayLayout.ParseOrDefault(Current.SoftballQuizOverlayAnchor).ToString();
            if (!IsFinite(Current.SoftballQuizZoneACenterX)) Current.SoftballQuizZoneACenterX = 212.6;
            if (!IsFinite(Current.SoftballQuizZoneACenterZ)) Current.SoftballQuizZoneACenterZ = 216.5;
            if (!IsFinite(Current.SoftballQuizZoneBCenterX)) Current.SoftballQuizZoneBCenterX = 221.4;
            if (!IsFinite(Current.SoftballQuizZoneBCenterZ)) Current.SoftballQuizZoneBCenterZ = 215.8;
            if (!IsFinite(Current.SoftballQuizZoneRadius) || Current.SoftballQuizZoneRadius < 0.5 || Current.SoftballQuizZoneRadius > 30)
                Current.SoftballQuizZoneRadius = 3.0;
            Current.SoftballQuizHoldMs = Math.Clamp(Current.SoftballQuizHoldMs < 0 ? 350 : Current.SoftballQuizHoldMs, 0, 5000);

            _log.VerboseEnabled = Current.EnableDebugLog;
            _log.TraceEnabled = Current.EnableTraceLog;
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(_configPath, JsonSerializer.Serialize(Current, JsonOptions));
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[CONFIG] 保存 config.json 失败：{ex.Message}");
            }
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}