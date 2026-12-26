using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Models.DungeonMonitor;

namespace StarTrustDPS.ViewModels.DungeonMonitor
{
    /// <summary>
    /// 队友列表遮罩的一行：只显示玩家名 + 告警 Buff 名；有告警（被敌方 Debuff 命中 / 被点名）时名字用告警色（默认红）+ 加粗 + 整行淡红底，
    /// 没中招的用默认色（默认白），一眼看出 debuff 上给了谁。
    /// </summary>
    public sealed partial class TeamMonitorRowViewModel : ObservableObject
    {
        private static readonly Brush NormalDotBrush = CreateFrozen(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));

        public string Uid { get; }

        [ObservableProperty] private string _name = string.Empty;
        [ObservableProperty] private string _alertText = string.Empty;
        [ObservableProperty] private bool _hasAlert;
        [ObservableProperty] private Brush _nameBrush = Brushes.White;
        [ObservableProperty] private Brush _alertBrush = Brushes.Red;
        [ObservableProperty] private Brush _dotBrush = NormalDotBrush;
        /// <summary>整行底色：中招的队友用告警色淡底，其余透明。</summary>
        [ObservableProperty] private Brush _rowBackground = Brushes.Transparent;
        /// <summary>玩家名粗细：中招加粗，默认常规。</summary>
        [ObservableProperty] private FontWeight _nameFontWeight = FontWeights.Normal;

        public TeamMonitorRowViewModel(TeamMonitorRowData data, Brush normalNameBrush, Brush alertNameBrush)
        {
            Uid = data.Uid;
            Apply(data, normalNameBrush, alertNameBrush);
        }

        public void Apply(TeamMonitorRowData data, Brush normalNameBrush, Brush alertNameBrush)
        {
            Name = data.Name;
            AlertText = data.AlertText;
            HasAlert = data.HasAlert;
            NameBrush = data.HasAlert ? alertNameBrush : normalNameBrush;
            AlertBrush = alertNameBrush;
            DotBrush = data.HasAlert ? alertNameBrush : NormalDotBrush;
            ApplyAlertVisual(data.HasAlert, alertNameBrush);
        }

        /// <summary>只换配色（设置页改颜色后立即生效），不改告警内容。</summary>
        public void ApplyBrushes(Brush normalNameBrush, Brush alertNameBrush)
        {
            NameBrush = HasAlert ? alertNameBrush : normalNameBrush;
            AlertBrush = alertNameBrush;
            DotBrush = HasAlert ? alertNameBrush : NormalDotBrush;
            ApplyAlertVisual(HasAlert, alertNameBrush);
        }

        private void ApplyAlertVisual(bool hasAlert, Brush alertNameBrush)
        {
            RowBackground = hasAlert ? BuildAlertRowBrush(alertNameBrush) : Brushes.Transparent;
            NameFontWeight = hasAlert ? FontWeights.Bold : FontWeights.Normal;
        }

        /// <summary>告警行底色 = 告警色（用户可自定义）加低透明度，跟着设置页颜色一起变。</summary>
        private static Brush BuildAlertRowBrush(Brush alertBrush)
        {
            if (alertBrush is SolidColorBrush scb)
            {
                Color c = scb.Color;
                return CreateFrozen(Color.FromArgb(0x40, c.R, c.G, c.B));
            }
            return Brushes.Transparent;
        }

        private static Brush CreateFrozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }
}