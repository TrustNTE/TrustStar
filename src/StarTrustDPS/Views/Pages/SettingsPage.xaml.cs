using System.Windows.Controls;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Pages
{
    public partial class SettingsPage : UserControl
    {
        public SettingsPage(SettingsViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}