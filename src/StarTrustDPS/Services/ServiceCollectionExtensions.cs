using Microsoft.Extensions.DependencyInjection;
using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Implementations;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.ViewModels;
using StarTrustDPS.Views;
using StarTrustDPS.Views.Controls;
using StarTrustDPS.Views.Pages;
using StarTrustDPS.Views.Windows;
using Wpf.Ui;
using Wpf.Ui.DependencyInjection;

namespace StarTrustDPS.Services
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddStarTrustServices(this IServiceCollection services)
        {
            // 基础服务
            services.AddSingleton<ILogService, LogService>();
            services.AddSingleton<IConfigService, ConfigService>();
            services.AddSingleton<ICatalogService, CatalogService>();
            services.AddSingleton<IPlayerInfoCacheService, PlayerInfoCacheService>();
            services.AddSingleton<IDpsEngine, DpsCaptureService>();
            services.AddSingleton<ICaptureEngineService, CaptureEngineService>();
            services.AddSingleton<IUpdateService, UpdateService>();
            services.AddSingleton<IWindowService, WindowService>();
            services.AddSingleton<IDialogService, DialogService>();

            // 软弹弹问答时间：窗口句柄绑定（独立封装，可复用）+ 问答状态机 + 语音播报
            services.AddSingleton<IGameWindowBindingService, GameWindowBindingService>();
            services.AddSingleton<ISoftballQuizService, SoftballQuizService>();
            services.AddSingleton<ISoftballQuizVoiceService, SoftballQuizVoiceService>();

            // 导航（WPF-UI）
            services.AddNavigationViewPageProvider();
            services.AddSingleton<INavigationService, NavigationService>();

            // ViewModels
            services.AddSingleton<MainWindowViewModel>();
            services.AddSingleton<RankingViewModel>();
            services.AddSingleton<CaptureEngineViewModel>();
            services.AddSingleton<PlayerStatsViewModel>();
            services.AddTransient<PlayerDetailViewModel>();
            services.AddSingleton<BuffMonitorViewModel>();
            services.AddSingleton<SoftballQuizOverlayViewModel>();
            services.AddSingleton<SoftballQuizViewModel>();
            services.AddSingleton<DashboardViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<LogWindowViewModel>();
            services.AddTransient<UpdateWindowViewModel>();

            // Views
            services.AddSingleton<MainWindow>();
            services.AddTransient<DashboardPage>();
            services.AddTransient<PlayerStatsPage>();
            services.AddTransient<BuffMonitorPage>();
            services.AddTransient<SoftballQuizPage>();
            services.AddTransient<SoftballQuizOverlayView>();
            services.AddTransient<OverlayHostWindow>();
            services.AddTransient<SettingsPage>();
            services.AddTransient<LogWindow>();
            services.AddTransient<UpdateWindow>();

            return services;
        }
    }
}