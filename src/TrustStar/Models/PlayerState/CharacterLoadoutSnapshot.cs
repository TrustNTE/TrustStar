using System;
using System.Collections.Generic;

namespace TrustStar.Models.PlayerState
{
    /// <summary>技能栏槽位（0x15 CharSerialize.Slot）：槽位 ID + 技能 ID。</summary>
    public sealed class LoadoutSkillSlot
    {
        public int SlotId { get; init; }
        public int SkillId { get; init; }
    }

    /// <summary>职业技能 / 意志技能的成长信息（ProfessionSkillInfo）。</summary>
    public sealed class LoadoutSkillProgress
    {
        public int SkillId { get; init; }
        public int Level { get; init; }
        public int RemodelLevel { get; init; }
        public int CurSkinId { get; init; }
    }

    /// <summary>已拥有的意志（aoyiSkillInfoMap 条目）。</summary>
    public sealed class LoadoutWillSkill
    {
        public int SkillId { get; init; }
        public int Level { get; init; }
        public int RemodelLevel { get; init; }
    }

    /// <summary>心相仪普通节点：节点 ID + 当前激活等级。</summary>
    public sealed class LoadoutHeartNormalNode
    {
        public int NodeId { get; init; }
        public int ActiveLevel { get; init; }
    }

    /// <summary>心相仪中级节点：节点 ID + 幻象因子道具 ID / UUID。</summary>
    public sealed class LoadoutHeartMiddleNode
    {
        public int NodeId { get; init; }
        public int ItemId { get; init; }
        public long FactorUuid { get; init; }
    }

    /// <summary>心相仪大型节点（心相刻印）：槽位 + 幻象技能 ID。</summary>
    public sealed class LoadoutHeartBigNode
    {
        public int Slot { get; init; }
        public int FantasyId { get; init; }
    }

    /// <summary>
    /// 心相仪投影（CultivateLineSubTypeData）：key 为模板 ID（SeasonTalentTemplateTable，如 S5 刻痕模板 21 激励圣咏）。
    /// </summary>
    public sealed class LoadoutHeartTemplate
    {
        public int TemplateId { get; init; }
        public bool IsActive { get; init; }
        public int ActivateEffectScore { get; init; }
        public IReadOnlyList<int> AreaList { get; init; } = Array.Empty<int>();
        public IReadOnlyList<LoadoutHeartNormalNode> NormalNodes { get; init; } = Array.Empty<LoadoutHeartNormalNode>();
        public IReadOnlyList<LoadoutHeartMiddleNode> MiddleNodes { get; init; } = Array.Empty<LoadoutHeartMiddleNode>();
        public IReadOnlyList<LoadoutHeartBigNode> BigNodes { get; init; } = Array.Empty<LoadoutHeartBigNode>();
    }

    /// <summary>一条心相仪线（CultivateLineData），如 800522 祈愿/巡游心相仪、800523 破妄心相仪。</summary>
    public sealed class LoadoutHeartLine
    {
        public int LineId { get; init; }
        /// <summary>当前方案编号；0 表示服务器本次未下发（容器默认值）。</summary>
        public int CurrentSchemeId { get; init; }
        public IReadOnlyList<LoadoutHeartTemplate> Templates { get; init; } = Array.Empty<LoadoutHeartTemplate>();
    }

    /// <summary>单个赛季的心相仪养成数据（SeasonCultivateLineData.seasonCultivateLineMap 的一个 key）。</summary>
    public sealed class LoadoutSeason
    {
        public int SeasonId { get; init; }
        public IReadOnlyList<LoadoutHeartLine> Lines { get; init; } = Array.Empty<LoadoutHeartLine>();
    }

    /// <summary>装备映痕条目（EquipList.equipSeasonTalentEntries，字段 12.7，当前快照样本未下发）。</summary>
    public sealed class LoadoutEquipTalentEntry
    {
        public int SlotAttrId { get; init; }
        public int EntryId { get; init; }
        public long StoredEntryUid { get; init; }
    }

    /// <summary>
    /// 角色自身配置快照（0x15 SyncContainerData 的 CharSerialize）：
    /// 意志（奥义/绝技槽 + 已拥有意志池）、技能栏、天赋、心相仪（赛季刻痕养成）与映痕。
    /// 在抓包线程生成并发布，订阅方不要修改集合内容。
    /// </summary>
    public sealed class CharacterLoadoutSnapshot
    {
        public static CharacterLoadoutSnapshot Empty { get; } = new()
        {
            UpdatedAt = DateTimeOffset.Now,
            SkillProgress = new Dictionary<int, LoadoutSkillProgress>(),
        };

        public long CharId { get; init; }
        public int ProfessionId { get; init; }
        public int TotalTalentPoints { get; init; }
        public int UsedTalentPoints { get; init; }
        public int TalentStageCfgId { get; init; }
        public DateTimeOffset UpdatedAt { get; init; }

        /// <summary>技能栏槽位（CharSerialize.Slot，field 55）；按槽位 ID 升序保存。</summary>
        public IReadOnlyList<LoadoutSkillSlot> Slots { get; init; } = Array.Empty<LoadoutSkillSlot>();

        /// <summary>技能成长信息（职业技能 + 意志池技能合并），key 为技能 ID。</summary>
        public IReadOnlyDictionary<int, LoadoutSkillProgress> SkillProgress { get; init; } = new Dictionary<int, LoadoutSkillProgress>();

        /// <summary>已拥有意志池（aoyiSkillInfoMap）；当前装备槽位见 Slots 的 7 / 8 槽。</summary>
        public IReadOnlyList<LoadoutWillSkill> OwnedWills { get; init; } = Array.Empty<LoadoutWillSkill>();

        /// <summary>已点天赋节点（ProfessionTalentInfo.usedTalentNodeIds）。</summary>
        public IReadOnlyList<int> TalentNodeIds { get; init; } = Array.Empty<int>();

        /// <summary>心相仪各赛季养成数据（SeasonCultivateLineData）。</summary>
        public IReadOnlyList<LoadoutSeason> Seasons { get; init; } = Array.Empty<LoadoutSeason>();

        /// <summary>装备映痕条目；HasEquipTalentEntryField 为 false 时表示本次快照未携带字段 12.7。</summary>
        public IReadOnlyList<LoadoutEquipTalentEntry> EquipTalentEntries { get; init; } = Array.Empty<LoadoutEquipTalentEntry>();
        public bool HasEquipTalentEntryField { get; init; }

        public bool HasData =>
            CharId != 0 || ProfessionId != 0 || Slots.Count > 0 || SkillProgress.Count > 0
            || OwnedWills.Count > 0 || TalentNodeIds.Count > 0 || Seasons.Count > 0 || HasEquipTalentEntryField;
    }
}
