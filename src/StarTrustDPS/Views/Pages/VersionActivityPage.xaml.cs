using System.Windows.Controls;
using StarTrustDPS.ViewModels.VersionActivity;

namespace StarTrustDPS.Views.Pages
{
    public partial class VersionActivityPage : UserControl
    {
        public VersionActivityPage(VersionActivityPageViewModel viewModel)
        {
            DataContext = viewModel;
            InitializeComponent();
        }
    }
}