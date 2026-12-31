using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TrustStar.ViewModels;

namespace TrustStar.Views.Pages
{
    public partial class SettingsPage : UserControl
    {
        private readonly SettingsViewModel _viewModel;

        public SettingsPage(SettingsViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            _viewModel = viewModel;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _viewModel.DpsRankingDisplayFocusRequested -= OnDpsRankingDisplayFocusRequested;
            _viewModel.DpsRankingDisplayFocusRequested += OnDpsRankingDisplayFocusRequested;
            if (_viewModel.ConsumeDpsRankingDisplayFocus())
                Dispatcher.BeginInvoke(new Action(FocusDpsRankingDisplayCard), DispatcherPriority.Loaded);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _viewModel.DpsRankingDisplayFocusRequested -= OnDpsRankingDisplayFocusRequested;
        }

        private void OnDpsRankingDisplayFocusRequested()
        {
            _viewModel.ConsumeDpsRankingDisplayFocus();
            Dispatcher.BeginInvoke(new Action(FocusDpsRankingDisplayCard), DispatcherPriority.Loaded);
        }

        private void FocusDpsRankingDisplayCard()
        {
            DpsRankingDisplayCard.IsExpanded = true;
            DpsRankingDisplayCard.UpdateLayout();
            Dispatcher.BeginInvoke(new Action(() => DpsRankingDisplayCard.BringIntoView()),
                DispatcherPriority.ContextIdle);
        }
    }
}