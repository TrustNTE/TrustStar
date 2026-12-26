using Microsoft.Extensions.DependencyInjection;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.ViewModels;
using StarTrustDPS.Views.Pages;
using Wpf.Ui;

namespace StarTrustDPS.Services.Implementations
{
    public sealed class StartPageNavigator : IStartPageNavigator
    {
        private readonly INavigationService _navigation;
        private readonly IServiceProvider _provider;

        public StartPageNavigator(INavigationService navigation, IServiceProvider provider)
        {
            _navigation = navigation;
            _provider = provider;
        }

        public void NavigateTo(string target)
        {
            // StartPageViewModel 依赖 IWindowService，窗口服务又依赖导航服务，这里延迟解析避免构造函数循环依赖
            _provider.GetService<StartPageViewModel>()?.HandleAppNavigation(target);
            _navigation.Navigate(typeof(StartPage));
        }
    }
}