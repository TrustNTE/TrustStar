using System.Windows.Controls;
using StarTrustDPS.ViewModels.DungeonMonitor;

namespace StarTrustDPS.Views.Pages
{
    /// <summary>「副本监控」标签页：运行状态/开关、副本方案与技能规则、敌人技能倒计时与队友列表实时快照。</summary>
    public partial class DungeonMonitorPage : UserControl
    {
        public DungeonMonitorPage(DungeonMonitorViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}