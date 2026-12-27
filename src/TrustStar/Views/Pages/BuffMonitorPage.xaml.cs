using System.Windows.Controls;
using TrustStar.ViewModels;

namespace TrustStar.Views.Pages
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