using System.Windows.Controls;
using TrustStar.ViewModels;

namespace TrustStar.Views.Pages
{
    public partial class RealtimeTriggerPage : UserControl
    {
        public RealtimeTriggerPage(RealtimeTriggerViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}