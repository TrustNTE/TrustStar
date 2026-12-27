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
    }
}