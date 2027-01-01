using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;
using TrustStar.Services.ModuleOptimizer;
using TrustStar.Services.Protocol;
using TrustStar.ViewModels.DungeonMonitor;

namespace TrustStar.ViewModels.PersonalPanel
{
    /// <summary>
    /// 「战斗监控台」独立窗口 VM（工具箱「战斗监控台」卡片直接打开本窗口）：
    /// 信息面板（人物属性抓包值 + 8 职业 / 16 流派与流派天赋）、技能监控、赛季因子监控、
    /// 副本监控（队友列表 / 敌人技能倒计时，复用副本监控的共享遮罩 VM）。
    /// 人物属性来自 0x03 SyncSceneInfo 的 self.attrs 全量 + 0x2e 自身 delta，经 IDpsEngine.SelfAttributesUpdated 推送；
    /// 赛季因子监控数据来自 ICatalogService.GetSeasonTalents()（S5 赛季刻痕 SeasonTalent：8 个刻痕 / 121 条词条）；
    /// 窗口关闭时 Dispose 退订。
    /// </summary>
    public partial class PersonalPanelViewModel : ObservableObject, IDisposable
    {
        private const string WaitingAttributeStatusText = "等待自身属性包";
        private const string EmptyAttributeValueText = "—";

        private static readonly int[] SupportedProfessionIds = [1, 3, 4, 5, 9, 11, 12, 13];

        private enum AttributeValueFormat
        {
            /// <summary>普通数值（AttrNumType=0）。</summary>
            Int32,
            /// <summary>64 位数值（生命等，AttrNumType=0）。</summary>
            Int64,
            /// <summary>万分比（AttrNumType=1）：值 ÷ 100 显示为百分比。</summary>
            PercentBasisPoints
        }

        private readonly record struct AttributeDefinition(string Group, string Name, int AttrId, AttributeValueFormat Format);

        /// <summary>
        /// 信息面板展示的人物属性（ID / 名称 / 万分比标记取自解包表 FightAttrTable.json 中 IsSyncMe=true 的条目）。
        /// 分组顺序即面板内从左到右的排列顺序。
        /// </summary>
        private static readonly AttributeDefinition[] AttributeDefinitions =
        {
            // 暴击与几率
            new("暴击与几率", "暴击", 11110, AttributeValueFormat.Int32),
            new("暴击与几率", "暴击率", 11710, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "暴击伤害", 12510, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "暴击治疗", 12740, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "暴击伤害抵抗", 12520, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "幸运", 11780, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "幸运一击伤害", 12530, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "格挡", 11970, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "格挡伤害减免", 12540, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "急速", 11930, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "精通", 11940, AttributeValueFormat.PercentBasisPoints),
            new("暴击与几率", "全能", 11950, AttributeValueFormat.PercentBasisPoints),

            // 基础属性
            new("基础属性", "生命上限", 11320, AttributeValueFormat.Int64),
            new("基础属性", "当前生命", 11310, AttributeValueFormat.Int64),
            new("基础属性", "物理攻击", 11330, AttributeValueFormat.Int32),
            new("基础属性", "魔法攻击", 11340, AttributeValueFormat.Int32),
            new("基础属性", "物理防御", 11350, AttributeValueFormat.Int32),
            new("基础属性", "魔法防御", 11360, AttributeValueFormat.Int32),
            new("基础属性", "力量", 11010, AttributeValueFormat.Int32),
            new("基础属性", "智力", 11020, AttributeValueFormat.Int32),
            new("基础属性", "敏捷", 11030, AttributeValueFormat.Int32),
            new("基础属性", "耐力", 11040, AttributeValueFormat.Int32),

            // 伤害与治疗
            new("伤害与治疗", "物理伤害加成", 12550, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "魔法伤害加成", 12570, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "对首领增伤", 12630, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "对护盾伤害加成", 12650, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "物理伤害减免", 12560, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "魔法伤害减免", 12580, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "对首领抵抗", 12640, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "护盾受到伤害减免", 12660, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "治疗强度", 11790, AttributeValueFormat.PercentBasisPoints),
            new("伤害与治疗", "受治疗强度", 11800, AttributeValueFormat.PercentBasisPoints),

            // 速度与元素
            new("速度与元素", "攻击速度", 11720, AttributeValueFormat.PercentBasisPoints),
            new("速度与元素", "施法速度", 11730, AttributeValueFormat.PercentBasisPoints),
            new("速度与元素", "蓄力速度", 11740, AttributeValueFormat.PercentBasisPoints),
            new("速度与元素", "技能冷却缩减", 11760, AttributeValueFormat.PercentBasisPoints),
            new("速度与元素", "全元素强度", 13000, AttributeValueFormat.Int32),
            new("速度与元素", "全元素攻击", 11500, AttributeValueFormat.Int32),
            new("速度与元素", "全元素抗性", 13200, AttributeValueFormat.Int32),
            new("速度与元素", "元素增伤", 13100, AttributeValueFormat.PercentBasisPoints),
            new("速度与元素", "元素减伤", 13310, AttributeValueFormat.PercentBasisPoints),
        };

