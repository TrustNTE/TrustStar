using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Helpers;
using TrustStar.Services;
using TrustStar.Services.Automation;
using TrustStar.Services.ChildSession;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.Services.Yiciyuan;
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
        private CancellationTokenSource? _cliPipeCancellationTokenSource;

        protected override void OnStartup(StartupEventArgs e)
        {
            IsChildSessionInstance = e.Args.Any(arg =>
                string.Equals(arg, "--child-session", StringComparison.OrdinalIgnoreCase));
            var childSessionCliArguments = ChildSessionCli.TryExtractStartChildSessionArguments(e.Args);
            var isChildSessionCli = childSessionCliArguments is not null;

            // 更新器自更新落地：更新器运行时无法覆盖自身，发布包把新版更新器同时放成 TrustStar.update.exe.new，
            // 由主程序在更新器已退出后启动时换成正式文件，避免主程序内置的 UpdaterSha256 与磁盘上的旧更新器对不上
            TryApplyPendingUpdater();

            base.OnStartup(e);

            if (!IsChildSessionInstance)
            {
                _instanceMutex = new Mutex(true, @"Global\TrustStar_SingleInstance", out bool createdNew);
                if (!createdNew)
                {
                    // 命令行 startChildSession 在已有主实例时转交给主实例执行，不重复加载一整套界面。
                    if (isChildSessionCli)
                        ChildSessionCli.TryForwardToRunningInstance(childSessionCliArguments!);
                    Shutdown();
                    return;
                }
            }

            var services = new ServiceCollection();
            services.AddStarTrustServices();
            Services = services.BuildServiceProvider();

            if (!IsChildSessionInstance)
            {
                _cliPipeCancellationTokenSource = new CancellationTokenSource();
                ChildSessionCli.StartPipeServer(_cliPipeCancellationTokenSource.Token);
            }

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

            // 启动即订阅副本流程 0x17/0x18 抓包通知：自动 C 本不依赖打开「实时触发」页面
            Services.GetRequiredService<IDungeonOpeningService>();

            // 启动即创建游星岛 · 异次元惩戒自动化状态机与游戏内状态遮罩：订阅 0x05 传送 / 0x08 消息，未打开活动页也能启动
            Services.GetRequiredService<IYiciyuanAutomationService>();
            Services.GetRequiredService<TrustStar.ViewModels.Yiciyuan.YiciyuanViewModel>();

            // 启动即启动全局键盘监听：无需进入快捷键页，已绑定的快捷键随软件启动立即生效
            Services.GetRequiredService<HotkeyCoordinatorService>();

            // 启动即准备游戏内日志遮罩与快捷键提示：默认开启，绑定到游戏窗口后自动显示在左侧预设位置
            Services.GetRequiredService<ILogOverlayService>();

            // 启动即订阅玩家状态：大世界坐标日志不依赖打开任何页面
            Services.GetRequiredService<IPlayerStateService>();

            // 启动即订阅战斗快照：打桩结束/刷新/换场景/空闲清空时自动归档历史，不依赖打开排行或历史窗口
            Services.GetRequiredService<IBattleHistoryService>();

            // 启动即监听截图引擎启动：判断到主界面时一次性输出角色资料与当前场景坐标
            Services.GetRequiredService<TrustStar.Services.MainInterface.MainInterfacePlayerInfoLogger>();

            // 启动即订阅模组数据抓包事件：未打开模组计算器时也持续缓存最新模组库存
            Services.GetRequiredService<IModuleInventoryService>();

            // 启动即订阅任务协议（0x15/0x16/0x4b/0x4c/0x4e）：未打开冒险索引时也缓存抓包识别到的任务状态；
            // 解包任务库仍由玩家在「任务追踪」卡片里手动点击加载。
            Services.GetRequiredService<IQuestTrackingService>();

            // 自动化：调度器绑定到任务车道协调器，启动用户任务前可先停掉正在运行的调度分组
            Services.GetRequiredService<TaskLaneCoordinator>().Bind(Services.GetRequiredService<SchedulerService>());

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

            if (isChildSessionCli)
            {
                mainWindow.Hide();
                _ = ChildSessionCli.RunStartChildSessionAsync(childSessionCliArguments!);
            }

            // 子实例可选监听截图引擎停止事件：用于命令行无人值守，任务跑完自动退出 TrustStar 让主实例注销分身。
            if (IsChildSessionInstance
                && e.Args.Any(arg => string.Equals(arg, "--exit-on-capture-stop", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var captureViewModel = Services.GetRequiredService<CaptureEngineViewModel>();
                    var seenRunning = captureViewModel.IsRunning;
                    captureViewModel.PropertyChanged += (_, args) =>
                    {
                        if (args.PropertyName != nameof(CaptureEngineViewModel.IsRunning)) return;
                        if (captureViewModel.IsRunning)
                        {
                            seenRunning = true;
                            return;
                        }

                        if (!seenRunning) return;
                        seenRunning = false;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { Services.GetRequiredService<ILogService>().LogInfo("[桌面分身] 截图引擎已停止，子实例按命令行参数自动退出。"); } catch { }
                            Shutdown();
                        }));
                    };
                }
                catch (Exception ex)
                {
                    try { Services.GetRequiredService<ILogService>().LogWarning($"[启动] 订阅截图引擎停止退出失败：{ex.Message}"); } catch { }
                }
            }

            // --auto：开机自启动（登录静默）→ 隐藏主界面，驻留右下角托盘
            if (!isChildSessionCli && e.Args.Contains("--auto", StringComparer.OrdinalIgnoreCase))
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
            LogService? logService = null;
            try
            {
                logService = Services.GetService<ILogService>() as LogService;
                logService?.Flush();
            }
            catch { }

            try
            {
                if (Services is IDisposable disposable) disposable.Dispose();
            }
            catch { }

            // 容器释放其它单例时产生的日志在 Dispose 期间入队，最后再刷一次，保证退出日志不丢。
            try { logService?.Flush(); } catch { }

            try { _instanceMutex?.ReleaseMutex(); } catch { }
            _instanceMutex?.Dispose();

            try { _cliPipeCancellationTokenSource?.Cancel(); } catch { }
            _cliPipeCancellationTokenSource?.Dispose();
            base.OnExit(e);
        }
    }
}