using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Controls.BattleMonitor;

namespace TrustStar.ViewModels.PersonalPanel
{
    /// <summary>
    /// 战斗监控台 · 游戏内遮罩模式：
    /// - 顶部可勾选模块：人物属性 / 增幅意志 / 队友意志监控 / 技能CD / 天赋CD / 赛季天赋CD / 赛季刻痕 / 关键触发监控 / 语音；
    /// - 各遮罩区域复用 IOverlayRegionHost（DraggableOverlayWindow：点击穿透 + ALT+左键自由拖动）；
    /// - 默认布局基准 1920×1080：人物属性左上、关键触发左侧中上、增幅意志右上、队友意志左下、冷却监控右下、赛季刻痕右下；
    /// - 运行状态全部来自抓包（DpsSnapshot / ActiveBuffData / TeamRosterUpdatedEvent / 0x15 角色配置），
    ///   静态 will_buffs.csv / cooldown_rules.csv / key_triggers.csv 只做 BuffID → 名称/分类的映射；冷却时长只来自抓包 AddTo→Remove 实测，
    ///   队友阶数抓包没有就显示未知，绝不写死。
    /// 抓包线程回调只做轻量缓存/入队，UI 集合由 150ms DispatcherTimer 在 UI 线程合并刷新；游戏不在前台时暂停刷新。
    /// </summary>
    public partial class BattleMonitorOverlayViewModel : ObservableObject, IDisposable
    {
        public const string AttributeRegionKey = "battle_monitor_attribute";
        public const string WillRegionKey = "battle_monitor_will";
        public const string TeamRegionKey = "battle_monitor_team";
        public const string CooldownRegionKey = "battle_monitor_cooldown";
        public const string SeasonMarkRegionKey = "battle_monitor_season_mark";
        public const string KeyTriggerRegionKey = "battle_monitor_key_trigger";

        // 1280×720 / 1920×1080 基准默认位置（DIP，游戏客户区 100% 缩放时即像素）；拖动后以配置中的自定义偏移为准
        private const double AttributeDefaultLeftDip = 40;
        private const double AttributeDefaultTopDip = 90;
        private const double WillDefaultTopDip = 90;
        private const double TeamDefaultLeftDip = 40;
        private const double TeamDefaultTopDip = 620;
        private const double CooldownDefaultTopDip = 520;
        private const double SeasonMarkDefaultTopDip = 690;
        private const double KeyTriggerDefaultLeftDip = 40;
        private const double KeyTriggerDefaultTopDip = 430;

        private readonly ICatalogService _catalog;
        private readonly IDpsEngine _engine;
        private readonly IConfigService _config;
        private readonly IOverlayRegionHost _overlayHost;
        private readonly IGameWindowBindingService _binding;
        private readonly IDungeonMonitorVoiceService _voice;
        private readonly ILogService _log;

        private readonly BattleAttributeOverlayView _attributeView;
        private readonly BattleWillOverlayView _willView;
        private readonly BattleTeamWillOverlayView _teamView;
        private readonly BattleCooldownOverlayView _cooldownView;
        private readonly BattleSeasonMarkOverlayView _seasonMarkView;
        private readonly BattleKeyTriggerOverlayView _keyTriggerView;

        private readonly Dictionary<int, WillBuffRule> _rules = new();
        private readonly Dictionary<int, CooldownBuffRule> _cooldownRules = new();
        private readonly IReadOnlyList<SeasonMarkMonitorInfo> _seasonMarkMonitors;
        private readonly SeasonMarkTracker _seasonTracker;
        private readonly Dictionary<int, IReadOnlyList<SeasonTalentEntryInfo>> _seasonEntriesByCore = new();
        // 最近一次 0x15 抓包识别出的刻痕配置缓存：先开游戏再开工具时补位，新的 0x15 到达后覆盖
        private SeasonMarkSelectionCacheData? _seasonSelectionCache;
        private readonly Dictionary<int, int> _seasonObservedStackCeilings = new();
        private readonly IReadOnlyList<KeyTriggerInfo> _keyTriggerDefs;
        private readonly HashSet<int> _keyTriggerStaticBuffIds = new();
        private readonly KeyTriggerTracker _keyTriggerTracker;
        private readonly NegativeDebuffTracker _negativeDebuffTracker = new();
        private readonly DispatcherTimer _refreshTimer;
        private readonly DispatcherTimer _configSaveTimer;
        private readonly HashSet<string> _shownRegions = new(StringComparer.Ordinal);
        // 意志释放语音去重：key = 释放者 UID | 意志 ID，value = 该意志最近一次效果 Buff 活动时刻（TickCount64）
        private readonly Dictionary<string, long> _lastVoiceTickByKey = new(StringComparer.Ordinal);
        private readonly object _voiceGate = new();

        // 冷却监控：抓包线程只写这些线程安全容器，UI 线程定时读取
        private readonly ConcurrentDictionary<(long HostUid, int BuffUuid), (int BuffId, long StartTick)> _cooldownStarts = new();
        private readonly ConcurrentDictionary<int, double> _observedCooldownDurations = new();

        private DpsSnapshot? _latestSnapshot;
        private TeamRosterUpdatedEvent? _latestRoster;
        private CharacterLoadoutSnapshot? _latestLoadout;
        private IReadOnlySet<int> _teamExcludedBuffIds = new HashSet<int>();
        private IReadOnlySet<int> _cooldownExcludedBuffIds = new HashSet<int>();
        private IReadOnlySet<int> _hiddenKeyTriggerBuffIds = new HashSet<int>();

        private string _teamRowsSignature = string.Empty;
        private int _lastWillRowCount = -1;
        private int _lastTeamRowCount = -1;
        private int _lastAttributeRowCount = -1;
        private long _lastBindAttemptTick;
        private int _voiceActive;
        private bool _loading;
        private bool _disposed;

        public ObservableCollection<BattleAttributeOverlayRowViewModel> AttributeRows { get; } = new();
        public ObservableCollection<WillBuffOverlayRowViewModel> WillRows { get; } = new();
        public ObservableCollection<AllyWillOverlayRowViewModel> TeamRows { get; } = new();
        public ObservableCollection<CooldownOverlayRowViewModel> SkillCooldownRows { get; } = new();
        public ObservableCollection<CooldownOverlayRowViewModel> TalentCooldownRows { get; } = new();
        public ObservableCollection<CooldownOverlayRowViewModel> SeasonCooldownRows { get; } = new();
        public ObservableCollection<SeasonMarkOverlayRowViewModel> SeasonMarkRows { get; } = new();
        public ObservableCollection<KeyTriggerOverlayRowViewModel> KeyTriggerRows { get; } = new();

        [ObservableProperty]
        private bool _isOverlayEnabled;

        [ObservableProperty]
        private bool _isAttributeOverlayEnabled = true;

        [ObservableProperty]
        private bool _isWillOverlayEnabled = true;

        [ObservableProperty]
        private bool _isTeamOverlayEnabled = true;

        [ObservableProperty]
        private bool _isSkillCooldownOverlayEnabled = true;

        [ObservableProperty]
        private bool _isTalentCooldownOverlayEnabled = true;

        [ObservableProperty]
        private bool _isSeasonCooldownOverlayEnabled = true;

        [ObservableProperty]
        private bool _isSeasonMarkOverlayEnabled = true;

        [ObservableProperty]
        private bool _isKeyTriggerOverlayEnabled = true;

        [ObservableProperty]
        private bool _isNegativeDebuffMonitorEnabled = true;

        [ObservableProperty]
        private bool _isVoiceEnabled = true;

        public bool IsAnyCooldownOverlayEnabled =>
            IsSkillCooldownOverlayEnabled || IsTalentCooldownOverlayEnabled || IsSeasonCooldownOverlayEnabled;

        [ObservableProperty]
        private double _attributeOpacityPercent = 85;

