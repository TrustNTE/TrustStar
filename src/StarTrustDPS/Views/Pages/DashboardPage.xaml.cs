using System.Windows.Controls;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Pages
{
    public partial class DashboardPage : UserControl
    {
        public DashboardPage(DashboardViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}