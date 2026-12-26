using System.Windows.Controls;
using StarTrustDPS.ViewModels.DungeonMonitor;

namespace StarTrustDPS.Views.Controls.DungeonMonitor
{
    /// <summary>敌人技能倒计时遮罩视图：内容全部绑定 DungeonMonitorEnemyOverlayViewModel，点击穿透与 ALT 拖动由 DraggableOverlayWindow 负责。</summary>
    public partial class DungeonMonitorEnemyOverlayView : UserControl
    {
        public DungeonMonitorEnemyOverlayView(DungeonMonitorEnemyOverlayViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}