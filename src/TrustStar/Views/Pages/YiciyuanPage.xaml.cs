using System.Windows.Controls;
using TrustStar.ViewModels.Yiciyuan;

namespace TrustStar.Views.Pages
{
    public partial class YiciyuanPage : UserControl
    {
        public YiciyuanPage(YiciyuanViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}