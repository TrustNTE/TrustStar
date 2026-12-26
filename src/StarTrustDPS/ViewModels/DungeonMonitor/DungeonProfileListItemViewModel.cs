using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models.DungeonMonitor;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 「副本监控」页副本列表里的一张卡片（一个副本方案 = Dungeons\&lt;副本名&gt;\profile.json 一份，挂在某个赛季分类下）。
    /// 卡片头部显示副本名、BOSS/技能摘要、赛季徽标、标签和收藏/喜欢/启动停止按钮；展开后显示该副本自己的
    /// 敌人技能规则、告警 Buff 列表与实时快照；展开时回调父级把它设为当前监控方案。
    /// </summary>
    public sealed partial class DungeonProfileListItemViewModel : ObservableObject
    {
        private readonly Action<DungeonProfileListItemViewModel> _activate;
        private readonly IDungeonFavoriteStateService _favoriteState;
        private readonly ILogService _log;

        public DungeonProfile Profile { get; }

        /// <summary>所属赛季（S5 → S1）。</summary>
        public string SeasonId { get; }

        /// <summary>是否当前赛季（徽标用绿色高亮）。</summary>
        public bool IsCurrentSeason { get; }

        /// <summary>卡片标题：该副本在该赛季里的正式名（如「不稳定空间·蚀·巨塔遗迹」）。</summary>
        public string DungeonName { get; }

        /// <summary>玩法标签（不稳定空间 / 团队副本）。</summary>
        public string PlayTag { get; }

        /// <summary>profile 里的描述（展开区「敌人技能规则」下的说明文字）。</summary>
        public string Description { get; }

        /// <summary>卡片副标题（BOSS / 技能条数 / 告警 Buff 条数）。</summary>
        public string HeaderSubtitle { get; }

        /// <summary>卡片标签（玩法类型 / 敌人技能 N 条 / 告警 Buff N 条 / 团灭级 X）。</summary>
        public IReadOnlyList<string> Tags { get; }

        /// <summary>该副本的敌人技能规则（按危险级别从高到低）。</summary>
        public IReadOnlyList<DungeonSkillRule> SkillRules { get; }

        /// <summary>该副本的告警 Buff 规则（按危险级别从高到低）。</summary>
        public IReadOnlyList<DungeonAlertBuffRule> AlertBuffRules { get; }

        /// <summary>是否当前正在使用的监控方案。</summary>
        [ObservableProperty] private bool _isCurrent;

        /// <summary>是否正在监控（当前方案 + 遮罩开启）：是则卡片按钮显示红色「停止」，否则蓝色「启动」。</summary>
        [ObservableProperty] private bool _isMonitoring;

        public bool ShowStartButton => !IsMonitoring;
        public bool ShowStopButton => IsMonitoring;

        partial void OnIsMonitoringChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowStartButton));
            OnPropertyChanged(nameof(ShowStopButton));
        }

        /// <summary>卡片是否展开（双向绑定 CardExpander.IsExpanded）。</summary>
        [ObservableProperty] private bool _isExpanded;

        [ObservableProperty] private bool _isFavorited;
        [ObservableProperty] private bool _isLiked;

        public bool ShowFavoriteHollow => !IsFavorited;
        public bool ShowFavoriteFilled => IsFavorited;
        public bool ShowLikeHollow => !IsLiked;
        public bool ShowLikeFilled => IsLiked;

        partial void OnIsFavoritedChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowFavoriteHollow));
            OnPropertyChanged(nameof(ShowFavoriteFilled));
        }

        partial void OnIsLikedChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowLikeHollow));
            OnPropertyChanged(nameof(ShowLikeFilled));
        }

        public DungeonProfileListItemViewModel(
            DungeonProfile profile,
            DungeonSeasonInfo season,
            DungeonSeasonDungeon entry,
            IDungeonFavoriteStateService favoriteState,
            ILogService log,
            Action<DungeonProfileListItemViewModel> activate)
        {
            Profile = profile;
            _activate = activate;
            _favoriteState = favoriteState;
            _log = log;

            SeasonId = season?.Id ?? string.Empty;
            IsCurrentSeason = season?.IsCurrentSeason ?? false;
            PlayTag = (entry?.Tag ?? string.Empty).Trim();
            DungeonName = string.IsNullOrWhiteSpace(entry?.Name)
                ? (string.IsNullOrWhiteSpace(profile.DungeonName) ? profile.Name : profile.DungeonName)
                : entry!.Name;
            Description = profile.Description;

            var skills = new List<DungeonSkillRule>(profile.Skills);
            skills.Sort((a, b) => b.Severity != a.Severity ? b.Severity.CompareTo(a.Severity) : a.SkillId.CompareTo(b.SkillId));
            SkillRules = skills;

            var buffs = new List<DungeonAlertBuffRule>(profile.AlertBuffs);
            buffs.Sort((a, b) => b.Severity != a.Severity ? b.Severity.CompareTo(a.Severity) : a.BuffId.CompareTo(b.BuffId));
            AlertBuffRules = buffs;

            int deadlySkills = 0;
            foreach (var skill in skills)
            {
                if (skill.Severity == EnemySkillSeverity.Deadly) deadlySkills++;
            }
            int deadlyBuffs = 0;
            foreach (var buff in buffs)
            {
                if (buff.Severity == EnemySkillSeverity.Deadly) deadlyBuffs++;
            }

            string boss = string.IsNullOrWhiteSpace(profile.BossName) ? "BOSS：—" : $"BOSS：{profile.BossName}";
            HeaderSubtitle = $"{boss} · 敌人技能 {skills.Count} 条（团灭级 {deadlySkills}） · 告警 Buff {buffs.Count} 条（团灭级 {deadlyBuffs}）";

            var tags = new List<string>();
            if (PlayTag.Length > 0) tags.Add(PlayTag);
            tags.Add($"敌人技能 {skills.Count}");
            tags.Add($"告警 Buff {buffs.Count}");
            if (deadlySkills > 0) tags.Add($"团灭级 {deadlySkills}");
            Tags = tags;

            _favoriteState.StateChanged += OnFavoriteStateChanged;
            SyncFromFavoriteState();
        }

        private void OnFavoriteStateChanged(object? sender, EventArgs e) => SyncFromFavoriteState();

        /// <summary>与收藏/喜欢服务同步（卡片自己和父级 VM 重排列表时都会调用）。</summary>
        public void SyncFromFavoriteState()
        {
            IsFavorited = _favoriteState.IsFavorite(Profile.Id);
            IsLiked = _favoriteState.IsLiked(Profile.Id);
        }

        partial void OnIsExpandedChanged(bool value)
        {
            // 展开即视为选中这个副本：把它设为当前监控方案（技能匹配 / 语音素材都换成该副本的）
            if (value) _activate(this);
        }

        [RelayCommand]
        private void ToggleFavorite()
        {
            bool now = _favoriteState.ToggleFavorite(Profile.Id);
            _log.Log($"[副本监控] {(now ? "收藏" : "取消收藏")}：{DungeonName}（{Profile.Id}）");
        }

        [RelayCommand]
        private void ToggleLike()
        {
            bool now = _favoriteState.ToggleLike(Profile.Id);
            _log.Log($"[副本监控] {(now ? "喜欢" : "取消喜欢")}：{DungeonName}（{Profile.Id}）");
        }

        /// <summary>搜索框过滤用：副本名 / BOSS 名 / 方案名 / 技能名 / 技能ID / 玩法标签 任一命中即可（不区分大小写）。</summary>
        public bool Matches(string keyword)
        {
            if (string.IsNullOrWhiteSpace(keyword)) return true;
            if (Contains(DungeonName, keyword) || Contains(Profile.Name, keyword)
                || Contains(Profile.BossName, keyword) || Contains(Profile.Id, keyword)
                || Contains(PlayTag, keyword))
                return true;
            foreach (var skill in SkillRules)
            {
                if (Contains(skill.Name, keyword) || skill.SkillId.ToString().Contains(keyword, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        private static bool Contains(string? text, string keyword)
            => !string.IsNullOrEmpty(text) && text.Contains(keyword, StringComparison.OrdinalIgnoreCase);

        /// <summary>页面 VM 销毁时取消对收藏/喜欢状态的订阅。</summary>
        public void Detach()
        {
            _favoriteState.StateChanged -= OnFavoriteStateChanged;
        }
    }
}