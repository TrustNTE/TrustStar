using System.Windows.Controls;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Pages
{
    public partial class SoftballQuizPage : UserControl
    {
        public SoftballQuizPage(SoftballQuizViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}