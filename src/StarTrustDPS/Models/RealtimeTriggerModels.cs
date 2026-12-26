using CommunityToolkit.Mvvm.ComponentModel;

namespace StarTrustDPS.Models
{
    /// <summary>「实时触发 - 不稳定空间」可勾选的随机副本池条目，SceneId 同时用于匹配进本协议里的目标场景 ID。</summary>
    public sealed partial class RealtimeTriggerDungeonOption : ObservableObject
    {
        public int SceneId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string SceneIdText => $"场景 ID {SceneId}";

        [ObservableProperty] private bool _isSelected;
    }
}