using TrustStar.Models;
using TrustStar.Models.BattleMonitor;

namespace TrustStar.Services.Interfaces
{
    /// <summary>技能名 / 职业 / 头像 / 流派等静态资源目录。</summary>
    public interface ICatalogService
    {
        string GetSkillName(int skillId);
        string GetSkillDescription(int skillId);
        string? GetProfessionName(int professionId);
        string? GetProfessionIcon(int professionId);

        /// <summary>玩家名前图标：协奏/狂音/愈合/惩击流用专属图标，其余流派回退到职业统一图标。</summary>
        string? GetSchoolIcon(int schoolId, int professionId);

        /// <summary>按玩家 UID 查头像文件路径；头像未提供时返回 null（界面用占位圆显示首字）。</summary>
        string? GetAvatarPath(string uid);

        /// <summary>按玩家 ID 查中文名（Assets\Data\玩家ID名字.csv，占位数据）。</summary>
        string? GetPlayerIdName(string id);

        /// <summary>天赋阶段配置 ID → 流派（TalentSchoolTable，Assets\Data\schools.json）。</summary>
        SchoolStageInfo? ResolveStage(int stageCfgId);

        /// <summary>BuffID → 可能所属流派列表（流派推荐天赋触发的 Buff，用于队友流派推断）。</summary>
        IReadOnlyList<int> GetSchoolsByBuff(int buffId);

        string? GetSchoolName(int schoolId);
        /// <summary>流派所属职业 ID；未知返回 0（用于校验 Buff 推断出的流派是否属于当前职业）。</summary>
        int GetSchoolProfessionId(int schoolId);

        /// <summary>流派的推荐天赋列表（含图标本地路径）。</summary>
        IReadOnlyList<SchoolTalentInfo> GetSchoolTalents(int schoolId);

        string? GetTalentIconPath(string iconFileName);

        /// <summary>Buff 全量元数据（Assets\Data\buff_table.csv）；未命中返回 null。</summary>
        BuffInfoData? GetBuffInfo(int buffId);

        /// <summary>Buff 监控页重点清单（Assets\Data\buff_watchlist.csv，按排序返回）。</summary>
        IReadOnlyList<BuffInfoData> GetWatchBuffs();

        /// <summary>战斗监控台遮罩用意志 Buff 规则（Assets\Data\BattleMonitor\will_buffs.csv）。</summary>
        IReadOnlyList<WillBuffRule> GetWillBuffRules();

        /// <summary>按 BuffID 查遮罩用意志 Buff 规则；未命中返回 null。</summary>
        WillBuffRule? GetWillBuffRule(int buffId);

        /// <summary>冷却监控规则（Assets\Data\BattleMonitor\cooldown_rules.csv）：技能CD / 天赋CD / 赛季天赋CD 的 BuffID 静态映射。</summary>
        IReadOnlyList<CooldownBuffRule> GetCooldownBuffRules();

        /// <summary>按 BuffID 查冷却监控规则；未命中返回 null。</summary>
        CooldownBuffRule? GetCooldownBuffRule(int buffId);

        /// <summary>关键触发监控静态映射（Assets\Data\BattleMonitor\key_triggers.csv）：8 项关键效果的 BuffID / 名称 / 分类 / 表内时长。</summary>
        IReadOnlyList<KeyTriggerInfo> GetKeyTriggers();

        /// <summary>赛季刻痕（SeasonTalent，Assets\Data\SeasonTalent\season_talents.json，S5 八刻痕 121 条词条）。</summary>
        IReadOnlyList<SeasonTalentInfo> GetSeasonTalents();

        /// <summary>按词条 / 树节点 ID 查 S5 赛季刻痕词条（心相仪普通节点命名用）；未命中返回 null。</summary>
        SeasonTalentEntryInfo? GetSeasonTalentEntry(int entryId);

        /// <summary>赛季刻痕遮罩追踪分支（Assets\Data\SeasonTalent\season_mark_monitors.csv，8 个刻痕的核心层数/触发/冷却节点）。</summary>
        IReadOnlyList<SeasonMarkMonitorInfo> GetSeasonMarkMonitors();

        /// <summary>按技能 ID 查意志（奥义 / 绝技 / 联动）资料；未命中返回 null。</summary>
        WillSkillInfo? GetWillSkill(int skillId);

        /// <summary>按意志技能 ID 查图标本地路径（will_icons.json 的战斗幻想道具图标，缺失时回退技能预览图）；未命中返回 null。</summary>
        string? GetWillIconPath(int skillId);

        /// <summary>按节点 ID 查天赋树节点资料；未命中返回 null。</summary>
        TalentNodeInfo? GetTalentNode(int nodeId);

        /// <summary>按模板 ID 查心相仪投影模板资料；未命中返回 null。</summary>
        HeartTemplateInfo? GetHeartTemplate(int templateId);

        /// <summary>心相仪线名称（800522 祈愿/巡游、800523 破妄）；未命中返回 null。</summary>
        string? GetHeartLineName(int seasonId, int lineId);

        /// <summary>赛季名称（如 5 → 远星巡游）；未命中返回 null。</summary>
        string? GetSeasonName(int seasonId);

        int BuffTableCount { get; }
    }
}