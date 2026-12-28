namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 智能播报模式的播报内容勾选状态（按副本保存，默认全部勾选）。
    /// 只保存用户显式改过的条目，没有记录的条目一律视为开启，兼容以后新增副本与新增技能。
    /// </summary>
    public interface IDungeonBroadcastSettingsService
    {
        /// <summary>该副本的该播报条目是否开启；没有记录时默认返回 true。</summary>
        bool IsEnabled(string? profileId, string? itemKey);

        /// <summary>设置并保存该副本该条目的播报开关。</summary>
        void SetEnabled(string profileId, string itemKey, bool enabled);

        /// <summary>任意条目的勾选状态变化后触发。</summary>
        event Action? Changed;
    }
}