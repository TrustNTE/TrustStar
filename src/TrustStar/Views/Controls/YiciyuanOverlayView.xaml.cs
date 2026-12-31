using System.Windows.Controls;
using TrustStar.ViewModels.Yiciyuan;

namespace TrustStar.Views.Controls
{
    /// <summary>异次元惩戒游戏内状态遮罩视图：内容绑定 YiciyuanOverlayViewModel。</summary>
    public partial class YiciyuanOverlayView : UserControl
    {
        public YiciyuanOverlayView(YiciyuanOverlayViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}