        [ObservableProperty]
        private double _backgroundOpacityPercent = 20;

        [ObservableProperty]
        private double _overlayTextSizePercent = 100;

        private Brush _overlayBackgroundBrush = BuildOverlayBackgroundBrush(20);

        /// <summary>三个遮罩卡片的背景画刷（只改变背景色 alpha，不影响文字/图标清晰度）。</summary>
        public Brush OverlayBackgroundBrush
        {
            get => _overlayBackgroundBrush;
            private set => SetProperty(ref _overlayBackgroundBrush, value);
        }

        public string BackgroundOpacityDisplayText => $"{BackgroundOpacityPercent:0}%";

        [ObservableProperty]
        private bool _hasWillRows;

        [ObservableProperty]
        private string _willEmptyText = "等待抓包：当前没有生效的意志 Buff";

        [ObservableProperty]
        private bool _hasTeamRows;

        [ObservableProperty]
        private string _teamHeaderText = "队友意志监控";

        [ObservableProperty]
        private bool _hasDanger;

        [ObservableProperty]
        private string _dangerBannerText = string.Empty;

        [ObservableProperty]
        private bool _hasTeamDanger;

        [ObservableProperty]
        private string _teamDangerBannerText = string.Empty;

        [ObservableProperty]
        private string _attributeHeaderText = "人物属性（0 项）";

        [ObservableProperty]
        private bool _hasSeasonMarkRows;

        [ObservableProperty]
        private string _seasonMarkHeaderText = "赛季刻痕（0）";

        [ObservableProperty]
        private bool _hasKeyTriggerRows;

        [ObservableProperty]
        private string _keyTriggerHeaderText = "关键触发监控（0）";

        public double AttributeOpacityFactor => Math.Clamp(AttributeOpacityPercent / 100.0, 0.2, 1.0);

        public string AttributeOpacityDisplayText => $"{AttributeOpacityPercent:0}%";

        /// <summary>遮罩文字/整体缩放倍率（0.8~1.5），四个遮罩视图通过 LayoutTransform 绑定。</summary>
        public double OverlayTextScale => Math.Clamp(OverlayTextSizePercent / 100.0, 0.8, 1.5);

        public string OverlayTextSizeDisplayText => $"{OverlayTextSizePercent:0}%";

        public BattleMonitorOverlayViewModel(
            ICatalogService catalog,
            IDpsEngine engine,
            IConfigService config,
            IOverlayRegionHost overlayHost,
            IGameWindowBindingService binding,
            IDungeonMonitorVoiceService voice,
            ILogService log,
            BattleAttributeOverlayView attributeView,
            BattleWillOverlayView willView,
            BattleTeamWillOverlayView teamView,
            BattleCooldownOverlayView cooldownView,
            BattleSeasonMarkOverlayView seasonMarkView,
            BattleKeyTriggerOverlayView keyTriggerView)
        {
            _catalog = catalog;
            _engine = engine;
            _config = config;
            _overlayHost = overlayHost;
            _binding = binding;
            _voice = voice;
            _log = log;
            _attributeView = attributeView;
            _willView = willView;
            _teamView = teamView;
            _cooldownView = cooldownView;
            _seasonMarkView = seasonMarkView;
            _keyTriggerView = keyTriggerView;

            _attributeView.DataContext = this;
            _willView.DataContext = this;
            _teamView.DataContext = this;
            _cooldownView.DataContext = this;
            _seasonMarkView.DataContext = this;
            _keyTriggerView.DataContext = this;

            _seasonMarkMonitors = _catalog.GetSeasonMarkMonitors();
            _seasonTracker = new SeasonMarkTracker(_seasonMarkMonitors);
            foreach (var talent in _catalog.GetSeasonTalents())
            {
                if (talent == null || talent.CoreId <= 0 || talent.Entries == null) continue;
                _seasonEntriesByCore[talent.CoreId] = talent.Entries;
            }
            LoadSeasonSelectionCache();
            _keyTriggerDefs = _catalog.GetKeyTriggers();
            _keyTriggerTracker = new KeyTriggerTracker(_keyTriggerDefs);
            foreach (var def in _keyTriggerDefs)
            {
                if (def != null && def.BuffId > 0) _keyTriggerStaticBuffIds.Add(def.BuffId);
            }
            LoadRules();
            LoadSettings();

            _refreshTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(150),
            };
            _refreshTimer.Tick += OnRefreshTick;

            _configSaveTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(350),
            };
            _configSaveTimer.Tick += OnConfigSaveTick;

            _latestSnapshot = engine.GetSnapshot();
            _latestRoster = null;
            _latestLoadout = engine.CurrentCharacterLoadout;
            UpdateSeasonSelectionCacheFromLoadout(_latestLoadout);

            _engine.StatsUpdated += OnStatsUpdated;
            _engine.PlayerBuffEffectReceived += OnPlayerBuffEffectReceived;
            _engine.TeamRosterUpdated += OnTeamRosterUpdated;
            _engine.CharacterLoadoutUpdated += OnCharacterLoadoutUpdated;
            _overlayHost.OffsetCommitted += OnOverlayOffsetCommitted;

