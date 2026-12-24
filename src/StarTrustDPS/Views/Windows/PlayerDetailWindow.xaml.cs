using StarTrustDPS.ViewModels;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    public partial class PlayerDetailWindow : FluentWindow
    {
        public PlayerDetailWindow(PlayerDetailViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            Closed += (_, _) => viewModel.Dispose();
        }
    }
}