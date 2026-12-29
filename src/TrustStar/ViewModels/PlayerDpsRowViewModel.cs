using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    /// <summary>伤害排行的一行：按 UID 复用并原地刷新，避免实时刷新时重建全部行导致 UI 卡顿/滚动跳动。</summary>
    public sealed partial class PlayerDpsRowViewModel : ObservableObject
    {
        /// <summary>玩家 UID（行对象按它作为键，创建后不变）。</summary>
        public string Uid { get; init; } = string.Empty;

        [ObservableProperty] private int _rank;
        /// <summary>排行编号：01、02…（对齐参考项目样式）。</summary>
        [ObservableProperty] private string _rankText = "01";
        /// <summary>玩家行底部色条：按排名取不同颜色。</summary>
        [ObservableProperty] private SolidColorBrush _accentBrush = RowAccentPalette.Default;
        /// <summary>排行弹窗进度条填充色（比列表色条更深，保证白字清晰）。</summary>
        [ObservableProperty] private SolidColorBrush _barBrush = RowAccentPalette.Default;
        /// <summary>当前口径总量 / 当前口径第一名总量（0~1，第一名满条）。</summary>
        [ObservableProperty] private double _barRatio;
        /// <summary>排行弹窗行底板。</summary>
        [ObservableProperty] private System.Windows.Media.Brush _rowBackgroundBrush = RowAccentPalette.GetRowBackground(0);
        /// <summary>参考项目风格主标题：玩家名 - 流派。</summary>
        [ObservableProperty] private string _nameSpecText = string.Empty;
        /// <summary>排行弹窗次行：职业 · 巡游强度 · 能力评分。</summary>
        [ObservableProperty] private string _metaText = string.Empty;
        /// <summary>鼠标悬停提示：完整属性 + 点击说明。</summary>
        [ObservableProperty] private string _toolTipText = string.Empty;
        /// <summary>当前口径总数值紧凑格式（M/K）。</summary>
        [ObservableProperty] private string _metricTotalCompactText = "0";
        /// <summary>当前口径每秒数值紧凑格式（不带 /S）。</summary>
        [ObservableProperty] private string _metricRateCompactText = "0";
        /// <summary>当前口径占团队总值的百分比文本。</summary>
        [ObservableProperty] private string _metricShareText = "0.0%";
        /// <summary>带前三名奖牌前缀的显示名：🥇 / 🥈 / 🥉。</summary>
        [ObservableProperty] private string _displayName = string.Empty;
        [ObservableProperty] private string _rawName = string.Empty;
        [ObservableProperty] private string _professionText = "未知职业";
        [ObservableProperty] private string? _professionIconPath;
        /// <summary>玩家名字前的图标：流派专属图标优先，否则职业统一图标。</summary>
        [ObservableProperty] private string? _playerIconPath;
        /// <summary>流派：自己的精确流派或「xx流（推断）」；未识别为 "—"。</summary>
        [ObservableProperty] private string _schoolText = "—";
        [ObservableProperty] private string _seasonStrengthText = "—";
        [ObservableProperty] private string _seasonLevelText = "—";
        [ObservableProperty] private string _fightPointText = "—";
        [ObservableProperty] private string? _avatarPath;
        [ObservableProperty] private string _avatarInitial = "?";
        [ObservableProperty] private bool _isCurrentPlayer;

        [ObservableProperty] private string _realtimeDpsText = "0";
        [ObservableProperty] private string _maxRealtimeDpsText = "0";
        [ObservableProperty] private string _totalDpsText = "0";
        [ObservableProperty] private string _totalDamageText = "0";
        [ObservableProperty] private double _damageSharePercent;
        [ObservableProperty] private string _critRateText = "0%";
        [ObservableProperty] private string _hitCountText = "0";
        [ObservableProperty] private string _totalHealingText = "0";
        [ObservableProperty] private string _realtimeHpsText = "0";
        [ObservableProperty] private string _totalHpsText = "0";

        /// <summary>带奖牌的称号样式（第一名金色等）。</summary>
        [ObservableProperty] private string _medal = string.Empty;

        /// <summary>原始统计，供独立「详细伤害」窗口读取技能/流派天赋。</summary>
        [ObservableProperty] private PlayerStatData _source = new();

        /// <summary>原地刷新同一 UID 的玩家数据（行对象不变，绑定自动更新）。</summary>
        public void Update(PlayerStatData p, int rank, ICatalogService? catalog, RankingMetric metric, long topValue)
        {
            string rawName = string.IsNullOrWhiteSpace(p.Name) ? "未知玩家" : p.Name;
            double critRate = p.TotalHitCount > 0 ? (double)p.CountCritical / p.TotalHitCount * 100.0 : 0;

            long metricTotal = metric switch
            {
                RankingMetric.DamageTaken => p.TotalTakenDamage,
                RankingMetric.Healing => p.TotalHealing,
                _ => p.TotalDamage
            };
            double metricRate = metric switch
            {
                RankingMetric.DamageTaken => p.RealTimeTakenDps,
                RankingMetric.Healing => p.RealTimeHps,
                _ => p.RealTimeDps
            };
            double metricShare = metric switch
            {
                RankingMetric.DamageTaken => p.TakenSharePercent,
                RankingMetric.Healing => p.HealingSharePercent,
                _ => p.DamageSharePercent
            };
            if (topValue <= 0) topValue = metricTotal;

            Rank = rank;
            RankText = rank.ToString("00");
            AccentBrush = RowAccentPalette.Get(rank);
            BarBrush = RowAccentPalette.GetBarBrush(rank);
            BarRatio = topValue > 0 ? Math.Clamp(metricTotal / (double)topValue, 0d, 1d) : 0d;
            RowBackgroundBrush = RowAccentPalette.GetRowBackground(rank);
            RawName = rawName;
            DisplayName = RankFormatter.FormatRankedName(rank, rawName);
            Medal = RankFormatter.MedalFor(rank);
            ProfessionText = p.ProfessionName ?? "未知职业";
            ProfessionIconPath = p.ProfessionId != 0 ? catalog?.GetProfessionIcon(p.ProfessionId) : null;
            PlayerIconPath = catalog?.GetSchoolIcon(p.SchoolId, p.ProfessionId);
            SchoolText = p.SchoolName == null ? "—" : (p.SchoolInferred ? p.SchoolName + "（推断）" : p.SchoolName);
            SeasonStrengthText = p.SeasonStrength > 0 ? p.SeasonStrength.ToString() : "—";
            SeasonLevelText = RankFormatter.FormatSeasonLevel(p.RoleLevel, p.SeasonLevel);
            FightPointText = p.FightPoint > 0 ? p.FightPoint.ToString() : "—";

            NameSpecText = SchoolText == "—" ? rawName : $"{rawName} - {SchoolText}";
            var metaParts = new List<string> { ProfessionText };
            if (p.RoleLevel > 0) metaParts.Add($"赛季等级 {SeasonLevelText}");
            if (p.SeasonStrength > 0) metaParts.Add($"巡游强度 {p.SeasonStrength}");
            if (p.FightPoint > 0) metaParts.Add($"能力评分 {p.FightPoint}");
            MetaText = string.Join(" · ", metaParts);
            ToolTipText = $"UID {p.Uid} · {ProfessionText}\n流派：{SchoolText} · 赛季等级：{SeasonLevelText} · 巡游强度：{SeasonStrengthText} · 能力评分：{FightPointText}\n点击打开独立详细伤害窗口";
            MetricTotalCompactText = RankFormatter.FormatCompactUpper(metricTotal);
            MetricRateCompactText = RankFormatter.FormatCompactPlain(metricRate);
            MetricShareText = metricShare.ToString("0.0") + "%";
            AvatarPath = p.AvatarPath;
            AvatarInitial = rawName.Length > 0 ? rawName.Substring(0, 1) : "?";
            IsCurrentPlayer = p.IsCurrentPlayer;
            RealtimeDpsText = RankFormatter.FormatNumber(p.RealTimeDps);
            MaxRealtimeDpsText = RankFormatter.FormatNumber(p.MaxRealTimeDps);
            TotalDpsText = RankFormatter.FormatNumber(p.TotalDps);
            TotalDamageText = RankFormatter.FormatNumber(p.TotalDamage);
            DamageSharePercent = p.DamageSharePercent;
            CritRateText = critRate.ToString("0.0") + "%";
            HitCountText = p.TotalHitCount.ToString("N0");
            TotalHealingText = RankFormatter.FormatNumber(p.TotalHealing);
            RealtimeHpsText = RankFormatter.FormatNumber(p.RealTimeHps);
            TotalHpsText = RankFormatter.FormatNumber(p.TotalHps);
            Source = p;
        }
    }

    /// <summary>详细伤害面板中的单条技能伤害。</summary>
    public sealed class SkillDetailRowViewModel
    {
        public int SkillId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string IconInitial { get; init; } = "技";
        public string DamageText { get; init; } = "0";
        public string ShareText { get; init; } = "0.0%";
        public double SharePercent { get; init; }
        public string HitCountText { get; init; } = "0";
        public string CritRateText { get; init; } = "0.0%";
        public string MaxHitText { get; init; } = "0";
        public string HealingText { get; init; } = "0";
    }

    /// <summary>详细伤害面板中的流派推荐天赋（带解包图标）。</summary>
    public sealed class TalentChipViewModel
    {
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public string Effect { get; init; } = string.Empty;
        public string? IconPath { get; init; }
        public string IconInitial { get; init; } = "天";
    }
}