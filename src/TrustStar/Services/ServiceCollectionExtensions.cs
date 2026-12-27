using Microsoft.Extensions.DependencyInjection;
using TrustStar.Models.Ocr;
using TrustStar.Services.Capture;
using TrustStar.Services.ChildSession;
using TrustStar.Services.Fonts;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.Services.Ocr;
using TrustStar.ViewModels;
using TrustStar.ViewModels.ChildSession;
using TrustStar.ViewModels.DungeonMonitor;
using TrustStar.ViewModels.Hotkey;
using TrustStar.Views;
using TrustStar.Views.ChildSession;
using TrustStar.Views.Controls;
using TrustStar.Views.Controls.DungeonMonitor;
using TrustStar.Views.Pages;
using TrustStar.Views.Windows;
using Wpf.Ui;
using Wpf.Ui.DependencyInjection;

namespace TrustStar.Services
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddStarTrustServices(this IServiceCollection services)
        {
            // 基础服务
            services.AddSingleton<ILogService, LogService>();
            services.AddSingleton<ILogBufferService, LogBufferService>();
            services.AddSingleton<IClipboardService, ClipboardService>();
            services.AddSingleton<IConfigService, ConfigService>();
            services.AddSingleton<ICatalogService, CatalogService>();
            services.AddSingleton<IPlayerInfoCacheService, PlayerInfoCacheService>();
            services.AddSingleton<IDpsEngine, DpsCaptureService>();
            services.AddSingleton<ICaptureEngineService, CaptureEngineService>();
            // 截图引擎业务生命周期：引擎停止时统一终止实时触发/问答/副本监控等业务模块
            services.AddSingleton<CaptureBusinessLifecycleService>();
            // 玩家状态：场景目录（SceneTable + 副本总目录）+ 当前地图/副本/分线/世界坐标聚合
            services.AddSingleton<ISceneCatalogService, SceneCatalogService>();
            services.AddSingleton<IPlayerStateService, PlayerStateService>();
            // 分辨率归一化：帧统一到 1920×1080 标准帧（截图/OCR/实时触发共用），逻辑坐标按当前视口还原
            services.AddSingleton<IRenderContextManager, RenderContextManager>();
            services.AddSingleton<ICoordinateMapper, CoordinateMapper>();
            services.AddSingleton<IUpdateService, UpdateService>();
            services.AddSingleton<IWindowService, WindowService>();
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<IFileDialogService, FileDialogService>();
            // 启动页内部跳转：引导窗点击「前往截图引擎配置」时导航到启动页并定位截图器卡片
            services.AddSingleton<IStartPageNavigator, StartPageNavigator>();

            // 设置页（移植自 TrustSP）：开机自启计划任务 + 界面字体 + 字体包下载
            services.AddSingleton<IStartupService, StartupService>();
            services.AddSingleton<IFontService, FontService>();
            services.AddSingleton<IFontDownloadService, FontDownloadService>();
            // 同时启动星痕共鸣：通过 WeGame /StartFor=2001991 打开星痕共鸣启动页
            services.AddSingleton<IGameLauncherService, GameLauncherService>();
            // 同时启动星痕共鸣：WeGame 阶段 OCR 点击「启动」按钮并恢复窗口状态
            services.AddSingleton<IWeGameAutoStartService, WeGameAutoStartService>();
            // 同时启动星痕共鸣：游戏阶段 OCR 检测「连接开始」「进入游戏」并点击，已在主界面则直接继续
            services.AddSingleton<IGameAutoStartService, GameAutoStartService>();

            // OCR：单例模型复用；模型目录默认自动探测 Assets\Models\Ocr_Models（rec.onnx + rec.yml）
            // 预热默认关闭（首次识别惰性加载），需提前加载可调用 IOcrService.WarmupAsync
            services.AddSingleton(new OcrOptions());
            services.AddSingleton<IOcrService, OcrService>();

            // 版本活动：目录（UserData/VersionActivities/activities.json）+ 收藏/喜欢用户状态
            services.AddSingleton<IVersionActivityCatalogService, VersionActivityCatalogService>();
            services.AddSingleton<IVersionActivityStateService, VersionActivityStateService>();

            // 软弹弹问答时间：窗口句柄绑定（独立封装，可复用）+ 问答状态机 + 语音播报
            services.AddSingleton<IGameWindowBindingService, GameWindowBindingService>();
            services.AddSingleton<ISoftballQuizService, SoftballQuizService>();
            services.AddSingleton<ISoftballQuizVoiceService, SoftballQuizVoiceService>();

            // 实时触发：输入模拟 + 语音提醒 + 执行引擎（坐标/模板匹配/队伍协议状态机）
            services.AddSingleton<IInputSimulationService, InputSimulationService>();
            services.AddSingleton<IRealtimeTriggerVoiceService, RealtimeTriggerVoiceService>();
            services.AddSingleton<IRealtimeTriggerService, RealtimeTriggerService>();

            // 副本监控（可复用）：自由定位遮罩区域宿主（点击穿透 + ALT 拖动）+ 副本监控状态机（副本差异按 Dungeons\&lt;副本名&gt;\profile.json 分类）+ 豆包音色语音播报
            services.AddSingleton<IOverlayRegionHost, OverlayRegionHostService>();
            services.AddSingleton<IDungeonMonitorService, DungeonMonitorService>();
            services.AddSingleton<IDungeonMonitorVoiceService, DungeonMonitorVoiceService>();
            // 副本监控：赛季副本目录（dungeon_seasons.json，S5 → S1）+ 卡片收藏/喜欢用户状态
            services.AddSingleton<IDungeonSeasonCatalogService, DungeonSeasonCatalogService>();
            services.AddSingleton<IDungeonFavoriteStateService, DungeonFavoriteStateService>();

            // 快捷键：全局键盘监听（旁听不吞键）+ 统筹树；启动时由 App 主动解析使绑定立即生效
            services.AddSingleton<IHotKeyService, HotKeyService>();
            services.AddSingleton<HotkeyCoordinatorService>();

            // 游戏内日志遮罩 + 快捷键提示遮罩：默认开启，绑定窗口自动显示在左侧预设位置
            services.AddSingleton<ILogOverlayService, LogOverlayService>();

            // 桌面分身：RDP 子会话管理、窗口状态和独立会话内的自身启动
            services.AddSingleton<IChildSessionService, ChildSessionService>();

            // 导航（WPF-UI）
            services.AddNavigationViewPageProvider();
            services.AddSingleton<INavigationService, NavigationService>();

            // ViewModels
            services.AddSingleton<MainWindowViewModel>();
            services.AddSingleton<StartPageViewModel>();
            services.AddSingleton<RealtimeTriggerViewModel>();
            services.AddSingleton<RankingViewModel>();
            services.AddSingleton<CaptureEngineViewModel>();
            services.AddTransient<PlayerDetailViewModel>();
            services.AddSingleton<BuffMonitorViewModel>();
            services.AddTransient<TrustStar.ViewModels.VersionActivity.VersionActivityPageViewModel>();
            services.AddSingleton<SoftballQuizOverlayViewModel>();
            services.AddSingleton<SoftballQuizViewModel>();
            services.AddSingleton<DungeonMonitorEnemyOverlayViewModel>();
            services.AddSingleton<DungeonMonitorTeamOverlayViewModel>();
            services.AddSingleton<DungeonMonitorViewModel>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<HotKeySettingsPageViewModel>();
            services.AddTransient<LogWindowViewModel>();
            services.AddTransient<ChildSessionWindowViewModel>();
            services.AddTransient<ChildSessionDiagnosticsWindowViewModel>();

            // Views
            services.AddSingleton<MainWindow>();
            services.AddTransient<StartPage>();
            services.AddTransient<RealtimeTriggerPage>();
            services.AddTransient<BuffMonitorPage>();
            services.AddTransient<VersionActivityPage>();
            services.AddTransient<SoftballQuizPage>();
            services.AddTransient<SoftballQuizOverlayView>();
            services.AddTransient<OverlayHostWindow>();
            // 副本监控：两套遮罩视图常驻单例（遮罩宿主复用同一实例），页面每次导航新建
            services.AddSingleton<DungeonMonitorEnemyOverlayView>();
            services.AddSingleton<DungeonMonitorTeamOverlayView>();
            services.AddTransient<DungeonMonitorPage>();
            services.AddTransient<SettingsPage>();
            services.AddTransient<HotKeySettingsPage>();
            services.AddTransient<LogWindow>();
            services.AddTransient<ChildSessionWindow>();
            services.AddTransient<ChildSessionDiagnosticsWindow>();

            return services;
        }
    }
}