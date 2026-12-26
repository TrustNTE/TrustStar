using System.Windows;
using StarTrustDPS.ViewModels;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>更新提示窗口。</summary>
    public partial class UpdateWindow : FluentWindow
    {
        public UpdateWindow(UpdateWindowViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            viewModel.CloseRequested += OnCloseRequested;
            viewModel.CloseApplicationRequested += OnCloseApplicationRequested;
        }

        private void OnCloseRequested(object? sender, EventArgs e)
        {
            if (sender is UpdateWindowViewModel vm)
            {
                DialogResult = vm.DialogResult;
            }
        }

        private void OnCloseApplicationRequested(object? sender, EventArgs e)
        {
            DialogResult = true;
            Application.Current.Shutdown();
        }
    }
}