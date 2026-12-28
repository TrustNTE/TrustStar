using System.Windows.Controls;
using TrustStar.ViewModels.Automation;

namespace TrustStar.Views.Pages.Automation
{
    public partial class RecordPage : UserControl
    {
        public RecordPage(RecordPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}