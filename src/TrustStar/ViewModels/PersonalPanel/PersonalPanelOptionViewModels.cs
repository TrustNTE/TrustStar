using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;

namespace TrustStar.ViewModels.PersonalPanel
{
    /// <summary>个人面板 · 职业选项（一个职业下挂两个流派）。</summary>
    public partial class PersonalPanelProfessionOptionViewModel : ObservableObject
    {
        public PersonalPanelProfessionOptionViewModel(int professionId, string professionName, IReadOnlyList<PersonalPanelSchoolOptionViewModel> schools)
        {
            ProfessionId = professionId;
            ProfessionName = professionName;
            Schools = schools;
        }

        public int ProfessionId { get; }
        public string ProfessionName { get; }
        public IReadOnlyList<PersonalPanelSchoolOptionViewModel> Schools { get; }

        [ObservableProperty]
        private bool _isSelected;
    }

    /// <summary>个人面板 · 流派选项。</summary>
    public partial class PersonalPanelSchoolOptionViewModel : ObservableObject
    {
        public PersonalPanelSchoolOptionViewModel(int professionId, string professionName, int schoolId, string schoolName)
        {
            ProfessionId = professionId;
            ProfessionName = professionName;
            SchoolId = schoolId;
            SchoolName = schoolName;
        }

        public int ProfessionId { get; }
        public string ProfessionName { get; }
        public int SchoolId { get; }
        public string SchoolName { get; }

        [ObservableProperty]
        private bool _isSelected;
    }

    /// <summary>个人面板 · 队友意志监控选择项（按意志聚合其所有队友增益/危险 Buff）。</summary>
    public partial class PersonalPanelTeamWillOptionViewModel : ObservableObject
    {
        public PersonalPanelTeamWillOptionViewModel(int willId, string name, string skillSummary, string buffSummary, string category, bool isDanger, IReadOnlyList<int> buffIds)
        {
            WillId = willId;
            Name = name;
            SkillSummary = skillSummary;
            BuffSummary = buffSummary;
            Category = category;
            IsDanger = isDanger;
            BuffIds = buffIds;
        }

        public int WillId { get; }
        public string Name { get; }
        public string SkillSummary { get; }
        public string BuffSummary { get; }
        public string Category { get; }
        public bool IsDanger { get; }
        public IReadOnlyList<int> BuffIds { get; }
        public string DetailText => string.IsNullOrWhiteSpace(BuffSummary)
            ? SkillSummary
            : (string.IsNullOrWhiteSpace(SkillSummary) ? BuffSummary : $"{SkillSummary} · {BuffSummary}");

        [ObservableProperty]
        private bool _isSelected = true;
    }

    /// <summary>个人面板 · 冷却监控选择项（候选来自实际抓包触发的冷却标记 Buff，可按 Buff 单独勾选）。</summary>
    public partial class PersonalPanelCooldownOptionViewModel : ObservableObject
    {
        public PersonalPanelCooldownOptionViewModel(CooldownBuffRule rule)
        {
            Rule = rule;
        }

        public CooldownBuffRule Rule { get; }
        public int BuffId => Rule.BuffId;
        public CooldownBuffCategory Category => Rule.Category;
        public string Name => Rule.DisplayName;
        public string CategoryText => Rule.CategoryText;
        public string DetailText => Rule.DetailText;

        [ObservableProperty]
        private bool _isSelected = true;
    }

    /// <summary>个人面板 · 关键触发监控选择项（候选来自 key_triggers.csv 的 BuffID 静态映射，可按项单独勾选）。</summary>
    public partial class PersonalPanelKeyTriggerOptionViewModel : ObservableObject
    {
        public PersonalPanelKeyTriggerOptionViewModel(KeyTriggerInfo info)
        {
            Info = info;
        }

        public KeyTriggerInfo Info { get; }
        public int BuffId => Info.BuffId;
        public string Name => Info.Name;
        public string Category => Info.Category;
        public string DetailText => $"{Info.Name}（{Info.DetailText}）";

        [ObservableProperty]
        private bool _isSelected = true;
    }

