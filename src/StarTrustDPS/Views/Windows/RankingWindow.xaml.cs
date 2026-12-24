using System.Windows;
using System.Windows.Documents;
using StarTrustDPS.ViewModels;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>
    /// 独立伤害排行弹窗：表头 + 虚拟化表格（序号/玩家姓名/UID/职业/流派/巡游强度/能力评分/总伤害/秒伤）。
    /// 字体统一从 ContentRoot 继承，按窗口宽度缩放；点击玩家姓名打开独立详细伤害窗口。
    /// </summary>
    public partial class RankingWindow : FluentWindow
    {
        private const double DesignWidth = 1180d;
        private const double BaseFontSize = 14d;
        private const double MinFontSize = 10.5d;
        private const double MaxFontSize = 20d;

        private readonly RankingViewModel _viewModel;

        public RankingWindow(RankingViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            UpdateFontScale();
            _viewModel.SetWindowActive(true);
        }

        private void OnWindowClosed(object? sender, EventArgs e) => _viewModel.SetWindowActive(false);

        private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFontScale();

        /// <summary>窗口自由拖动缩放时，表头与所有行统一按窗口宽度缩放字号。</summary>
        private void UpdateFontScale()
        {
            if (ContentRoot == null || RankingGrid == null || RefreshIcon == null) return;
            double width = ActualWidth > 0 ? ActualWidth : Width;
            double fontSize = Math.Clamp(BaseFontSize * width / DesignWidth, MinFontSize, MaxFontSize);
            TextElement.SetFontSize(ContentRoot, fontSize);
            // DataGrid 默认样式会固定自身字号，表头/单元格/姓名按钮统一从 DataGrid 继承缩放后的字号。
            RankingGrid.FontSize = fontSize;
            RefreshIcon.FontSize = fontSize * 1.15;
        }
    }
}