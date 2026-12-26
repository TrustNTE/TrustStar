using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StarTrustDPS.ViewModels.Hotkey;

namespace StarTrustDPS.Views.Pages
{
    public partial class HotKeySettingsPage : UserControl
    {
        public HotKeySettingsPage(HotKeySettingsPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
        }

        /// <summary>整行点击即展开 / 收起目录，避免 TreeView 默认的双击才展开与行内按钮争抢焦点。</summary>
        private void HeaderRow_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (e.ClickCount > 1) return;

            if (sender is FrameworkElement fe && fe.TemplatedParent is TreeViewItem tvi && tvi.HasItems)
                tvi.IsExpanded = !tvi.IsExpanded;
        }
    }
}