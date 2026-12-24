using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>统计表一行：按 UID 复用并原地刷新，避免实时刷新时 99+ 玩家滚动位置跳动。</summary>
    public sealed partial class PlayerStatsRowViewModel : ObservableObject
    {
        public string Uid { get; init; } = string.Empty;
        public PlayerStatData Source { get; private set; } = new();

        [ObservableProperty] private int _rank;
        /// <summary>玩家行底部色条：按排名取不同颜色，原地刷新时同步更新。</summary>
        [ObservableProperty] private SolidColorBrush _accentBrush = RowAccentPalette.Default;
        [ObservableProperty] private string _displayName = "未知玩家";
        [ObservableProperty] private string? _playerIconPath;
        [ObservableProperty] private string _professionText = "—";
        [ObservableProperty] private string _schoolText = "—";
        [ObservableProperty] private string _seasonStrengthText = "—";
        [ObservableProperty] private string _fightPointText = "—";
        [ObservableProperty] private string _totalDamageText = "0";
        [ObservableProperty] private string _totalDpsText = "0/S";

        public void Update(PlayerStatData p, int rank, ICatalogService catalog)
        {
            Source = p;
            Rank = rank;
            AccentBrush = RowAccentPalette.Get(rank);
            DisplayName = string.IsNullOrWhiteSpace(p.Name) ? "未知玩家" : p.Name;
            PlayerIconPath = catalog.GetSchoolIcon(p.SchoolId, p.ProfessionId);
            ProfessionText = string.IsNullOrWhiteSpace(p.ProfessionName) ? "未知职业" : p.ProfessionName!;
            SchoolText = p.SchoolName == null ? "—" : (p.SchoolInferred ? p.SchoolName + "（推断）" : p.SchoolName);
            SeasonStrengthText = p.SeasonStrength > 0 ? p.SeasonStrength.ToString() : "—";
            FightPointText = p.FightPoint > 0 ? p.FightPoint.ToString() : "—";
            TotalDamageText = RankFormatter.FormatCompact(p.TotalDamage);
            TotalDpsText = RankFormatter.FormatCompactDps(p.TotalDps);
        }
    }
}