    /// <summary>个人面板 · 赛季刻痕选择项（S5 赛季刻痕 SeasonTalent：核心词条 + 普通 / 精炼词条）。</summary>
    public partial class PersonalPanelSeasonFactorViewModel : ObservableObject
    {
        public PersonalPanelSeasonFactorViewModel(SeasonTalentInfo info)
        {
            CoreId = info.CoreId;
            Name = info.Name;
            IconPath = info.IconPath;
            CoreDescription = info.CoreDescription;
            CoreIdText = $"核心 ID {info.CoreId}";

            int coreCount = info.Entries.Count(e => e.Category == "核心");
            int normalCount = info.Entries.Count(e => e.Category == "普通");
            int refineCount = info.Entries.Count(e => e.Category == "精炼");
            EntryCount = info.Entries.Count;
            EntryCountText = $"{EntryCount} 条词条 · 核心 {coreCount} / 普通 {normalCount} / 精炼 {refineCount}";
            EntryCountShortText = $"核心 {coreCount} · 普通 {normalCount} · 精炼 {refineCount}";

            Entries = BuildDisplayEntries(info.Entries);
        }

        public int CoreId { get; }
        public string Name { get; }
        public string? IconPath { get; }
        public string CoreDescription { get; }
        public string CoreIdText { get; }
        public int EntryCount { get; }
        public string EntryCountText { get; }

        /// <summary>刻痕卡片上的短计数（4 列卡片宽度有限，避免被裁剪）。</summary>
        public string EntryCountShortText { get; }

        /// <summary>详情面板展示的词条（不含核心词条；同名同描述的重复词条合并计数，如精炼 ×4）。</summary>
        public IReadOnlyList<PersonalPanelSeasonEntryViewModel> Entries { get; }

        /// <summary>是否为 0x15 抓包识别到的当前携带赛季刻痕（每个赛季只能携带一个）。</summary>
        [ObservableProperty]
        private bool _isEquipped;

        /// <summary>是否为当前在下方详情面板查看的刻痕。</summary>
        [ObservableProperty]
        private bool _isViewing;

        private static IReadOnlyList<PersonalPanelSeasonEntryViewModel> BuildDisplayEntries(IReadOnlyList<SeasonTalentEntryInfo> entries)
        {
            var result = new List<PersonalPanelSeasonEntryViewModel>();
            foreach (var entry in entries)
            {
                // 核心词条的效果已在详情头部单独展示，这里不重复列
                if (entry.Category == "核心") continue;

                var existing = result.LastOrDefault();
                if (existing != null
                    && existing.Category == entry.Category
                    && existing.Name == entry.Name
                    && existing.Description == entry.Description
                    && existing.IconPath == entry.IconPath
                    && existing.Note == entry.Note)
                {
                    existing.Count++;
                    continue;
                }
                result.Add(new PersonalPanelSeasonEntryViewModel(entry));
            }
            return result;
        }
    }

    /// <summary>个人面板 · 赛季刻痕的一条词条（展示用，同名同描述重复词条合并计数）。</summary>
    public sealed class PersonalPanelSeasonEntryViewModel
    {
        private const string MissingDescriptionText = "解包数据中没有该词条的描述文案";

        public PersonalPanelSeasonEntryViewModel(SeasonTalentEntryInfo entry)
        {
            EntryId = entry.EntryId;
            Name = entry.Name;
            Category = entry.Category;
            IconPath = entry.IconPath;
            IsDescriptionMissing = string.IsNullOrWhiteSpace(entry.Description);
            Description = IsDescriptionMissing ? MissingDescriptionText : entry.Description;
            Note = entry.Note;
            BuffIdText = entry.BuffId > 0 ? $"Buff {entry.BuffId}" : string.Empty;
            Count = 1;
        }

        public int EntryId { get; }
        public string Name { get; }
        public string Category { get; }
        public string Description { get; }
        public string? IconPath { get; }
        public string Note { get; }
        public string BuffIdText { get; }
        public bool IsDescriptionMissing { get; }
        public bool HasBuffId => BuffIdText.Length > 0;
        public bool HasNote => Note.Length > 0;

        /// <summary>同名同描述的重复词条数量（如 4 条通用精炼合并为 1 项）。</summary>
        public int Count { get; set; }

        public string DisplayName => Count > 1 ? $"{Name} ×{Count}" : Name;
    }
}
