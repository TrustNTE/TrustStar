using System.Windows;
using System.Windows.Controls;
using TrustStar.ViewModels.DungeonMonitor;

namespace TrustStar.Views.Controls.DungeonMonitor
{
    /// <summary>队友列表遮罩视图：只显示玩家名 + 告警 Buff 名，名字颜色绑定 TeamMonitorRowViewModel 的 Brush。</summary>
    public partial class DungeonMonitorTeamOverlayView : UserControl
    {
        public DungeonMonitorTeamOverlayView(DungeonMonitorTeamOverlayViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }

        /// <summary>是否显示「ALT+左键拖动」提示：游戏内遮罩用 ALT 拖动；战斗监控台独立窗口按顶栏拖动，不显示该提示。</summary>
        public bool ShowDragHint
        {
            get => DragHintText.Visibility == Visibility.Visible;
            set => DragHintText.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}