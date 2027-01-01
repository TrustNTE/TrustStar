using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    /// <summary>独立玩家详细窗口 ViewModel：按当前排行页签显示伤害 / 治疗 / 承伤 / 阵亡口径，并随抓包实时刷新。</summary>
    public partial class PlayerDetailViewModel : ObservableObject, IDisposable
    {
        private const int RefreshIntervalMs = 500;
        private const string WindowTitleSuffix = " · TrustStar-Trust与你同在！";

        private readonly IDpsEngine _engine;
        private readonly ICatalogService _catalog;
        private readonly IConfigService _config;
        private string _uid = string.Empty;
        private RankingMetric _metric = RankingMetric.Dps;
        private int _rank;
        private int _combatDurationSeconds;
        private PlayerStatData? _lastPlayer;
        private long _lastDispatchMs;
        private bool _disposed;

        [ObservableProperty] private string _windowTitle = "玩家详细伤害" + WindowTitleSuffix;
        [ObservableProperty] private string _displayName = "未知玩家";
        [ObservableProperty] private string? _playerIconPath;
        [ObservableProperty] private string _professionText = "未知职业";
        [ObservableProperty] private string _schoolText = "—";
        [ObservableProperty] private string _uidText = "—";
        [ObservableProperty] private string _metaText = string.Empty;
        [ObservableProperty] private string _seasonStrengthText = "—";
        [ObservableProperty] private string _seasonLevelText = "—";
        [ObservableProperty] private string _fightPointText = "—";
        [ObservableProperty] private string _rankText = "#—";
        [ObservableProperty] private string _deathBadgeText = "阵亡 0 次";
        [ObservableProperty] private string _deathSummaryText = "暂无阵亡记录";
        [ObservableProperty] private bool _hasDeathRecords;
        [ObservableProperty] private string _metricLabel1 = "总伤害";
        [ObservableProperty] private string _metricText1 = "0";
        [ObservableProperty] private string _metricLabel2 = "平均秒伤";
        [ObservableProperty] private string _metricText2 = "0";
        [ObservableProperty] private string _metricLabel3 = "最高秒伤";
        [ObservableProperty] private string _metricText3 = "0";
        [ObservableProperty] private string _combatTimeText = "00:00";
        [ObservableProperty] private string _chartSubtitleText = "每秒实时秒伤";
        [ObservableProperty] private bool _useChineseDamageUnits;
        [ObservableProperty] private bool _isDamageChartVisible = true;
        [ObservableProperty] private string _skillSectionTitle = "技能伤害明细";
        [ObservableProperty] private string _skillSectionHint = "按总伤害排序";
        [ObservableProperty] private string _skillValueHeader = "总伤害";
        [ObservableProperty] private string _skillHitHeader = "命中";
        [ObservableProperty] private string _skillCritHeader = "暴击率";
        [ObservableProperty] private string _skillMaxHeader = "最大伤害";
        [ObservableProperty] private string _skillExtraHeader = "治疗";
        [ObservableProperty] private string _skillEmptyText = string.Empty;
        [ObservableProperty] private string _talentEmptyText = string.Empty;
        [ObservableProperty] private IReadOnlyList<DpsTimelinePoint> _timelinePoints = Array.Empty<DpsTimelinePoint>();

        public ObservableCollection<SkillDetailRowViewModel> Skills { get; } = new();
        public ObservableCollection<DeathDetailRowViewModel> DeathRecords { get; } = new();
        public ObservableCollection<TalentChipViewModel> Talents { get; } = new();

        public PlayerDetailViewModel(IDpsEngine engine, ICatalogService catalog, IConfigService config)
        {
            _engine = engine;
            _catalog = catalog;
            _config = config;
            _useChineseDamageUnits = config.Current.UseChineseDamageUnits;
            _engine.StatsUpdated += OnStatsUpdated;
            _config.Changed += OnConfigChanged;
        }

        private void OnConfigChanged()
        {
            if (_disposed) return;
            bool useChineseUnits = _config.Current.UseChineseDamageUnits;
            if (UseChineseDamageUnits == useChineseUnits) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                UseChineseDamageUnits = useChineseUnits;
                return;
            }
            if (dispatcher.CheckAccess()) UseChineseDamageUnits = useChineseUnits;
            else dispatcher.BeginInvoke(() => UseChineseDamageUnits = useChineseUnits);
        }

        public void Load(PlayerStatData player, RankingMetric metric, int rank)
        {
            _uid = player.Uid;
            _metric = metric;
            _rank = rank;
            _combatDurationSeconds = _engine.GetSnapshot().CombatDurationSeconds;
            Apply(player);
        }

        /// <summary>同一个详细窗口从其他排页签再次打开时，切换统计口径并立即刷新。</summary>
        public void SetMetric(RankingMetric metric, int rank)
        {
            _metric = metric;
            _rank = rank;
            if (_lastPlayer != null) Apply(_lastPlayer);
        }

        private void OnStatsUpdated(DpsSnapshot snapshot)
        {
            if (_disposed || string.IsNullOrEmpty(_uid)) return;
            long now = Environment.TickCount64;
            if (now - _lastDispatchMs < RefreshIntervalMs) return;
            _lastDispatchMs = now;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) ApplySnapshot(snapshot);
            else dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
        }

        private void ApplySnapshot(DpsSnapshot snapshot)
        {
            if (_disposed) return;
            _combatDurationSeconds = snapshot.CombatDurationSeconds;
            var player = snapshot.Players.FirstOrDefault(p => p.Uid == _uid);
            if (player != null) Apply(player);
        }

        private void Apply(PlayerStatData p)
        {
            _lastPlayer = p;
            ApplyMetricHeaders();

            DisplayName = string.IsNullOrWhiteSpace(p.Name) ? "未知玩家" : p.Name;
            PlayerIconPath = _catalog.GetSchoolIcon(p.SchoolId, p.ProfessionId);
            ProfessionText = string.IsNullOrWhiteSpace(p.ProfessionName) ? "未知职业" : p.ProfessionName!;
            SchoolText = p.SchoolName == null ? "—" : (p.SchoolInferred ? p.SchoolName + "（推断）" : p.SchoolName);
            UidText = p.Uid;
            SeasonLevelText = RankFormatter.FormatSeasonLevel(p.RoleLevel, p.SeasonLevel);
            MetaText = $"职业：{ProfessionText} · 流派：{SchoolText} · 赛季等级：{SeasonLevelText} · UID {p.Uid}";
            SeasonStrengthText = p.SeasonStrength > 0 ? p.SeasonStrength.ToString() : "—";
            FightPointText = p.FightPoint > 0 ? p.FightPoint.ToString() : "—";
            int displayRank = _rank > 0 ? _rank : p.Rank;
            RankText = displayRank > 0 ? $"#{displayRank}" : "#—";
            DeathBadgeText = $"阵亡 {p.DeathCount} 次";
            DeathSummaryText = p.Deaths.Count > 0
                ? $"共阵亡 {p.DeathCount} 次 · 阵亡前最大单次：原始 {RankFormatter.FormatNumber(p.MaxHitBeforeDeath)} / 实际掉血 {RankFormatter.FormatNumber(p.MaxHpLossBeforeDeath)}"
                : "暂无阵亡记录";
            DeathRecords.Clear();
            PlayerDetailBuilder.FillDeaths(p, DeathRecords);
            HasDeathRecords = DeathRecords.Count > 0;
            CombatTimeText = RankFormatter.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, _combatDurationSeconds)));

            ApplyMetricValues(p);
            Skills.Clear();
            PlayerDetailBuilder.FillSkills(p, _metric, Skills);
            SkillEmptyText = Skills.Count == 0 ? EmptySkillTextForMetric(_metric) : string.Empty;

            Talents.Clear();
            PlayerDetailBuilder.FillTalents(p.SchoolId, _catalog, Talents);
            TalentEmptyText = Talents.Count == 0 ? "该流派暂无推荐天赋数据" : string.Empty;
        }

        private void ApplyMetricHeaders()
        {
            switch (_metric)
            {
                case RankingMetric.Healing:
                    WindowTitle = "玩家详细治疗" + WindowTitleSuffix;
                    MetricLabel1 = "团队治疗";
                    MetricLabel2 = "总治疗";
                    MetricLabel3 = "团队治疗/秒";
                    IsDamageChartVisible = false;
                    SkillSectionTitle = "技能治疗明细";
                    SkillSectionHint = "按团队治疗排序";
                    SkillValueHeader = "团队治疗";
                    SkillHitHeader = "命中";
                    SkillCritHeader = "暴击率";
                    SkillMaxHeader = "最大治疗";
                    SkillExtraHeader = "自身治疗";
                    break;
                case RankingMetric.DamageTaken:
                    WindowTitle = "玩家详细承伤" + WindowTitleSuffix;
                    MetricLabel1 = "原始承伤";
                    MetricLabel2 = "实际掉血";
                    MetricLabel3 = "承伤/秒";
                    IsDamageChartVisible = false;
                    SkillSectionTitle = "承伤来源明细";
                    SkillSectionHint = "按实际掉血排序";
                    SkillValueHeader = "实际掉血";
                    SkillHitHeader = "命中";
                    SkillCritHeader = "暴击率";
                    SkillMaxHeader = "最大掉血";
                    SkillExtraHeader = "原始伤害";
                    break;
                case RankingMetric.Deaths:
                    WindowTitle = "玩家详细阵亡" + WindowTitleSuffix;
                    MetricLabel1 = "阵亡次数";
                    MetricLabel2 = "阵亡前最大承伤";
                    MetricLabel3 = "阵亡前最大掉血";
                    IsDamageChartVisible = false;
                    SkillSectionTitle = "承伤来源明细";
                    SkillSectionHint = "按实际掉血排序";
                    SkillValueHeader = "实际掉血";
                    SkillHitHeader = "命中";
                    SkillCritHeader = "暴击率";
                    SkillMaxHeader = "最大掉血";
                    SkillExtraHeader = "原始伤害";
                    break;
                default:
                    WindowTitle = "玩家详细伤害" + WindowTitleSuffix;
                    MetricLabel1 = "总伤害";
                    MetricLabel2 = "平均秒伤";
                    MetricLabel3 = "最高秒伤";
                    IsDamageChartVisible = true;
                    SkillSectionTitle = "技能伤害明细";
                    SkillSectionHint = "按总伤害排序";
                    SkillValueHeader = "总伤害";
                    SkillHitHeader = "命中";
                    SkillCritHeader = "暴击率";
                    SkillMaxHeader = "最大伤害";
                    SkillExtraHeader = "治疗";
                    break;
            }
        }

        private void ApplyMetricValues(PlayerStatData p)
        {
            switch (_metric)
            {
                case RankingMetric.Healing:
                    MetricText1 = RankFormatter.FormatNumber(p.TeamHealing);
                    MetricText2 = RankFormatter.FormatNumber(p.TotalHealing);
                    MetricText3 = RankFormatter.FormatNumber(p.TotalTeamHps);
                    TimelinePoints = Array.Empty<DpsTimelinePoint>();
                    ChartSubtitleText = string.Empty;
                    break;
                case RankingMetric.DamageTaken:
                    MetricText1 = RankFormatter.FormatNumber(p.TotalTakenDamage);
                    MetricText2 = RankFormatter.FormatNumber(p.EffectiveTakenDamage);
                    MetricText3 = RankFormatter.FormatNumber(p.RealTimeTakenDps);
                    TimelinePoints = Array.Empty<DpsTimelinePoint>();
                    ChartSubtitleText = string.Empty;
                    break;
                case RankingMetric.Deaths:
                    MetricText1 = p.DeathCount.ToString();
                    MetricText2 = RankFormatter.FormatNumber(p.MaxHitBeforeDeath);
                    MetricText3 = RankFormatter.FormatNumber(p.MaxHpLossBeforeDeath);
                    TimelinePoints = Array.Empty<DpsTimelinePoint>();
                    ChartSubtitleText = string.Empty;
                    break;
                default:
                    MetricText1 = RankFormatter.FormatNumber(p.TotalDamage);
                    MetricText2 = RankFormatter.FormatNumber(p.TotalDps);
                    MetricText3 = RankFormatter.FormatNumber(p.MaxRealTimeDps);
                    TimelinePoints = p.Timeline ?? Array.Empty<DpsTimelinePoint>();
                    ChartSubtitleText = TimelinePoints.Count > 1
                        ? $"每秒实时秒伤 · 共 {TimelinePoints.Count} 个采样点"
                        : "每秒实时秒伤 · 等待更多采样";
                    break;
            }
        }

        private static string EmptySkillTextForMetric(RankingMetric metric) => metric switch
        {
            RankingMetric.Healing => "暂无技能治疗明细",
            RankingMetric.DamageTaken => "暂无承伤来源明细",
            RankingMetric.Deaths => "暂无承伤来源明细",
            _ => "暂无技能伤害明细"
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _engine.StatsUpdated -= OnStatsUpdated;
            _config.Changed -= OnConfigChanged;
        }
    }
}