using System.Windows.Controls;
using TrustStar.ViewModels.AdventureIndex;

namespace TrustStar.Views.Pages
{
    public partial class AdventureIndexPage : UserControl
    {
        public AdventureIndexPage(AdventureIndexViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}
