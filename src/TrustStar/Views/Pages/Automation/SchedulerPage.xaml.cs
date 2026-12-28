using System.Windows.Controls;
using System.Windows.Input;
using TrustStar.ViewModels.Automation;

namespace TrustStar.Views.Pages.Automation
{
    public partial class SchedulerPage : UserControl
    {
        public SchedulerPage(SchedulerViewModel vm)
        {
            InitializeComponent();
            DataContext = vm;
        }

        /// <summary>双击分组 → 重命名。</summary>
        private void GroupsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (DataContext is SchedulerViewModel vm && vm.SelectedGroup != null)
                vm.RenameGroupCommand.Execute(vm.SelectedGroup);
        }
    }
}