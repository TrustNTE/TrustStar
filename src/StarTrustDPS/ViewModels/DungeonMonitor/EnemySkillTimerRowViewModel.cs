using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Models.DungeonMonitor;

namespace StarTrustDPS.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 敌人技能倒计时遮罩的一行：技能名 + 倒计时 + 进度条 + 目标/应对说明。
    /// 属性变化全部走 INotifyPropertyChanged，倒计时每 100ms 原地刷新，不重建行对象。
    /// </summary>
    public sealed partial class EnemySkillTimerRowViewModel : ObservableObject
    {
        /// <summary>进度条最大宽度（DIP）= 遮罩宽度 300 - 卡片左右内边距 24。</summary>
        private const double BarMaxWidthDip = DungeonMonitorOverlayLayout.EnemyPanelWidthDip - 24;

        public int SkillLevelId { get; }
        public int SkillId { get; }

        [ObservableProperty] private string _name = string.Empty;
        [ObservableProperty] private string _skillIdText = string.Empty;
        [ObservableProperty] private string _countdownText = "00:00";
        [ObservableProperty] private double _barWidth;
        [ObservableProperty] private string _detailText = string.Empty;
        [ObservableProperty] private EnemySkillSeverity _severity;

        public EnemySkillTimerRowViewModel(EnemySkillTimerData data)
        {
            SkillLevelId = data.SkillLevelId;
            SkillId = data.SkillId;
            Apply(data);
        }

        public void Apply(EnemySkillTimerData data)
        {
            Name = data.Name;
            SkillIdText = data.SkillId.ToString();
            CountdownText = FormatCountdown(data.RemainingSeconds);
            BarWidth = Math.Max(0, Math.Min(1, data.RemainingFraction)) * BarMaxWidthDip;
            DetailText = BuildDetail(data);
            Severity = data.Severity;
        }

        /// <summary>剩余秒数格式化成 mm:ss（向上取整，0.2 秒仍显示 00:01，到点才消失）。</summary>
        public static string FormatCountdown(double seconds)
        {
            int total = (int)Math.Ceiling(Math.Max(0, seconds) - 0.001);
            return $"{total / 60:00}:{total % 60:00}";
        }

        /// <summary>第二行：目标说明 + （单体锁定技能才显示）Boss 当前目标名字 + 应对提示。</summary>
        private static string BuildDetail(EnemySkillTimerData data)
        {
            var parts = new List<string>(3);
            if (!string.IsNullOrWhiteSpace(data.TargetHint)) parts.Add(data.TargetHint);
            if (string.Equals(data.TargetKind, "target", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(data.TargetName))
                parts.Add($"锁定 {data.TargetName}");
            if (!string.IsNullOrWhiteSpace(data.Advice)) parts.Add(data.Advice);
            return string.Join(" · ", parts);
        }
    }
}