using System.Windows.Controls;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Pages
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