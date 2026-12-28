using System.Windows.Controls;
using TrustStar.ViewModels.Toolbox;

namespace TrustStar.Views.Pages
{
    public partial class ToolboxPage : UserControl
    {
        public ToolboxPage(ToolboxPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}