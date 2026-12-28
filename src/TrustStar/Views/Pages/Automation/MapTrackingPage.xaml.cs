using System.Windows.Controls;
using TrustStar.ViewModels.Automation;

namespace TrustStar.Views.Pages.Automation
{
    public partial class MapTrackingPage : UserControl
    {
        public MapTrackingPage(MapTrackingPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}