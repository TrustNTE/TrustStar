using TrustStar.Helpers;
using TrustStar.Models;

namespace TrustStar.ViewModels
{
    /// <summary>战斗历史列表中的一条记录展示信息（不修改底层归档数据）。</summary>
    public sealed class BattleHistoryRecordViewModel
    {
        public BattleHistoryRecordViewModel(BattleHistoryRecord record)
        {
            Record = record;
            int playerCount = 0;
            foreach (var player in record.Snapshot.Players)
            {
                if (player.TotalDamage > 0 || player.TotalHealing > 0 || player.TotalTakenDamage > 0 || player.DeathCount > 0)
                    playerCount++;
            }
            PlayerCount = playerCount;

            string sceneName = string.IsNullOrWhiteSpace(record.DungeonName)
                ? (string.IsNullOrWhiteSpace(record.SceneName) ? "未知场景" : record.SceneName)
                : record.DungeonName;
            HeaderTitle = record.SceneId > 0
                ? $"场地 ID {record.SceneId} · {sceneName}"
                : $"场地 ID 未知 · {sceneName}";
            BossText = $"Boss：{(string.IsNullOrWhiteSpace(record.BossName) ? "—" : record.BossName)}";
            SavedAtText = record.SavedAt.ToString("yyyy-MM-dd HH:mm:ss");
            DurationText = RankFormatter.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, record.Snapshot.CombatDurationSeconds)));
            IsDummy = record.Snapshot.DummyTimer.IsCompleted;
            ModeText = IsDummy ? $"打桩 {record.Snapshot.DummyTimer.DurationSeconds} 秒" : "战斗";
            SummaryText = $"团队总伤 {RankFormatter.FormatNumber(record.Snapshot.TeamTotalDamage)} · 玩家 {playerCount} 人";
        }

        public BattleHistoryRecord Record { get; }
        public string Id => Record.Id;
        public string HeaderTitle { get; }
        public string BossText { get; }
        public string SavedAtText { get; }
        public string DurationText { get; }
        public bool IsDummy { get; }
        public string ModeText { get; }
        public int PlayerCount { get; }
        public string SummaryText { get; }
    }
}
