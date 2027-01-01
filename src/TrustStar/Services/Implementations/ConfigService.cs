using System.IO;
using System.Text.Json;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Models.AdventureIndex;
using TrustStar.Models.ChildSession;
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
        private readonly string? _seedConfigPath;
        private readonly ILogService _log;
        private readonly object _saveLock = new();

        public AppConfig Current { get; private set; } = new();

        public event Action? Changed;

        public ConfigService(ILogService log)
        {
            _log = log;
            var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            if (App.IsChildSessionInstance)
            {
                // 分身里的 TrustStar 与主实例同时运行：共用 config.json 会互相覆盖设置，分身使用独立配置文件；
                // 首次启动分身时读取主配置作为种子，让主题、快捷键等基础设置保持一致。
                _configPath = Path.Combine(baseDirectory, "config.childsession.json");
                _seedConfigPath = Path.Combine(baseDirectory, "config.json");
            }
            else
            {
                _configPath = Path.Combine(baseDirectory, "config.json");
            }

            Load();
        }

        public void Load()
        {
            try
            {
                var readPath = File.Exists(_configPath)
                    ? _configPath
                    : _seedConfigPath is not null && File.Exists(_seedConfigPath)
                        ? _seedConfigPath
                        : null;
                if (readPath is not null)
                {
                    var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(readPath), JsonOptions);
                    if (cfg != null) Current = cfg;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[CONFIG] 读取配置文件失败，使用默认配置：{ex.Message}");
                Current = new AppConfig();
            }

            // 快捷键：旧配置没有该字段时初始化为空表，避免监听与设置页访问空引用
            if (Current.HotKeySettings == null) Current.HotKeySettings = new();
            // 旧配置没有桌面分身节点时初始化默认值，避免窗口首次打开访问空引用
            if (Current.ChildSession == null) Current.ChildSession = new();
            // 旧配置没有开发者工具节点时初始化为默认值，避免打开开发者工具/图像编辑器访问空引用
            if (Current.DevTools == null) Current.DevTools = new();
            var resolution = ChildSessionResolution.Normalize(
                Current.ChildSession.DesktopWidth,
                Current.ChildSession.DesktopHeight);
            Current.ChildSession.DesktopWidth = resolution.Width;
            Current.ChildSession.DesktopHeight = resolution.Height;

            // 打桩计时兜底：非法值回到默认 3 分钟
            if (Current.DummyTimerSeconds < 10 || Current.DummyTimerSeconds > 7200)
                Current.DummyTimerSeconds = 180;

            // 战斗历史保留份数：默认 5 份，非法值回默认；保存满后自动覆盖最旧一份
            if (Current.BattleHistoryMaxCount <= 0 || Current.BattleHistoryMaxCount > 50)
                Current.BattleHistoryMaxCount = AppConfig.DefaultBattleHistoryMaxCount;

            // DPS 统计：空闲自动刷新默认 30 秒（0 = 关闭），换场景自动清空默认开启
            if (Current.DpsIdleResetSeconds < 0) Current.DpsIdleResetSeconds = 30;
            if (Current.DpsIdleResetSeconds > 3600) Current.DpsIdleResetSeconds = 3600;
            Current.CaptureIntervalMs = Math.Clamp(Current.CaptureIntervalMs <= 0 ? 50 : Current.CaptureIntervalMs, 10, 5000);

            // 冒险索引 · 任务追踪：按住 V 时长默认 3 秒、主界面轮询默认 500ms，非法值回默认
            if (Current.QuestTracking == null) Current.QuestTracking = new QuestTrackingConfig();
            if (Current.QuestTracking.HoldKeyMs <= 0) Current.QuestTracking.HoldKeyMs = QuestTrackingConfig.DefaultHoldKeyMs;
            Current.QuestTracking.HoldKeyMs = Math.Clamp(Current.QuestTracking.HoldKeyMs, QuestTrackingConfig.MinHoldKeyMs, QuestTrackingConfig.MaxHoldKeyMs);
            if (Current.QuestTracking.MainInterfacePollIntervalMs <= 0) Current.QuestTracking.MainInterfacePollIntervalMs = QuestTrackingConfig.DefaultMainInterfacePollIntervalMs;
            Current.QuestTracking.MainInterfacePollIntervalMs = Math.Clamp(Current.QuestTracking.MainInterfacePollIntervalMs, QuestTrackingConfig.MinMainInterfacePollIntervalMs, QuestTrackingConfig.MaxMainInterfacePollIntervalMs);

            // 冒险索引 · 不稳定空间：赛季商店购买配置（每 N 次通关 1~99、商品序号 1~21）非法值回默认
            if (Current.UnstableSpace == null) Current.UnstableSpace = new UnstableSpaceConfig();
            Current.UnstableSpace.Normalize();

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
            Current.RankingColWillWeight = NormalizeRankingColumnWeight(Current.RankingColWillWeight, AppConfig.DefaultRankingColWillWeight);
            Current.RankingColSeasonLevelWeight = NormalizeRankingColumnWeight(Current.RankingColSeasonLevelWeight, AppConfig.DefaultRankingColSeasonLevelWeight);
            Current.RankingColSeasonStrengthWeight = NormalizeRankingColumnWeight(Current.RankingColSeasonStrengthWeight, AppConfig.DefaultRankingColSeasonStrengthWeight);
            Current.RankingColFightPointWeight = NormalizeRankingColumnWeight(Current.RankingColFightPointWeight, AppConfig.DefaultRankingColFightPointWeight);
            Current.RankingColTotalDamageWeight = NormalizeRankingColumnWeight(Current.RankingColTotalDamageWeight, AppConfig.DefaultRankingColTotalDamageWeight);
            Current.RankingColDpsWeight = NormalizeRankingColumnWeight(Current.RankingColDpsWeight, AppConfig.DefaultRankingColDpsWeight);

            Current.PipPosition = Math.Clamp(Current.PipPosition, 0, 3);
            if (string.IsNullOrWhiteSpace(Current.CaptureMode)) Current.CaptureMode = "① WGC";
            // 星痕共鸣不支持通用键鼠 / 后台键鼠：旧配置里的非物理驱动统一回退到物理键鼠
            Current.MouseDriveType = InputDriveTypeExtensions.PhysicalLabel;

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
            Current.YiciyuanOverlayX = NormalizeOffset(Current.YiciyuanOverlayX);
            Current.YiciyuanOverlayY = NormalizeOffset(Current.YiciyuanOverlayY);

            // 实时触发：旧配置缺少字段或为空时回到默认全选副本池；允许用户主动清空（空字符串表示一个都不选）
            if (Current.RealtimeUnstableDungeonIds == null)
                Current.RealtimeUnstableDungeonIds = "6024,6225,6424,6519,6529,6548,6568,6595,6618";
            if (!IsFinite(Current.RealtimeEntranceCenterX) || Current.RealtimeEntranceCenterX == 0)
                Current.RealtimeEntranceCenterX = -17.055;
            if (!IsFinite(Current.RealtimeEntranceCenterZ) || Current.RealtimeEntranceCenterZ == 0)
                Current.RealtimeEntranceCenterZ = 123.301;
            if (!IsFinite(Current.RealtimeEntranceRadius) || Current.RealtimeEntranceRadius < 0.5 || Current.RealtimeEntranceRadius > 30)
                Current.RealtimeEntranceRadius = 3.5;
            // 自动 C 本：人物面板键只接受 A–Z / 0–9 / F1–F12，非法值回默认 C；首按延迟 0–400ms
            Current.RealtimeDungeonOpeningKey = DungeonOpeningKeyCatalog.NormalizeKey(Current.RealtimeDungeonOpeningKey);
            Current.RealtimeDungeonOpeningFirstDelayMs = DungeonOpeningKeyCatalog.NormalizeFirstDelay(Current.RealtimeDungeonOpeningFirstDelayMs);
            // 游戏窗口不在前台时的处理方式：旧值「暂停并等待 / 自动切回游戏并继续」与非法值统一归一化为默认「临时置顶」
            string? rawForegroundAction = Current.RealtimeNotForegroundAction;
            Current.RealtimeNotForegroundAction = NormalizeForegroundAction(rawForegroundAction);
            bool foregroundActionMigrated = !string.Equals(rawForegroundAction, Current.RealtimeNotForegroundAction, StringComparison.Ordinal);
            // 物理点击保持时长：未配置/非法值回到默认 20ms，允许在合理范围内调整
            Current.ClickHoldMs = Math.Clamp(Current.ClickHoldMs <= 0 ? 20 : Current.ClickHoldMs, 5, 500);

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
                // 旧版遮罩按游戏客户区四角贴边并保存客户区相对偏移；先迁移为屏幕预设的旧默认值，随后由下方锚定迁移统一修正为跟随游戏客户区
                Current.LogMaskPosition = 0;
                Current.LogMaskCustomX = null;
                Current.LogMaskCustomY = null;
                Current.LogMaskOpacity = 0.3;
                Current.LogMaskTextOpacity = 1.0;
                Current.LogMaskScreenPosition = true;
                maskMigrated = true;
            }

            // 遮罩位置必须跟随游戏客户区：窗口化或超宽屏下游戏客户区不在 (0,0)，按屏幕绝对坐标摆放会跑到游戏窗口外看不见
            bool maskAnchorMigrated = false;
            if (!Current.LogMaskAnchoredToGame)
            {
                Current.LogMaskCustomX = null;
                Current.LogMaskCustomY = null;
                Current.LogMaskAnchoredToGame = true;
                maskAnchorMigrated = true;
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
            if (maskMigrated || maskAnchorMigrated || foregroundActionMigrated) Save();
        }

        private static double NormalizeRankingColumnWeight(double value, double fallback)
        {
            if (!IsFinite(value) || value <= 0) return fallback;
            return Math.Clamp(value, AppConfig.RankingColumnWeightMin, AppConfig.RankingColumnWeightMax);
        }

        /// <summary>游戏窗口前台处理策略：默认「临时置顶」；旧值（暂停并等待 / 自动切回游戏并继续）与非法值统一回落到默认「临时置顶」。</summary>
        private static string NormalizeForegroundAction(string? value) => value?.Trim() switch
        {
            AppConfig.RealtimeNotForegroundPause => AppConfig.RealtimeNotForegroundPause,
            _ => AppConfig.RealtimeNotForegroundActivate
        };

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
            lock (_saveLock)
            {
                try
                {
                    // 多个页面/后台线程可能同时保存配置：序列化与写盘放在同一把锁内，
                    // 先写临时文件再原子替换，避免并发写把 config.json 截成半截导致下次启动回退默认配置。
                    string tempPath = _configPath + ".tmp";
                    string json = JsonSerializer.Serialize(Current, JsonOptions);
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, _configPath, overwrite: true);
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[CONFIG] 保存 config.json 失败：{ex.Message}");
                    return;
                }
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