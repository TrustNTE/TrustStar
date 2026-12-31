using System.Windows;
using TrustStar.ViewModels.PersonalPanel;
using TrustStar.Views.Controls.DungeonMonitor;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows
{
    /// <summary>
    /// 「战斗监控台」独立窗口：由工具箱「战斗监控台」卡片直接打开，
    /// 承载信息面板（人物属性 / 职业流派）、技能监控（0x15 角色配置：意志 / 技能栏 / 天赋 / 巡游心相仪）、
    /// 赛季因子监控、副本监控（队友列表 / 敌人技能倒计时）五个分区。
    /// </summary>
    public partial class PersonalPanelWindow : FluentWindow
    {
        private readonly PersonalPanelViewModel _viewModel;

        public PersonalPanelWindow(PersonalPanelViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;

            // 副本监控分区：复用副本监控的两张遮罩卡片（同一份共享 VM，随副本监控定时刷新）
            TeamMonitorHost.Content = new DungeonMonitorTeamOverlayView(viewModel.TeamOverlay) { ShowDragHint = false };
            EnemyMonitorHost.Content = new DungeonMonitorEnemyOverlayView(viewModel.EnemyOverlay);

            Closed += (_, _) => _viewModel.Dispose();
        }
    }
}
