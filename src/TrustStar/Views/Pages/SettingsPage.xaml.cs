using System.Windows.Controls;
using TrustStar.ViewModels;

namespace TrustStar.Views.Pages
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