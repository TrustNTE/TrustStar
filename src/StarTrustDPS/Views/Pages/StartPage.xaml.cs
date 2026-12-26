using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using StarTrustDPS.ViewModels;

namespace StarTrustDPS.Views.Pages
{
    public partial class StartPage : UserControl
    {
        private readonly StartPageViewModel _viewModel;

        public StartPage(StartPageViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            _viewModel = viewModel;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _viewModel.CaptureFocusRequested -= OnCaptureFocusRequested;
            _viewModel.CaptureFocusRequested += OnCaptureFocusRequested;
            if (_viewModel.ConsumeCaptureFocusRequest())
                Dispatcher.BeginInvoke(new Action(ScrollToCaptureCard), DispatcherPriority.Loaded);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _viewModel.CaptureFocusRequested -= OnCaptureFocusRequested;
        }

        private void OnCaptureFocusRequested()
        {
            Dispatcher.BeginInvoke(new Action(ScrollToCaptureCard), DispatcherPriority.Loaded);
        }

        private void ScrollToCaptureCard() => CaptureCard.BringIntoView();
    }
}