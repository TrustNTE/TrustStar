using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Models.Fonts;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    public partial class SettingsViewModel : ObservableObject, IDisposable
    {
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IDpsEngine _engine;
        private readonly ICaptureEngineService _capture;
        private readonly IWindowService _windows;
        private readonly IStartupService _startup;
        private readonly IFontService _font;
        private readonly IFontDownloadService _fontDownload;
        private readonly IDialogService _dialog;
        private readonly IUpdateService _update;

        private bool _isInitializing;

        public string[] Themes { get; } = { "浅色", "深色", "跟随系统" };
        public string[] RealtimeNotForegroundOptions { get; } =
        {
            AppConfig.RealtimeNotForegroundActivate,
            AppConfig.RealtimeNotForegroundPause
        };
        public string[] CaptureFrameBackendOptions { get; } = ScreenCapturer.FrameBackendOptions;

        [ObservableProperty] private string _appTheme = "深色";
        [ObservableProperty] private string _selectedCaptureFrameBackend = ScreenCapturer.FrameBackendGpu;
        [ObservableProperty] private bool _isAutoStartEnabled;
        [ObservableProperty] private bool _exitToTray;
        [ObservableProperty] private bool _autoStartCaptureOnProgramStart;
        [ObservableProperty] private IReadOnlyList<UiFontInfo> _uiFonts = Array.Empty<UiFontInfo>();
        [ObservableProperty] private UiFontInfo? _selectedUiFont;

        [ObservableProperty] private int _dummyTimerSeconds = 180;
        [ObservableProperty] private int _dpsIdleResetSeconds = 30;
        [ObservableProperty] private bool _dpsResetOnSceneChange = true;
        [ObservableProperty] private string _realtimeNotForegroundAction = AppConfig.RealtimeNotForegroundActivate;

        // 伤害排行显示设置（拖动即时生效并保存）
        [ObservableProperty] private double _rankingBackgroundOpacity = 1.0;
        [ObservableProperty] private double _rankingDataOpacity = 1.0;
        [ObservableProperty] private bool _rankingShowName = true;
        [ObservableProperty] private bool _rankingShowUid = true;
        [ObservableProperty] private bool _rankingShowProfession = true;
        [ObservableProperty] private bool _rankingShowSchool = true;
        [ObservableProperty] private bool _rankingShowWill = true;
        [ObservableProperty] private bool _rankingShowSeasonLevel = true;
        [ObservableProperty] private bool _rankingShowSeasonStrength = true;
        [ObservableProperty] private bool _rankingShowFightPoint = true;
        [ObservableProperty] private bool _rankingShowTotalDamage = true;
        [ObservableProperty] private bool _rankingShowDps = true;
        [ObservableProperty] private bool _useChineseDamageUnits;

        // 伤害排行各列宽度/间隔权重（拖动即时生效并保存）
        [ObservableProperty] private double _rankingColIndexWeight = AppConfig.DefaultRankingColIndexWeight;
        [ObservableProperty] private double _rankingColNameWeight = AppConfig.DefaultRankingColNameWeight;
        [ObservableProperty] private double _rankingColUidWeight = AppConfig.DefaultRankingColUidWeight;
        [ObservableProperty] private double _rankingColProfessionWeight = AppConfig.DefaultRankingColProfessionWeight;
        [ObservableProperty] private double _rankingColSchoolWeight = AppConfig.DefaultRankingColSchoolWeight;
        [ObservableProperty] private double _rankingColWillWeight = AppConfig.DefaultRankingColWillWeight;
        [ObservableProperty] private double _rankingColSeasonLevelWeight = AppConfig.DefaultRankingColSeasonLevelWeight;
        [ObservableProperty] private double _rankingColSeasonStrengthWeight = AppConfig.DefaultRankingColSeasonStrengthWeight;
        [ObservableProperty] private double _rankingColFightPointWeight = AppConfig.DefaultRankingColFightPointWeight;
        [ObservableProperty] private double _rankingColTotalDamageWeight = AppConfig.DefaultRankingColTotalDamageWeight;
        [ObservableProperty] private double _rankingColDpsWeight = AppConfig.DefaultRankingColDpsWeight;

        [ObservableProperty] private bool _enableDebugLog;
        [ObservableProperty] private bool _enablePacketLog = true;
        [ObservableProperty] private bool _selfOnlyMode;
        [ObservableProperty] private string _dummyTimerHint = "默认 180 秒（3 分钟），从出现第一条伤害开始计时";
        [ObservableProperty] private string _saveStatusText = string.Empty;

        // 副本监控：遮罩/语音开关 + 队友列表名字配色（默认白色，告警红色）
        [ObservableProperty] private bool _dungeonMonitorOverlayEnabled = true;
        [ObservableProperty] private bool _dungeonMonitorVoiceEnabled = true;
        [ObservableProperty] private string _dungeonMonitorPlayerNameColor = "#FFFFFF";
        [ObservableProperty] private string _dungeonMonitorAlertNameColor = "#FF5252";
        [ObservableProperty] private bool _unstableSpacePurchaseEnabled;
        [ObservableProperty] private int _unstableSpacePurchaseEveryNClears = 8;
        [ObservableProperty] private int _unstableSpacePurchaseItemIndex = 1;
        [ObservableProperty] private bool _unstableSpacePurchaseQuotaLimitedFirst = true;

        public SettingsViewModel(
            IConfigService config,
            ILogService log,
            IDpsEngine engine,
            ICaptureEngineService capture,
            IWindowService windows,
            IStartupService startup,
            IFontService font,
            IFontDownloadService fontDownload,
            IDialogService dialog,
            IUpdateService update)
        {
            _config = config;
            _log = log;
            _engine = engine;
            _capture = capture;
            _windows = windows;
            _startup = startup;
            _font = font;
            _fontDownload = fontDownload;
            _dialog = dialog;
            _update = update;
            LoadFromConfig();
            _config.Changed += OnConfigChanged;
        }

        public void Dispose() => _config.Changed -= OnConfigChanged;

        private void LoadFromConfig()
        {
            var c = _config.Current;
            _isInitializing = true;
            DummyTimerSeconds = c.DummyTimerSeconds;
            DpsIdleResetSeconds = c.DpsIdleResetSeconds;
            DpsResetOnSceneChange = c.DpsResetOnSceneChange;
            RealtimeNotForegroundAction = c.RealtimeNotForegroundAction == AppConfig.RealtimeNotForegroundPause
                ? AppConfig.RealtimeNotForegroundPause
                : AppConfig.RealtimeNotForegroundActivate;
            EnableDebugLog = c.EnableDebugLog;
            EnablePacketLog = c.EnablePacketLog;
            SelfOnlyMode = c.SelfOnlyMode;
            ExitToTray = c.ExitToTray;
            AutoStartCaptureOnProgramStart = c.AutoStartCaptureOnProgramStart;
            UpdateDummyHint();

            AppTheme = c.AppTheme;
            SelectedCaptureFrameBackend = ScreenCapturer.FrameBackendDisplayName(c.CaptureMode);
            RankingBackgroundOpacity = c.RankingBackgroundOpacity;
            RankingDataOpacity = c.RankingDataOpacity;
            RankingShowName = c.RankingShowName;
            RankingShowUid = c.RankingShowUid;
            RankingShowProfession = c.RankingShowProfession;
            RankingShowSchool = c.RankingShowSchool;
            RankingShowWill = c.RankingShowWill;
            RankingShowSeasonLevel = c.RankingShowSeasonLevel;
            RankingShowSeasonStrength = c.RankingShowSeasonStrength;
            RankingShowFightPoint = c.RankingShowFightPoint;
            RankingShowTotalDamage = c.RankingShowTotalDamage;
            RankingShowDps = c.RankingShowDps;
            UseChineseDamageUnits = c.UseChineseDamageUnits;
            RankingColIndexWeight = c.RankingColIndexWeight;
            RankingColNameWeight = c.RankingColNameWeight;
            RankingColUidWeight = c.RankingColUidWeight;
            RankingColProfessionWeight = c.RankingColProfessionWeight;
            RankingColSchoolWeight = c.RankingColSchoolWeight;
            RankingColWillWeight = c.RankingColWillWeight;
            RankingColSeasonLevelWeight = c.RankingColSeasonLevelWeight;
            RankingColSeasonStrengthWeight = c.RankingColSeasonStrengthWeight;
            RankingColFightPointWeight = c.RankingColFightPointWeight;
            RankingColTotalDamageWeight = c.RankingColTotalDamageWeight;
            RankingColDpsWeight = c.RankingColDpsWeight;
            DungeonMonitorOverlayEnabled = c.DungeonMonitorOverlayEnabled;
            DungeonMonitorVoiceEnabled = c.DungeonMonitorVoiceEnabled;
            DungeonMonitorPlayerNameColor = c.DungeonMonitorPlayerNameColor;
            DungeonMonitorAlertNameColor = c.DungeonMonitorAlertNameColor;
            var unstableSpace = c.UnstableSpace ?? new TrustStar.Models.AdventureIndex.UnstableSpaceConfig();
            UnstableSpacePurchaseEnabled = unstableSpace.PurchaseEnabled;
            UnstableSpacePurchaseEveryNClears = unstableSpace.PurchaseEveryNClears;
            UnstableSpacePurchaseItemIndex = unstableSpace.PurchaseItemIndex;
            UnstableSpacePurchaseQuotaLimitedFirst = unstableSpace.PurchaseQuotaLimitedFirst;
            IsAutoStartEnabled = _startup.IsEnabled();
            UiFonts = _font.GetFonts();
            SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == c.UiFontId)
                             ?? UiFonts.FirstOrDefault(f => f.Id == "builtin.misans")
                             ?? UiFonts.FirstOrDefault();
            _isInitializing = false;
        }

        partial void OnDummyTimerSecondsChanged(int value)
        {
            UpdateDummyHint();
            if (_isInitializing) return;
            if (value < 10 || value > 7200) return;
            _config.Current.DummyTimerSeconds = value;
            _config.Save();
            _engine.DummyTimerSeconds = value;
            _log.Log($"[设置] 打桩计时时长已更新为 {value} 秒");
        }

        partial void OnDpsIdleResetSecondsChanged(int value)
        {
            if (_isInitializing) return;
            if (value < 0 || value > 3600) return;
            _config.Current.DpsIdleResetSeconds = value;
            _config.Save();
            _log.Log($"[设置] 自动刷新已更新为 {(value == 0 ? "关闭" : $"{value} 秒")}");
        }

        partial void OnDpsResetOnSceneChangeChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.DpsResetOnSceneChange = value;
            _config.Save();
            _log.Log($"[设置] 换场景自动清空已{(value ? "开启" : "关闭")}");
        }

        partial void OnRealtimeNotForegroundActionChanged(string value)
        {
            if (_isInitializing || string.IsNullOrWhiteSpace(value)) return;
            string normalized = value == AppConfig.RealtimeNotForegroundPause
                ? AppConfig.RealtimeNotForegroundPause
                : AppConfig.RealtimeNotForegroundActivate;
            if (normalized != value)
            {
                _isInitializing = true;
                RealtimeNotForegroundAction = normalized;
                _isInitializing = false;
            }
            _config.Current.RealtimeNotForegroundAction = normalized;
            _config.Save();
            SaveStatusText = $"游戏未在前台时：{normalized}";
            _log.Log($"[设置] 游戏未在前台时处理方式已更新为：{normalized}");
        }

        partial void OnEnableDebugLogChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.EnableDebugLog = value;
            _config.Current.IsDeveloperMode = value;
            _config.Save();
            _log.VerboseEnabled = value || Debugger.IsAttached;
            _log.Log($"[设置] DEBUG 日志已{(value ? "开启" : "关闭")}");
        }

        partial void OnEnablePacketLogChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.EnablePacketLog = value;
            _config.Save();
            _log.PacketEnabled = value;
            _log.Log($"[设置] 抓包日志（Packet Capture）已{(value ? "开启" : "关闭")}");
        }

        partial void OnSelfOnlyModeChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.SelfOnlyMode = value;
            _config.Save();
            _log.Log($"[设置] 只看自己已{(value ? "开启" : "关闭")}");
        }

        partial void OnUseChineseDamageUnitsChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.UseChineseDamageUnits = value;
            _config.Save();
            SaveStatusText = $"伤害数字显示：{(value ? "中文（万/亿）" : "M/K 紧凑")}（已实时应用）";
        }

        partial void OnRankingBackgroundOpacityChanged(double value)
        {
            if (_isInitializing) return;
            double normalized = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 1.0;
            if (Math.Abs(normalized - value) > 0.0001)
            {
                _isInitializing = true;
                RankingBackgroundOpacity = normalized;
                _isInitializing = false;
            }
            _config.Current.RankingBackgroundOpacity = normalized;
            _config.Save();
            SaveStatusText = $"排行背景透明度：{normalized:P0}（已实时应用）";
        }

        partial void OnRankingDataOpacityChanged(double value)
        {
            if (_isInitializing) return;
            double normalized = double.IsFinite(value) ? Math.Clamp(value, 0.1, 1.0) : 1.0;
            if (Math.Abs(normalized - value) > 0.0001)
            {
                _isInitializing = true;
                RankingDataOpacity = normalized;
                _isInitializing = false;
            }
            _config.Current.RankingDataOpacity = normalized;
            _config.Save();
            SaveStatusText = $"玩家数据透明度：{normalized:P0}（已实时应用）";
        }

        partial void OnRankingShowNameChanged(bool value) => PersistRankingColumn(c => c.RankingShowName = value, "玩家姓名", value);
        partial void OnRankingShowUidChanged(bool value) => PersistRankingColumn(c => c.RankingShowUid = value, "UID", value);
        partial void OnRankingShowProfessionChanged(bool value) => PersistRankingColumn(c => c.RankingShowProfession = value, "职业", value);
        partial void OnRankingShowSchoolChanged(bool value) => PersistRankingColumn(c => c.RankingShowSchool = value, "流派", value);
        partial void OnRankingShowWillChanged(bool value) => PersistRankingColumn(c => c.RankingShowWill = value, "意志", value);
        partial void OnRankingShowSeasonLevelChanged(bool value) => PersistRankingColumn(c => c.RankingShowSeasonLevel = value, "赛季等级", value);
        partial void OnRankingShowSeasonStrengthChanged(bool value) => PersistRankingColumn(c => c.RankingShowSeasonStrength = value, "巡游强度", value);
        partial void OnRankingShowFightPointChanged(bool value) => PersistRankingColumn(c => c.RankingShowFightPoint = value, "能力评分", value);
        partial void OnRankingShowTotalDamageChanged(bool value) => PersistRankingColumn(c => c.RankingShowTotalDamage = value, "总伤害", value);
        partial void OnRankingShowDpsChanged(bool value) => PersistRankingColumn(c => c.RankingShowDps = value, "秒伤", value);

        partial void OnRankingColIndexWeightChanged(double value) =>
            PersistRankingColumnWeight("序号", value, AppConfig.DefaultRankingColIndexWeight,
                v => RankingColIndexWeight = v, (c, v) => c.RankingColIndexWeight = v);
        partial void OnRankingColNameWeightChanged(double value) =>
            PersistRankingColumnWeight("玩家姓名", value, AppConfig.DefaultRankingColNameWeight,
                v => RankingColNameWeight = v, (c, v) => c.RankingColNameWeight = v);
        partial void OnRankingColUidWeightChanged(double value) =>
            PersistRankingColumnWeight("UID", value, AppConfig.DefaultRankingColUidWeight,
                v => RankingColUidWeight = v, (c, v) => c.RankingColUidWeight = v);
        partial void OnRankingColProfessionWeightChanged(double value) =>
            PersistRankingColumnWeight("职业", value, AppConfig.DefaultRankingColProfessionWeight,
                v => RankingColProfessionWeight = v, (c, v) => c.RankingColProfessionWeight = v);
        partial void OnRankingColSchoolWeightChanged(double value) =>
            PersistRankingColumnWeight("流派", value, AppConfig.DefaultRankingColSchoolWeight,
                v => RankingColSchoolWeight = v, (c, v) => c.RankingColSchoolWeight = v);
        partial void OnRankingColWillWeightChanged(double value) =>
            PersistRankingColumnWeight("意志", value, AppConfig.DefaultRankingColWillWeight,
                v => RankingColWillWeight = v, (c, v) => c.RankingColWillWeight = v);
        partial void OnRankingColSeasonLevelWeightChanged(double value) =>
            PersistRankingColumnWeight("赛季等级", value, AppConfig.DefaultRankingColSeasonLevelWeight,
                v => RankingColSeasonLevelWeight = v, (c, v) => c.RankingColSeasonLevelWeight = v);
        partial void OnRankingColSeasonStrengthWeightChanged(double value) =>
            PersistRankingColumnWeight("巡游强度", value, AppConfig.DefaultRankingColSeasonStrengthWeight,
                v => RankingColSeasonStrengthWeight = v, (c, v) => c.RankingColSeasonStrengthWeight = v);
        partial void OnRankingColFightPointWeightChanged(double value) =>
            PersistRankingColumnWeight("能力评分", value, AppConfig.DefaultRankingColFightPointWeight,
                v => RankingColFightPointWeight = v, (c, v) => c.RankingColFightPointWeight = v);
        partial void OnRankingColTotalDamageWeightChanged(double value) =>
            PersistRankingColumnWeight("总伤害", value, AppConfig.DefaultRankingColTotalDamageWeight,
                v => RankingColTotalDamageWeight = v, (c, v) => c.RankingColTotalDamageWeight = v);
        partial void OnRankingColDpsWeightChanged(double value) =>
            PersistRankingColumnWeight("秒伤", value, AppConfig.DefaultRankingColDpsWeight,
                v => RankingColDpsWeight = v, (c, v) => c.RankingColDpsWeight = v);

        partial void OnUnstableSpacePurchaseEnabledChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.UnstableSpace.PurchaseEnabled = value;
            _config.Save();
            SaveStatusText = $"不稳定空间赛季商店购买已{(value ? "开启" : "关闭")}";
            _log.Log($"[设置] 不稳定空间赛季商店自动购买已{(value ? "开启" : "关闭")}");
        }

        partial void OnUnstableSpacePurchaseEveryNClearsChanged(int value)
        {
            if (_isInitializing) return;
            if (value < TrustStar.Models.AdventureIndex.UnstableSpaceConfig.MinPurchaseEveryNClears
                || value > TrustStar.Models.AdventureIndex.UnstableSpaceConfig.MaxPurchaseEveryNClears) return;
            _config.Current.UnstableSpace.PurchaseEveryNClears = value;
            _config.Save();
            SaveStatusText = $"不稳定空间赛季商店：每通关 {value} 次购买一次";
        }

        partial void OnUnstableSpacePurchaseItemIndexChanged(int value)
        {
            if (_isInitializing) return;
            if (value < TrustStar.Models.AdventureIndex.UnstableSpaceConfig.MinPurchaseItemIndex
                || value > TrustStar.Models.AdventureIndex.UnstableSpaceConfig.MaxPurchaseItemIndex) return;
            _config.Current.UnstableSpace.PurchaseItemIndex = value;
            _config.Save();
            SaveStatusText = $"不稳定空间赛季商店：购买第 {value} 个商品";
        }

        partial void OnUnstableSpacePurchaseQuotaLimitedFirstChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.UnstableSpace.PurchaseQuotaLimitedFirst = value;
            _config.Save();
            SaveStatusText = $"不稳定空间赛季商店：{(value ? "优先购买本周限购" : "固定购买指定序号商品")}";
        }

        private static double NormalizeRankingColumnWeight(double value, double fallback)
        {
            if (!double.IsFinite(value) || value <= 0) return fallback;
            return Math.Clamp(value, AppConfig.RankingColumnWeightMin, AppConfig.RankingColumnWeightMax);
        }

        private void PersistRankingColumnWeight(string columnName, double value, double fallback,
            Action<double> assignViewModel, Action<AppConfig, double> applyConfig)
        {
            if (_isInitializing) return;
            double normalized = NormalizeRankingColumnWeight(value, fallback);
            if (Math.Abs(normalized - value) > 0.0001)
            {
                _isInitializing = true;
                assignViewModel(normalized);
                _isInitializing = false;
            }
            applyConfig(_config.Current, normalized);
            _config.Save();
            SaveStatusText = $"伤害排行：{columnName}列宽/间隔 {normalized:F2}×（已实时应用）";
        }

        private void ApplyDefaultRankingColumnWeights()
        {
            _isInitializing = true;
            RankingColIndexWeight = AppConfig.DefaultRankingColIndexWeight;
            RankingColNameWeight = AppConfig.DefaultRankingColNameWeight;
            RankingColUidWeight = AppConfig.DefaultRankingColUidWeight;
            RankingColProfessionWeight = AppConfig.DefaultRankingColProfessionWeight;
            RankingColSchoolWeight = AppConfig.DefaultRankingColSchoolWeight;
            RankingColWillWeight = AppConfig.DefaultRankingColWillWeight;
            RankingColSeasonLevelWeight = AppConfig.DefaultRankingColSeasonLevelWeight;
            RankingColSeasonStrengthWeight = AppConfig.DefaultRankingColSeasonStrengthWeight;
            RankingColFightPointWeight = AppConfig.DefaultRankingColFightPointWeight;
            RankingColTotalDamageWeight = AppConfig.DefaultRankingColTotalDamageWeight;
            RankingColDpsWeight = AppConfig.DefaultRankingColDpsWeight;
            _isInitializing = false;

            var c = _config.Current;
            c.RankingColIndexWeight = AppConfig.DefaultRankingColIndexWeight;
            c.RankingColNameWeight = AppConfig.DefaultRankingColNameWeight;
            c.RankingColUidWeight = AppConfig.DefaultRankingColUidWeight;
            c.RankingColProfessionWeight = AppConfig.DefaultRankingColProfessionWeight;
            c.RankingColSchoolWeight = AppConfig.DefaultRankingColSchoolWeight;
            c.RankingColWillWeight = AppConfig.DefaultRankingColWillWeight;
            c.RankingColSeasonLevelWeight = AppConfig.DefaultRankingColSeasonLevelWeight;
            c.RankingColSeasonStrengthWeight = AppConfig.DefaultRankingColSeasonStrengthWeight;
            c.RankingColFightPointWeight = AppConfig.DefaultRankingColFightPointWeight;
            c.RankingColTotalDamageWeight = AppConfig.DefaultRankingColTotalDamageWeight;
            c.RankingColDpsWeight = AppConfig.DefaultRankingColDpsWeight;
        }

        [RelayCommand]
        private void ResetRankingColumnWeights()
        {
            ApplyDefaultRankingColumnWeights();
            _config.Save();
            SaveStatusText = "伤害排行各列间距已恢复默认（已实时应用）";
        }

        private void PersistRankingColumn(Action<AppConfig> apply, string columnName, bool visible)
        {
            if (_isInitializing) return;
            apply(_config.Current);
            _config.Save();
            SaveStatusText = $"伤害排行：{columnName}列已{(visible ? "显示" : "隐藏")}（已实时应用）";
        }

        [RelayCommand]
        private void SelectAllRankingColumns()
        {
            SetAllRankingColumns(true);
            SaveStatusText = "伤害排行显示列已全部勾选（已实时应用）";
        }

        [RelayCommand]
        private void ResetRankingAppearance()
        {
            _isInitializing = true;
            RankingBackgroundOpacity = 1.0;
            RankingDataOpacity = 1.0;
            UseChineseDamageUnits = false;
            _isInitializing = false;

            var c = _config.Current;
            c.RankingBackgroundOpacity = 1.0;
            c.RankingDataOpacity = 1.0;
            c.UseChineseDamageUnits = false;
            ApplyDefaultRankingColumnWeights();
            SetAllRankingColumns(true);
            SaveStatusText = "伤害排行显示已恢复默认（透明度 100% · 全部显示 · 默认列间距 · M/K 紧凑数字）";
        }

        private void SetAllRankingColumns(bool visible)
        {
            _isInitializing = true;
            RankingShowName = visible;
            RankingShowUid = visible;
            RankingShowProfession = visible;
            RankingShowSchool = visible;
            RankingShowWill = visible;
            RankingShowSeasonLevel = visible;
            RankingShowSeasonStrength = visible;
            RankingShowFightPoint = visible;
            RankingShowTotalDamage = visible;
            RankingShowDps = visible;
            _isInitializing = false;

            var c = _config.Current;
            c.RankingShowName = visible;
            c.RankingShowUid = visible;
            c.RankingShowProfession = visible;
            c.RankingShowSchool = visible;
            c.RankingShowWill = visible;
            c.RankingShowSeasonLevel = visible;
            c.RankingShowSeasonStrength = visible;
            c.RankingShowFightPoint = visible;
            c.RankingShowTotalDamage = visible;
            c.RankingShowDps = visible;
            _config.Save();
        }

        partial void OnAppThemeChanged(string value)
        {
            if (_isInitializing || string.IsNullOrWhiteSpace(value)) return;
            _config.Current.AppTheme = value;
            _config.Save();
            ThemeHelper.Apply(value);
            _log.Log($"[设置] 软件主题外观已切换为：{value}");
        }

        partial void OnSelectedCaptureFrameBackendChanged(string value)
        {
            if (_isInitializing || string.IsNullOrWhiteSpace(value)) return;

            // GPU → ① WGC；CPU → ② PrintWindow；无法识别的选项回退到 GPU
            string captureMode = ScreenCapturer.CaptureModeForFrameBackend(value);
            string normalizedOption = ScreenCapturer.FrameBackendDisplayName(captureMode);
            if (!string.Equals(normalizedOption, value, StringComparison.Ordinal))
            {
                _isInitializing = true;
                try { SelectedCaptureFrameBackend = normalizedOption; }
                finally { _isInitializing = false; }
            }

            _config.Current.CaptureMode = captureMode;
            _config.Save();
            _capture.UpdateCaptureMode(captureMode);
        }

        /// <summary>
        /// 配置保存后同步「抓帧方式」显示：启动页「截图引擎选择」切换引擎（如 ⑤ DWM 视为 GPU、③ DXGI 视为 CPU）时，
        /// 设置页下拉跟随更新，但不再反写配置或重复应用引擎。
        /// </summary>
        private void OnConfigChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) SyncCaptureFrameBackendFromConfig();
            else dispatcher.BeginInvoke(new Action(SyncCaptureFrameBackendFromConfig));
        }

        private void SyncCaptureFrameBackendFromConfig()
        {
            string option = ScreenCapturer.FrameBackendDisplayName(_config.Current.CaptureMode);
            if (string.Equals(SelectedCaptureFrameBackend, option, StringComparison.Ordinal)) return;

            bool wasInitializing = _isInitializing;
            _isInitializing = true;
            try { SelectedCaptureFrameBackend = option; }
            finally { _isInitializing = wasInitializing; }
        }

        partial void OnIsAutoStartEnabledChanged(bool value)
        {
            if (_isInitializing) return;
            bool ok = value ? _startup.Enable() : _startup.Disable();
            if (!ok)
            {
                _dialog.ShowError("开机自启动", value ? "创建开机自启计划任务失败，请查看日志。" : "关闭开机自启失败，请查看日志。");
                _isInitializing = true;
                IsAutoStartEnabled = _startup.IsEnabled();
                _isInitializing = false;
                return;
            }
            SaveStatusText = value ? "已开启开机自启动" : "已关闭开机自启动";
            _log.Log($"[设置] 开机自启动已{(value ? "开启" : "关闭")}");
        }

        partial void OnExitToTrayChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.ExitToTray = value;
            _config.Save();
            SaveStatusText = value ? "已开启退出时最小化到系统托盘" : "已关闭退出时最小化到系统托盘";
            _log.Log($"[设置] 退出时最小化到系统托盘：{(value ? "开启" : "关闭")}");
        }

        partial void OnAutoStartCaptureOnProgramStartChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.AutoStartCaptureOnProgramStart = value;
            _config.Save();
            SaveStatusText = value ? "已开启启动程序时自动启动截图引擎" : "已关闭启动程序时自动启动截图引擎";
            _log.Log($"[设置] 启动程序时自动启动截图引擎：{(value ? "开启" : "关闭")}");
        }

        partial void OnSelectedUiFontChanged(UiFontInfo? value)
        {
            if (_isInitializing || value is null) return;

            string actual = _font.ApplyFont(value.Id);
            _config.Current.UiFontId = actual;
            _config.Save();

            if (actual != value.Id)
            {
                _dialog.ShowInfo("字体不可用", "所选字体文件缺失或无法读取，已自动回退。");
                _isInitializing = true;
                SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == actual);
                _isInitializing = false;
            }
            _log.Log($"[设置] 软件界面字体已切换为：{value.DisplayName}");
        }

        // ───────────── 副本监控：遮罩 / 语音开关 + 队友列表名字配色（选色后立即保存并实时应用到遮罩）─────────────

        partial void OnDungeonMonitorOverlayEnabledChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.DungeonMonitorOverlayEnabled = value;
            _config.Save();
            SaveStatusText = $"副本监控遮罩已{(value ? "开启" : "关闭")}（已实时应用）";
        }

        partial void OnDungeonMonitorVoiceEnabledChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.DungeonMonitorVoiceEnabled = value;
            _config.Save();
            SaveStatusText = $"副本监控语音播报已{(value ? "开启" : "关闭")}（已实时应用）";
        }

        partial void OnDungeonMonitorPlayerNameColorChanged(string value)
        {
            if (_isInitializing) return;
            string hex = NormalizeHexColor(value, "#FFFFFF");
            if (hex != value)
            {
                _isInitializing = true;
                DungeonMonitorPlayerNameColor = hex;
                _isInitializing = false;
            }
            _config.Current.DungeonMonitorPlayerNameColor = hex;
            _config.Save();
            SaveStatusText = $"副本监控玩家名字颜色：{hex}（已实时应用）";
        }

        partial void OnDungeonMonitorAlertNameColorChanged(string value)
        {
            if (_isInitializing) return;
            string hex = NormalizeHexColor(value, "#FF5252");
            if (hex != value)
            {
                _isInitializing = true;
                DungeonMonitorAlertNameColor = hex;
                _isInitializing = false;
            }
            _config.Current.DungeonMonitorAlertNameColor = hex;
            _config.Save();
            SaveStatusText = $"副本监控告警名字颜色：{hex}（已实时应用）";
        }

        [RelayCommand]
        private void PickDungeonMonitorColor(string propertyName)
        {
            bool isAlert = propertyName == nameof(DungeonMonitorAlertNameColor);
            string currentHex = isAlert ? DungeonMonitorAlertNameColor : DungeonMonitorPlayerNameColor;
            string? hex = _dialog.PickColor(currentHex);
            if (hex == null) return;

            if (isAlert) DungeonMonitorAlertNameColor = hex;
            else DungeonMonitorPlayerNameColor = hex;
        }

        [RelayCommand]
        private void ResetDungeonMonitorColors()
        {
            _isInitializing = true;
            DungeonMonitorPlayerNameColor = "#FFFFFF";
            DungeonMonitorAlertNameColor = "#FF5252";
            _isInitializing = false;
            _config.Current.DungeonMonitorPlayerNameColor = "#FFFFFF";
            _config.Current.DungeonMonitorAlertNameColor = "#FF5252";
            _config.Save();
            SaveStatusText = "副本监控名字颜色已恢复默认（默认白色 / 告警红色）（已实时应用）";
        }

        private static string NormalizeHexColor(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            string text = value.Trim().ToUpperInvariant();
            return System.Text.RegularExpressions.Regex.IsMatch(text, "^#[0-9A-F]{6}$") ? text : fallback;
        }

        [RelayCommand]
        private void OpenFontFolder()
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _font.FontsDirectory,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                _log.LogError($"[字体] 打开字体目录失败: {ex.Message}");
            }
        }

        [RelayCommand]
        private void DownloadFont()
        {
            var vm = new FontDownloadWindowViewModel(_fontDownload);
            _windows.ShowFontDownloadDialog(vm);
            RefreshFonts();
        }

        [RelayCommand]
        private void DeleteFont()
        {
            var font = SelectedUiFont;
            if (font?.CanDelete != true) return;

            if (!_dialog.Confirm("删除字体", $"确定删除「{font.DisplayName}」吗？该操作不可恢复。"))
                return;

            if (!_font.DeleteFont(font.Id))
            {
                _dialog.ShowError("删除字体", "删除失败，请查看日志。");
                return;
            }

            _config.Current.UiFontId = "system";
            _config.Save();
            _font.ApplyFont("system");
            RefreshFonts();
        }

        [RelayCommand]
        private void ResetFont()
        {
            _isInitializing = true;
            SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == "system") ?? UiFonts.FirstOrDefault();
            _isInitializing = false;
            if (SelectedUiFont != null)
                ApplyFontAndPersist(SelectedUiFont);
        }

        private void ApplyFontAndPersist(UiFontInfo font)
        {
            string actual = _font.ApplyFont(font.Id);
            _config.Current.UiFontId = actual;
            _config.Save();
        }

        private void RefreshFonts()
        {
            _isInitializing = true;
            UiFonts = _font.GetFonts();
            SelectedUiFont = UiFonts.FirstOrDefault(f => f.Id == _config.Current.UiFontId)
                             ?? UiFonts.FirstOrDefault(f => f.Id == "system")
                             ?? UiFonts.FirstOrDefault();
            _isInitializing = false;
        }

        private void UpdateDummyHint()
        {
            int s = Math.Clamp(DummyTimerSeconds, 10, 7200);
            int minutes = s / 60, seconds = s % 60;
            DummyTimerHint = $"默认 180 秒（3 分钟），开启打桩模式后从出现第一条伤害开始计时 · 当前：{minutes} 分 {seconds} 秒";
        }

        [RelayCommand]
        private async Task CheckUpdateAsync()
        {
            try
            {
                var result = await _update.CheckUpdateAsync(
                    new UpdateOption { Trigger = UpdateTrigger.Manual, Channel = UpdateChannel.Stable });
                await HandleUpdateResultAsync(result);
            }
            catch (Exception ex)
            {
                _dialog.ShowError("检查更新失败", ex.Message);
            }
        }

        [RelayCommand]
        private async Task CheckBetaUpdateAsync()
        {
            bool confirmed = _dialog.Confirm("警告", "测试版非常不稳定，请谨慎选择更新！\n\n是否继续检查测试版？");
            if (!confirmed) return;

            try
            {
                var result = await _update.CheckUpdateAsync(
                    new UpdateOption { Trigger = UpdateTrigger.Manual, Channel = UpdateChannel.Alpha });
                await HandleUpdateResultAsync(result);
            }
            catch (Exception ex)
            {
                _dialog.ShowError("检查更新失败", ex.Message);
            }
        }

        private Task HandleUpdateResultAsync(UpdateCheckResult result)
        {
            if (!result.NeedPrompt)
            {
                if (result.ShowUpToDateMessage)
                    _dialog.ShowInfo("提示", $"当前已是最新版本！({result.CurrentVersion})");
                return Task.CompletedTask;
            }

            var vm = new UpdateWindowViewModel(result, _update, _config, _log, _dialog, _windows);
            _windows.ShowUpdateWindow(vm);
            return Task.CompletedTask;
        }

        [RelayCommand]
        private void ShowAbout() => _windows.ShowAboutWindow();
    }
}