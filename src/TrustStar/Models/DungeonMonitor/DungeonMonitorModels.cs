namespace TrustStar.Models.DungeonMonitor
{
    /// <summary>一条敌人技能倒计时（来自 0x08 BossDeadlySkillCD 的 DBM 预告）。</summary>
    public sealed class EnemySkillTimerData
    {
        /// <summary>DBM 的 SkillFightLevelID（如 660040801）。</summary>
        public int SkillLevelId { get; init; }
        /// <summary>技能 ID（SkillFightLevelID / 100，如 6600408）。</summary>
        public int SkillId { get; init; }
        public string Name { get; init; } = string.Empty;
        /// <summary>target / all / named / 空，决定第二行是否显示 Boss 当前目标名字。</summary>
        public string TargetKind { get; init; } = string.Empty;
        /// <summary>目标说明：「全团 5 人」「当前T」「点名治疗」。</summary>
        public string TargetHint { get; init; } = string.Empty;
        /// <summary>Boss 当前目标玩家名（仅 TargetKind = target 时填）。</summary>
        public string TargetName { get; init; } = string.Empty;
        /// <summary>应对提示。</summary>
        public string Advice { get; init; } = string.Empty;
        public EnemySkillSeverity Severity { get; init; }
        /// <summary>预告总时长（秒）。</summary>
        public double TotalSeconds { get; init; }
        /// <summary>剩余秒数（>= 0）。</summary>
        public double RemainingSeconds { get; init; }
        /// <summary>剩余比例 0~1，用于倒计时进度条。</summary>
        public double RemainingFraction { get; init; }
    }

    /// <summary>Boss 当前正在读条的技能（Boss 属性 11=2 + 100=技能ID）。</summary>
    public sealed class EnemySkillCastData
    {
        public long EntityUuid { get; init; }
        public int SkillId { get; init; }
        public string Name { get; init; } = string.Empty;
        public EnemySkillSeverity Severity { get; init; }
        /// <summary>按属性 106（读条开始时间戳）估算的已读条秒数；时钟不同步时为 0。</summary>
        public double ElapsedSeconds { get; init; }
    }

    /// <summary>队友列表的一行：只显示玩家名 + 当前告警（被点名 / 中 Buff）。</summary>
    public sealed class TeamMonitorRowData
    {
        public string Uid { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        /// <summary>告警文字（多个 Buff 用「、」连接）；无告警为空。</summary>
        public string AlertText { get; init; } = string.Empty;
        public bool HasAlert { get; init; }
        public EnemySkillSeverity Severity { get; init; }
    }

    /// <summary>副本监控在某一时刻的完整快照：敌人技能倒计时 + 正在读条 + 队友告警。</summary>
    public sealed class DungeonMonitorSnapshot
    {
        public string ProfileName { get; init; } = string.Empty;
        public string BossName { get; init; } = string.Empty;
        /// <summary>Boss 当前锁定的玩家名（属性 30/450/456 → 玩家 UID → 名字）。</summary>
        public string BossTargetName { get; init; } = string.Empty;
        public IReadOnlyList<EnemySkillTimerData> EnemyTimers { get; init; } = Array.Empty<EnemySkillTimerData>();
        public EnemySkillCastData? CurrentCast { get; init; }
        public IReadOnlyList<TeamMonitorRowData> TeamRows { get; init; } = Array.Empty<TeamMonitorRowData>();
        public DateTime UpdatedAt { get; init; }

        public static DungeonMonitorSnapshot Empty { get; } = new();
    }

    /// <summary>语音播报请求：优先播放副本自己 voice 目录下的豆包音色素材 ClipKey，素材缺失时用 Text 走系统 TTS 兜底。</summary>
    public sealed class DungeonMonitorVoiceCue
    {
        /// <summary>发起播报的副本方案 Id（决定去 Dungeons\&lt;副本名&gt;\voice\ 哪个目录找素材）。</summary>
        public string ProfileId { get; init; } = string.Empty;
        /// <summary>播报条目键（skill:{SkillId} / buff:{BuffId}），用于匹配智能播报模式的勾选状态。</summary>
        public string ItemKey { get; init; } = string.Empty;
        public string ClipKey { get; init; } = string.Empty;
        public string Text { get; init; } = string.Empty;
        public bool IsDangerous { get; init; }
        public DateTime RequestedAt { get; init; }
    }
}