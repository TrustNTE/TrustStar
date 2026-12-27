using System.Windows.Controls;
using TrustStar.ViewModels.VersionActivity;

namespace TrustStar.Views.Pages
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