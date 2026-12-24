using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Pages
{
    public partial class PlayerStatsPage : UserControl
    {
        private readonly PlayerStatsViewModel _viewModel;

        public PlayerStatsPage(PlayerStatsViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;
            PlayerList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnListScrollChanged));
        }

        /// <summary>
        /// 只在用户真正滚动（VerticalChange）且没有伴随行数布局变化（ExtentHeightChange）时追加下一批，
        /// 避免新行加入导致 Extent 增长后在同一位置连续触发、一次滑到底把 99+ 玩家全加载出来。
        /// </summary>
        private void OnListScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentHeight <= 0) return;
            // 只响应用户滚动（VerticalChange），忽略新行加入引起的纯布局 Extent 变化。
            if (Math.Abs(e.VerticalChange) < 0.5) return;
            bool nearBottom = e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 80;
            if (!nearBottom) return;

            int beforeCount = _viewModel.Rows.Count;
            double keepOffset = e.VerticalOffset;
            _viewModel.LoadMoreIfNeeded();
            if (_viewModel.Rows.Count == beforeCount || e.OriginalSource is not ScrollViewer viewer) return;

            // WPF ScrollViewer 在底部追加内容时会自动贴底，导致同一位置连续触发加载；
            // 这里把视口锚回加载前的位置，新一批 20 名出现在下方，由用户继续下滑/拖动滚动条再看。
            viewer.ScrollToVerticalOffset(keepOffset);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Math.Abs(viewer.VerticalOffset - keepOffset) > 1)
                    viewer.ScrollToVerticalOffset(keepOffset);
            }), DispatcherPriority.Loaded);
        }
    }
}