using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using StarTrustDPS.Services;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.ViewModels;
using StarTrustDPS.Views;

namespace StarTrustDPS
{
    public partial class App : Application
    {
        public static IServiceProvider Services { get; private set; } = null!;

        private Mutex? _instanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            _instanceMutex = new Mutex(true, @"Global\StarTrustDPS_SingleInstance", out bool createdNew);
            if (!createdNew)
            {
                Shutdown();
                return;
            }

            var services = new ServiceCollection();
            services.AddStarTrustServices();
            Services = services.BuildServiceProvider();

            // 启动即订阅问答状态机：没打开「软弹弹问答时间」页面时，游戏内遮罩与语音播报也能自动生效
            Services.GetRequiredService<SoftballQuizViewModel>();

            DispatcherUnhandledException += (_, args) =>
            {
                try
                {
                    Services.GetRequiredService<ILogService>()
                        .LogError($"[APP] 未处理异常：{args.Exception.GetType().Name}: {args.Exception.Message}");
                }
                catch { }
                args.Handled = true;
            };

            var mainWindow = Services.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (Services is IDisposable disposable) disposable.Dispose();
            }
            catch { }

            try { _instanceMutex?.ReleaseMutex(); } catch { }
            _instanceMutex?.Dispose();
            base.OnExit(e);
        }
    }
}