using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 智能播报模式里的一个副本选项卡：头部显示副本名 / 敌人名 / 已勾选数量，展开后是该副本的播报内容勾选列表。
    /// 播报内容 = 开启了播报（Announce=true）或已配置语音素材的技能规则 + 全部告警 Buff；默认全部勾选。
    /// </summary>
    public sealed partial class SmartBroadcastDungeonViewModel : ObservableObject
    {
        private readonly IDungeonBroadcastSettingsService _settings;
        private readonly Action<SmartBroadcastDungeonViewModel, BroadcastItemViewModel, bool>? _onItemToggled;

        public DungeonProfile Profile { get; }
        public string DungeonName { get; }
        public string BossName { get; }
        public string SeasonId { get; }
        public bool IsCurrentSeason { get; }

        public ObservableCollection<BroadcastItemViewModel> Items { get; } = new();

        public bool HasItems => Items.Count > 0;
        public string EmptyHint => HasItems ? string.Empty : "该副本暂无可勾选的播报内容（没有开启播报的技能或告警 Buff）。";

        [ObservableProperty] private bool _isRecognized;
        [ObservableProperty] private bool _isExpanded;
        [ObservableProperty] private string _checkedSummaryText = string.Empty;

        public string HeaderSubtitle
        {
            get
            {
                string boss = string.IsNullOrWhiteSpace(BossName) ? "敌人：—" : $"敌人：{BossName}";
                return $"{boss} · {CheckedSummaryText}";
            }
        }

        public SmartBroadcastDungeonViewModel(
            DungeonProfile profile,
            string dungeonName,
            string seasonId,
            bool isCurrentSeason,
            IDungeonBroadcastSettingsService settings,
            ILogService log,
            Action<SmartBroadcastDungeonViewModel, BroadcastItemViewModel, bool>? onItemToggled = null)
        {
            Profile = profile;
            DungeonName = dungeonName;
            SeasonId = seasonId;
            IsCurrentSeason = isCurrentSeason;
            BossName = profile.BossName;
            _settings = settings;
            _onItemToggled = onItemToggled;

            BuildItems(profile, log);
            UpdateCheckedSummary();
        }

        private void BuildItems(DungeonProfile profile, ILogService log)
        {
            var skills = new List<DungeonSkillRule>(profile.Skills);
            skills.Sort((a, b) => b.Severity != a.Severity ? b.Severity.CompareTo(a.Severity) : a.SkillId.CompareTo(b.SkillId));
            foreach (var skill in skills)
            {
                if (!skill.Announce && string.IsNullOrWhiteSpace(skill.VoiceClip)) continue;
                string key = $"skill:{skill.SkillId}";
                string title = string.IsNullOrWhiteSpace(skill.Name) ? $"技能 {skill.SkillId}" : skill.Name;
                string detail = string.IsNullOrWhiteSpace(skill.Advice) ? $"技能 ID {skill.SkillId} · 播报技能名" : skill.Advice;
                string clip = !string.IsNullOrWhiteSpace(skill.VoiceClip) ? skill.VoiceClip : profile.GenericWarnClip;
                Items.Add(new BroadcastItemViewModel(
                    key,
                    "技能",
                    title,
                    detail,
                    skill.Severity,
                    DescribeVoice(profile.Id, clip, log),
                    _settings.IsEnabled(profile.Id, key),
                    OnItemToggled));
            }

            var buffs = new List<DungeonAlertBuffRule>(profile.AlertBuffs);
            buffs.Sort((a, b) => b.Severity != a.Severity ? b.Severity.CompareTo(a.Severity) : a.BuffId.CompareTo(b.BuffId));
            foreach (var buff in buffs)
            {
                string key = $"buff:{buff.BuffId}";
                string title = string.IsNullOrWhiteSpace(buff.Name) ? $"Buff {buff.BuffId}" : buff.Name;
                string clip = !string.IsNullOrWhiteSpace(buff.VoiceClip) ? buff.VoiceClip : profile.TeamAlertClip;
                Items.Add(new BroadcastItemViewModel(
                    key,
                    "告警",
                    title,
                    $"队友中了该 Buff 时播报（Buff ID {buff.BuffId}）",
                    buff.Severity,
                    DescribeVoice(profile.Id, clip, log),
                    _settings.IsEnabled(profile.Id, key),
                    OnItemToggled));
            }
        }

        private static string DescribeVoice(string profileId, string clipKey, ILogService log)
        {
            try
            {
                string? path = DungeonProfileStore.FindVoiceClip(profileId, clipKey);
                return path != null ? $"豆包音色 · {Path.GetFileName(path)}" : "系统 TTS 兜底";
            }
            catch (Exception ex)
            {
                log.LogDebug($"[DUNGEON-SMART] 查询语音素材失败：{profileId}/{clipKey}：{ex.Message}");
                return "系统 TTS 兜底";
            }
        }

        private void OnItemToggled(BroadcastItemViewModel item, bool value)
        {
            _settings.SetEnabled(Profile.Id, item.ItemKey, value);
            UpdateCheckedSummary();
            _onItemToggled?.Invoke(this, item, value);
        }

        public void UpdateCheckedSummary()
        {
            int checkedCount = 0;
            foreach (var item in Items)
            {
                if (item.IsChecked) checkedCount++;
            }
            CheckedSummaryText = $"已勾选 {checkedCount}/{Items.Count} 项";
            OnPropertyChanged(nameof(HeaderSubtitle));
        }

        /// <summary>刷新全部条目的勾选显示（外部状态变化时用；不会触发保存）。</summary>
        public void ReloadChecks()
        {
            foreach (var item in Items) item.Initialize(_settings.IsEnabled(Profile.Id, item.ItemKey));
            UpdateCheckedSummary();
        }
    }
}