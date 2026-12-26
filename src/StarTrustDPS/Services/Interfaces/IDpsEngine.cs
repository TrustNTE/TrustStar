using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IDpsEngine
    {
        event Action<DpsSnapshot>? StatsUpdated;
        event Action? StateChanged;

        /// <summary>场景服 0x08 文本消息推送（MessageTable 消息 ID + 参数）。在抓包线程触发，订阅方自行切 UI 线程。</summary>
        event Action<ShowMessageEvent>? ShowMessageReceived;

        /// <summary>场景服 0x08 上的 BossDeadlySkillCD（DBM 技能倒计时预告）。在抓包线程触发。</summary>
        event Action<BossDeadlySkillCdEvent>? BossDeadlySkillCdReceived;

        /// <summary>Boss 等非玩家实体的读条/目标属性更新（已按实体累积完整状态）。在抓包线程触发。</summary>
        event Action<EnemyEntityAttrEvent>? EnemyEntityAttrsReceived;

        /// <summary>玩家 BuffEffectSync 原始条目（AddTo 携带 BuffTable 的 BuffID）。在抓包线程触发。</summary>
        event Action<PlayerBuffEffectEvent>? PlayerBuffEffectReceived;

        /// <summary>敌方实体打向玩家的伤害事件里 owner_id 是 BuffID 的 Debuff 命中信号（如 885031 蛮血威压）。在抓包线程触发。</summary>
        event Action<EnemyDebuffAppliedEvent>? EnemyDebuffApplied;

        /// <summary>当前队伍名单快照（社交资料推送 team_data 整队名单，随推送刷新）。在抓包线程触发。</summary>
        event Action<TeamRosterUpdatedEvent>? TeamRosterUpdated;

        /// <summary>自身实体世界坐标更新（0x2e 的 attr 52/53，移动时约 3.5 条/秒，静止不发包）。在抓包线程触发。</summary>
        event Action<SelfWorldPose>? SelfPoseUpdated;

        /// <summary>自身场景属性（场景名/场景 ID/实例 UUID/分线）更新。在抓包线程触发。</summary>
        event Action<SelfSceneInfo>? SelfSceneUpdated;

        /// <summary>场景上下文被重置（换场景、停止/清空抓包）：此前累计的场景与坐标作废。在抓包线程触发。</summary>
        event Action? SceneContextReset;

        /// <summary>队伍基础信息（队长/队伍 ID/成员数）变化。在抓包线程触发。</summary>
        event Action<TeamInfoUpdatedEvent>? TeamInfoUpdated;

        /// <summary>队伍中其他成员离开（用于及时更新队伍人数）。在抓包线程触发。</summary>
        event Action<TeamMemberLeftEvent>? TeamMemberLeft;

        /// <summary>队伍进副本活动状态变化。在抓包线程触发。</summary>
        event Action<TeamActivityEvent>? TeamActivityUpdated;

        /// <summary>队员确认/取消结果。在抓包线程触发。</summary>
        event Action<TeamVoteResultEvent>? TeamVoteResultReceived;

        bool IsCapturing { get; }
        string? CurrentPlayerUid { get; }
        int DummyTimerSeconds { get; set; }

        /// <summary>枚举可抓包网卡（Npcap）。</summary>
        IReadOnlyList<CaptureDeviceInfo> GetDevices();

        void Start(string deviceName);
        void Stop();
        void Clear();

        /// <summary>
        /// 刷新统计：清空当前伤害/治疗/技能/时间轴并重新开始计算，但保留抓包连接、TCP 重组状态与已识别的玩家资料。
        /// 返回刷新后的空快照，调用方可据此丢弃刷新前生成的旧快照。
        /// </summary>
        DpsSnapshot ResetStats();

        DpsSnapshot GetSnapshot();
    }

    public sealed class CaptureDeviceInfo
    {
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public override string ToString() => Description;
    }
}