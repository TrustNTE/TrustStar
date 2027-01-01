using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models.BattleMonitor;

namespace TrustStar.ViewModels.PersonalPanel
{
    /// <summary>人物属性遮罩的一行：名称 + 抓包值 + 解包图标（按属性着色）。</summary>
    public partial class BattleAttributeOverlayRowViewModel : ObservableObject
    {
        public BattleAttributeOverlayRowViewModel(string name, string value, string? iconPath = null, string colorHex = "#FFD54F")
        {
            Name = name;
            _value = value;
            IconPath = iconPath ?? string.Empty;
            HasIcon = !string.IsNullOrWhiteSpace(IconPath);
            IconBrush = CreateBrush(colorHex);
        }

        public string Name { get; }

        public string IconPath { get; }

        public bool HasIcon { get; }

        public Brush IconBrush { get; }

        [ObservableProperty]
        private string _value;

        private static Brush CreateBrush(string colorHex)
        {
            try
            {
                Color color = (Color)ColorConverter.ConvertFromString(colorHex);
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
            catch
            {
                var fallback = new SolidColorBrush(Color.FromRgb(0xFF, 0xD5, 0x4F));
                fallback.Freeze();
                return fallback;
            }
        }
    }

    /// <summary>增幅意志遮罩的一行（倒计时进度条随 100ms UI 定时器更新）。</summary>
    public partial class WillBuffOverlayRowViewModel : ObservableObject
    {
        public WillBuffOverlayRowViewModel(WillBuffOverlayRowData data)
        {
            Key = data.Key;
            PlayerUid = data.PlayerUid;
            PlayerName = data.PlayerName;
            IconPath = data.IconPath;
            Title = data.Title;
            Subtitle = data.Subtitle;
            Role = data.Role;
            IsCooldownGate = data.IsCooldownGate;
            IsDanger = data.IsDanger;
            AlertText = data.AlertText;
            HasAlertText = !string.IsNullOrWhiteSpace(data.AlertText);
            HasIcon = !string.IsNullOrWhiteSpace(data.IconPath);
            TierBadge = WillTierFormatter.DisplayBadge(data.Tier);
            HasKnownTier = WillTierFormatter.Normalize(data.Tier).HasValue;
            Apply(data);
        }

        public string Key { get; }
        public string PlayerUid { get; }
        public string PlayerName { get; }
        public string IconPath { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public string Role { get; }
        public bool IsCooldownGate { get; }
        public bool IsDanger { get; }
        public string AlertText { get; }
        public bool HasAlertText { get; }
        public bool HasIcon { get; }
        public string TierBadge { get; }
        public bool HasKnownTier { get; }

        [ObservableProperty]
        private string _remainingText = string.Empty;

        [ObservableProperty]
        private string _remainingSecondsText = string.Empty;

        [ObservableProperty]
        private double _progress;

        [ObservableProperty]
        private bool _hasDuration;

        public void Apply(WillBuffOverlayRowData data)
        {
            HasDuration = data.HasDuration;
            Progress = data.Progress;
            RemainingText = data.HasDuration
                ? $"{data.RemainingSeconds:0.0}s"
                : $"已持续 {data.ElapsedSeconds:0.0}s";
        }
    }

    public sealed class AllyWillTagViewModel
    {
        public AllyWillTagViewModel(AllyWillTagData data)
        {
            Text = data.Text;
            IsDanger = data.IsDanger;
            IsCooldownGate = data.IsCooldownGate;
        }

        public string Text { get; }
        public bool IsDanger { get; }
        public bool IsCooldownGate { get; }
    }

    /// <summary>队友意志监控的一行队友（标签来自抓包中该玩家当前生效的意志 Buff）。</summary>
    public sealed class AllyWillOverlayRowViewModel
    {
        public AllyWillOverlayRowViewModel(AllyWillOverlayRowData data)
        {
            Key = data.Key;
            PlayerName = data.PlayerName;
            ProfessionText = data.ProfessionText;
            IsDanger = data.IsDanger;
            DangerText = data.DangerText;
            Signature = data.Signature;
            Tags = data.Tags.Select(t => new AllyWillTagViewModel(t)).ToArray();
            HasTags = Tags.Count > 0;
            HasDanger = IsDanger;
        }

        public string Key { get; }
        public string PlayerName { get; }
        public string ProfessionText { get; }
        public bool IsDanger { get; }
        public string DangerText { get; }
        public string Signature { get; }
        public IReadOnlyList<AllyWillTagViewModel> Tags { get; }
        public bool HasTags { get; }
        public bool HasDanger { get; }
    }

    /// <summary>冷却监控遮罩的一行（倒计时进度条与文案由 150ms UI 定时器更新）。</summary>
    public partial class CooldownOverlayRowViewModel : ObservableObject
    {
        public CooldownOverlayRowViewModel(CooldownOverlayRowData data)
        {
            Key = data.Key;
            BuffId = data.BuffId;
            Category = data.Category;
            Title = data.Title;
            Subtitle = data.Subtitle;
            AccentBrush = CreateAccentBrush(data.Category);
            Apply(data);
        }

