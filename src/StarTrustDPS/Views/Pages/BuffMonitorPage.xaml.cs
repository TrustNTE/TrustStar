using System.Windows.Controls;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Pages
{
    public partial class BuffMonitorPage : UserControl
    {
        public BuffMonitorPage(BuffMonitorViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}