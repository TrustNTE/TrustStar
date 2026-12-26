using System.Text.Json.Serialization;

namespace StarTrustDPS.Models.DungeonMonitor
{
    /// <summary>敌方技能 / 队友告警的危险级别：普通 / 需要注意 / 团灭级。</summary>
    public enum EnemySkillSeverity
    {
        Normal = 0,
        Warning = 1,
        Deadly = 2
    }

    /// <summary>
    /// 一条敌方技能规则：按 SkillId（= SkillFightLevelID / 100）匹配 DBM 预告与 Boss 读条。
    /// 未配置规则的技能自动回退到 ICatalogService 的表格技能名，级别为 Normal。
    /// </summary>
    public sealed class DungeonSkillRule
    {
        /// <summary>技能 ID，如 6600408（DBM 的 SkillFightLevelID 660040801 / 100）。</summary>
        public int SkillId { get; set; }

        /// <summary>显示名（缺省用表格里的技能名）。</summary>
        public string Name { get; set; } = string.Empty;

        public EnemySkillSeverity Severity { get; set; } = EnemySkillSeverity.Normal;

        /// <summary>
        /// 锁定/目标类型：
        /// target = 单体锁定（显示 Boss 当前目标名字）；all = 全团；named = 点名（不显示 Boss 当前目标）；空 = 不显示目标。
        /// </summary>
        public string TargetKind { get; set; } = string.Empty;

        /// <summary>目标说明：「全团 5 人」「当前T」「点名治疗」等。</summary>
        public string TargetHint { get; set; } = string.Empty;

        /// <summary>应对提示，同时作为语音兜底文本。</summary>
        public string Advice { get; set; } = string.Empty;

        /// <summary>语音素材名（不含扩展名，位于该副本自己的 Dungeons\&lt;副本名&gt;\voice\ 目录）；为空时用兜底文本走系统 TTS。</summary>
        public string VoiceClip { get; set; } = string.Empty;

        /// <summary>DBM 预告到达 / 读条开始时是否语音播报。</summary>
        public bool Announce { get; set; } = true;

        [JsonIgnore]
        public bool IsDangerous => Severity == EnemySkillSeverity.Deadly;
    }

    /// <summary>队友身上出现就需要在队友列表里高亮（名字变红）并语音提醒的 Buff。</summary>
    public sealed class DungeonAlertBuffRule
    {
        public int BuffId { get; set; }
        public string Name { get; set; } = string.Empty;
        public EnemySkillSeverity Severity { get; set; } = EnemySkillSeverity.Warning;
        /// <summary>该 Buff 首次出现在某位队友身上时的语音素材名；为空时用副本的 TeamAlertClip。</summary>
        public string VoiceClip { get; set; } = string.Empty;

        /// <summary>页面上显示的语音提示（没配专属素材时标注用默认团队告警语音）。</summary>
        [JsonIgnore]
        public string VoiceHint => string.IsNullOrWhiteSpace(VoiceClip) ? "语音：默认团队告警语音" : $"语音：{VoiceClip}";
    }

    /// <summary>
    /// 多阶段 BOSS 的阶段归属规则：按技能 ID（精确列表或前缀）判断该技能属于哪个阶段的 BOSS，
    /// 遮罩标题据此显示当前正在行动的 BOSS 名；单 BOSS 副本不配也能跑（标题固定用 BossName）。
    /// </summary>
    public sealed class DungeonBossPhaseRule
    {
        /// <summary>该阶段的 BOSS 显示名（如「荒魂幽影」）。</summary>
        public string BossName { get; set; } = string.Empty;

        /// <summary>该阶段 BOSS 的技能 ID 列表（按技能池精确归属；批量自动生成的副本方案用）。</summary>
        public List<int> SkillIds { get; set; } = new();

        /// <summary>该阶段 BOSS 技能 ID 的前缀（如 "66004"、"40511"）。</summary>
        public List<string> SkillIdPrefixes { get; set; } = new();
    }

    /// <summary>一个副本（BOSS）的监控方案：技能显示名/危险级别/语音、需要高亮的点名 Buff。</summary>
    public sealed class DungeonProfile
    {
        public string Id { get; set; } = string.Empty;
        /// <summary>副本名（副本列表/详情页标题，如「千魂归息之所」）；缺省时用副本文件夹名。</summary>
        public string DungeonName { get; set; } = string.Empty;
        /// <summary>完整显示名（如「千魂归息之所 · 双生执仪者」）。</summary>
        public string Name { get; set; } = string.Empty;
        public string BossName { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        /// <summary>多阶段 BOSS 的阶段规则（可选）；为空时遮罩标题固定显示 BossName。</summary>
        public List<DungeonBossPhaseRule> BossPhases { get; set; } = new();

        /// <summary>未配置规则的 DBM 技能使用的通用预警语音素材名。</summary>
        public string GenericWarnClip { get; set; } = "skill_generic";

        /// <summary>队友告警（点名类 Buff）通用语音素材名。</summary>
        public string TeamAlertClip { get; set; } = "team_alert";

        public List<DungeonSkillRule> Skills { get; set; } = new();

        public List<DungeonAlertBuffRule> AlertBuffs { get; set; } = new();

        private Dictionary<int, DungeonSkillRule>? _skillIndex;
        private Dictionary<int, DungeonAlertBuffRule>? _alertBuffIndex;

        public DungeonSkillRule? FindSkill(int skillId)
        {
            if (_skillIndex == null)
            {
                _skillIndex = new Dictionary<int, DungeonSkillRule>();
                foreach (var rule in Skills)
                {
                    if (rule.SkillId != 0) _skillIndex[rule.SkillId] = rule;
                }
            }
            return _skillIndex.TryGetValue(skillId, out var found) ? found : null;
        }

        public DungeonAlertBuffRule? FindAlertBuff(int buffId)
        {
            if (_alertBuffIndex == null)
            {
                _alertBuffIndex = new Dictionary<int, DungeonAlertBuffRule>();
                foreach (var rule in AlertBuffs)
                {
                    if (rule.BuffId != 0) _alertBuffIndex[rule.BuffId] = rule;
                }
            }
            return _alertBuffIndex.TryGetValue(buffId, out var found) ? found : null;
        }

        /// <summary>按技能 ID 找所属阶段的 BOSS 名；没配阶段规则或匹配不到时返回空串。</summary>
        public string FindPhaseBossName(int skillId)
        {
            if (skillId == 0 || BossPhases == null || BossPhases.Count == 0) return string.Empty;
            string sid = skillId.ToString();
            foreach (var phase in BossPhases)
            {
                if (phase == null || string.IsNullOrWhiteSpace(phase.BossName)) continue;
                if (phase.SkillIds != null && phase.SkillIds.Contains(skillId)) return phase.BossName;
                if (phase.SkillIdPrefixes == null) continue;
                foreach (var prefix in phase.SkillIdPrefixes)
                {
                    if (!string.IsNullOrWhiteSpace(prefix) && sid.StartsWith(prefix, StringComparison.Ordinal))
                        return phase.BossName;
                }
            }
            return string.Empty;
        }
    }

    /// <summary>旧版平铺方案文件 dungeon_profiles.json 的顶层结构（仅兼容读取，新副本按文件夹归类存放）。</summary>
    public sealed class DungeonProfileFile
    {
        public List<DungeonProfile> Profiles { get; set; } = new();
    }
}