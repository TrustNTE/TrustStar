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
        private readonly ChildSessionDiagnosticsWindowViewModel _viewModel;

        public ChildSessionDiagnosticsWindow(ChildSessionDiagnosticsWindowViewModel viewModel)
        {
            _viewModel = viewModel;
            InitializeComponent();
            DataContext = viewModel;
        }

        protected override void OnClosed(EventArgs e)
        {
            // 关闭窗口时取消仍在等待 termsrv 校验/确认框的异步循环，避免已关闭窗口的 VM 被任务长期持有。
            _viewModel.Dispose();
            base.OnClosed(e);
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
    }
}