        private readonly ICatalogService _catalog;
        private readonly IDpsEngine _engine;
        private readonly IConfigService _config;
        private readonly List<PersonalPanelAttributeItemViewModel> _attributeItems = new();
        private readonly List<PersonalPanelTeamWillOptionViewModel> _teamWillOptions = new();
        private readonly List<PersonalPanelCooldownOptionViewModel> _skillCooldownOptions = new();
        private readonly List<PersonalPanelCooldownOptionViewModel> _talentCooldownOptions = new();
        private readonly List<PersonalPanelCooldownOptionViewModel> _seasonCooldownOptions = new();
        private readonly HashSet<int> _cooldownHiddenBuffIds = new();
        private readonly List<PersonalPanelSeasonFactorViewModel> _seasonFactors = new();
        private readonly List<PersonalPanelKeyTriggerOptionViewModel> _keyTriggerOptions = new();
        private readonly HashSet<int> _keyTriggerHiddenBuffIds = new();
        private readonly Dictionary<int, AttributeValueFormat> _formatByAttrId = new();
        private string? _lastIdentityKey;
        private bool _disposed;

        // 0x15 角色配置快照的 UI 刷新合并：抓包线程构建展示数据，同一时刻只排队一次 BeginInvoke
        private LoadoutDisplayData? _pendingLoadout;
        private int _loadoutDispatchScheduled;

        public ObservableCollection<PersonalPanelProfessionOptionViewModel> Professions { get; } = new();
        public ObservableCollection<PersonalPanelTeamWillOptionViewModel> TeamWillOptions { get; } = new();
        public ObservableCollection<PersonalPanelCooldownOptionViewModel> SkillCooldownOptions { get; } = new();
        public ObservableCollection<PersonalPanelCooldownOptionViewModel> TalentCooldownOptions { get; } = new();
        public ObservableCollection<PersonalPanelCooldownOptionViewModel> SeasonCooldownOptions { get; } = new();
        public ObservableCollection<PersonalPanelSeasonFactorViewModel> SeasonFactors { get; } = new();
        public ObservableCollection<PersonalPanelKeyTriggerOptionViewModel> KeyTriggerOptions { get; } = new();
        public ObservableCollection<SchoolTalentInfo> SelectedSchoolTalents { get; } = new();
        public ObservableCollection<PersonalPanelAttributeGroupViewModel> AttributeGroups { get; } = new();
        public ObservableCollection<LoadoutWillSlotDisplay> LoadoutWillSlots { get; } = new();
        public ObservableCollection<LoadoutSkillSlotDisplay> LoadoutSkills { get; } = new();
        public ObservableCollection<LoadoutTalentNodeDisplay> LoadoutTalents { get; } = new();
        public ObservableCollection<LoadoutHeartLineDisplay> LoadoutHeartLines { get; } = new();

        /// <summary>副本监控 · 队友列表（与副本监控游戏内遮罩共用同一份 VM）。</summary>
        public DungeonMonitorTeamOverlayViewModel TeamOverlay { get; }

        /// <summary>副本监控 · 敌人技能倒计时（与副本监控游戏内遮罩共用同一份 VM）。</summary>
        public DungeonMonitorEnemyOverlayViewModel EnemyOverlay { get; }

        /// <summary>战斗监控台 · 游戏内遮罩模式（人物属性 / 增幅意志 / 队友意志监控）。</summary>
        public BattleMonitorOverlayViewModel BattleOverlay { get; }

        [ObservableProperty]
        private PersonalPanelProfessionOptionViewModel? _selectedProfession;

        [ObservableProperty]
        private PersonalPanelSchoolOptionViewModel? _selectedSchool;

        [ObservableProperty]
        private string _selectedIdentityText = "等待抓包识别角色";

        /// <summary>身份来源提示：当前选择 · 抓包识别 / 抓包推断 / 手动选择 / 等待抓包识别。</summary>
        [ObservableProperty]
        private string _identitySourceText = "当前选择 · 等待抓包识别";

        [ObservableProperty]
        private string _selectedSchoolIconPath = string.Empty;

        [ObservableProperty]
        private string _selectedSchoolTalentCountText = "0 项";

        [ObservableProperty]
        private string _selectedSchoolTalentSummary = "启动抓包并进入游戏后自动识别职业流派";

        [ObservableProperty]
        private string _teamWillSelectionSummary = "已选 0 / 0";

        [ObservableProperty]
        private string _cooldownSelectionSummary = "已选 0 / 0";

        [ObservableProperty]
        private string _skillCooldownGroupSummary = "已选 0 / 0";

        [ObservableProperty]
        private string _talentCooldownGroupSummary = "已选 0 / 0";

