using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Helpers;
using TrustStar.Services;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;
using TrustStar.Views;

namespace TrustStar
{
    public partial class App : Application
    {
        public static IServiceProvider Services { get; private set; } = null!;

        /// <summary>
        /// 当前进程是否由桌面分身启动。子实例与主实例共享同一份程序和配置，
        /// 但不参与单实例互斥，否则桌面分身里的第二个 TrustStar 会被主实例直接挡掉。
        /// </summary>
        public static bool IsChildSessionInstance { get; private set; }

        private Mutex? _instanceMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            IsChildSessionInstance = e.Args.Any(arg =>
                string.Equals(arg, "--child-session", StringComparison.OrdinalIgnoreCase));

            // 更新器自更新落地：更新器运行时无法覆盖自身，发布包把新版更新器同时放成 TrustStar.update.exe.new，
            // 由主程序在更新器已退出后启动时换成正式文件，避免主程序内置的 UpdaterSha256 与磁盘上的旧更新器对不上
            TryApplyPendingUpdater();

            base.OnStartup(e);

            if (!IsChildSessionInstance)
            {
                _instanceMutex = new Mutex(true, @"Global\TrustStar_SingleInstance", out bool createdNew);
                if (!createdNew)
                {
                    Shutdown();
                    return;
                }
            }

            var services = new ServiceCollection();
            services.AddStarTrustServices();
            Services = services.BuildServiceProvider();

            // 设置页（移植自 TrustSP）：先于任何窗口创建应用保存的界面字体与主题外观。
            // 应用主题时 WPF-UI 会把 Application.MainWindow 的合成背景重刷为不透明底色，而 WPF 会把应用里第一个
            // 实例化的 Window 自动认作 MainWindow；若日志遮罩/快捷键提示这类透明分层窗口先于主窗口创建并被认作
            // MainWindow，整块遮罩就会被刷成不透明 #202020。因此主题必须在创建任何窗口之前应用。
            try
            {
                var configService = Services.GetRequiredService<IConfigService>();
                var config = configService.Current;

                var fontService = Services.GetRequiredService<IFontService>();
                string actualFontId = fontService.ApplyFont(config.UiFontId);
                if (actualFontId != config.UiFontId)
                {
                    config.UiFontId = actualFontId;
                    configService.Save();
                }

                ThemeHelper.Apply(config.AppTheme);
            }
            catch (Exception ex)
            {
                try { Services.GetRequiredService<ILogService>().LogWarning($"[APP] 启动应用字体/主题失败：{ex.Message}"); } catch { }
            }

            // 启动即订阅日志缓冲：日志窗口打开时能回填启动以来的历史日志（cap 200）
            Services.GetRequiredService<ILogBufferService>();

            // 截图引擎守卫：依赖截图引擎的功能在启用前先经这里判断，未启动时弹引导窗
            EngineGuard.Initialize(
                Services.GetRequiredService<ICaptureEngineService>(),
                Services.GetRequiredService<ILogService>(),
                Services.GetRequiredService<IStartPageNavigator>());

            // 启动即订阅问答状态机：没打开「软弹弹问答时间」页面时，游戏内遮罩与语音播报也能自动生效
            Services.GetRequiredService<SoftballQuizViewModel>();

            // 启动即启动副本监控定时刷新：没打开「副本监控」页面时，两套局部遮罩与语音播报也能自动生效
            Services.GetRequiredService<TrustStar.ViewModels.DungeonMonitor.DungeonMonitorViewModel>();

            // 启动即启动实时触发执行引擎：自动剧情与不稳定空间不依赖打开「实时触发」页面
            Services.GetRequiredService<IRealtimeTriggerService>();

            // 启动即启动全局键盘监听：无需进入快捷键页，已绑定的快捷键随软件启动立即生效
            Services.GetRequiredService<HotkeyCoordinatorService>();

            // 启动即准备游戏内日志遮罩与快捷键提示：默认开启，绑定到游戏窗口后自动显示在左侧预设位置
            Services.GetRequiredService<ILogOverlayService>();

            // 启动即订阅玩家状态：大世界坐标日志不依赖打开任何页面
            Services.GetRequiredService<IPlayerStateService>();

            DispatcherUnhandledException += (_, args) =>
            {
                try
                {
                    var log = Services.GetRequiredService<ILogService>();
                    var ex = args.Exception;
                    log.LogError($"[APP] 未处理异常：{ex.GetType().Name}: {ex.Message}");
                    if (ex.InnerException != null)
                        log.LogError($"[APP] 内部异常：{ex.InnerException.GetType().Name}: {ex.InnerException.Message}");
                    log.LogDebug($"[APP] 异常堆栈：{ex}");
                }
                catch { }
                args.Handled = true;
            };

            var mainWindow = Services.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.Show();

            // 设置页开启「启动程序时自动启动截图引擎」时才自动启动；默认不启动，等用户手动点「启动」
            try
            {
                Services.GetRequiredService<CaptureEngineViewModel>().AutoStartCaptureOnProgramStart();
            }
            catch (Exception ex)
            {
                try { Services.GetRequiredService<ILogService>().LogWarning($"[启动] 启动程序时自动启动截图引擎失败：{ex.Message}"); } catch { }
            }

            // --auto：开机自启动（登录静默）→ 隐藏主界面，驻留右下角托盘
            if (e.Args.Contains("--auto", StringComparer.OrdinalIgnoreCase))
            {
                mainWindow.Hide();
                try { Services.GetRequiredService<ILogService>().Log("[APP] --auto 登录自启：已静默到系统托盘"); } catch { }
            }
        }

        private static void TryApplyPendingUpdater()
        {
            try
            {
                string dir = AppDomain.CurrentDomain.BaseDirectory;
                string pending = System.IO.Path.Combine(dir, "TrustStar.update.exe.new");
                string target = System.IO.Path.Combine(dir, "TrustStar.update.exe");
                if (!System.IO.File.Exists(pending)) return;

                // 内容相同就保留 .new 不反复写盘：下一版清单比对时哈希一致，可避免重复下载更新器
                if (System.IO.File.Exists(target))
                {
                    byte[] pendingHash = System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(pending));
                    byte[] targetHash = System.Security.Cryptography.SHA256.HashData(System.IO.File.ReadAllBytes(target));
                    if (pendingHash.AsSpan().SequenceEqual(targetHash)) return;
                }
                System.IO.File.Move(pending, target, overwrite: true);
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (Services.GetService<ILogService>() is LogService logService)
                    logService.Flush();
            }
            catch { }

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