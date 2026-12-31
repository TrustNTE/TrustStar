using System.ComponentModel;
using System.Windows;
using TrustStar.ViewModels;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows
{
    public partial class BattleHistoryWindow : FluentWindow
    {
        private readonly BattleHistoryViewModel _viewModel;

        public BattleHistoryWindow(BattleHistoryViewModel viewModel)
        {
            _viewModel = viewModel;
            InitializeComponent();
            DataContext = viewModel;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Closed += (_, _) =>
            {
                _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
                _viewModel.Dispose();
            };
            UpdateMetricColumns();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(BattleHistoryViewModel.ActiveMetric)
                or nameof(BattleHistoryViewModel.MetricTotalHeader)
                or nameof(BattleHistoryViewModel.MetricRateHeader)
                or nameof(BattleHistoryViewModel.IsDeathsTab))
            {
                UpdateMetricColumns();
            }
        }

        private void UpdateMetricColumns()
        {
            MetricTotalColumn.Header = _viewModel.MetricTotalHeader;
            MetricRateColumn.Header = _viewModel.MetricRateHeader;
            MetricRateColumn.Visibility = _viewModel.IsDeathsTab ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