        [ObservableProperty]
        private string _seasonCooldownGroupSummary = "已选 0 / 0";

        [ObservableProperty]
        private string _seasonFactorEquippedSummary = "当前携带：等待抓包";

        [ObservableProperty]
        private string _keyTriggerSelectionSummary = "已选 0 / 0";

        [ObservableProperty]
        private string _seasonTalentOverviewText = "S5 赛季刻痕";

        /// <summary>当前在详情面板查看的赛季刻痕（默认第一个）。</summary>
        [ObservableProperty]
        private PersonalPanelSeasonFactorViewModel? _selectedSeasonFactor;

        [ObservableProperty]
        private string _attributeStatusText = WaitingAttributeStatusText;

        [ObservableProperty]
        private string _attributeSelectionSummary = "已选 0 / 0";

        /// <summary>是否已收到 0x15 角色配置（意志 / 技能 / 天赋 / 巡游心相仪）。</summary>
        [ObservableProperty]
        private bool _hasLoadoutData;

        [ObservableProperty]
        private string _loadoutStatusText = "角色配置等待抓包（0x15）";

        [ObservableProperty]
        private string _loadoutHeaderBadgeText = "等待抓包";

        [ObservableProperty]
        private string _loadoutWillSummaryText = "已拥有意志 0 个";

        [ObservableProperty]
        private string _loadoutSkillSummaryText = "0 个槽位";

        [ObservableProperty]
        private string _loadoutTalentSummaryText = "等待天赋数据";

        [ObservableProperty]
        private string _loadoutHeartSummaryText = "等待心相仪数据";

        [ObservableProperty]
        private string _loadoutEquipTalentText = "映痕：等待抓包";

        public PersonalPanelViewModel(
            ICatalogService catalog,
            IDpsEngine engine,
            IConfigService config,
            DungeonMonitorViewModel monitor,
            BattleMonitorOverlayViewModel battleOverlay)
        {
            _catalog = catalog;
            _engine = engine;
            _config = config;
            TeamOverlay = monitor.TeamOverlay;
            EnemyOverlay = monitor.EnemyOverlay;
            BattleOverlay = battleOverlay;

            BuildProfessions();
            BuildAttributeGroups();
            BuildTeamWillOptions();
            BuildCooldownOptions();
            BuildSeasonFactors();
            BuildKeyTriggerOptions();
            UpdateAttributeSummary();
            UpdateTeamWillSummary();

            if (_seasonFactors.Count > 0) SelectSeasonFactor(_seasonFactors[0]);

            _engine.StatsUpdated += OnEngineStatsUpdated;
            _engine.SelfAttributesUpdated += OnSelfAttributesUpdated;
            _engine.CharacterLoadoutUpdated += OnCharacterLoadoutUpdated;
            ApplySnapshot(_engine.CurrentSelfAttributes);
            ApplyLoadout(CharacterLoadoutDisplayBuilder.Build(_engine.CurrentCharacterLoadout, _catalog));
            SyncEquippedSeasonFactor(_engine.CurrentCharacterLoadout);
            RefreshCapturedIdentity();
            PushBattleOverlaySelections();
        }

        /// <summary>手动切换流派（只切换资料预览，不改抓包身份）。</summary>
        public void SelectSchool(PersonalPanelSchoolOptionViewModel school)
        {
            ApplySchoolSelection(school, "当前选择 · 手动选择", null, false);
        }

        private void ApplySchoolSelection(PersonalPanelSchoolOptionViewModel school, string sourceText, string? playerName, bool schoolInferred)
        {
            if (school == null) return;

            foreach (var profession in Professions)
            {
                profession.IsSelected = profession.ProfessionId == school.ProfessionId;
                foreach (var option in profession.Schools)
                    option.IsSelected = ReferenceEquals(option, school);
            }

            SelectedProfession = Professions.FirstOrDefault(p => p.ProfessionId == school.ProfessionId);
            SelectedSchool = school;
            SelectedIdentityText = schoolInferred
                ? $"{school.ProfessionName} · {school.SchoolName}（推断）"
                : $"{school.ProfessionName} · {school.SchoolName}";
            IdentitySourceText = sourceText;
            SelectedSchoolIconPath = _catalog.GetSchoolIcon(school.SchoolId, school.ProfessionId) ?? string.Empty;

            SelectedSchoolTalents.Clear();
            foreach (var talent in _catalog.GetSchoolTalents(school.SchoolId))
                SelectedSchoolTalents.Add(talent);
            SelectedSchoolTalentCountText = $"{SelectedSchoolTalents.Count} 项";
            SelectedSchoolTalentSummary = string.IsNullOrWhiteSpace(playerName)
                ? $"流派资料 · {SelectedSchoolTalents.Count} 项"
                : $"{playerName} · 流派资料 {SelectedSchoolTalents.Count} 项";
        }

