using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Models.DungeonMonitor;

namespace StarTrustDPS.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 敌人技能倒计时遮罩的 ViewModel：标题（Boss 名 + 当前锁定玩家）、倒计时行列表、当前读条行。
    /// 由页面 VM 每 100ms 调 Update 推送快照；行对象只在技能集合变化时重建。
    /// </summary>
    public sealed partial class DungeonMonitorEnemyOverlayViewModel : ObservableObject
    {
        public ObservableCollection<EnemySkillTimerRowViewModel> Rows { get; } = new();

        [ObservableProperty] private bool _hasRows;
        [ObservableProperty] private string _bossNameText = "敌方技能";
        [ObservableProperty] private string _bossTargetText = "锁定：—";
        [ObservableProperty] private bool _hasCurrentCast;
        [ObservableProperty] private string _currentCastText = string.Empty;
        [ObservableProperty] private bool _isPreview;

        public void Update(DungeonMonitorSnapshot snapshot, bool isPreview)
        {
            IsPreview = isPreview;
            BossNameText = string.IsNullOrWhiteSpace(snapshot.BossName) ? "敌方技能" : snapshot.BossName;
            BossTargetText = string.IsNullOrEmpty(snapshot.BossTargetName) ? "锁定：—" : $"锁定：{snapshot.BossTargetName}";

            IReadOnlyList<EnemySkillTimerData> timers = snapshot.EnemyTimers;
            bool sameRows = timers.Count == Rows.Count;
            if (sameRows)
            {
                for (int i = 0; i < timers.Count; i++)
                {
                    if (Rows[i].SkillLevelId != timers[i].SkillLevelId || Rows[i].Severity != timers[i].Severity)
                    {
                        sameRows = false;
                        break;
                    }
                }
            }

            if (!sameRows)
            {
                Rows.Clear();
                foreach (var timer in timers) Rows.Add(new EnemySkillTimerRowViewModel(timer));
            }
            else
            {
                for (int i = 0; i < timers.Count; i++) Rows[i].Apply(timers[i]);
            }
            HasRows = Rows.Count > 0;

            var cast = snapshot.CurrentCast;
            HasCurrentCast = cast != null;
            if (cast != null) CurrentCastText = $"读条中：{cast.Name}";
        }

        public void Clear()
        {
            Rows.Clear();
            HasRows = false;
            HasCurrentCast = false;
            CurrentCastText = string.Empty;
            BossNameText = "敌方技能";
            BossTargetText = "锁定：—";
            IsPreview = false;
        }
    }
}