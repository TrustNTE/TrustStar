using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustStar.Models
{
    /// <summary>「实时触发 - 不稳定空间筛选器」可勾选的随机副本池条目，SceneId 同时用于匹配进本协议里的目标场景 ID。</summary>
    public sealed partial class RealtimeTriggerDungeonOption : ObservableObject
    {
        public int SceneId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string SceneIdText => $"场景 ID {SceneId}";

        [ObservableProperty] private bool _isSelected;
    }

    /// <summary>不稳定空间筛选器的副本勾选规则：至少勾选 2 个副本，否则无法启动筛选。</summary>
    public static class UnstableSpaceFilterPolicy
    {
        public const int MinimumSelectedCount = 2;
        public const string TooFewDungeonsMessage = "不稳定空间筛选器至少选择2个副本，不然无法筛选。";

        public static bool HasEnoughDungeons(int selectedCount) => selectedCount >= MinimumSelectedCount;
    }
}