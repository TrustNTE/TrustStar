using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;
using TrustStar.Views;
using TrustStar.Views.Pages;
using Wpf.Ui;

namespace TrustStar.Services.Implementations
{
    public sealed class SettingsNavigator : ISettingsNavigator
    {
        private readonly INavigationService _navigation;
        private readonly IServiceProvider _provider;

        public SettingsNavigator(INavigationService navigation, IServiceProvider provider)
        {
            _navigation = navigation;
            _provider = provider;
        }

        public void NavigateToDpsRankingDisplay()
        {
            if (Application.Current?.MainWindow is MainWindow main)
                main.ShowWindow();
            // SettingsViewModel 依赖 IWindowService，按需延迟解析避免与窗口服务形成构造循环依赖
            _provider.GetService<SettingsViewModel>()?.RequestDpsRankingDisplayFocus();
            _navigation.Navigate(typeof(SettingsPage));
        }
    }
}