namespace StarTrustDPS.Models
{
    /// <summary>队伍基础信息变化（队长/队伍 ID 由 TeamNtf 的 base_info 提供；离开或解散时 TeamId 归零）。</summary>
    public sealed class TeamInfoUpdatedEvent
    {
        public long TeamId { get; init; }
        public long LeaderId { get; init; }
        public long SelfCharId { get; init; }
        public int MemberCount { get; init; }
        public bool IsDissolved { get; init; }
        public string Source { get; init; } = string.Empty;
    }

    /// <summary>队伍中其他成员离开（自己离队/解散仍走 TeamInfoUpdated）。</summary>
    public sealed class TeamMemberLeftEvent
    {
        public long CharId { get; init; }
        public long SelfCharId { get; init; }
    }

    /// <summary>队伍进副本活动状态（TeamNtf method 14 NotifyTeamActivityState）。</summary>
    public sealed class TeamActivityEvent
    {
        public int ActivityId { get; init; }
        public int State { get; init; }
        public long Time { get; init; }
        public int SceneId { get; init; }
        public long CreatorCharId { get; init; }
        public IReadOnlyList<long> AgreeMembers { get; init; } = Array.Empty<long>();
        public IReadOnlyList<long> MemberCharIds { get; init; } = Array.Empty<long>();
    }

    /// <summary>队员对进副本确认的操作结果（TeamNtf method 17 TeamActivityVoteResult）。</summary>
    public sealed class TeamVoteResultEvent
    {
        /// <summary>0 空、1 同意、2 拒绝、3 取消、4 超时。</summary>
        public int Code { get; init; }
        public long CharId { get; init; }
    }

    public static class TeamActivityStateCode
    {
        public const int None = 0;
        public const int Start = 1;
        public const int Checking = 2;
        public const int Voting = 3;
        public const int Doing = 4;
        public const int End = 5;
    }

    public static class TeamVoteResultCode
    {
        public const int Null = 0;
        public const int Agree = 1;
        public const int Refuse = 2;
        public const int Cancel = 3;
        public const int Timeout = 4;
    }
}