            UpdateOverlayVisibility();
        }

        private void LoadRules()
        {
            foreach (var rule in _catalog.GetWillBuffRules())
            {
                if (rule.BuffId > 0) _rules[rule.BuffId] = rule;
            }
            // 重点监控清单里存在、但意志遮罩规则表尚未覆盖的 Buff（如 55241 威慑射击）：按清单兜底
            foreach (var info in _catalog.GetWatchBuffs())
            {
                if (info.BuffId <= 0 || _rules.ContainsKey(info.BuffId)) continue;
                // 意志类 Buff 必须由 will_buffs.csv 明确给出意志 ID 与时长；重点清单里的意志项仅作旧清单，不再兜底生成无时长/无意志 ID 的假规则
                if (string.Equals(info.WatchCategory, "意志", StringComparison.Ordinal)) continue;
                _rules[info.BuffId] = new WillBuffRule
                {
                    BuffId = info.BuffId,
                    WillId = 0,
                    WillName = info.WatchOwner,
                    SkillName = string.Empty,
                    BuffName = info.Name,
                    Role = string.IsNullOrWhiteSpace(info.WatchCategory) ? "限制" : info.WatchCategory,
                    DurationSeconds = 0,
                    AllyBenefit = false,
                    IsDanger = false,
                    AlertText = info.WatchNote,
                    Note = "重点监控清单兜底",
                };
            }

            // 冷却监控静态映射：cooldown_rules.csv（技能 / 天赋 / 赛季天赋冷却标记 Buff 的分类与名称）
            foreach (var rule in _catalog.GetCooldownBuffRules())
            {
                if (rule.BuffId > 0) _cooldownRules[rule.BuffId] = rule;
            }
        }

        private void LoadSettings()
        {
            _loading = true;
            try
            {
                AppConfig c = _config.Current;
                IsOverlayEnabled = c.BattleMonitorOverlayEnabled;
                IsAttributeOverlayEnabled = c.BattleMonitorAttributeOverlayEnabled;
                IsWillOverlayEnabled = c.BattleMonitorWillOverlayEnabled;
                IsTeamOverlayEnabled = c.BattleMonitorTeamOverlayEnabled;
                IsSkillCooldownOverlayEnabled = c.BattleMonitorSkillCooldownOverlayEnabled;
                IsTalentCooldownOverlayEnabled = c.BattleMonitorTalentCooldownOverlayEnabled;
                IsSeasonCooldownOverlayEnabled = c.BattleMonitorSeasonCooldownOverlayEnabled;
                IsSeasonMarkOverlayEnabled = c.BattleMonitorSeasonMarkOverlayEnabled;
                IsKeyTriggerOverlayEnabled = c.BattleMonitorKeyTriggerOverlayEnabled;
                IsNegativeDebuffMonitorEnabled = c.BattleMonitorKeyTriggerNegativeEnabled;
                IsVoiceEnabled = c.BattleMonitorVoiceEnabled;
                AttributeOpacityPercent = Math.Clamp(c.BattleMonitorAttributeOverlayOpacity * 100.0, 20.0, 100.0);
                BackgroundOpacityPercent = Math.Clamp(c.BattleMonitorOverlayBackgroundOpacity * 100.0, 0.0, 100.0);
                OverlayTextSizePercent = Math.Clamp(c.BattleMonitorOverlayTextScale * 100.0, 80.0, 150.0);
                _overlayHost.SetCustomOffset(AttributeRegionKey, c.BattleMonitorAttributeOverlayX, c.BattleMonitorAttributeOverlayY);
                _overlayHost.SetCustomOffset(WillRegionKey, c.BattleMonitorWillOverlayX, c.BattleMonitorWillOverlayY);
                _overlayHost.SetCustomOffset(TeamRegionKey, c.BattleMonitorTeamOverlayX, c.BattleMonitorTeamOverlayY);
                _overlayHost.SetCustomOffset(CooldownRegionKey, c.BattleMonitorCooldownOverlayX, c.BattleMonitorCooldownOverlayY);
                _overlayHost.SetCustomOffset(SeasonMarkRegionKey, c.BattleMonitorSeasonMarkOverlayX, c.BattleMonitorSeasonMarkOverlayY);
                _overlayHost.SetCustomOffset(KeyTriggerRegionKey, c.BattleMonitorKeyTriggerOverlayX, c.BattleMonitorKeyTriggerOverlayY);
            }
            finally
            {
                _loading = false;
            }
        }

        partial void OnIsOverlayEnabledChanged(bool value) => OnSettingChanged();
        partial void OnIsAttributeOverlayEnabledChanged(bool value) => OnSettingChanged();
        partial void OnIsWillOverlayEnabledChanged(bool value) => OnSettingChanged();
        partial void OnIsTeamOverlayEnabledChanged(bool value) => OnSettingChanged();
        partial void OnIsSkillCooldownOverlayEnabledChanged(bool value) => OnCooldownOverlayToggleChanged();
        partial void OnIsTalentCooldownOverlayEnabledChanged(bool value) => OnCooldownOverlayToggleChanged();
        partial void OnIsSeasonCooldownOverlayEnabledChanged(bool value) => OnCooldownOverlayToggleChanged();
        partial void OnIsSeasonMarkOverlayEnabledChanged(bool value) => OnSettingChanged();
        partial void OnIsKeyTriggerOverlayEnabledChanged(bool value) => OnSettingChanged();
        partial void OnIsNegativeDebuffMonitorEnabledChanged(bool value) => OnSettingChanged();
        partial void OnIsVoiceEnabledChanged(bool value) => OnSettingChanged();

        private void OnCooldownOverlayToggleChanged()
        {
            OnPropertyChanged(nameof(IsAnyCooldownOverlayEnabled));
            OnSettingChanged();
        }

        partial void OnAttributeOpacityPercentChanged(double value)
        {
            OnPropertyChanged(nameof(AttributeOpacityFactor));
            OnPropertyChanged(nameof(AttributeOpacityDisplayText));
            if (!_loading) ScheduleConfigSave();
        }

        partial void OnBackgroundOpacityPercentChanged(double value)
        {
            OverlayBackgroundBrush = BuildOverlayBackgroundBrush(value);
            OnPropertyChanged(nameof(BackgroundOpacityDisplayText));
            if (!_loading) ScheduleConfigSave();
        }

        partial void OnOverlayTextSizePercentChanged(double value)
        {
            OnPropertyChanged(nameof(OverlayTextScale));
            OnPropertyChanged(nameof(OverlayTextSizeDisplayText));
            if (_loading) return;
            // 缩放后卡片尺寸变化，已显示的遮罩窗口需要立即重新测量并更新位置/大小
            if (_shownRegions.Contains(AttributeRegionKey)) _overlayHost.Refresh(AttributeRegionKey);
            if (_shownRegions.Contains(WillRegionKey)) _overlayHost.Refresh(WillRegionKey);
            if (_shownRegions.Contains(TeamRegionKey)) _overlayHost.Refresh(TeamRegionKey);
            if (_shownRegions.Contains(CooldownRegionKey)) _overlayHost.Refresh(CooldownRegionKey);
            if (_shownRegions.Contains(SeasonMarkRegionKey)) _overlayHost.Refresh(SeasonMarkRegionKey);
            if (_shownRegions.Contains(KeyTriggerRegionKey)) _overlayHost.Refresh(KeyTriggerRegionKey);
            ScheduleConfigSave();
        }

        /// <summary>按百分比生成遮罩背景色 #111520 的 alpha 画刷；0% 完全透明，100% 完全不透明。</summary>
        public static Brush BuildOverlayBackgroundBrush(double percent)
        {
            double factor = Math.Clamp(percent / 100.0, 0.0, 1.0);
            byte alpha = (byte)Math.Round(factor * 255);
            var brush = new SolidColorBrush(Color.FromArgb(alpha, 0x11, 0x15, 0x20));
            brush.Freeze();
            return brush;
        }

        private void OnSettingChanged()
        {
            if (_loading || _disposed) return;
            UpdateOverlayVisibility();
            ScheduleConfigSave();
        }

        private void ScheduleConfigSave()
        {
            if (_disposed) return;
            if (!_configSaveTimer.IsEnabled) _configSaveTimer.Start();
        }

        private void OnConfigSaveTick(object? sender, EventArgs e)
        {
            _configSaveTimer.Stop();
            SaveSettingsToConfig();
        }

        private void SaveSettingsToConfig(bool force = false)
        {
            if (_disposed && !force) return;
            try
            {
                AppConfig c = _config.Current;
                c.BattleMonitorOverlayEnabled = IsOverlayEnabled;
                c.BattleMonitorAttributeOverlayEnabled = IsAttributeOverlayEnabled;
                c.BattleMonitorWillOverlayEnabled = IsWillOverlayEnabled;
                c.BattleMonitorTeamOverlayEnabled = IsTeamOverlayEnabled;
                c.BattleMonitorSkillCooldownOverlayEnabled = IsSkillCooldownOverlayEnabled;
                c.BattleMonitorTalentCooldownOverlayEnabled = IsTalentCooldownOverlayEnabled;
                c.BattleMonitorSeasonCooldownOverlayEnabled = IsSeasonCooldownOverlayEnabled;
                c.BattleMonitorSeasonMarkOverlayEnabled = IsSeasonMarkOverlayEnabled;
                c.BattleMonitorKeyTriggerOverlayEnabled = IsKeyTriggerOverlayEnabled;
                c.BattleMonitorKeyTriggerNegativeEnabled = IsNegativeDebuffMonitorEnabled;
                c.BattleMonitorVoiceEnabled = IsVoiceEnabled;
                c.BattleMonitorAttributeOverlayOpacity = Math.Clamp(AttributeOpacityPercent / 100.0, 0.2, 1.0);
                c.BattleMonitorOverlayBackgroundOpacity = Math.Clamp(BackgroundOpacityPercent / 100.0, 0.0, 1.0);
                c.BattleMonitorOverlayTextScale = Math.Clamp(OverlayTextSizePercent / 100.0, 0.8, 1.5);
                _config.Save();
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[BATTLE-OVERLAY] 保存遮罩设置失败：{ex.Message}");
            }
        }

        // ───────────────────────────── 顶部勾选 → 遮罩显示/隐藏 ─────────────────────────────

        private void UpdateOverlayVisibility()
        {
            if (_disposed) return;
            bool master = IsOverlayEnabled;
            ApplyRegion(AttributeRegionKey, _attributeView, master && IsAttributeOverlayEnabled, AttributeDefaultTopDip, AttributeDefaultLeftDip);
            ApplyRegion(WillRegionKey, _willView, master && IsWillOverlayEnabled, WillDefaultTopDip, null);
            ApplyRegion(TeamRegionKey, _teamView, master && IsTeamOverlayEnabled, TeamDefaultTopDip, TeamDefaultLeftDip);
            ApplyRegion(CooldownRegionKey, _cooldownView, master && IsAnyCooldownOverlayEnabled, CooldownDefaultTopDip, null);
            ApplyRegion(SeasonMarkRegionKey, _seasonMarkView, master && IsSeasonMarkOverlayEnabled, SeasonMarkDefaultTopDip, null);
            ApplyRegion(KeyTriggerRegionKey, _keyTriggerView, master && IsKeyTriggerOverlayEnabled, KeyTriggerDefaultTopDip, KeyTriggerDefaultLeftDip);

            bool voiceOn = master && IsVoiceEnabled && (IsWillOverlayEnabled || IsTeamOverlayEnabled);
            Volatile.Write(ref _voiceActive, voiceOn ? 1 : 0);

            if (master)
            {
                TryBindGameWindow(force: true);
                if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
            }
            else if (_refreshTimer.IsEnabled)
            {
                _refreshTimer.Stop();
            }
        }

        private void ApplyRegion(string key, FrameworkElement view, bool shouldShow, double defaultTopDip, double? defaultLeftDip)
        {
            if (shouldShow)
            {
                _overlayHost.Show(key, view, defaultTopDip, defaultLeftDip, showOnlyWhenGameForeground: true);
                _shownRegions.Add(key);
            }
            else if (_shownRegions.Remove(key))
            {
                _overlayHost.Hide(key);
            }
        }

        private void TryBindGameWindow(bool force = false)
        {
            if (_binding.IsBound) return;
            long now = Environment.TickCount64;
            if (!force && now - _lastBindAttemptTick < 2000) return;
            _lastBindAttemptTick = now;
            try { _binding.BindToGameWindow(quiet: true); }
            catch (Exception ex) { _log.LogDebug($"[BATTLE-OVERLAY] 自动绑定游戏窗口失败：{ex.Message}"); }
        }

        // ───────────────────────────── 抓包线程回调：只缓存，不碰 UI ─────────────────────────────

        private void OnStatsUpdated(DpsSnapshot snapshot) => Volatile.Write(ref _latestSnapshot, snapshot);

        private void OnTeamRosterUpdated(TeamRosterUpdatedEvent evt) => Volatile.Write(ref _latestRoster, evt);

        private void OnCharacterLoadoutUpdated(CharacterLoadoutSnapshot snapshot)
        {
            Volatile.Write(ref _latestLoadout, snapshot);
            UpdateSeasonSelectionCacheFromLoadout(snapshot);
        }

        private void LoadSeasonSelectionCache()
        {
            var cache = SeasonMarkSelectionCache.Load(_log);
            if (cache == null || cache.CoreId <= 0) return;
            if (!_seasonMarkMonitors.Any(m => m != null && m.CoreId == cache.CoreId)) return;
            _seasonSelectionCache = cache;
            if (cache.ObservedStackCeiling > 0)
                _seasonObservedStackCeilings[cache.CoreId] = cache.ObservedStackCeiling;
        }

        /// <summary>
        /// 0x15 到达时缓存当前刻痕与点亮词条，供下次先开游戏再开工具时回填；
        /// 只在识别到有效刻痕时写入，抓包清空/空快照不覆盖已有缓存。
        /// </summary>
        private void UpdateSeasonSelectionCacheFromLoadout(CharacterLoadoutSnapshot? snapshot)
        {
            if (snapshot == null) return;
            int? coreId = SeasonMarkTracker.ResolveEquippedCoreId(
                snapshot,
                _seasonMarkMonitors,
                templateId => _catalog.GetHeartTemplate(templateId)?.CoreId ?? 0);
            if (!coreId.HasValue) return;

            int[] selected = SeasonMarkTracker.ResolveSelectedEntryIds(snapshot).OrderBy(id => id).ToArray();
            var current = _seasonSelectionCache;
            if (current != null && current.CoreId == coreId.Value && current.CharId == snapshot.CharId
                && current.SelectedEntryIds != null && current.SelectedEntryIds.SequenceEqual(selected))
                return;

            var data = new SeasonMarkSelectionCacheData
            {
                CharId = snapshot.CharId,
                CoreId = coreId.Value,
                SelectedEntryIds = selected,
                UpdatedAt = DateTimeOffset.Now,
            };
            _seasonSelectionCache = data;
            _seasonObservedStackCeilings.Remove(coreId.Value);
            SeasonMarkSelectionCache.Save(data, _log);
            _log.LogDebug($"[BATTLE-OVERLAY] 已识别当前赛季刻痕 core={data.CoreId}，点亮词条 {selected.Length} 个，已写入缓存");
        }

        /// <summary>
        /// 路线尚未由 0x15 同步（先开游戏后开工具、或未切场景）时，把实测叠到过的最高层数按刻痕缓存下来，
        /// 供重启工具后继续把上限显示为实测可达值；一旦新的 0x15 到达，以点亮词条解析结果为准。
        /// </summary>
        private void PersistSeasonObservedCeiling(int coreId, long selfCharId, int observedCeiling)
        {
            if (_seasonObservedStackCeilings.TryGetValue(coreId, out int known) && known >= observedCeiling) return;
            _seasonObservedStackCeilings[coreId] = observedCeiling;
            var current = _seasonSelectionCache;
            if (current != null && current.CoreId == coreId
                && current.SelectedEntryIds != null && current.SelectedEntryIds.Length > 0)
                return; // 路线已明确，不被实测兜底覆盖
            var data = new SeasonMarkSelectionCacheData
            {
                CharId = selfCharId,
                CoreId = coreId,
                SelectedEntryIds = Array.Empty<int>(),
                ObservedStackCeiling = observedCeiling,
                UpdatedAt = DateTimeOffset.Now,
            };
            _seasonSelectionCache = data;
            SeasonMarkSelectionCache.Save(data, _log);
            _log.LogDebug($"[BATTLE-OVERLAY] 路线未同步，记录实测赛季刻痕层数上限 core={coreId} ceiling={observedCeiling}");
        }

        private void OnPlayerBuffEffectReceived(PlayerBuffEffectEvent evt)
        {
            if (_disposed || evt == null) return;
            TrackCooldownBuffEffect(evt);
            if (IsSelfHost(evt.HostUid)) _seasonTracker.Record(evt);
            if (IsSelfHost(evt.HostUid))
            {
                _keyTriggerTracker.Record(evt);
                TrackNegativeDebuffEffect(evt);
            }
            if (evt.Type != 1 && evt.Type != 3) return; // AddTo / Replace 才播报，Remove/StackLayer 不播
            if (evt.BuffId <= 0) return;
            if (Volatile.Read(ref _voiceActive) == 0) return;
            if (!_rules.TryGetValue(evt.BuffId, out var rule)) return;
            if (rule.WillId <= 0 && !rule.IsDanger) return; // 共享内置CD/重点清单兜底不播报，避免噪音

            // 队友增益 / 危险意志：按「队友意志监控」勾选列表过滤，未勾选不播报
            var teamExcluded = Volatile.Read(ref _teamExcludedBuffIds);
            if ((rule.AllyBenefit || rule.IsDanger) && teamExcluded.Contains(evt.BuffId)) return;

            // 释放者以抓包 LogicEffect SourceUid 为准（队友增益 Buff 的宿主可能是收益者，不等于释放者）。
            // 队友增益类 Buff 没带来源 UUID 时不能把宿主当释放者，否则会把吃 Buff 的自己当成施法者并套用自己的阶数。
            bool sourceKnown = evt.SourceUid > 0;
            bool casterKnown = sourceKnown || !rule.AllyBenefit;
            long casterUid = sourceKnown ? evt.SourceUid : evt.HostUid;
            bool isSelf = casterKnown && IsSelfHost(casterUid);
            int? tier = isSelf && rule.WillId > 0 ? ResolveSelfTier(rule.WillId) : null;
            string playerName = casterKnown ? ResolvePlayerName(casterUid, isSelf) : "队友";
            string text = BuildVoiceText(rule, playerName, tier, isSelf);

            // 只播报「谁放了什么意志」：同一个释放者 + 同一个意志的连续效果 Buff 合并成一次播报，
            // 只有效果活动中断超过 8 秒后才视为下一次释放，避免队友多个效果 Buff/多受益者重复刷屏。
            string voiceKey = $"{casterUid}|{(rule.WillId > 0 ? rule.WillId : evt.BuffId)}";
            long now = Environment.TickCount64;
            const long activityGapMs = 8000;
            lock (_voiceGate)
            {
                bool announce = !_lastVoiceTickByKey.TryGetValue(voiceKey, out long last) || now - last >= activityGapMs;
                _lastVoiceTickByKey[voiceKey] = now;
                if (!announce) return;
                if (_lastVoiceTickByKey.Count > 512)
                {
                    var stale = new List<string>();
                    foreach (var pair in _lastVoiceTickByKey)
                    {
                        if (now - pair.Value > 120_000) stale.Add(pair.Key);
                    }
                    foreach (string key in stale) _lastVoiceTickByKey.Remove(key);
                }
            }

            _voice.Enqueue(new DungeonMonitorVoiceCue
            {
                ProfileId = "battle_monitor_overlay",
                ItemKey = $"battle_will:{evt.BuffId}",
                ClipKey = string.Empty,
                Text = text,
                IsDangerous = rule.IsDanger,
                RequestedAt = DateTime.Now,
            });
        }

        /// <summary>
        /// 冷却监控抓包处理（抓包线程）：AddTo/Replace 记开始时间，Remove 按 (HostUid, BuffUuid)
        /// 配对计算实测持续时长；Type=6 是层数/持续刷新、不结束冷却。只处理 cooldown_rules.csv 中已分类的冷却标记 Buff。
        /// </summary>
        private void TrackCooldownBuffEffect(PlayerBuffEffectEvent evt)
        {
            if (_disposed || evt.BuffId <= 0) return;
            if (!_cooldownRules.TryGetValue(evt.BuffId, out var rule)) return;

            var key = (evt.HostUid, evt.BuffUuid);
            long now = Environment.TickCount64;
            if (evt.Type == 1 || evt.Type == 3)
            {
                if (evt.Type == 3) _cooldownStarts[key] = (rule.BuffId, now);
                else _cooldownStarts.TryAdd(key, (rule.BuffId, now));

                if (_cooldownStarts.Count > 1024)
                {
                    foreach (var pair in _cooldownStarts)
                    {
                        if (now - pair.Value.StartTick > 300_000)
                            _cooldownStarts.TryRemove(pair.Key, out _);
                    }
                }
            }
            else if (evt.Type == 2 || evt.IsRemoved)
            {
                if (_cooldownStarts.TryRemove(key, out var state) && state.BuffId == rule.BuffId)
                {
                    double duration = (now - state.StartTick) / 1000.0;
                    // 只接受像样的完整周期，过滤瞬时替换/毫秒抖动；上限 300s 防止异常挂起污染倒计时
                    if (duration >= 0.05 && duration <= 300.0)
                        _observedCooldownDurations[rule.BuffId] = duration;
                }
            }
        }

        /// <summary>
        /// 动态负面 Debuff 抓包处理（抓包线程）：按解包 Buff 表判断是否负面（图标路径含 debuff），
        /// 不写死具体 BuffID；与关键触发静态表重复的 BuffID 不重复追踪，避免同一行出现两次。
        /// </summary>
        private void TrackNegativeDebuffEffect(PlayerBuffEffectEvent evt)
        {
            if (evt.BuffId <= 0 || _keyTriggerStaticBuffIds.Contains(evt.BuffId)) return;
            var info = _catalog.GetBuffInfo(evt.BuffId);
            if (!NegativeDebuffTracker.IsNegativeDebuff(info)) return;
            _negativeDebuffTracker.Record(evt, info!.Name);
        }

        private bool IsSelfHost(long hostUid)
        {
            string? selfUid = _engine.CurrentPlayerUid;
            if (!string.IsNullOrEmpty(selfUid) && long.TryParse(selfUid, out long parsed) && parsed == hostUid) return true;
            var loadout = Volatile.Read(ref _latestLoadout);
            return loadout != null && loadout.CharId != 0 && loadout.CharId == hostUid;
        }

        private int? ResolveSelfTier(int willId)
        {
            var loadout = Volatile.Read(ref _latestLoadout);
            var tiers = BattleMonitorOverlayBuilder.ResolveSelfWillTiers(loadout);
            return tiers.TryGetValue(willId, out int tier) ? tier : null;
        }

        private string ResolvePlayerName(long uid, bool isSelf)
        {
            string uidText = uid.ToString();
            var snapshot = Volatile.Read(ref _latestSnapshot);
            if (snapshot != null)
            {
                foreach (var player in snapshot.Players)
                {
                    if (string.Equals(player.Uid, uidText, StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(player.Name))
                        return player.Name;
                }
                if (isSelf)
                {
                    foreach (var player in snapshot.Players)
                    {
                        if (player.IsCurrentPlayer && !string.IsNullOrWhiteSpace(player.Name)) return player.Name;
                    }
                }
            }
            var roster = Volatile.Read(ref _latestRoster);
            if (roster?.Members != null)
            {
                foreach (var member in roster.Members)
                {
                    if (member.Uid == uid && !string.IsNullOrWhiteSpace(member.Name)) return member.Name;
                }
            }
            return isSelf ? "自己" : $"玩家 {uidText}";
        }

        /// <summary>意志释放语音文案：谁放了什么意志；自己的阶数来自 0x15 抓包（0~5 阶），队友阶数抓包未下发时不猜、只播释放者和意志名。</summary>
        public static string BuildVoiceText(WillBuffRule rule, string playerName, int? tier, bool isSelf)
        {
            if (rule.IsDanger)
                return $"注意，{playerName}释放了{rule.DisplayName}，全队注意躲避";

            string tierText = WillTierFormatter.ChineseTier(tier);
            string who = isSelf || string.IsNullOrWhiteSpace(playerName) ? "你" : playerName;
            return string.IsNullOrEmpty(tierText)
                ? $"{who}放了{rule.DisplayName}"
                : $"{who}放了{tierText}{rule.DisplayName}";
        }

        // ───────────────────────────── 面板推送：选中属性 / 取消勾选的 Buff ─────────────────────────────

        /// <summary>由战斗监控台 VM 在 UI 线程推送：当前勾选的人物属性（名称+抓包值）。</summary>
        public void SetAttributeLines(IReadOnlyList<BattleAttributeLine> lines)
        {
            if (_disposed) return;
            bool changed = false;
            if (AttributeRows.Count != lines.Count)
            {
                AttributeRows.Clear();
                foreach (var line in lines) AttributeRows.Add(CreateAttributeRow(line));
                changed = true;
            }
            else
            {
                for (int i = 0; i < lines.Count; i++)
                {
                    if (!string.Equals(AttributeRows[i].Name, lines[i].Name, StringComparison.Ordinal))
                    {
                        AttributeRows.Clear();
                        foreach (var line in lines) AttributeRows.Add(CreateAttributeRow(line));
                        changed = true;
                        break;
                    }
                    AttributeRows[i].Value = lines[i].Value;
                }
            }
            AttributeHeaderText = $"人物属性（{AttributeRows.Count} 项）";
            if (changed || _lastAttributeRowCount != AttributeRows.Count)
            {
                _lastAttributeRowCount = AttributeRows.Count;
                RefreshRegionIfShown(AttributeRegionKey);
            }
        }

        private BattleAttributeOverlayRowViewModel CreateAttributeRow(BattleAttributeLine line)
        {
            BattleAttributeVisual visual = BattleAttributeIconCatalog.Resolve(line.AttrId, line.Name);
            string? iconPath = _catalog.GetTalentIconPath(visual.IconFileName);
            return new BattleAttributeOverlayRowViewModel(line.Name, line.Value, iconPath, visual.ColorHex);
        }

        /// <summary>由战斗监控台 VM 推送：队友意志监控里取消勾选的 BuffID 集合，隐藏且不播报。</summary>
        public void SetTeamExcludedBuffIds(IReadOnlySet<int> excludedBuffIds)
        {
            Volatile.Write(ref _teamExcludedBuffIds, excludedBuffIds ?? new HashSet<int>());
            if (_disposed || !IsOverlayEnabled) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) RefreshCore();
            else dispatcher.BeginInvoke(new Action(() => { if (!_disposed && IsOverlayEnabled) RefreshCore(); }));
        }

        /// <summary>由战斗监控台 VM 推送：冷却监控列表里取消勾选的 BuffID 集合，不在遮罩显示。</summary>
        public void SetCooldownExcludedBuffIds(IReadOnlySet<int> excludedBuffIds)
        {
            Volatile.Write(ref _cooldownExcludedBuffIds, excludedBuffIds ?? new HashSet<int>());
            if (_disposed || !IsOverlayEnabled) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) RefreshCore();
            else dispatcher.BeginInvoke(new Action(() => { if (!_disposed && IsOverlayEnabled) RefreshCore(); }));
        }

        /// <summary>由战斗监控台 VM 推送：关键触发监控里取消勾选的 BuffID 集合，不在遮罩显示。</summary>
        public void SetKeyTriggerHiddenBuffIds(IReadOnlySet<int> hiddenBuffIds)
        {
            Volatile.Write(ref _hiddenKeyTriggerBuffIds, hiddenBuffIds ?? new HashSet<int>());
            if (_disposed || !IsOverlayEnabled) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) RefreshCore();
            else dispatcher.BeginInvoke(new Action(() => { if (!_disposed && IsOverlayEnabled) RefreshCore(); }));
        }

        public void ForceRefreshNow()
        {
            if (_disposed) return;
            RefreshCore();
        }

        // ───────────────────────────── UI 定时刷新（100ms，轻量） ─────────────────────────────

        private void OnRefreshTick(object? sender, EventArgs e)
        {
            if (_disposed) return;
            if (!_binding.IsBound)
            {
                TryBindGameWindow();
                return;
            }
            // 游戏不在前台/最小化时遮罩本来就隐藏，此时不做任何数据构建与 UI 刷新，避免和前台面板抢 UI 线程
            if (!_binding.IsGameVisible || !_binding.IsGameForeground) return;
            RefreshCore();
        }

        private void RefreshCore()
        {
            bool willVisible = IsOverlayEnabled && IsWillOverlayEnabled;
            bool teamVisible = IsOverlayEnabled && IsTeamOverlayEnabled;
            bool skillVisible = IsOverlayEnabled && IsSkillCooldownOverlayEnabled;
            bool talentVisible = IsOverlayEnabled && IsTalentCooldownOverlayEnabled;
            bool seasonVisible = IsOverlayEnabled && IsSeasonCooldownOverlayEnabled;
            bool cooldownVisible = skillVisible || talentVisible || seasonVisible;
            bool seasonMarkVisible = IsOverlayEnabled && IsSeasonMarkOverlayEnabled;
            bool keyTriggerVisible = IsOverlayEnabled && IsKeyTriggerOverlayEnabled;
            if (!willVisible && !teamVisible && !cooldownVisible && !seasonMarkVisible && !keyTriggerVisible) return;

            var snapshot = Volatile.Read(ref _latestSnapshot);
            var roster = Volatile.Read(ref _latestRoster);
            var loadout = Volatile.Read(ref _latestLoadout);
            var teamExcluded = Volatile.Read(ref _teamExcludedBuffIds);
            var selfTiers = BattleMonitorOverlayBuilder.ResolveSelfWillTiers(loadout);
            DateTime now = DateTime.Now;

            if (willVisible)
            {
                var desiredWill = BattleMonitorOverlayBuilder.BuildWillRows(
                    snapshot, _rules, null, selfTiers, _catalog.GetWillIconPath, now, loadout?.CharId ?? 0);
                bool previousDanger = HasDanger;
                UpdateDangerBanner(desiredWill);
                bool dangerChanged = previousDanger != HasDanger;
                SyncWillRows(desiredWill, snapshot, dangerChanged);
            }

            if (teamVisible)
            {
                var teamAllExcluded = new HashSet<int>(teamExcluded);

                var desiredTeam = BattleMonitorOverlayBuilder.BuildAllyRows(
                    roster?.Members, snapshot?.Players, snapshot?.ActiveBuffs, _rules, teamAllExcluded);
                SyncTeamRows(desiredTeam);

                // 队友监控顶部的危险横幅只跟「队友意志监控」勾选联动，与增幅意志遮罩互不影响
                var teamDangerSource = BattleMonitorOverlayBuilder.BuildWillRows(
                    snapshot, _rules, teamAllExcluded, selfTiers, _catalog.GetWillIconPath, now, loadout?.CharId ?? 0);
                UpdateTeamDangerBanner(teamDangerSource);
            }

            if (cooldownVisible)
            {
                var cooldownExcluded = Volatile.Read(ref _cooldownExcludedBuffIds);
                long selfCharId = loadout?.CharId ?? 0;
                if (skillVisible)
                {
                    SyncCooldownRows(SkillCooldownRows, BattleMonitorOverlayBuilder.BuildCooldownRows(
                        snapshot, _cooldownRules, CooldownBuffCategory.Skill, cooldownExcluded,
                        _observedCooldownDurations, now, selfCharId));
                }
                if (talentVisible)
                {
                    SyncCooldownRows(TalentCooldownRows, BattleMonitorOverlayBuilder.BuildCooldownRows(
                        snapshot, _cooldownRules, CooldownBuffCategory.Talent, cooldownExcluded,
                        _observedCooldownDurations, now, selfCharId));
                }
                if (seasonVisible)
                {
                    SyncCooldownRows(SeasonCooldownRows, BattleMonitorOverlayBuilder.BuildCooldownRows(
                        snapshot, _cooldownRules, CooldownBuffCategory.Season, cooldownExcluded,
                        _observedCooldownDurations, now, selfCharId));
                }
            }

            if (seasonMarkVisible)
            {
                long nowTick = Environment.TickCount64;
                long selfCharId = loadout?.CharId ?? 0;
                string? selfUid = snapshot?.CurrentPlayerUid;
                if (string.IsNullOrEmpty(selfUid) && selfCharId > 0) selfUid = selfCharId.ToString();

                // 赛季刻痕每个赛季只能携带一个：优先用 0x15 识别；错过 0x15 时依次用
                // 自身当前激活的刻痕 Buff、上次 0x15 抓包缓存回填，不默认展开全部刻痕。
                int? equippedCoreId = SeasonMarkTracker.ResolveEquippedCoreId(
                    loadout,
                    _seasonMarkMonitors,
                    templateId => _catalog.GetHeartTemplate(templateId)?.CoreId ?? 0);
                equippedCoreId ??= SeasonMarkTracker.ResolveEquippedCoreIdFromActiveBuffs(
                    _seasonMarkMonitors, snapshot?.ActiveBuffs, selfUid, selfCharId);
                var cachedSelection = _seasonSelectionCache;
                if (!equippedCoreId.HasValue && cachedSelection != null
                    && _seasonMarkMonitors.Any(m => m != null && m.CoreId == cachedSelection.CoreId))
                {
                    equippedCoreId = cachedSelection.CoreId;
                }

                var equippedSeasonMarks = ResolveEquippedSeasonMarkMonitors(equippedCoreId);
                var selectedEntries = ResolveSeasonMarkSelectedEntryIds(
                    loadout, equippedCoreId, cachedSelection, snapshot, selfUid, selfCharId);
                var trackedSnapshot = _seasonTracker.CaptureSnapshot(nowTick);
                var mergedSnapshot = SeasonMarkTracker.MergeActiveBuffStacks(
                    _seasonMarkMonitors, trackedSnapshot, snapshot?.ActiveBuffs, selfUid, selfCharId);

                // 路线（0x15 或上次 0x15 缓存）明确时，上限完全按点亮词条解析；路线还没同步时，
                // 用本次运行实际抓包叠到的最高层数兜底（例如战意实际叠到 12 层就显示 x/12），不写死加层数值。
                bool routeKnown = selectedEntries.Count > 0;
                int observedCeiling = 0;
                if (equippedCoreId.HasValue)
                {
                    foreach (var monitor in equippedSeasonMarks)
                    {
                        if (monitor?.Tracks == null) continue;
                        foreach (var track in monitor.Tracks)
                        {
                            if (track == null || track.Kind != SeasonMarkTrackKind.Stack || track.BuffId <= 0) continue;
                            if (!mergedSnapshot.TryGetValue(track.BuffId, out var stackState) || stackState == null) continue;
                            observedCeiling = Math.Max(observedCeiling, Math.Max(stackState.ObservedMaxStacks, stackState.Stacks));
                        }
                    }
                    if (_seasonObservedStackCeilings.TryGetValue(equippedCoreId.Value, out int cachedCeiling))
                        observedCeiling = Math.Max(observedCeiling, cachedCeiling);
                    if (!routeKnown && observedCeiling > 0)
                        PersistSeasonObservedCeiling(equippedCoreId.Value, selfCharId, observedCeiling);
                }

                var desiredSeasonMarks = SeasonMarkTracker.BuildRows(
                    equippedSeasonMarks,
                    mergedSnapshot,
                    null,
                    nowTick,
                    selectedEntries,
                    entryId => _catalog.GetSeasonTalentEntry(entryId),
                    routeKnown ? 0 : observedCeiling);
                SyncSeasonMarkRows(desiredSeasonMarks);
            }

            if (keyTriggerVisible)
            {
                long nowTick = Environment.TickCount64;
                var hiddenKeyTriggers = Volatile.Read(ref _hiddenKeyTriggerBuffIds);
                var desiredKeyTriggers = new List<KeyTriggerOverlayRowData>(KeyTriggerTracker.BuildRows(
                    _keyTriggerDefs,
                    _keyTriggerTracker.CaptureSnapshot(nowTick),
                    hiddenKeyTriggers,
                    nowTick));
                if (IsNegativeDebuffMonitorEnabled)
                {
                    desiredKeyTriggers.AddRange(NegativeDebuffTracker.BuildRows(
                        _negativeDebuffTracker.CaptureSnapshot(), nowTick));
                }
                SyncKeyTriggerRows(desiredKeyTriggers);
            }
        }

        private void UpdateDangerBanner(IReadOnlyList<WillBuffOverlayRowData> desiredWill)
        {
            WillBuffOverlayRowData? danger = null;
            foreach (var row in desiredWill)
            {
                if (!row.IsDanger) continue;
                danger = row;
                break;
            }
            if (danger == null)
            {
                if (HasDanger) HasDanger = false;
                if (DangerBannerText.Length > 0) DangerBannerText = string.Empty;
                return;
            }

            string banner = FormatDangerBanner(danger);
            if (!string.Equals(DangerBannerText, banner, StringComparison.Ordinal)) DangerBannerText = banner;
            if (!HasDanger) HasDanger = true;
        }

        private void UpdateTeamDangerBanner(IReadOnlyList<WillBuffOverlayRowData> teamScopedWill)
        {
            WillBuffOverlayRowData? danger = null;
            foreach (var row in teamScopedWill)
            {
                if (!row.IsDanger) continue;
                danger = row;
                break;
            }
            if (danger == null)
            {
                if (HasTeamDanger) HasTeamDanger = false;
                if (TeamDangerBannerText.Length > 0) TeamDangerBannerText = string.Empty;
                return;
            }

            string banner = FormatDangerBanner(danger);
            if (!string.Equals(TeamDangerBannerText, banner, StringComparison.Ordinal)) TeamDangerBannerText = banner;
            if (!HasTeamDanger) HasTeamDanger = true;
        }

        private static string FormatDangerBanner(WillBuffOverlayRowData danger)
        {
            // 横幅按整秒刷新即可，避免每 100ms 重排长文本造成遮罩窗口布局抖动
            string remaining = danger.HasDuration ? $"（剩余 {Math.Ceiling(danger.RemainingSeconds):0}s）" : string.Empty;
            return string.IsNullOrWhiteSpace(danger.AlertText)
                ? $"⚠ {danger.PlayerName} 释放了{danger.Title}，注意远离{remaining}"
                : $"⚠ {danger.PlayerName} 释放了{danger.Title}：{danger.AlertText}{remaining}";
        }

        private void SyncWillRows(IReadOnlyList<WillBuffOverlayRowData> desired, DpsSnapshot? snapshot, bool dangerChanged)
        {
            bool rebuild = desired.Count != WillRows.Count;
            if (!rebuild)
            {
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!string.Equals(desired[i].Key, WillRows[i].Key, StringComparison.Ordinal))
                    {
                        rebuild = true;
                        break;
                    }
                }
            }

            if (rebuild)
            {
                WillRows.Clear();
                foreach (var row in desired) WillRows.Add(new WillBuffOverlayRowViewModel(row));
            }
            else
            {
                for (int i = 0; i < desired.Count; i++) WillRows[i].Apply(desired[i]);
            }

            bool hasRows = desired.Count > 0;
            if (HasWillRows != hasRows) HasWillRows = hasRows;
            string emptyText = snapshot == null
                ? "等待抓包：还没有收到 Buff 数据"
                : (!snapshot.IsCapturing ? "抓包未运行，暂无意志 Buff" : "当前没有生效的意志 Buff");
            if (!string.Equals(WillEmptyText, emptyText, StringComparison.Ordinal)) WillEmptyText = emptyText;

            if (desired.Count != _lastWillRowCount || dangerChanged)
            {
                _lastWillRowCount = desired.Count;
                RefreshRegionIfShown(WillRegionKey);
            }
        }

        private void SyncTeamRows(IReadOnlyList<AllyWillOverlayRowData> desired)
        {
            string signature = string.Join("\n", desired.Select(r => $"{r.Key}#{r.Signature}"));
            string header = $"队友意志监控（{desired.Count} 人）";
            if (!string.Equals(TeamHeaderText, header, StringComparison.Ordinal)) TeamHeaderText = header;

            if (string.Equals(signature, _teamRowsSignature, StringComparison.Ordinal)) return;
            _teamRowsSignature = signature;
            TeamRows.Clear();
            foreach (var row in desired) TeamRows.Add(new AllyWillOverlayRowViewModel(row));
            bool hasRows = desired.Count > 0;
            if (HasTeamRows != hasRows) HasTeamRows = hasRows;

            if (desired.Count != _lastTeamRowCount)
            {
                _lastTeamRowCount = desired.Count;
            }
            RefreshRegionIfShown(TeamRegionKey);
        }

        private void SyncCooldownRows(ObservableCollection<CooldownOverlayRowViewModel> target, IReadOnlyList<CooldownOverlayRowData> desired)
        {
            bool rebuild = desired.Count != target.Count;
            if (!rebuild)
            {
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!string.Equals(desired[i].Key, target[i].Key, StringComparison.Ordinal))
                    {
                        rebuild = true;
                        break;
                    }
                }
            }

            if (!rebuild)
            {
                for (int i = 0; i < desired.Count; i++) target[i].Apply(desired[i]);
                return;
            }

            target.Clear();
            foreach (var row in desired) target.Add(new CooldownOverlayRowViewModel(row));
            RefreshRegionIfShown(CooldownRegionKey);
        }

        private void RefreshRegionIfShown(string key)
        {
            if (!_shownRegions.Contains(key)) return;
            _overlayHost.Refresh(key);
        }

        private IReadOnlyList<SeasonMarkMonitorInfo> ResolveEquippedSeasonMarkMonitors(int? coreId)
        {
            if (!coreId.HasValue) return Array.Empty<SeasonMarkMonitorInfo>();
            foreach (var monitor in _seasonMarkMonitors)
            {
                if (monitor != null && monitor.CoreId == coreId.Value)
                    return new[] { monitor };
            }
            return Array.Empty<SeasonMarkMonitorInfo>();
        }

        /// <summary>
        /// 汇总当前点亮词条：0x15 快照优先；快照缺失或没有节点时用上次缓存；
        /// 另外用自身当前激活的词条 Buff 补认，路线中途改动且尚未收到 0x15 时也能更新上限。
        /// </summary>
        private HashSet<int> ResolveSeasonMarkSelectedEntryIds(
            CharacterLoadoutSnapshot? loadout,
            int? coreId,
            SeasonMarkSelectionCacheData? cachedSelection,
            DpsSnapshot? snapshot,
            string? selfUid,
            long selfCharId)
        {
            var selected = new HashSet<int>();
            if (!coreId.HasValue) return selected;

            if (loadout != null && loadout.Seasons.Count > 0)
            {
                foreach (int entryId in SeasonMarkTracker.ResolveSelectedEntryIds(loadout)) selected.Add(entryId);
            }
            if (selected.Count == 0 && cachedSelection != null && cachedSelection.CoreId == coreId.Value
                && cachedSelection.SelectedEntryIds != null)
            {
                foreach (int entryId in cachedSelection.SelectedEntryIds)
                {
                    if (entryId > 0) selected.Add(entryId);
                }
            }
            if (_seasonEntriesByCore.TryGetValue(coreId.Value, out var entries))
            {
                var allowedEntries = new HashSet<int>();
                foreach (var entry in entries)
                {
                    if (entry != null && entry.EntryId > 0) allowedEntries.Add(entry.EntryId);
                }
                if (allowedEntries.Count > 0) selected.RemoveWhere(id => !allowedEntries.Contains(id));

                foreach (int entryId in SeasonMarkTracker.ResolveSelectedEntryIdsFromActiveBuffs(
                             entries, snapshot?.ActiveBuffs, selfUid, selfCharId))
                    selected.Add(entryId);
            }
            return selected;
        }

        private void SyncSeasonMarkRows(IReadOnlyList<SeasonMarkOverlayRowData> desired)
        {
            bool rebuild = desired.Count != SeasonMarkRows.Count;
            if (!rebuild)
            {
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!string.Equals(desired[i].Key, SeasonMarkRows[i].Key, StringComparison.Ordinal))
                    {
                        rebuild = true;
                        break;
                    }
                }
            }

            if (rebuild)
            {
                SeasonMarkRows.Clear();
                foreach (var row in desired) SeasonMarkRows.Add(new SeasonMarkOverlayRowViewModel(row));
            }
            else
            {
                for (int i = 0; i < desired.Count; i++) SeasonMarkRows[i].Apply(desired[i]);
            }

            string header = $"赛季刻痕（{desired.Count}）";
            if (!string.Equals(SeasonMarkHeaderText, header, StringComparison.Ordinal)) SeasonMarkHeaderText = header;
            bool hasRows = desired.Count > 0;
            if (HasSeasonMarkRows != hasRows) HasSeasonMarkRows = hasRows;
            if (rebuild) RefreshRegionIfShown(SeasonMarkRegionKey);
        }

        private void SyncKeyTriggerRows(IReadOnlyList<KeyTriggerOverlayRowData> desired)
        {
            bool rebuild = desired.Count != KeyTriggerRows.Count;
            if (!rebuild)
            {
                for (int i = 0; i < desired.Count; i++)
                {
                    if (!string.Equals(desired[i].Key, KeyTriggerRows[i].Key, StringComparison.Ordinal))
                    {
                        rebuild = true;
                        break;
                    }
                }
            }

            if (rebuild)
            {
                KeyTriggerRows.Clear();
                foreach (var row in desired) KeyTriggerRows.Add(new KeyTriggerOverlayRowViewModel(row));
            }
            else
            {
                for (int i = 0; i < desired.Count; i++) KeyTriggerRows[i].Apply(desired[i]);
            }

            string header = $"关键触发监控（{desired.Count}）";
            if (!string.Equals(KeyTriggerHeaderText, header, StringComparison.Ordinal)) KeyTriggerHeaderText = header;
            bool hasRows = desired.Count > 0;
            if (HasKeyTriggerRows != hasRows) HasKeyTriggerRows = hasRows;
            if (rebuild) RefreshRegionIfShown(KeyTriggerRegionKey);
        }

        // ───────────────────────────── 位置持久化 / 生命周期 ─────────────────────────────

        private void OnOverlayOffsetCommitted(string regionKey, double x, double y)
        {
            if (_disposed) return;
            AppConfig c = _config.Current;
            if (regionKey == AttributeRegionKey)
            {
                c.BattleMonitorAttributeOverlayX = x;
                c.BattleMonitorAttributeOverlayY = y;
            }
            else if (regionKey == WillRegionKey)
            {
                c.BattleMonitorWillOverlayX = x;
                c.BattleMonitorWillOverlayY = y;
            }
            else if (regionKey == TeamRegionKey)
            {
                c.BattleMonitorTeamOverlayX = x;
                c.BattleMonitorTeamOverlayY = y;
            }
            else if (regionKey == CooldownRegionKey)
            {
                c.BattleMonitorCooldownOverlayX = x;
                c.BattleMonitorCooldownOverlayY = y;
            }
            else if (regionKey == SeasonMarkRegionKey)
            {
                c.BattleMonitorSeasonMarkOverlayX = x;
                c.BattleMonitorSeasonMarkOverlayY = y;
            }
            else if (regionKey == KeyTriggerRegionKey)
            {
                c.BattleMonitorKeyTriggerOverlayX = x;
                c.BattleMonitorKeyTriggerOverlayY = y;
            }
            else
            {
                return;
            }
            ScheduleConfigSave();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Volatile.Write(ref _voiceActive, 0);
            try { _engine.StatsUpdated -= OnStatsUpdated; } catch { }
            try { _engine.PlayerBuffEffectReceived -= OnPlayerBuffEffectReceived; } catch { }
            try { _engine.TeamRosterUpdated -= OnTeamRosterUpdated; } catch { }
            try { _engine.CharacterLoadoutUpdated -= OnCharacterLoadoutUpdated; } catch { }
            try { _overlayHost.OffsetCommitted -= OnOverlayOffsetCommitted; } catch { }

            try { _refreshTimer.Stop(); _refreshTimer.Tick -= OnRefreshTick; } catch { }
            try { _configSaveTimer.Stop(); _configSaveTimer.Tick -= OnConfigSaveTick; } catch { }

            foreach (string key in _shownRegions.ToArray())
            {
                try { _overlayHost.Hide(key); } catch { }
            }
            _shownRegions.Clear();
            try { _configSaveTimer.Stop(); SaveSettingsToConfig(force: true); } catch { }
        }
    }
}
