using System.Windows;
using TrustStar.ViewModels.ChildSession;

namespace TrustStar.Views.ChildSession
{
    /// <summary>
    /// 桌面分身的环境诊断与修复窗口。
    /// 窗口只负责显示，检查和修复由视图模型调度到服务层；面板仅在用户主动打开时创建。
    /// </summary>
    public partial class ChildSessionDiagnosticsWindow : Wpf.Ui.Controls.FluentWindow
    {
        public ChildSessionDiagnosticsWindow(ChildSessionDiagnosticsWindowViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}