        public string Key { get; }
        public int BuffId { get; }
        public CooldownBuffCategory Category { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public Brush AccentBrush { get; }

        [ObservableProperty]
        private string _timeText = string.Empty;

        [ObservableProperty]
        private double _progress;

        [ObservableProperty]
        private bool _hasCountdown;

        public void Apply(CooldownOverlayRowData data)
        {
            HasCountdown = data.HasCountdown;
            Progress = data.Progress;
            if (!data.HasCountdown)
                TimeText = $"已持续 {data.ElapsedSeconds:0.0}s";
            else if (data.RemainingSeconds > 0.05)
                TimeText = $"{data.RemainingSeconds:0.0}s";
            else
                TimeText = "即将就绪";
        }

        private static Brush CreateAccentBrush(CooldownBuffCategory category)
        {
            Color color = category switch
            {
                CooldownBuffCategory.Talent => Color.FromRgb(0xFF, 0xC8, 0x57),
                CooldownBuffCategory.Season => Color.FromRgb(0xC7, 0x92, 0xEA),
                _ => Color.FromRgb(0x60, 0xCD, 0xFF),
            };
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    /// <summary>赛季刻痕遮罩的一个刻痕块（层数 / 触发 / 掉层高亮由 150ms UI 定时器更新）。</summary>
    public partial class SeasonMarkOverlayRowViewModel : ObservableObject
    {
        public SeasonMarkOverlayRowViewModel(SeasonMarkOverlayRowData data)
        {
            Key = data.Key;
            CoreId = data.CoreId;
            Name = data.Name;
            IconPath = data.IconPath;
            HasIcon = !string.IsNullOrWhiteSpace(data.IconPath);
            Apply(data);
        }

        public string Key { get; }
        public int CoreId { get; }
        public string Name { get; }
        public string IconPath { get; }
        public bool HasIcon { get; }

        [ObservableProperty]
        private string _detailText = string.Empty;

        [ObservableProperty]
        private string _stackText = string.Empty;

        [ObservableProperty]
        private bool _hasStack;

        [ObservableProperty]
        private bool _hasDetail;

        [ObservableProperty]
        private string _alertText = string.Empty;

        [ObservableProperty]
        private bool _isAlert;

        [ObservableProperty]
        private bool _isFlashing;

        [ObservableProperty]
        private bool _isActive;

        public void Apply(SeasonMarkOverlayRowData data)
        {
            if (!string.Equals(DetailText, data.DetailText, StringComparison.Ordinal)) DetailText = data.DetailText;
            if (HasDetail != data.HasDetail) HasDetail = data.HasDetail;
            if (!string.Equals(StackText, data.StackText, StringComparison.Ordinal)) StackText = data.StackText;
            if (HasStack != data.HasStack) HasStack = data.HasStack;
            if (!string.Equals(AlertText, data.AlertText, StringComparison.Ordinal)) AlertText = data.AlertText;
            if (IsAlert != data.IsAlert) IsAlert = data.IsAlert;
            if (IsFlashing != data.IsFlashing) IsFlashing = data.IsFlashing;
            if (IsActive != data.IsActive) IsActive = data.IsActive;
        }
    }

    /// <summary>关键触发监控遮罩的一行：名称 + 已触发/未触发（倒计时）状态，触发时高亮 1.5 秒。</summary>
    public partial class KeyTriggerOverlayRowViewModel : ObservableObject
    {
        public KeyTriggerOverlayRowViewModel(KeyTriggerOverlayRowData data)
        {
            Key = data.Key;
            BuffId = data.BuffId;
            Name = data.Name;
            AccentBrush = CreateAccentBrush(data.Category);
            Apply(data);
        }

        public string Key { get; }
        public int BuffId { get; }
        public string Name { get; }
        public Brush AccentBrush { get; }

        [ObservableProperty]
        private string _stateText = "未触发";

        [ObservableProperty]
        private bool _isActive;

        [ObservableProperty]
        private bool _isFlashing;

        public void Apply(KeyTriggerOverlayRowData data)
        {
            if (!string.Equals(StateText, data.StateText, StringComparison.Ordinal)) StateText = data.StateText;
            if (IsActive != data.IsActive) IsActive = data.IsActive;
            if (IsFlashing != data.IsFlashing) IsFlashing = data.IsFlashing;
        }

        private static Brush CreateAccentBrush(string category)
        {
            Color color = category switch
            {
                "负面" => Color.FromRgb(0xFF, 0x6B, 0x6B),
                "模组" => Color.FromRgb(0x7E, 0xE0, 0xB8),
                "意志" => Color.FromRgb(0xFF, 0xC8, 0x57),
                _ => Color.FromRgb(0x60, 0xCD, 0xFF),
            };
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}
