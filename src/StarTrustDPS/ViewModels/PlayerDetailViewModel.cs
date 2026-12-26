using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>独立玩家详细窗口 ViewModel：基本资料、时间曲线、技能伤害明细、流派推荐天赋，并随抓包实时刷新。</summary>
    public partial class PlayerDetailViewModel : ObservableObject, IDisposable
    {
        private const int RefreshIntervalMs = 500;

        private readonly IDpsEngine _engine;
        private readonly ICatalogService _catalog;
        private string _uid = string.Empty;
        private long _lastDispatchMs;
        private bool _disposed;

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
        [ObservableProperty] private string _totalDamageText = "0";
        [ObservableProperty] private string _totalDpsText = "0";
        [ObservableProperty] private string _peakDpsText = "0";
        [ObservableProperty] private string _combatTimeText = "00:00";
        [ObservableProperty] private string _chartSubtitleText = "每秒实时秒伤";
        [ObservableProperty] private string _skillEmptyText = string.Empty;
        [ObservableProperty] private string _talentEmptyText = string.Empty;
        [ObservableProperty] private IReadOnlyList<DpsTimelinePoint> _timelinePoints = Array.Empty<DpsTimelinePoint>();

        public ObservableCollection<SkillDetailRowViewModel> Skills { get; } = new();
        public ObservableCollection<TalentChipViewModel> Talents { get; } = new();

        public PlayerDetailViewModel(IDpsEngine engine, ICatalogService catalog)
        {
            _engine = engine;
            _catalog = catalog;
            _engine.StatsUpdated += OnStatsUpdated;
        }

        public void Load(PlayerStatData player)
        {
            _uid = player.Uid;
            Apply(player);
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
            var player = snapshot.Players.FirstOrDefault(p => p.Uid == _uid);
            if (player != null) Apply(player);
        }

        private void Apply(PlayerStatData p)
        {
            DisplayName = string.IsNullOrWhiteSpace(p.Name) ? "未知玩家" : p.Name;
            PlayerIconPath = _catalog.GetSchoolIcon(p.SchoolId, p.ProfessionId);
            ProfessionText = string.IsNullOrWhiteSpace(p.ProfessionName) ? "未知职业" : p.ProfessionName!;
            SchoolText = p.SchoolName == null ? "—" : (p.SchoolInferred ? p.SchoolName + "（推断）" : p.SchoolName);
            UidText = p.Uid;
            SeasonLevelText = RankFormatter.FormatSeasonLevel(p.RoleLevel, p.SeasonLevel);
            MetaText = $"职业：{ProfessionText} · 流派：{SchoolText} · 赛季等级：{SeasonLevelText} · UID {p.Uid}";
            SeasonStrengthText = p.SeasonStrength > 0 ? p.SeasonStrength.ToString() : "—";
            FightPointText = p.FightPoint > 0 ? p.FightPoint.ToString() : "—";
            RankText = p.Rank > 0 ? $"#{p.Rank}" : "#—";
            TotalDamageText = RankFormatter.FormatNumber(p.TotalDamage);
            TotalDpsText = RankFormatter.FormatNumber(p.TotalDps);
            PeakDpsText = RankFormatter.FormatNumber(p.MaxRealTimeDps);

            TimelinePoints = p.Timeline ?? Array.Empty<DpsTimelinePoint>();
            double duration = TimelinePoints.Count > 0 ? TimelinePoints[^1].Second : 0;
            CombatTimeText = RankFormatter.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, duration)));
            ChartSubtitleText = TimelinePoints.Count > 1
                ? $"每秒实时秒伤 · 共 {TimelinePoints.Count} 个采样点"
                : "每秒实时秒伤 · 等待更多采样";

            Skills.Clear();
            PlayerDetailBuilder.FillSkills(p, Skills);
            SkillEmptyText = Skills.Count == 0 ? "暂无技能伤害明细" : string.Empty;

            Talents.Clear();
            PlayerDetailBuilder.FillTalents(p.SchoolId, _catalog, Talents);
            TalentEmptyText = Talents.Count == 0 ? "该流派暂无推荐天赋数据" : string.Empty;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _engine.StatsUpdated -= OnStatsUpdated;
        }
    }
}