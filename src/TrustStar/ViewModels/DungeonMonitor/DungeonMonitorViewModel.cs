using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Controls.DungeonMonitor;

namespace TrustStar.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 「副本监控」标签页 ViewModel（单例、App 启动即创建并开始 100ms 定时刷新，不打开页面也能生效）：
    /// 1) 把 DungeonMonitorService 的快照推给敌人技能倒计时 / 队友列表两套遮罩 VM；
    /// 2) 是否显示两套局部遮罩只看截图引擎是否运行（预览中直接显示示例）：启用遮罩 + 游戏窗口已绑定且可见 + 截图引擎运行中（或预览中）；
    /// 3) 副本列表（每个副本一个文件夹 profile.json，可继续新增副本）：每个副本是一张可展开卡片，
///    展开后显示该副本自己的敌人技能规则 + 告警 Buff 列表 + 实时快照，展开即设为当前监控方案；
/// 4) 预览（20 秒示例数据）、重置遮罩位置、清空状态；
/// 5) 遮罩拖动结束的位置、设置页改的颜色/开关，都经 IConfigService 持久化并即时生效。
/// </summary>
    public sealed partial class DungeonMonitorViewModel : ObservableObject, IDisposable, ICaptureBusinessModule
    {
        public const string EnemyRegionKey = "dungeon_enemy";
        public const string TeamRegionKey = "dungeon_team";

        private const double PreviewSeconds = 20;
        private const double AutoBindIntervalSeconds = 1.5;

        private readonly IDungeonMonitorService _monitor;
        private readonly IDungeonMonitorVoiceService _voice;
        private readonly IDpsEngine _engine;
        private readonly ICaptureEngineService _capture;
        private readonly IGameWindowBindingService _binding;
        private readonly IConfigService _config;
        private readonly IOverlayRegionHost _overlayHost;
        private readonly CaptureBusinessLifecycleService _lifecycle;
        private readonly ILogService _log;
        private readonly IDungeonSeasonCatalogService _seasonCatalog;
        private readonly IDungeonFavoriteStateService _favoriteState;
        private readonly IDungeonBroadcastSettingsService _broadcastSettings;
        private readonly IPlayerStateService _playerState;
        private readonly IDungeonAutoIdentifyService _autoIdentify;
        private readonly DungeonMonitorEnemyOverlayView _enemyView;
        private readonly DungeonMonitorTeamOverlayView _teamView;
        private readonly DispatcherTimer _tickTimer;

        /// <summary>全部赛季副本卡片（按赛季目录 dungeon_seasons.json 构建，S5 → S1）；页面只绑定 VisibleDungeons。</summary>
        private readonly List<DungeonProfileListItemViewModel> _allItems = new();

        private DateTime _previewUntilUtc = DateTime.MinValue;
        private DateTime _lastAutoBindUtc = DateTime.MinValue;
        private bool _loading;
        private bool _revertingOverlayToggle;
        private bool _disposed;
        private bool _enemyShown;
        private bool _teamShown;
        private string _lastSmartSceneKey = string.Empty;
        private string _categoryBeforeSmartBroadcast = "S5";

        public DungeonMonitorEnemyOverlayViewModel EnemyOverlay { get; }
        public DungeonMonitorTeamOverlayViewModel TeamOverlay { get; }

        /// <summary>当前分类（我的收藏 / 我的喜欢 / S5~S1 赛季）下过滤后的副本卡片（页面 ListBox 绑定这个）。</summary>
        public ObservableCollection<DungeonProfileListItemViewModel> VisibleDungeons { get; } = new();

        /// <summary>智能播报模式里的副本选项卡（按赛季顺序在前，其余副本方案在后）。</summary>
        public ObservableCollection<SmartBroadcastDungeonViewModel> SmartBroadcastDungeons { get; } = new();

        /// <summary>左侧分类：智能播报模式 / 我的收藏 / 我的喜欢 / S5 / S4 / S3 / S2 / S1。</summary>
        public const string CategorySmartBroadcast = "SmartBroadcast";
        public const string CategoryFavorites = "Favorites";
        public const string CategoryLikes = "Likes";

        [ObservableProperty] private DungeonProfile? _selectedProfile;
        [ObservableProperty] private string _dungeonSearchText = string.Empty;
        [ObservableProperty] private string _dungeonCountText = string.Empty;
        [ObservableProperty] private string _selectedCategory = "S5";
        [ObservableProperty] private bool _showNoFavorites;
        [ObservableProperty] private bool _showNoLikes;
        [ObservableProperty] private bool _showNoSearchResult;
        [ObservableProperty] private bool _showNoSeasonDungeons;
        [ObservableProperty] private bool _isSettingsOpen;
        [ObservableProperty] private bool _isSmartBroadcastRunning;
        [ObservableProperty] private string _smartDetectedDungeonName = "未识别";
        [ObservableProperty] private string _smartDetectedEnemyName = "—";

        public bool ShowSmartStartButton => !IsSmartBroadcastRunning;
        public bool ShowSmartStopButton => IsSmartBroadcastRunning;
        public string SmartEntrySubtitle
        {
            get
            {
                if (!IsSmartBroadcastRunning) return "启动后自动识别当前赛季副本与敌人，按副本勾选播报";
                if (string.IsNullOrWhiteSpace(SmartDetectedDungeonName) || SmartDetectedDungeonName.StartsWith("未识别", StringComparison.Ordinal))
                    return "运行中 · 进入副本自动识别";
                return $"已识别：{SmartDetectedDungeonName} · 敌人：{SmartDetectedEnemyName}";
            }
        }

        public bool IsSmartBroadcastCategory => string.Equals(SelectedCategory, CategorySmartBroadcast, StringComparison.OrdinalIgnoreCase);
        public bool IsCategoryFavorites => string.Equals(SelectedCategory, CategoryFavorites, StringComparison.OrdinalIgnoreCase);
        public bool IsCategoryLikes => string.Equals(SelectedCategory, CategoryLikes, StringComparison.OrdinalIgnoreCase);
        public bool IsSeasonS5 => string.Equals(SelectedCategory, "S5", StringComparison.OrdinalIgnoreCase);
        public bool IsSeasonS4 => string.Equals(SelectedCategory, "S4", StringComparison.OrdinalIgnoreCase);
        public bool IsSeasonS3 => string.Equals(SelectedCategory, "S3", StringComparison.OrdinalIgnoreCase);
        public bool IsSeasonS2 => string.Equals(SelectedCategory, "S2", StringComparison.OrdinalIgnoreCase);
        public bool IsSeasonS1 => string.Equals(SelectedCategory, "S1", StringComparison.OrdinalIgnoreCase);
        /// <summary>右侧显示「智能播报模式」面板（选中智能播报分类时）。</summary>
        public bool ShowSmartBroadcast => IsSmartBroadcastCategory;
        /// <summary>右侧显示副本卡片列表（非智能播报分类时）。</summary>
        public bool ShowDungeonList => !IsSmartBroadcastCategory;
        /// <summary>顶栏搜索框只在副本列表分类显示，智能播报模式没有列表搜索。</summary>
        public bool ShowDungeonSearch => !IsSmartBroadcastCategory;
        [ObservableProperty] private bool _overlayEnabled = true;
        [ObservableProperty] private bool _voiceEnabled = true;
        [ObservableProperty] private bool _isPreviewing;
        [ObservableProperty] private string _previewButtonText = "预览遮罩（20 秒）";
        /// <summary>「遮罩与语音播报」卡片副标题：一行显示开关/窗口/抓包状态。</summary>
        [ObservableProperty] private string _optionsSubtitleText = "遮罩开启 · 语音开启 · 游戏窗口未绑定 · 未抓包";
        [ObservableProperty] private string _summaryText = "暂无数据";
        [ObservableProperty] private string _lastVoiceText = "最近播报：暂无";

        public DungeonMonitorViewModel(
            IDungeonMonitorService monitor,
            IDungeonMonitorVoiceService voice,
            IDpsEngine engine,
            ICaptureEngineService capture,
            IGameWindowBindingService binding,
            IConfigService config,
            IOverlayRegionHost overlayHost,
            CaptureBusinessLifecycleService lifecycle,
            ILogService log,
            IDungeonSeasonCatalogService seasonCatalog,
            IDungeonFavoriteStateService favoriteState,
            IDungeonBroadcastSettingsService broadcastSettings,
            IPlayerStateService playerState,
            IDungeonAutoIdentifyService autoIdentify,
            DungeonMonitorEnemyOverlayViewModel enemyOverlay,
            DungeonMonitorTeamOverlayViewModel teamOverlay,
            DungeonMonitorEnemyOverlayView enemyView,
            DungeonMonitorTeamOverlayView teamView)
        {
            _monitor = monitor;
            _voice = voice;
            _engine = engine;
            _capture = capture;
            _binding = binding;
            _config = config;
            _overlayHost = overlayHost;
            _lifecycle = lifecycle;
            _log = log;
            _seasonCatalog = seasonCatalog;
            _favoriteState = favoriteState;
            _broadcastSettings = broadcastSettings;
            _playerState = playerState;
            _autoIdentify = autoIdentify;
            EnemyOverlay = enemyOverlay;
            TeamOverlay = teamOverlay;
            _enemyView = enemyView;
            _teamView = teamView;

            if (_seasonCatalog.Seasons.Count > 0) SelectedCategory = _seasonCatalog.Seasons[0].Id;

            _tickTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _tickTimer.Tick += OnTick;

            LoadFromConfig();
            SelectInitialProfile();
            BuildDungeonList();
            ApplyProfileOffsetsFromConfig();

            _config.Changed += OnConfigChanged;
            _favoriteState.StateChanged += OnFavoriteStateChanged;
            _overlayHost.OffsetCommitted += OnOverlayOffsetCommitted;
            _monitor.VoiceRequested += OnVoiceRequested;
            _voice.CuePlayed += OnCuePlayed;
            _monitor.StateChanged += OnMonitorStateChanged;
            _engine.StateChanged += OnEngineStateChanged;
            _capture.StateChanged += OnCaptureEngineStateChanged;
            _playerState.StateChanged += OnPlayerStateChanged;

            // 只有截图引擎运行中或已有遮罩需要收起时才启动 100ms 定时器；空闲挂机时不创建任何 UI 刷新。
            EnsureTickTimer();
            _lifecycle.Register(this);
        }

        public string BusinessName => "副本监控";

        /// <summary>截图引擎停止时终止副本监控：关闭遮罩开关、隐藏遮罩、停止语音队列并清空监控状态。</summary>
        public bool StopForCaptureEngineStopped()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                if (dispatcher.HasShutdownStarted) return false;
                return (bool)dispatcher.Invoke(new Func<bool>(StopForCaptureEngineStopped));
            }

            if (_disposed) return false;
            bool wasActive = OverlayEnabled || IsPreviewing || _enemyShown || _teamShown || IsSmartBroadcastRunning;
            if (OverlayEnabled)
            {
                OverlayEnabled = false;
            }
            if (IsSmartBroadcastRunning)
            {
                IsSmartBroadcastRunning = false;
                ResetSmartRecognitionDisplay();
                _log.LogDebug("[DUNGEON-SMART] 截图引擎已停止，智能播报已停止");
            }
            ClearState();
            try { _voice.StopAll(); } catch { }
            if (!wasActive) return false;

            _log.LogInfo("[DUNGEON] 截图引擎已停止，已终止副本监控并隐藏遮罩、清空语音队列");
            return true;
        }

        // ───────────────────────────── 配置读写 ─────────────────────────────

        private void LoadFromConfig()
        {
            _loading = true;
            try
            {
                var cfg = _config.Current;
                OverlayEnabled = cfg.DungeonMonitorOverlayEnabled;
                VoiceEnabled = cfg.DungeonMonitorVoiceEnabled;
                _voice.IsEnabled = cfg.DungeonMonitorVoiceEnabled;
                _voice.IsTtsFallbackEnabled = cfg.DungeonMonitorVoiceTtsFallback;
                TeamOverlay.ApplyColors(cfg.DungeonMonitorPlayerNameColor, cfg.DungeonMonitorAlertNameColor);
            }
            finally
            {
                _loading = false;
            }
        }

        private void SelectInitialProfile()
        {
            string profileId = _config.Current.DungeonMonitorProfileId;
            DungeonProfile match = _monitor.Profile;
            foreach (var p in _monitor.AvailableProfiles)
            {
                if (string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)) { match = p; break; }
            }
            if (!ReferenceEquals(match, _monitor.Profile)) _monitor.SetProfile(match);

            _loading = true;
            try { SelectedProfile = match; }
            finally { _loading = false; }
        }

        /// <summary>
        /// 按赛季目录（dungeon_seasons.json，S5 → S1）构建副本卡片：只收录能确认赛季归属的副本，
        /// 每个赛季条目按 ProfileId 找到 Dungeons 文件夹里的 profile.json。
        /// </summary>
        private void BuildDungeonList()
        {
            foreach (var old in _allItems) old.Detach();
            _allItems.Clear();

            var profileById = new Dictionary<string, DungeonProfile>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in _monitor.AvailableProfiles)
            {
                if (!string.IsNullOrWhiteSpace(profile.Id)) profileById[profile.Id] = profile;
            }

            var seasons = _seasonCatalog.Seasons;
            if (seasons.Count > 0) SelectedCategory = seasons[0].Id;

            foreach (var season in seasons)
            {
                foreach (var entry in season.Dungeons)
                {
                    if (!profileById.TryGetValue(entry.ProfileId, out var profile))
                    {
                        _log.LogWarning($"[DUNGEON] 赛季 {season.Id} 副本「{entry.Name}」找不到 profile Id={entry.ProfileId}，已跳过");
                        continue;
                    }
                    _allItems.Add(new DungeonProfileListItemViewModel(
                        profile, season, entry, _favoriteState, _log, ActivateDungeonFromCard));
                }
            }

            if (_allItems.Count == 0)
                _log.LogWarning("[DUNGEON] 赛季副本目录为空：检查 Assets\\Data\\DungeonMonitor\\dungeon_seasons.json");

            UpdateCurrentDungeonFlags();
            BuildSmartBroadcastList();
            ApplyDungeonFilter();
        }

        /// <summary>
        /// 智能播报模式的副本选项卡列表：优先按赛季目录顺序（S5 → S1），其余未进赛季目录的副本方案按名称排在后面。
        /// 每个副本一个可展开卡片，展开后勾选该副本的播报内容。
        /// </summary>
        /// <summary>智能播报模式只开放当前赛季副本的播报勾选选项。</summary>
        private void BuildSmartBroadcastList()
        {
            SmartBroadcastDungeons.Clear();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in _allItems)
            {
                if (!item.IsCurrentSeason || !seen.Add(item.Profile.Id)) continue;
                SmartBroadcastDungeons.Add(new SmartBroadcastDungeonViewModel(
                    item.Profile, item.DungeonName,
                    _broadcastSettings, _log, OnSmartBroadcastItemToggled));
            }
            _log.LogDebug($"[DUNGEON-SMART] 智能播报副本选项卡已构建：当前赛季 {SmartBroadcastDungeons.Count} 个副本，可勾选条目副本 {SmartBroadcastDungeons.Count(d => d.HasItems)} 个");
        }

        private void OnSmartBroadcastItemToggled(SmartBroadcastDungeonViewModel dungeon, BroadcastItemViewModel item, bool enabled)
        {
            _log.LogDebug($"[DUNGEON-SMART] 副本「{dungeon.DungeonName}」播报条目「{item.Title}」({item.ItemKey}) → {(enabled ? "播报" : "关闭")}");
        }

        partial void OnDungeonSearchTextChanged(string value)
        {
            ApplyDungeonFilter();
        }

        partial void OnSelectedCategoryChanged(string value)
        {
            OnPropertyChanged(nameof(IsSmartBroadcastCategory));
            OnPropertyChanged(nameof(ShowSmartBroadcast));
            OnPropertyChanged(nameof(ShowDungeonList));
            OnPropertyChanged(nameof(ShowDungeonSearch));
            OnPropertyChanged(nameof(IsCategoryFavorites));
            OnPropertyChanged(nameof(IsCategoryLikes));
            OnPropertyChanged(nameof(IsSeasonS5));
            OnPropertyChanged(nameof(IsSeasonS4));
            OnPropertyChanged(nameof(IsSeasonS3));
            OnPropertyChanged(nameof(IsSeasonS2));
            OnPropertyChanged(nameof(IsSeasonS1));
            ApplyDungeonFilter();
            EnsureTickTimer();
        }

        /// <summary>左侧分类栏：我的收藏 / 我的喜欢 / S5~S1 赛季。</summary>
        [RelayCommand]
        private void SelectCategory(string? category)
        {
            if (string.IsNullOrWhiteSpace(category)) return;
            SelectedCategory = category.Trim();
        }

        /// <summary>收藏 / 喜欢状态变化（可能来自任意一张卡片）：先同步各卡片状态，再按当前分类重排列表（在「我的收藏」里取消收藏会立刻移出列表）。</summary>
        private void OnFavoriteStateChanged(object? sender, EventArgs e)
        {
            foreach (var item in _allItems) item.SyncFromFavoriteState();
            ApplyDungeonFilter();
        }

        /// <summary>顶栏「遮罩与语音播报」按钮：展开/收起全局遮罩与语音设置卡片。</summary>
        [RelayCommand]
        private void ToggleSettings()
        {
            IsSettingsOpen = !IsSettingsOpen;
        }

        /// <summary>
        /// 按当前分类（我的收藏 / 我的喜欢 / 某赛季）+ 搜索关键字过滤副本卡片（副本名 / BOSS 名 / 技能名 / 技能ID，不区分大小写），
        /// 并更新数量文案与空态。
        /// </summary>
        private void ApplyDungeonFilter()
        {
            string keyword = (DungeonSearchText ?? string.Empty).Trim();
            string category = SelectedCategory ?? string.Empty;

            if (string.Equals(category, CategorySmartBroadcast, StringComparison.OrdinalIgnoreCase))
            {
                VisibleDungeons.Clear();
                DungeonCountText = "智能播报模式 · 按副本勾选播报内容";
                ShowNoFavorites = false;
                ShowNoLikes = false;
                ShowNoSearchResult = false;
                ShowNoSeasonDungeons = false;
                return;
            }

            IEnumerable<DungeonProfileListItemViewModel> query = category switch
            {
                CategoryFavorites => _allItems.Where(i => i.IsFavorited),
                CategoryLikes => _allItems.Where(i => i.IsLiked),
                _ => _allItems.Where(i => string.Equals(i.SeasonId, category, StringComparison.OrdinalIgnoreCase)),
            };

            var matched = new List<DungeonProfileListItemViewModel>();
            int categoryTotal = 0;
            foreach (var item in query)
            {
                categoryTotal++;
                if (keyword.Length == 0 || item.Matches(keyword)) matched.Add(item);
            }

            VisibleDungeons.Clear();
            foreach (var item in matched) VisibleDungeons.Add(item);

            string title = category switch
            {
                CategoryFavorites => "我的收藏",
                CategoryLikes => "我的喜欢",
                _ => $"{category} 赛季",
            };
            DungeonCountText = keyword.Length == 0
                ? $"{title} · 共 {categoryTotal} 个副本"
                : $"{title} · 匹配 {VisibleDungeons.Count} / {categoryTotal} 个副本";

            bool empty = VisibleDungeons.Count == 0;
            ShowNoFavorites = empty && keyword.Length == 0 && category == CategoryFavorites;
            ShowNoLikes = empty && keyword.Length == 0 && category == CategoryLikes;
            ShowNoSearchResult = empty && keyword.Length > 0;
            ShowNoSeasonDungeons = empty && keyword.Length == 0 && category != CategoryFavorites && category != CategoryLikes;
        }

        /// <summary>副本列表里标出当前监控方案，并刷新卡片上的启动/停止按钮状态。</summary>
        private void UpdateCurrentDungeonFlags()
        {
            var current = _monitor.Profile;
            foreach (var item in _allItems)
            {
                bool same = IsSameProfile(item.Profile, current);
                if (item.IsCurrent != same) item.IsCurrent = same;
                bool monitoring = same && OverlayEnabled;
                if (item.IsMonitoring != monitoring) item.IsMonitoring = monitoring;
            }
        }

        private static bool IsSameProfile(DungeonProfile? a, DungeonProfile? b)
        {
            if (a == null || b == null) return false;
            return ReferenceEquals(a, b) || string.Equals(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyProfileOffsetsFromConfig()
        {
            var cfg = _config.Current;
            _overlayHost.SetCustomOffset(EnemyRegionKey, cfg.DungeonMonitorEnemyOverlayX, cfg.DungeonMonitorEnemyOverlayY);
            _overlayHost.SetCustomOffset(TeamRegionKey, cfg.DungeonMonitorTeamOverlayX, cfg.DungeonMonitorTeamOverlayY);
        }

        private void OnConfigChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(ApplyConfigToRuntime));
                return;
            }
            ApplyConfigToRuntime();
        }

        /// <summary>设置页保存后：开关、颜色、遮罩位置、方案 Id 全部即时生效。</summary>
        private void ApplyConfigToRuntime()
        {
            if (_disposed) return;
            var cfg = _config.Current;
            _loading = true;
            try
            {
                OverlayEnabled = cfg.DungeonMonitorOverlayEnabled;
                VoiceEnabled = cfg.DungeonMonitorVoiceEnabled;
            }
            finally
            {
                _loading = false;
            }
            _voice.IsEnabled = cfg.DungeonMonitorVoiceEnabled;
            _voice.IsTtsFallbackEnabled = cfg.DungeonMonitorVoiceTtsFallback;
            TeamOverlay.ApplyColors(cfg.DungeonMonitorPlayerNameColor, cfg.DungeonMonitorAlertNameColor);
            ApplyProfileOffsetsFromConfig();

            string wantedId = cfg.DungeonMonitorProfileId;
            if (SelectedProfile == null || !string.Equals(SelectedProfile.Id, wantedId, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var p in _monitor.AvailableProfiles)
                {
                    if (!string.Equals(p.Id, wantedId, StringComparison.OrdinalIgnoreCase)) continue;
                    _monitor.SetProfile(p);
                    _loading = true;
                    try { SelectedProfile = p; }
                    finally { _loading = false; }
                    UpdateCurrentDungeonFlags();
                    break;
                }
            }
            UpdateCurrentDungeonFlags();
        }

        partial void OnOverlayEnabledChanged(bool value)
        {
            if (_loading || _revertingOverlayToggle) return;
            if (value && !EngineGuard.EnsureReady())
            {
                // 截图引擎没启动：弹引导窗并撤销勾选，避免副本监控看似启用却无法工作
                _revertingOverlayToggle = true;
                try { OverlayEnabled = false; } finally { _revertingOverlayToggle = false; }
                return;
            }
            _config.Current.DungeonMonitorOverlayEnabled = value;
            _config.Save();
            UpdateCurrentDungeonFlags();
        }

        partial void OnVoiceEnabledChanged(bool value)
        {
            if (_loading) return;
            _config.Current.DungeonMonitorVoiceEnabled = value;
            _config.Save();
            _voice.IsEnabled = value;
            if (!value) _voice.StopAll();
        }

        partial void OnSelectedProfileChanged(DungeonProfile? value)
        {
            if (_loading || value == null) return;
            _monitor.SetProfile(value);
            _config.Current.DungeonMonitorProfileId = value.Id;
            _config.Save();
            UpdateCurrentDungeonFlags();
            _previewUntilUtc = DateTime.MinValue;
            UpdatePreviewState();
        }

        private void OnOverlayOffsetCommitted(string regionKey, double x, double y)
        {
            if (regionKey == EnemyRegionKey)
            {
                _config.Current.DungeonMonitorEnemyOverlayX = x;
                _config.Current.DungeonMonitorEnemyOverlayY = y;
            }
            else if (regionKey == TeamRegionKey)
            {
                _config.Current.DungeonMonitorTeamOverlayX = x;
                _config.Current.DungeonMonitorTeamOverlayY = y;
            }
            else
            {
                return;
            }
            _config.Save();
            _log.LogInfo("[DUNGEON] 遮罩位置已保存");
            _log.LogDebug($"[DUNGEON] 遮罩位置详情：{regionKey} X={x:F0} Y={y:F0}");
        }

        // ───────────────────────────── 语音 ─────────────────────────────

        private void OnVoiceRequested(DungeonMonitorVoiceCue cue)
        {
            // 截图引擎未运行（或刚停止）时不再播报，避免引擎已停但语音业务仍在执行
            if (!EngineGuard.IsReady) return;
            // 只有启动「智能播报模式」后才允许播报；未启动一律不播
            if (!IsSmartBroadcastRunning)
            {
                _log.LogDebug($"[DUNGEON-SMART] 智能播报未启动，忽略播报请求：{cue.ProfileId}/{cue.ItemKey}");
                return;
            }
            if (!_broadcastSettings.IsEnabled(cue.ProfileId, cue.ItemKey))
            {
                _log.LogDebug($"[DUNGEON-SMART] 播报条目未勾选，跳过播报：{cue.ProfileId}/{cue.ItemKey}");
                return;
            }
            _voice.Enqueue(cue);
        }

        // ───────────────────────────── 智能播报模式 ─────────────────────────────

        partial void OnIsSmartBroadcastRunningChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowSmartStartButton));
            OnPropertyChanged(nameof(ShowSmartStopButton));
            OnPropertyChanged(nameof(SmartEntrySubtitle));
        }

        partial void OnSmartDetectedDungeonNameChanged(string value)
        {
            OnPropertyChanged(nameof(SmartEntrySubtitle));
        }

        partial void OnSmartDetectedEnemyNameChanged(string value)
        {
            OnPropertyChanged(nameof(SmartEntrySubtitle));
        }

        /// <summary>顶栏/面板按钮：启动 = 允许自动识别副本与播报；停止 = 立即停播并清空队列。</summary>
        [RelayCommand]
        private void EnterSmartBroadcast()
        {
            if (_disposed) return;
            if (!string.Equals(SelectedCategory, CategorySmartBroadcast, StringComparison.OrdinalIgnoreCase))
                _categoryBeforeSmartBroadcast = SelectedCategory;
            SelectedCategory = CategorySmartBroadcast;
        }

        /// <summary>从智能播报面板回到进入前的副本列表分类。</summary>
        [RelayCommand]
        private void ReturnFromSmartBroadcast()
        {
            if (_disposed) return;
            string target = string.IsNullOrWhiteSpace(_categoryBeforeSmartBroadcast) ? "S5" : _categoryBeforeSmartBroadcast;
            SelectedCategory = string.Equals(target, CategorySmartBroadcast, StringComparison.OrdinalIgnoreCase) ? "S5" : target;
        }

        [RelayCommand]
        private void ToggleSmartBroadcast()
        {
            if (_disposed) return;
            if (IsSmartBroadcastRunning)
            {
                IsSmartBroadcastRunning = false;
                ResetSmartRecognitionDisplay();
                try { _voice.StopAll(); } catch { }
                _log.LogInfo("[DUNGEON-SMART] 已停止智能播报");
                return;
            }

            if (!EngineGuard.EnsureReady()) return;
            if (!VoiceEnabled) VoiceEnabled = true;
            IsSmartBroadcastRunning = true;
            _lastSmartSceneKey = string.Empty;
            _log.LogInfo("[DUNGEON-SMART] 已启动智能播报");
            TryAutoIdentify(_playerState.Current);
            EnsureTickTimer();
        }

        private void OnPlayerStateChanged(PlayerStateSnapshot state)
        {
            if (_disposed || !IsSmartBroadcastRunning) return;
            TryAutoIdentify(state);
        }

        /// <summary>按抓包场景自动识别副本并切换到对应方案；同一场景只处理一次，详细过程写 DEBUG。</summary>
        private void TryAutoIdentify(PlayerStateSnapshot state)
        {
            if (!state.HasSceneInfo) return;
            string sceneKey = $"{state.SceneId}|{state.SceneName}";
            if (string.Equals(sceneKey, _lastSmartSceneKey, StringComparison.Ordinal)) return;
            _lastSmartSceneKey = sceneKey;

            DungeonIdentificationResult? result;
            try
            {
                result = _autoIdentify.Identify(state);
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[DUNGEON-SMART] 自动识别副本异常：{ex.Message}");
                return;
            }

            if (result == null)
            {
                _log.LogDebug($"[DUNGEON-SMART] 场景变化：{state.CategoryText} · {state.DisplayLocation}（场景ID {state.SceneId}）未匹配到副本方案");
                return;
            }

            _log.LogDebug($"[DUNGEON-SMART] 场景变化：{state.DisplayLocation}（场景ID {state.SceneId}）→ 识别副本「{result.Profile.DungeonName}」（{result.MatchReason}）");
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                if (!dispatcher.HasShutdownStarted) _ = dispatcher.BeginInvoke(new Action(() => ApplyAutoIdentifiedDungeon(result)));
                return;
            }
            ApplyAutoIdentifiedDungeon(result);
        }

        private void ApplyAutoIdentifiedDungeon(DungeonIdentificationResult result)
        {
            if (_disposed || !IsSmartBroadcastRunning) return;

            SmartBroadcastDungeonViewModel? target = null;
            foreach (var dungeon in SmartBroadcastDungeons)
            {
                bool match = string.Equals(dungeon.Profile.Id, result.Profile.Id, StringComparison.OrdinalIgnoreCase);
                if (dungeon.IsRecognized != match) dungeon.IsRecognized = match;
                if (match) target = dungeon;
            }
            if (target == null)
            {
                _log.LogDebug($"[DUNGEON-SMART] 识别到非当前赛季副本「{result.Profile.DungeonName}」，不切换方案（智能播报只支持当前赛季）");
                return;
            }

            foreach (var dungeon in SmartBroadcastDungeons)
            {
                if (!ReferenceEquals(dungeon, target) && dungeon.IsExpanded) dungeon.IsExpanded = false;
            }
            if (!target.IsExpanded) target.IsExpanded = true;

            string displayName = target.DungeonName;
            SmartDetectedDungeonName = displayName;

            if (!IsSameProfile(_monitor.Profile, result.Profile))
            {
                SetCurrentProfile(result.Profile);
                _log.LogDebug($"[DUNGEON-SMART] 自动切换监控方案：{displayName}（{result.Profile.Id}）");
            }
            UpdateSmartEnemyName(ResolveSmartEnemyName());
        }

        /// <summary>当前敌人名：优先用状态机按读条/技能阶段动态算出的 BossName，其次回退当前方案 BossName。</summary>
        private string ResolveSmartEnemyName()
        {
            string boss = _monitor.GetSnapshot(DateTime.UtcNow).BossName;
            if (string.IsNullOrWhiteSpace(boss)) boss = _monitor.Profile.BossName;
            return boss;
        }

        private void UpdateSmartEnemyName(string? bossName)
        {
            string name = string.IsNullOrWhiteSpace(bossName) ? "—" : bossName;
            if (SmartDetectedEnemyName != name) SmartDetectedEnemyName = name;
        }

        private void ResetSmartRecognitionDisplay()
        {
            _lastSmartSceneKey = string.Empty;
            foreach (var dungeon in SmartBroadcastDungeons)
            {
                if (dungeon.IsRecognized) dungeon.IsRecognized = false;
            }
            SmartDetectedDungeonName = "未识别";
            SmartDetectedEnemyName = "—";
        }

        private void OnCuePlayed(string source)
        {
            string text = $"最近播报：{source}（{DateTime.Now:HH:mm:ss}）";
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() => LastVoiceText = text));
                return;
            }
            LastVoiceText = text;
        }

        private void OnEngineStateChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                _ = dispatcher.BeginInvoke(new Action(OnEngineStateChanged));
                return;
            }
            if (_disposed) return;
            // 抓包状态只用于界面文案（抓包中/未抓包），不决定遮罩是否显示、定时器是否运行。
            RefreshTick(force: true);
        }

        /// <summary>截图引擎运行状态是副本监控显示/刷新的唯一前置判断：启动即开始刷新，停止即补跑一次隐藏遮罩。</summary>
        private void OnCaptureEngineStateChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                _ = dispatcher.BeginInvoke(new Action(OnCaptureEngineStateChanged));
                return;
            }
            if (_disposed) return;
            if (_capture.IsRunning)
            {
                EnsureTickTimer();
                RefreshTick(force: true);
            }
            else
            {
                RefreshTick(force: true);
            }
        }

        /// <summary>按需启动刷新定时器：截图引擎运行中、预览中或仍有遮罩显示时才需要 100ms 刷新。</summary>
        private void EnsureTickTimer()
        {
            if (_disposed || _tickTimer.IsEnabled) return;
            if (_capture.IsRunning || DateTime.UtcNow < _previewUntilUtc || _enemyShown || _teamShown || IsSmartBroadcastRunning)
                _tickTimer.Start();
        }

        private void OnMonitorStateChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || _disposed) return;
            _ = dispatcher.BeginInvoke(new Action(() =>
            {
                if (_disposed) return;
                EnsureTickTimer();
                RefreshTick(force: true);
            }));
        }

        // ───────────────────────────── 命令 ─────────────────────────────

        // ───────────────────────────── 副本列表 / 副本详情 ─────────────────────────────

        /// <summary>展开副本卡片时调用：把该副本设为当前监控方案（技能匹配/告警 Buff/语音素材都换成该副本的）。</summary>
        private void ActivateDungeonFromCard(DungeonProfileListItemViewModel item)
        {
            if (item == null || _disposed) return;
            // 同一时间只展开一张副本卡片：收起其他副本，避免多份实时快照同时显示
            foreach (var other in _allItems)
            {
                if (!ReferenceEquals(other, item) && other.IsExpanded) other.IsExpanded = false;
            }
            if (IsSameProfile(_monitor.Profile, item.Profile)) { UpdateCurrentDungeonFlags(); return; }
            SetCurrentProfile(item.Profile);
        }

        /// <summary>切换当前监控方案：同步遮罩状态机、配置里的方案 Id 与卡片上的当前/启停标记。</summary>
        private void SetCurrentProfile(DungeonProfile profile)
        {
            _loading = true;
            try { SelectedProfile = profile; }
            finally { _loading = false; }
            _monitor.SetProfile(profile);
            _config.Current.DungeonMonitorProfileId = profile.Id;
            _config.Save();
            _previewUntilUtc = DateTime.MinValue;
            UpdatePreviewState();
            UpdateCurrentDungeonFlags();
        }

        /// <summary>
        /// 卡片上的启动/停止按钮：
        /// 启动 = 设为当前监控方案并打开遮罩；停止 = 关闭遮罩（当前方案保留，按钮都变回「启动」）。
        /// </summary>
        [RelayCommand]
        private void ToggleDungeonMonitor(DungeonProfileListItemViewModel? item)
        {
            if (item == null || _disposed) return;
            if (item.IsMonitoring)
            {
                _log.LogInfo($"[DUNGEON] 停止副本监控：{item.DungeonName}");
                OverlayEnabled = false;
                return;
            }

            if (!EngineGuard.EnsureReady()) return;

            _log.LogInfo($"[DUNGEON] 启动副本监控：{item.DungeonName}");
            if (!IsSameProfile(_monitor.Profile, item.Profile)) SetCurrentProfile(item.Profile);
            if (!OverlayEnabled) OverlayEnabled = true;
            else UpdateCurrentDungeonFlags();
        }

        [RelayCommand]
        private void TogglePreview()
        {
            if (DateTime.UtcNow < _previewUntilUtc)
            {
                _previewUntilUtc = DateTime.MinValue;
            }
            else
            {
                if (!EngineGuard.EnsureReady()) return;
                _previewUntilUtc = DateTime.UtcNow.AddSeconds(PreviewSeconds);
            }
            UpdatePreviewState();
            EnsureTickTimer();
            RefreshTick(force: true);
        }

        [RelayCommand]
        private void ResetOverlayPositions()
        {
            var cfg = _config.Current;
            cfg.DungeonMonitorEnemyOverlayX = null;
            cfg.DungeonMonitorEnemyOverlayY = null;
            cfg.DungeonMonitorTeamOverlayX = null;
            cfg.DungeonMonitorTeamOverlayY = null;
            _config.Save();
            _log.LogInfo("[DUNGEON] 遮罩位置已重置为默认（贴游戏客户区右边）");
        }

        [RelayCommand]
        private void ClearState()
        {
            _previewUntilUtc = DateTime.MinValue;
            UpdatePreviewState();
            _monitor.Reset();
            EnemyOverlay.Clear();
            TeamOverlay.Clear();
            _overlayHost.Hide(EnemyRegionKey);
            _overlayHost.Hide(TeamRegionKey);
            _enemyShown = false;
            _teamShown = false;
            SummaryText = "暂无数据";
        }

        // ───────────────────────────── 100ms 定时刷新 ─────────────────────────────

        private void AutoBindIfNeeded(DateTime nowUtc)
        {
            if (_binding.IsBound) return;
            if ((nowUtc - _lastAutoBindUtc).TotalSeconds < AutoBindIntervalSeconds) return;
            _lastAutoBindUtc = nowUtc;
            try { _binding.BindToGameWindow(true); }
            catch { }
        }

        private void UpdatePreviewState()
        {
            bool previewing = DateTime.UtcNow < _previewUntilUtc;
            if (IsPreviewing != previewing) IsPreviewing = previewing;
            string text = previewing ? "停止预览" : $"预览遮罩（{PreviewSeconds:0} 秒）";
            if (PreviewButtonText != text) PreviewButtonText = text;
        }

        private void OnTick(object? sender, EventArgs e) => RefreshTick(force: false);

        private void RefreshTick(bool force)
        {
            if (_disposed) return;
            try
            {
                DateTime now = DateTime.UtcNow;
                bool previewing = now < _previewUntilUtc;
                UpdatePreviewState();

                // 空闲挂机（截图引擎未运行、未预览、遮罩也没显示、智能播报没运行）时直接停表，不读取快照、不更新任何 UI 属性。
                if (!force && !previewing && !_capture.IsRunning && !_enemyShown && !_teamShown && !IsSmartBroadcastRunning)
                {
                    _tickTimer.Stop();
                    return;
                }

                AutoBindIfNeeded(now);

                DungeonMonitorSnapshot snapshot = previewing
                    ? _monitor.GetPreviewSnapshot(now)
                    : _monitor.GetSnapshot(now);

                EnemyOverlay.Update(snapshot, previewing);
                TeamOverlay.Update(snapshot, previewing);

                bool gameVisible = _binding.IsBound && _binding.IsGameVisible;
                // 是否显示遮罩只看截图引擎是否运行（或预览中）；抓包只提供数据，不参与显示判断。
                bool hasData = previewing || _capture.IsRunning;

                bool showEnemy = OverlayEnabled && gameVisible && hasData
                                 && (snapshot.EnemyTimers.Count > 0 || snapshot.CurrentCast != null);
                bool showTeam = OverlayEnabled && gameVisible && hasData && snapshot.TeamRows.Count > 0;

                UpdateOverlayVisibility(EnemyRegionKey, _enemyView, showEnemy, DungeonMonitorOverlayLayout.EnemyDefaultTopDip, ref _enemyShown);
                UpdateOverlayVisibility(TeamRegionKey, _teamView, showTeam, DungeonMonitorOverlayLayout.TeamDefaultTopDip, ref _teamShown);

                UpdateStatusTexts(previewing, snapshot);
                if (!previewing && (IsSmartBroadcastRunning || IsSmartBroadcastCategory))
                    UpdateSmartEnemyName(snapshot.BossName);

                // 预览刚结束且截图引擎未运行、没有遮罩/智能播报时，本次已经把遮罩收起，停表进入空闲状态。
                if (!previewing && !_capture.IsRunning && !_enemyShown && !_teamShown && !IsSmartBroadcastRunning)
                    _tickTimer.Stop();
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[DUNGEON] 刷新副本监控失败：{ex.Message}");
            }
        }

        private void UpdateOverlayVisibility(string regionKey, FrameworkElement content, bool shouldShow, double defaultTopDip, ref bool shownFlag)
        {
            if (shouldShow)
            {
                if (!shownFlag)
                {
                    _overlayHost.Show(regionKey, content, defaultTopDip);
                    shownFlag = true;
                }
                else
                {
                    _overlayHost.Refresh(regionKey);
                }
            }
            else if (shownFlag)
            {
                _overlayHost.Hide(regionKey);
                shownFlag = false;
            }
        }

        private void UpdateStatusTexts(bool previewing, DungeonMonitorSnapshot snapshot)
        {
            // 卡片副标题只保留一行关键状态：开关 + 游戏窗口绑定 + 抓包
            string window = !_binding.IsBound
                ? "游戏窗口未绑定"
                : (_binding.IsGameVisible ? "游戏窗口已绑定" : "游戏窗口已绑定·最小化");
            string capture = _engine.IsCapturing ? "抓包中" : "未抓包";
            string overlay = OverlayEnabled ? "遮罩开启" : "遮罩关闭";
            string voice = VoiceEnabled ? "语音开启" : "语音关闭";
            OptionsSubtitleText = $"{overlay} · {voice} · {window} · {capture}";

            // 副本卡片标题右侧的一行实时快照摘要
            var parts = new List<string>(5);
            if (previewing) parts.Add("预览示例");
            parts.Add($"队友 {snapshot.TeamRows.Count} 人");
            parts.Add(snapshot.EnemyTimers.Count > 0 ? $"技能倒计时 {snapshot.EnemyTimers.Count} 条" : "暂无技能倒计时");
            if (snapshot.CurrentCast != null) parts.Add($"读条中：{snapshot.CurrentCast.Name}");
            if (!string.IsNullOrEmpty(snapshot.BossTargetName)) parts.Add($"Boss 锁定 {snapshot.BossTargetName}");
            SummaryText = string.Join(" · ", parts);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifecycle.Unregister(this); } catch { }
            _tickTimer.Stop();
            _tickTimer.Tick -= OnTick;
            _config.Changed -= OnConfigChanged;
            _favoriteState.StateChanged -= OnFavoriteStateChanged;
            _overlayHost.OffsetCommitted -= OnOverlayOffsetCommitted;
            _monitor.VoiceRequested -= OnVoiceRequested;
            _voice.CuePlayed -= OnCuePlayed;
            _monitor.StateChanged -= OnMonitorStateChanged;
            _engine.StateChanged -= OnEngineStateChanged;
            _capture.StateChanged -= OnCaptureEngineStateChanged;
            _playerState.StateChanged -= OnPlayerStateChanged;
            foreach (var item in _allItems) item.Detach();
        }
    }
}