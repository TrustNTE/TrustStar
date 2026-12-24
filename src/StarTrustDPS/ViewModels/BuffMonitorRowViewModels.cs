using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;

namespace StarTrustDPS.ViewModels
{
    /// <summary>「Buff 监控」重点清单卡片：静态元数据 + 随快照刷新的实时状态。</summary>
    public sealed partial class BuffWatchRowViewModel : ObservableObject
    {
        public int BuffId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string Owner { get; init; } = string.Empty;
        public string Note { get; init; } = string.Empty;
        public string DisplayNote { get; init; } = string.Empty;

        [ObservableProperty] private bool _isActive;
        [ObservableProperty] private string _statusText = "未生效";
        [ObservableProperty] private string _activeDetailText = string.Empty;

        public static BuffWatchRowViewModel From(BuffInfoData info)
        {
            string note = !string.IsNullOrWhiteSpace(info.WatchNote) ? info.WatchNote : info.Description;
            return new BuffWatchRowViewModel
            {
                BuffId = info.BuffId,
                Name = info.Name,
                Category = info.WatchCategory,
                Owner = info.WatchOwner,
                Note = note,
                DisplayNote = string.IsNullOrWhiteSpace(note) ? info.Description : note,
            };
        }

        public void Update(IReadOnlyList<ActiveBuffData> activeBuffs)
        {
            var hits = activeBuffs.Where(b => b.BuffId == BuffId).ToList();
            if (hits.Count == 0)
            {
                IsActive = false;
                StatusText = "未生效";
                ActiveDetailText = string.Empty;
                return;
            }

            IsActive = true;
            StatusText = hits.Count > 1 ? $"生效中 · {hits.Count} 人" : "生效中";
            ActiveDetailText = string.Join(" · ", hits.Take(3).Select(b =>
            {
                string stack = b.Stacks > 1 ? $" ×{b.Stacks}" : string.Empty;
                return $"{b.PlayerName} {RankFormatter.FormatDuration(TimeSpan.FromSeconds(b.ElapsedSeconds))}{stack}";
            }));
        }

        public bool Matches(string keyword)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return true;
            return Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || Owner.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || Category.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || Note.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                || BuffId.ToString().Contains(keyword, StringComparison.Ordinal);
        }
    }

    /// <summary>实时生效 Buff 表格的一行。</summary>
    public sealed class ActiveBuffRowViewModel
    {
        public string PlayerName { get; init; } = string.Empty;
        public string Uid { get; init; } = string.Empty;
        public string? PlayerIconPath { get; init; }
        public string BuffName { get; init; } = string.Empty;
        public string BuffIdText { get; init; } = string.Empty;
        public string CategoryText { get; init; } = string.Empty;
        public bool IsWatch { get; init; }
        public string ElapsedText { get; init; } = "00:00";
        public string StacksText { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;

        public static ActiveBuffRowViewModel From(ActiveBuffData buff, string? playerIconPath)
        {
            string category = buff.IsWatch
                ? (buff.WatchCategory == "限制" ? "重点 · 限制" : $"重点 · {buff.WatchOwner}".TrimEnd(' ', '·'))
                : (string.IsNullOrWhiteSpace(buff.Tags) ? "普通 Buff" : buff.Tags.Split('|')[0]);
            return new ActiveBuffRowViewModel
            {
                PlayerName = buff.PlayerName,
                Uid = buff.Uid,
                PlayerIconPath = playerIconPath,
                BuffName = buff.Name,
                BuffIdText = buff.BuffId.ToString(),
                CategoryText = category,
                IsWatch = buff.IsWatch,
                ElapsedText = RankFormatter.FormatDuration(TimeSpan.FromSeconds(buff.ElapsedSeconds)),
                StacksText = buff.Stacks > 1 ? $"×{buff.Stacks}" : string.Empty,
                Description = buff.Description,
            };
        }
    }

    /// <summary>最近 Buff 变动事件的一行。</summary>
    public sealed class BuffEventRowViewModel
    {
        public string TimeText { get; init; } = string.Empty;
        public string PlayerName { get; init; } = string.Empty;
        public string BuffName { get; init; } = string.Empty;
        public string BuffIdText { get; init; } = string.Empty;
        public string ActionText { get; init; } = string.Empty;
        public bool IsWatch { get; init; }
        public string DetailText { get; init; } = string.Empty;

        public static BuffEventRowViewModel From(BuffEventData e)
        {
            string detail = e.Action == "移除"
                ? $"持续 {RankFormatter.FormatDuration(TimeSpan.FromSeconds(e.DurationSeconds))}"
                : (e.Stacks > 1 ? $"层数 ×{e.Stacks}" : string.Empty);
            return new BuffEventRowViewModel
            {
                TimeText = e.Time.ToString("HH:mm:ss"),
                PlayerName = e.PlayerName,
                BuffName = e.Name,
                BuffIdText = e.BuffId.ToString(),
                ActionText = e.Action,
                IsWatch = e.IsWatch,
                DetailText = detail,
            };
        }
    }
}