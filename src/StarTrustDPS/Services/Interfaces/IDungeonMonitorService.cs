using StarTrustDPS.Models.DungeonMonitor;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 副本监控状态机（可复用，副本差异都放进 DungeonProfile）：
    /// 1) 0x08 BossDeadlySkillCD（DBM 预告）→ 敌人技能倒计时列表；
    /// 2) Boss 实体属性（11/100/106/30/450/456）→ 当前读条技能 + 当前锁定的玩家；
    /// 3) 社交推送的实时队伍名单 + 玩家 BuffEffectSync → 队友列表（只显示玩家名 + 告警 Buff）；
    /// 4) 需要提醒时发出语音播报请求（新预告、点名告警、未预告技能的读条）。
    /// 事件在抓包线程触发，订阅方自行切 UI 线程。
    /// </summary>
    public interface IDungeonMonitorService
    {
        /// <summary>状态变化（新预告 / 读条变化 / 告警变化）——UI 收到后应立即重绘。</summary>
        event Action? StateChanged;

        /// <summary>语音播报请求（豆包音色素材名 + 兜底文本）。</summary>
        event Action<DungeonMonitorVoiceCue>? VoiceRequested;

        /// <summary>当前使用的副本方案。</summary>
        DungeonProfile Profile { get; }

        /// <summary>所有可用的副本方案（Assets\Data\DungeonMonitor\Dungeons\&lt;副本名&gt;\profile.json，每个副本一份）。</summary>
        IReadOnlyList<DungeonProfile> AvailableProfiles { get; }

        /// <summary>切换副本方案（清空当前倒计时与告警后按新方案匹配）。</summary>
        void SetProfile(DungeonProfile profile);

        /// <summary>按指定时刻现算快照（倒计时剩余时间随时间变化）。</summary>
        DungeonMonitorSnapshot GetSnapshot(DateTime utcNow);

        /// <summary>示例快照：页面「预览遮罩」用（不依赖抓包数据，便于先看遮罩与拖动效果）。</summary>
        DungeonMonitorSnapshot GetPreviewSnapshot(DateTime utcNow);

        /// <summary>清空倒计时、读条、告警状态（停抓包、切副本、手动清空时调用）。</summary>
        void Reset();
    }
}