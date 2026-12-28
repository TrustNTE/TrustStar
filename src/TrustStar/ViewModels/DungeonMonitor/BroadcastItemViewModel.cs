using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models.DungeonMonitor;

namespace TrustStar.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 智能播报模式里的一条可勾选播报内容（某个技能规则或某个队友告警 Buff）。
    /// 勾选状态按副本持久化；初始化赋值不触发保存，只有用户操作才回调写入。
    /// </summary>
    public sealed partial class BroadcastItemViewModel : ObservableObject
    {
        private readonly Action<BroadcastItemViewModel, bool> _onToggled;
        private bool _initializing;

        /// <summary>播报条目键：skill:{SkillId} / buff:{BuffId}，与 DungeonMonitorVoiceCue.ItemKey 对应。</summary>
        public string ItemKey { get; }

        /// <summary>条目类型文字：技能 / 告警。</summary>
        public string KindText { get; }

        /// <summary>显示名（技能名或 Buff 名）。</summary>
        public string Title { get; }

        /// <summary>播报说明 / 应对提示。</summary>
        public string Detail { get; }

        public EnemySkillSeverity Severity { get; }

        /// <summary>实际使用的音源说明（豆包音色 xxx.wav / 系统 TTS 兜底）。</summary>
        public string VoiceHint { get; }

        [ObservableProperty] private bool _isChecked = true;

        public BroadcastItemViewModel(
            string itemKey,
            string kindText,
            string title,
            string detail,
            EnemySkillSeverity severity,
            string voiceHint,
            bool isChecked,
            Action<BroadcastItemViewModel, bool> onToggled)
        {
            ItemKey = itemKey;
            KindText = kindText;
            Title = title;
            Detail = detail;
            Severity = severity;
            VoiceHint = voiceHint;
            _onToggled = onToggled;
            Initialize(isChecked);
        }

        public void Initialize(bool isChecked)
        {
            _initializing = true;
            try { IsChecked = isChecked; }
            finally { _initializing = false; }
        }

        partial void OnIsCheckedChanged(bool value)
        {
            if (_initializing) return;
            _onToggled(this, value);
        }
    }
}