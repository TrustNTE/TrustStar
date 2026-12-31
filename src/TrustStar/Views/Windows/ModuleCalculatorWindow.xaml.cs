using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TrustStar.ViewModels.ModuleCalculator;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows
{
    public partial class ModuleCalculatorWindow : FluentWindow
    {
        private readonly ModuleCalculatorViewModel _viewModel;
        private ContentControl? _topBottomLayoutHost;

        public ModuleCalculatorWindow(ModuleCalculatorViewModel viewModel)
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
            EnsureTopBottomLayoutHost();
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ModuleCalculatorViewModel.IsTopBottomLayout))
            {
                EnsureTopBottomLayoutHost();
            }
        }

        private void EnsureTopBottomLayoutHost()
        {
            if (_topBottomLayoutHost != null || !_viewModel.IsTopBottomLayout) return;
            if (LayoutHostGrid.Resources["TopBottomLayoutTemplate"] is not DataTemplate template) return;

            var host = new ContentControl
            {
                Content = _viewModel,
                ContentTemplate = template,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            host.SetBinding(VisibilityProperty, new Binding(nameof(ModuleCalculatorViewModel.IsTopBottomLayout))
            {
                Converter = (IValueConverter)Resources["BoolToVisibility"]
            });
            _topBottomLayoutHost = host;
            LayoutHostGrid.Children.Add(host);
        }
    }
}