        /// <summary>抓包统计快照回调（抓包线程，约 250ms 一次）：检测抓包识别到的当前玩家身份是否变化。</summary>
        private void OnEngineStatsUpdated(DpsSnapshot snapshot) => RefreshCapturedIdentity();

        /// <summary>
        /// 读取抓包识别的当前玩家身份（职业 / 流派 / 天赋阶段，来自 SyncContainerData 等抓包资料），
        /// 身份变化时自动切换到该玩家的职业流派；未识别前保持「等待抓包识别角色」。
        /// </summary>
        private void RefreshCapturedIdentity()
        {
            if (_disposed) return;
            PlayerIdentitySnapshot? identity;
            try { identity = _engine.GetCurrentPlayerIdentity(); }
            catch { return; }

            string key = identity == null
                ? string.Empty
                : $"{identity.Uid}|{identity.ProfessionId}|{identity.StageCfgId}|{identity.SchoolId}|{identity.SchoolName}|{identity.SchoolInferred}";
            if (string.Equals(key, _lastIdentityKey, StringComparison.Ordinal)) return;
            _lastIdentityKey = key;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
                try { dispatcher.BeginInvoke(new Action(() => ApplyCapturedIdentity(identity))); } catch { }
                return;
            }
            ApplyCapturedIdentity(identity);
        }

        private void ApplyCapturedIdentity(PlayerIdentitySnapshot? identity)
        {
            if (_disposed || identity == null) return;

            var profession = Professions.FirstOrDefault(p => p.ProfessionId == identity.ProfessionId);
            if (profession == null && identity.SchoolId > 0)
                profession = Professions.FirstOrDefault(p => p.Schools.Any(s => s.SchoolId == identity.SchoolId));
            if (profession == null) return;

            var school = identity.SchoolId > 0
                ? profession.Schools.FirstOrDefault(s => s.SchoolId == identity.SchoolId)
                : null;
            if (school == null && !string.IsNullOrWhiteSpace(identity.SchoolName))
                school = profession.Schools.FirstOrDefault(s => string.Equals(s.SchoolName, identity.SchoolName, StringComparison.Ordinal));
            if (school == null) return;

            ApplySchoolSelection(
                school,
                identity.SchoolInferred ? "当前选择 · 抓包推断" : "当前选择 · 抓包识别",
                identity.Name,
                identity.SchoolInferred);
        }

        /// <summary>切换详情面板查看的赛季刻痕。</summary>
        public void SelectSeasonFactor(PersonalPanelSeasonFactorViewModel factor)
        {
            if (factor == null) return;
            foreach (var option in _seasonFactors)
                option.IsViewing = ReferenceEquals(option, factor);
            SelectedSeasonFactor = factor;
        }

        [RelayCommand]
        private void SelectSeasonFactorOption(PersonalPanelSeasonFactorViewModel? factor)
        {
            if (factor != null) SelectSeasonFactor(factor);
        }

        [RelayCommand]
        private void SelectSchoolOption(PersonalPanelSchoolOptionViewModel? school)
        {
            if (school != null) SelectSchool(school);
        }

