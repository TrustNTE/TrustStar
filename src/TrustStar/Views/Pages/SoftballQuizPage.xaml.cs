using System.Windows.Controls;
using TrustStar.ViewModels;

namespace TrustStar.Views.Pages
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