using System.Windows.Controls;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Controls
{
    /// <summary>软弹弹问答游戏内遮罩视图：内容全部绑定 SoftballQuizOverlayViewModel，点击穿透由 OverlayHostWindow 负责。</summary>
    public partial class SoftballQuizOverlayView : UserControl
    {
        public SoftballQuizOverlayView(SoftballQuizOverlayViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }
    }
}