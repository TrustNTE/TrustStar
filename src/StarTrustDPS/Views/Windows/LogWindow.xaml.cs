using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Windows
{
    public partial class LogWindow : Window
    {
        private readonly LogWindowViewModel _viewModel;
        private bool _scrollPending;

        public LogWindow(LogWindowViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;
            DataContextChanged += (_, _) => { };
            if (viewModel.Lines is INotifyCollectionChanged notify)
                notify.CollectionChanged += OnLinesChanged;
            Closed += (_, _) =>
            {
                if (_viewModel.Lines is INotifyCollectionChanged n)
                    n.CollectionChanged -= OnLinesChanged;
            };
            this.FontFamily = (System.Windows.Media.FontFamily)System.Windows.Application.Current.FindResource("AppFontRegular");
        }

        private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add || LogList.Items.Count == 0) return;

            // 不能在 CollectionChanged 回调里同步 ScrollIntoView：
            // ListBox 自身还来不及消费这次集合变更时会触发 ItemsControl/ItemContainerGenerator 不一致异常。
            // 延后到 Background 优先级的 UI 帧再滚动，自动合并高频日志的连续刷屏。
            if (_scrollPending) return;
            _scrollPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _scrollPending = false;
                if (!_viewModel.AutoScroll || LogList.Items.Count == 0) return;
                var last = LogList.Items[^1];
                if (last != null) LogList.ScrollIntoView(last);
            }));
        }
    }
}