using System.IO;
using System.Text.Json;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Models.Input;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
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

        public event Action? Changed;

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

            // 快捷键：旧配置没有该字段时初始化为空表，避免监听与设置页访问空引用
            if (Current.HotKeySettings == null) Current.HotKeySettings = new();
            // 旧配置没有桌面分身节点时初始化默认值，避免窗口首次打开访问空引用
            if (Current.ChildSession == null) Current.ChildSession = new();

            // 打桩计时兜底：非法值回到默认 3 分钟
            if (Current.DummyTimerSeconds < 10 || Current.DummyTimerSeconds > 7200)
                Current.DummyTimerSeconds = 180;

            // DPS 统计：空闲自动刷新默认 30 秒（0 = 关闭），换场景自动清空默认开启
            if (Current.DpsIdleResetSeconds < 0) Current.DpsIdleResetSeconds = 30;
            if (Current.DpsIdleResetSeconds > 3600) Current.DpsIdleResetSeconds = 3600;
            Current.CaptureIntervalMs = Math.Clamp(Current.CaptureIntervalMs <= 0 ? 50 : Current.CaptureIntervalMs, 10, 5000);

            // 伤害排行显示：透明度非法值回默认，列显示开关缺失时保持默认全选（true）
            if (!IsFinite(Current.RankingBackgroundOpacity)) Current.RankingBackgroundOpacity = 1.0;
            Current.RankingBackgroundOpacity = Math.Clamp(Current.RankingBackgroundOpacity, 0.0, 1.0);
            if (!IsFinite(Current.RankingDataOpacity)) Current.RankingDataOpacity = 1.0;
            Current.RankingDataOpacity = Math.Clamp(Current.RankingDataOpacity, 0.1, 1.0);

            // 伤害排行各列宽度/间隔权重：非法值回默认，过低会让列被压扁、过高会挤掉其它列
            Current.RankingColIndexWeight = NormalizeRankingColumnWeight(Current.RankingColIndexWeight, AppConfig.DefaultRankingColIndexWeight);
            Current.RankingColNameWeight = NormalizeRankingColumnWeight(Current.RankingColNameWeight, AppConfig.DefaultRankingColNameWeight);
            Current.RankingColUidWeight = NormalizeRankingColumnWeight(Current.RankingColUidWeight, AppConfig.DefaultRankingColUidWeight);
            Current.RankingColProfessionWeight = NormalizeRankingColumnWeight(Current.RankingColProfessionWeight, AppConfig.DefaultRankingColProfessionWeight);
            Current.RankingColSchoolWeight = NormalizeRankingColumnWeight(Current.RankingColSchoolWeight, AppConfig.DefaultRankingColSchoolWeight);
            Current.RankingColSeasonLevelWeight = NormalizeRankingColumnWeight(Current.RankingColSeasonLevelWeight, AppConfig.DefaultRankingColSeasonLevelWeight);
            Current.RankingColSeasonStrengthWeight = NormalizeRankingColumnWeight(Current.RankingColSeasonStrengthWeight, AppConfig.DefaultRankingColSeasonStrengthWeight);
            Current.RankingColFightPointWeight = NormalizeRankingColumnWeight(Current.RankingColFightPointWeight, AppConfig.DefaultRankingColFightPointWeight);
            Current.RankingColTotalDamageWeight = NormalizeRankingColumnWeight(Current.RankingColTotalDamageWeight, AppConfig.DefaultRankingColTotalDamageWeight);
            Current.RankingColDpsWeight = NormalizeRankingColumnWeight(Current.RankingColDpsWeight, AppConfig.DefaultRankingColDpsWeight);

            Current.PipPosition = Math.Clamp(Current.PipPosition, 0, 3);
            if (string.IsNullOrWhiteSpace(Current.CaptureMode)) Current.CaptureMode = "① WGC";
            Current.MouseDriveType = InputDriveTypeExtensions.Parse(Current.MouseDriveType).ToConfigString();

            // 软弹弹问答：坐标/半径/遮罩位置非法值回到默认值
            Current.SoftballQuizOverlayAnchor = OverlayLayout.ParseOrDefault(Current.SoftballQuizOverlayAnchor).ToString();
            if (!IsFinite(Current.SoftballQuizZoneACenterX)) Current.SoftballQuizZoneACenterX = 212.6;
            if (!IsFinite(Current.SoftballQuizZoneACenterZ)) Current.SoftballQuizZoneACenterZ = 216.5;
            if (!IsFinite(Current.SoftballQuizZoneBCenterX)) Current.SoftballQuizZoneBCenterX = 221.4;
            if (!IsFinite(Current.SoftballQuizZoneBCenterZ)) Current.SoftballQuizZoneBCenterZ = 215.8;
            if (!IsFinite(Current.SoftballQuizZoneRadius) || Current.SoftballQuizZoneRadius < 0.5 || Current.SoftballQuizZoneRadius > 30)
                Current.SoftballQuizZoneRadius = 3.0;
            Current.SoftballQuizHoldMs = Math.Clamp(Current.SoftballQuizHoldMs < 0 ? 350 : Current.SoftballQuizHoldMs, 0, 5000);

            // 副本监控：名字颜色非法值回默认（默认白色 / 告警红色）；遮罩自定义位置非法值回到默认（贴右边）
            Current.DungeonMonitorPlayerNameColor = NormalizeLogColor(Current.DungeonMonitorPlayerNameColor, "#FFFFFF");
            Current.DungeonMonitorAlertNameColor = NormalizeLogColor(Current.DungeonMonitorAlertNameColor, "#FF5252");
            if (string.IsNullOrWhiteSpace(Current.DungeonMonitorProfileId)) Current.DungeonMonitorProfileId = "qianhun_rest";
            Current.DungeonMonitorTeamOverlayX = NormalizeOffset(Current.DungeonMonitorTeamOverlayX);
            Current.DungeonMonitorTeamOverlayY = NormalizeOffset(Current.DungeonMonitorTeamOverlayY);
            Current.DungeonMonitorEnemyOverlayX = NormalizeOffset(Current.DungeonMonitorEnemyOverlayX);
            Current.DungeonMonitorEnemyOverlayY = NormalizeOffset(Current.DungeonMonitorEnemyOverlayY);

            // 实时触发：旧配置缺少字段或为空时回到默认全选副本池；允许用户主动清空（空字符串表示一个都不选）
            if (Current.RealtimeUnstableDungeonIds == null)
                Current.RealtimeUnstableDungeonIds = "6024,6225,6424,6519,6529,6548,6568,6595,6618";
            if (!IsFinite(Current.RealtimeEntranceCenterX) || Current.RealtimeEntranceCenterX == 0)
                Current.RealtimeEntranceCenterX = -17.055;
            if (!IsFinite(Current.RealtimeEntranceCenterZ) || Current.RealtimeEntranceCenterZ == 0)
                Current.RealtimeEntranceCenterZ = 123.301;
            if (!IsFinite(Current.RealtimeEntranceRadius) || Current.RealtimeEntranceRadius < 0.5 || Current.RealtimeEntranceRadius > 30)
                Current.RealtimeEntranceRadius = 3.5;
            if (Current.RealtimeNotForegroundAction != AppConfig.RealtimeNotForegroundActivate)
                Current.RealtimeNotForegroundAction = AppConfig.RealtimeNotForegroundPause;

            // 设置页外观（移植自 TrustSP）：主题/字体非法值回默认
            if (Current.AppTheme is not ("浅色" or "深色" or "跟随系统"))
                Current.AppTheme = "深色";
            if (string.IsNullOrWhiteSpace(Current.UiFontId))
                Current.UiFontId = "builtin.misans";

            // 日志（完整复刻自 TrustSP）：颜色非法值回默认；开发者模式与 DEBUG 总闸保持同步
            Current.LogColorDefault = NormalizeLogColor(Current.LogColorDefault, "#00FFFF");
            Current.LogColorError = NormalizeLogColor(Current.LogColorError, "#FF5252");
            Current.LogColorGuard = NormalizeLogColor(Current.LogColorGuard, "#FFA940");
            Current.LogColorHighFreq = NormalizeLogColor(Current.LogColorHighFreq, "#7A828E");
            Current.LogColorMouse = NormalizeLogColor(Current.LogColorMouse, "#FF00FF");
            Current.LogColorKeyboard = NormalizeLogColor(Current.LogColorKeyboard, "#00FF00");
            Current.LogColorDebug = NormalizeLogColor(Current.LogColorDebug, "#8A8F98");
            LogPalette.UpdateFromConfig(Current);

            Current.EnableDebugLog = Current.EnableDebugLog || Current.IsDeveloperMode;
            Current.IsDeveloperMode = Current.EnableDebugLog;

            // 日志遮罩：透明度/位置/快捷键提示参数非法值回到默认值
            bool maskMigrated = false;
            if (!Current.LogMaskScreenPosition)
            {
                // 旧版遮罩按游戏客户区四角贴边并保存客户区相对偏移；改为屏幕绝对坐标预设（左 43,475 / 右 1430,485）后
                // 旧偏移不再适用，旧配置一次性重置为新的默认值：左侧位置、背景透明度 30%、文字透明度 100%
                Current.LogMaskPosition = 0;
                Current.LogMaskCustomX = null;
                Current.LogMaskCustomY = null;
                Current.LogMaskOpacity = 0.3;
                Current.LogMaskTextOpacity = 1.0;
                Current.LogMaskScreenPosition = true;
                maskMigrated = true;
            }
            if (!IsFinite(Current.LogMaskOpacity)) Current.LogMaskOpacity = 0.3;
            Current.LogMaskOpacity = Math.Clamp(Current.LogMaskOpacity, 0.0, 1.0);
            if (!IsFinite(Current.LogMaskTextOpacity)) Current.LogMaskTextOpacity = 1.0;
            Current.LogMaskTextOpacity = Math.Clamp(Current.LogMaskTextOpacity, 0.1, 1.0);
            Current.LogMaskPosition = Math.Clamp(Current.LogMaskPosition, 0, 1);
            Current.LogMaskCustomX = NormalizeOffset(Current.LogMaskCustomX);
            Current.LogMaskCustomY = NormalizeOffset(Current.LogMaskCustomY);
            if (Current.HotkeyHintRowCount < 1 || Current.HotkeyHintRowCount > 20) Current.HotkeyHintRowCount = 4;
            if (Current.HotkeyHintScrollSpeed < 5 || Current.HotkeyHintScrollSpeed > 40) Current.HotkeyHintScrollSpeed = 20;

            _log.IsEnabled = Current.IsLogEnabled;
            _log.VerboseEnabled = Current.EnableDebugLog || System.Diagnostics.Debugger.IsAttached;
            _log.PacketEnabled = Current.EnablePacketLog;

            // 迁移结果立即落盘，避免每次启动重复重置
            if (maskMigrated) Save();
        }

        private static double NormalizeRankingColumnWeight(double value, double fallback)
        {
            if (!IsFinite(value) || value <= 0) return fallback;
            return Math.Clamp(value, AppConfig.RankingColumnWeightMin, AppConfig.RankingColumnWeightMax);
        }

        private static string NormalizeLogColor(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value) || !System.Text.RegularExpressions.Regex.IsMatch(value.Trim(), "^#[0-9A-Fa-f]{6}$"))
                return fallback;
            return value.Trim().ToUpperInvariant();
        }

        /// <summary>遮罩自定义偏移：只接受有限数值（允许负数，位置可以拖到游戏窗口外），其余当 null（走默认贴右边）。</summary>
        private static double? NormalizeOffset(double? value)
        {
            if (value is not { } v) return null;
            if (double.IsNaN(v) || double.IsInfinity(v)) return null;
            return Math.Clamp(v, -20000, 20000);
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
                return;
            }

            try { Changed?.Invoke(); }
            catch (Exception ex)
            {
                _log.LogWarning($"[CONFIG] 配置变更通知失败：{ex.Message}");
            }
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}