        [RelayCommand]
        private void SelectAllAttributes()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var item in _attributeItems) item.IsSelected = true; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateAttributeSummary();
            PushBattleOverlaySelections();
        }

        [RelayCommand]
        private void InvertAttributes()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var item in _attributeItems) item.IsSelected = !item.IsSelected; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateAttributeSummary();
            PushBattleOverlaySelections();
        }

        [RelayCommand]
        private void ClearAttributes()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var item in _attributeItems) item.IsSelected = false; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateAttributeSummary();
            PushBattleOverlaySelections();
        }

        [RelayCommand]
        private void SelectAllTeamWills()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in _teamWillOptions) option.IsSelected = true; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateTeamWillSummary();
            PushBattleOverlaySelections();
            SaveTeamWillSelectionToConfig();
        }

        [RelayCommand]
        private void InvertTeamWills()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in _teamWillOptions) option.IsSelected = !option.IsSelected; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateTeamWillSummary();
            PushBattleOverlaySelections();
            SaveTeamWillSelectionToConfig();
        }

        [RelayCommand]
        private void ClearTeamWills()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in _teamWillOptions) option.IsSelected = false; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateTeamWillSummary();
            PushBattleOverlaySelections();
            SaveTeamWillSelectionToConfig();
        }

        [RelayCommand]
        private void SelectAllCooldowns()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in AllCooldownOptions()) option.IsSelected = true; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateCooldownSummary();
            PushBattleOverlaySelections();
            SaveCooldownSelectionToConfig();
        }

        [RelayCommand]
        private void InvertCooldowns()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in AllCooldownOptions()) option.IsSelected = !option.IsSelected; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateCooldownSummary();
            PushBattleOverlaySelections();
            SaveCooldownSelectionToConfig();
        }

        [RelayCommand]
        private void ClearCooldowns()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in AllCooldownOptions()) option.IsSelected = false; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateCooldownSummary();
            PushBattleOverlaySelections();
            SaveCooldownSelectionToConfig();
        }

        [RelayCommand]
        private void SelectAllKeyTriggers()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in _keyTriggerOptions) option.IsSelected = true; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateKeyTriggerSummary();
            PushBattleOverlaySelections();
            SaveKeyTriggerSelectionToConfig();
        }

        [RelayCommand]
        private void InvertKeyTriggers()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in _keyTriggerOptions) option.IsSelected = !option.IsSelected; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateKeyTriggerSummary();
            PushBattleOverlaySelections();
            SaveKeyTriggerSelectionToConfig();
        }

        [RelayCommand]
        private void ClearKeyTriggers()
        {
            _suppressBattleOverlayPush = true;
            try { foreach (var option in _keyTriggerOptions) option.IsSelected = false; }
            finally { _suppressBattleOverlayPush = false; }
            UpdateKeyTriggerSummary();
            PushBattleOverlaySelections();
            SaveKeyTriggerSelectionToConfig();
        }

        /// <summary>
        /// 0x15 角色配置快照到达（抓包线程）：先在线程外完成名称解析与展示数据构建，
        /// 再合并为一次 Dispatcher.BeginInvoke 应用到 UI，避免高频 0x15 造成 UI 线程阻塞。
        /// </summary>
        private void OnCharacterLoadoutUpdated(CharacterLoadoutSnapshot snapshot)
        {
            if (_disposed) return;
            var display = CharacterLoadoutDisplayBuilder.Build(snapshot, _catalog);
            Volatile.Write(ref _pendingLoadout, display);
            if (Interlocked.Exchange(ref _loadoutDispatchScheduled, 1) != 0) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                Interlocked.Exchange(ref _loadoutDispatchScheduled, 0);
                return;
            }
            if (dispatcher.CheckAccess())
            {
                ApplyPendingLoadout();
                return;
            }
            try { dispatcher.BeginInvoke(new Action(ApplyPendingLoadout)); }
            catch { Interlocked.Exchange(ref _loadoutDispatchScheduled, 0); }
        }

        private void ApplyPendingLoadout()
        {
            Interlocked.Exchange(ref _loadoutDispatchScheduled, 0);
            var display = Interlocked.Exchange(ref _pendingLoadout, null);
            if (_disposed || display == null) return;
            ApplyLoadout(display);
            SyncEquippedSeasonFactor(_engine.CurrentCharacterLoadout);
        }

        private void ApplyLoadout(LoadoutDisplayData data)
        {
            if (_disposed) return;
            HasLoadoutData = data.HasData;
            LoadoutStatusText = data.HasData ? data.UpdatedText : "角色配置等待抓包（0x15）";
            LoadoutHeaderBadgeText = data.HasData ? "已同步" : "等待抓包";
            LoadoutWillSummaryText = data.WillSummaryText;
            LoadoutSkillSummaryText = data.SkillSummaryText;
            LoadoutTalentSummaryText = data.TalentSummaryText;
            LoadoutHeartSummaryText = data.HeartSummaryText;
            LoadoutEquipTalentText = data.EquipTalentText;

            ReplaceCollection(LoadoutWillSlots, data.WillSlots);
            ReplaceCollection(LoadoutSkills, data.Skills);
            ReplaceCollection(LoadoutTalents, data.Talents);
            ReplaceCollection(LoadoutHeartLines, data.HeartLines);
        }

        private static void ReplaceCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
        {
            target.Clear();
            foreach (var item in items) target.Add(item);
        }

        /// <summary>自身人物属性快照到达（抓包线程）：切回 UI 线程刷新人物属性数值。</summary>
        private void OnSelfAttributesUpdated(SelfAttributesSnapshot snapshot)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess())
            {
                ApplySnapshot(snapshot);
                return;
            }
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
            try { dispatcher.BeginInvoke(new Action(() => ApplySnapshot(snapshot))); } catch { }
        }

        private void ApplySnapshot(SelfAttributesSnapshot snapshot)
        {
            if (_disposed) return;

            bool hasValues = snapshot.Count > 0;
            foreach (var group in AttributeGroups)
            {
                foreach (var item in group.Items)
                    item.Value = hasValues ? FormatAttributeValue(snapshot, item.AttrId) : EmptyAttributeValueText;
            }
            AttributeStatusText = hasValues
                ? $"已同步 {snapshot.Count} 条 · {snapshot.UpdatedAt:HH:mm:ss} 更新"
                : WaitingAttributeStatusText;
            PushBattleOverlaySelections();
        }

        private string FormatAttributeValue(SelfAttributesSnapshot snapshot, int attrId)
        {
            if (!snapshot.Values.TryGetValue(attrId, out byte[]? raw) || raw == null || raw.Length == 0)
                return EmptyAttributeValueText;

            var format = _formatByAttrId.TryGetValue(attrId, out AttributeValueFormat known)
                ? known
                : AttributeValueFormat.Int32;
            return format switch
            {
                AttributeValueFormat.PercentBasisPoints => FormatPercent(GameProto.DecodeAttrInt32(raw)),
                AttributeValueFormat.Int64 => GameProto.DecodeAttrInt64(raw).ToString("N0"),
                _ => GameProto.DecodeAttrInt32(raw).ToString("N0")
            };
        }

        /// <summary>万分比 → 百分比文本：500 → 5%，1250 → 12.5%。</summary>
        private static string FormatPercent(int basisPoints) => (basisPoints / 100.0).ToString("0.##") + "%";

        private void BuildAttributeGroups()
        {
            var itemsByGroup = new Dictionary<string, List<PersonalPanelAttributeItemViewModel>>();
            foreach (var def in AttributeDefinitions)
            {
                if (!itemsByGroup.TryGetValue(def.Group, out var items))
                {
                    items = new List<PersonalPanelAttributeItemViewModel>();
                    itemsByGroup[def.Group] = items;
                    AttributeGroups.Add(new PersonalPanelAttributeGroupViewModel(def.Group, items));
                }
                items.Add(new PersonalPanelAttributeItemViewModel(def.AttrId, def.Name));
                var item = items[^1];
                item.PropertyChanged += OnAttributeItemPropertyChanged;
                _attributeItems.Add(item);
                _formatByAttrId[def.AttrId] = def.Format;
            }
        }

        private void BuildProfessions()
        {
            foreach (int professionId in SupportedProfessionIds)
            {
                var schools = ModuleRecommendationCatalog.GetSchoolsByProfession(professionId);
                if (schools.Count == 0) continue;

                string professionName = schools[0].ProfessionName;
                var schoolOptions = schools
                    .OrderBy(school => school.SchoolId)
                    .Select(school => new PersonalPanelSchoolOptionViewModel(professionId, professionName, school.SchoolId, school.SchoolName))
                    .ToArray();
                Professions.Add(new PersonalPanelProfessionOptionViewModel(professionId, professionName, schoolOptions));
            }
        }

        private void BuildTeamWillOptions()
        {
            // 从 will_buffs.csv 规则里聚合「队友增益 / 危险」意志（WillId>0），不写死名单
            var groups = new List<(int WillId, List<WillBuffRule> Rules)>();
            var byWillId = new Dictionary<int, List<WillBuffRule>>();
            foreach (var rule in _catalog.GetWillBuffRules())
            {
                if (rule.WillId <= 0 || (!rule.AllyBenefit && !rule.IsDanger)) continue;
                if (!byWillId.TryGetValue(rule.WillId, out var list))
                {
                    list = new List<WillBuffRule>();
                    byWillId[rule.WillId] = list;
                    groups.Add((rule.WillId, list));
                }
                list.Add(rule);
            }

            string? saved = _config.Current.BattleMonitorTeamWillSelectedIds;
            HashSet<int>? selectedIds = null;
            if (saved != null)
            {
                selectedIds = new HashSet<int>();
                foreach (string part in saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (int.TryParse(part, out int willId)) selectedIds.Add(willId);
                }
            }

            foreach (var (willId, rules) in groups)
            {
                string name = rules[0].DisplayName;
                string skillSummary = string.Join(" / ", rules.Select(r => r.SkillName)
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                string buffSummary = string.Join(" / ", rules.Select(r => r.BuffName)
                    .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
                bool isDanger = rules.Any(r => r.IsDanger);
                var option = new PersonalPanelTeamWillOptionViewModel(
                    willId,
                    name,
                    skillSummary,
                    buffSummary,
                    isDanger ? "危险" : "队友增益",
                    isDanger,
                    rules.Select(r => r.BuffId).ToArray())
                {
                    IsSelected = selectedIds == null || selectedIds.Contains(willId),
                };
                option.PropertyChanged += OnTeamWillOptionPropertyChanged;
                _teamWillOptions.Add(option);
                TeamWillOptions.Add(option);
            }
        }

        private void BuildSeasonFactors()
        {
            var talents = _catalog.GetSeasonTalents();
            int totalEntries = 0;
            foreach (var talent in talents)
            {
                var factor = new PersonalPanelSeasonFactorViewModel(talent);
                _seasonFactors.Add(factor);
                SeasonFactors.Add(factor);
                totalEntries += factor.EntryCount;
            }
            SeasonTalentOverviewText = talents.Count > 0
                ? $"S5 赛季刻痕 · {talents.Count} 个刻痕 · {totalEntries} 条词条"
                : "S5 赛季刻痕 · 数据未加载";
        }

        /// <summary>
        /// 按 0x15 心相仪投影的 IsActive 标记同步当前携带的赛季刻痕：只高亮并自动查看该刻痕。
        /// 每个赛季只能携带一个，因此不再提供多选 / 隐藏开关。
        /// </summary>
        private void SyncEquippedSeasonFactor(CharacterLoadoutSnapshot? loadout)
        {
            int? coreId = SeasonMarkTracker.ResolveEquippedCoreId(
                loadout,
                _catalog.GetSeasonMarkMonitors(),
                templateId => _catalog.GetHeartTemplate(templateId)?.CoreId ?? 0);
            PersonalPanelSeasonFactorViewModel? equipped = null;
            foreach (var factor in _seasonFactors)
            {
                bool isEquipped = coreId.HasValue && factor.CoreId == coreId.Value;
                if (factor.IsEquipped != isEquipped) factor.IsEquipped = isEquipped;
                if (isEquipped) equipped = factor;
            }
            SeasonFactorEquippedSummary = equipped != null
                ? $"当前携带：{equipped.Name}"
                : "当前携带：等待抓包";
            if (equipped != null && !ReferenceEquals(SelectedSeasonFactor, equipped))
                SelectSeasonFactor(equipped);
        }

        /// <summary>从 key_triggers.csv（解包静态映射）构建关键触发监控候选项；是否触发与倒计时由抓包决定。</summary>
        private void BuildKeyTriggerOptions()
        {
            _keyTriggerHiddenBuffIds.Clear();
            string? savedHidden = _config.Current.BattleMonitorKeyTriggerHiddenBuffIds;
            if (!string.IsNullOrWhiteSpace(savedHidden))
            {
                foreach (string part in savedHidden.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (int.TryParse(part, out int buffId) && buffId > 0) _keyTriggerHiddenBuffIds.Add(buffId);
                }
            }

            foreach (var info in _catalog.GetKeyTriggers())
            {
                if (info == null || info.BuffId <= 0) continue;
                var option = new PersonalPanelKeyTriggerOptionViewModel(info)
                {
                    IsSelected = !_keyTriggerHiddenBuffIds.Contains(info.BuffId),
                };
                option.PropertyChanged += OnKeyTriggerOptionPropertyChanged;
                _keyTriggerOptions.Add(option);
                KeyTriggerOptions.Add(option);
            }
            UpdateKeyTriggerSummary();
        }

        private void OnAttributeItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PersonalPanelAttributeItemViewModel.IsSelected))
            {
                UpdateAttributeSummary();
                if (!_suppressBattleOverlayPush) PushBattleOverlaySelections();
            }
        }

        private void OnTeamWillOptionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PersonalPanelTeamWillOptionViewModel.IsSelected))
            {
                UpdateTeamWillSummary();
                if (!_suppressBattleOverlayPush) PushBattleOverlaySelections();
                SaveTeamWillSelectionToConfig();
            }
        }

        private void LoadCooldownHiddenIds()
        {
            _cooldownHiddenBuffIds.Clear();
            string? saved = _config.Current.BattleMonitorCooldownHiddenBuffIds;
            if (string.IsNullOrWhiteSpace(saved)) return;
            foreach (string part in saved.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int buffId) && buffId > 0) _cooldownHiddenBuffIds.Add(buffId);
            }
        }

        /// <summary>从 cooldown_rules.csv（解包表静态映射）构建技能 / 天赋 / 赛季天赋三类冷却监控候选项；运行状态由抓包决定。</summary>
        private void BuildCooldownOptions()
        {
            LoadCooldownHiddenIds();
            foreach (var rule in _catalog.GetCooldownBuffRules())
            {
                if (rule == null || rule.BuffId <= 0) continue;
                var option = new PersonalPanelCooldownOptionViewModel(rule)
                {
                    IsSelected = !_cooldownHiddenBuffIds.Contains(rule.BuffId),
                };
                option.PropertyChanged += OnCooldownOptionPropertyChanged;
                switch (rule.Category)
                {
                    case CooldownBuffCategory.Skill:
                        _skillCooldownOptions.Add(option);
                        SkillCooldownOptions.Add(option);
                        break;
                    case CooldownBuffCategory.Talent:
                        _talentCooldownOptions.Add(option);
                        TalentCooldownOptions.Add(option);
                        break;
                    case CooldownBuffCategory.Season:
                        _seasonCooldownOptions.Add(option);
                        SeasonCooldownOptions.Add(option);
                        break;
                }
            }
            UpdateCooldownSummary();
        }

        private void OnCooldownOptionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(PersonalPanelCooldownOptionViewModel.IsSelected)) return;
            if (sender is PersonalPanelCooldownOptionViewModel option)
            {
                if (option.IsSelected) _cooldownHiddenBuffIds.Remove(option.BuffId);
                else _cooldownHiddenBuffIds.Add(option.BuffId);
            }
            UpdateCooldownSummary();
            if (!_suppressBattleOverlayPush) PushBattleOverlaySelections();
            if (!_suppressBattleOverlayPush) SaveCooldownSelectionToConfig();
        }

        private IEnumerable<PersonalPanelCooldownOptionViewModel> AllCooldownOptions()
            => _skillCooldownOptions.Concat(_talentCooldownOptions).Concat(_seasonCooldownOptions);

        private void UpdateCooldownSummary()
        {
            int total = _skillCooldownOptions.Count + _talentCooldownOptions.Count + _seasonCooldownOptions.Count;
            int selected = _skillCooldownOptions.Count(o => o.IsSelected)
                + _talentCooldownOptions.Count(o => o.IsSelected)
                + _seasonCooldownOptions.Count(o => o.IsSelected);
            CooldownSelectionSummary = $"已选 {selected} / {total}";
            SkillCooldownGroupSummary = $"已选 {_skillCooldownOptions.Count(o => o.IsSelected)} / {_skillCooldownOptions.Count}";
            TalentCooldownGroupSummary = $"已选 {_talentCooldownOptions.Count(o => o.IsSelected)} / {_talentCooldownOptions.Count}";
            SeasonCooldownGroupSummary = $"已选 {_seasonCooldownOptions.Count(o => o.IsSelected)} / {_seasonCooldownOptions.Count}";
        }

        private void SaveCooldownSelectionToConfig()
        {
            try
            {
                _config.Current.BattleMonitorCooldownHiddenBuffIds = string.Join(",",
                    _cooldownHiddenBuffIds.OrderBy(id => id));
                _config.Save();
            }
            catch
            {
                // 配置保存失败不影响勾选即时生效
            }
        }

        private bool _suppressBattleOverlayPush;

        /// <summary>把当前勾选的人物属性 / 队友意志选择推给遮罩 VM（遮罩只显示已勾选内容）。</summary>
        private void PushBattleOverlaySelections()
        {
            if (_suppressBattleOverlayPush || BattleOverlay == null) return;
            var attributes = _attributeItems
                .Where(item => item.IsSelected)
                .Select(item => new BattleAttributeLine { AttrId = item.AttrId, Name = item.Name, Value = item.Value })
                .ToArray();
            BattleOverlay.SetAttributeLines(attributes);

            var teamExcluded = _teamWillOptions
                .Where(option => !option.IsSelected)
                .SelectMany(option => option.BuffIds)
                .ToHashSet();
            BattleOverlay.SetTeamExcludedBuffIds(teamExcluded);
            BattleOverlay.SetCooldownExcludedBuffIds(new HashSet<int>(_cooldownHiddenBuffIds));
            BattleOverlay.SetKeyTriggerHiddenBuffIds(new HashSet<int>(_keyTriggerHiddenBuffIds));
        }

        private void OnKeyTriggerOptionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(PersonalPanelKeyTriggerOptionViewModel.IsSelected)) return;
            if (sender is PersonalPanelKeyTriggerOptionViewModel option)
            {
                if (option.IsSelected) _keyTriggerHiddenBuffIds.Remove(option.BuffId);
                else _keyTriggerHiddenBuffIds.Add(option.BuffId);
            }
            UpdateKeyTriggerSummary();
            if (_suppressBattleOverlayPush) return;
            PushBattleOverlaySelections();
            SaveKeyTriggerSelectionToConfig();
        }

        private void UpdateKeyTriggerSummary()
        {
            KeyTriggerSelectionSummary = $"已选 {_keyTriggerOptions.Count(option => option.IsSelected)} / {_keyTriggerOptions.Count}";
        }

        private void SaveKeyTriggerSelectionToConfig()
        {
            try
            {
                _config.Current.BattleMonitorKeyTriggerHiddenBuffIds = string.Join(",",
                    _keyTriggerHiddenBuffIds.OrderBy(id => id));
                _config.Save();
            }
            catch
            {
                // 配置保存失败不影响勾选即时生效
            }
        }

        private void SaveTeamWillSelectionToConfig()
        {
            try
            {
                var selectedIds = _teamWillOptions
                    .Where(option => option.IsSelected)
                    .Select(option => option.WillId)
                    .OrderBy(id => id);
                _config.Current.BattleMonitorTeamWillSelectedIds = string.Join(",", selectedIds);
                _config.Save();
            }
            catch
            {
                // 配置保存失败不影响勾选即时生效
            }
        }

        private void UpdateAttributeSummary()
        {
            AttributeSelectionSummary = $"已选 {_attributeItems.Count(item => item.IsSelected)} / {_attributeItems.Count}";
        }

        private void UpdateTeamWillSummary()
        {
            TeamWillSelectionSummary = $"已选 {_teamWillOptions.Count(option => option.IsSelected)} / {_teamWillOptions.Count}";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Volatile.Write(ref _pendingLoadout, null);
            try { _engine.StatsUpdated -= OnEngineStatsUpdated; } catch { }
            try { _engine.SelfAttributesUpdated -= OnSelfAttributesUpdated; } catch { }
            try { _engine.CharacterLoadoutUpdated -= OnCharacterLoadoutUpdated; } catch { }
            try { BattleOverlay.Dispose(); } catch { }
        }
    }
}
