using Microsoft.Extensions.DependencyInjection;
using TrustStar.Models.Ocr;
using TrustStar.Services.Automation;
using TrustStar.Services.Automation.Macro;
using TrustStar.Services.Automation.Scripting;
using TrustStar.Services.Capture;
using TrustStar.Services.ChildSession;
using TrustStar.Services.ClickVerification;
using TrustStar.Services.DriverTest;
using TrustStar.Services.InputGuard;
using TrustStar.Services.Fonts;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.Services.MainInterface;
using TrustStar.Services.Ocr;
using TrustStar.Services.RealtimeTriggers;
using TrustStar.Services.ModuleOptimizer;
using TrustStar.Services.SelfRescue;
using TrustStar.Services.Yiciyuan;
using TrustStar.ViewModels;
using TrustStar.ViewModels.AdventureIndex;
using TrustStar.ViewModels.Automation;
using TrustStar.ViewModels.ChildSession;
using TrustStar.ViewModels.DriverTest;
using TrustStar.ViewModels.DungeonMonitor;
using TrustStar.ViewModels.Hotkey;
using TrustStar.ViewModels.ModuleCalculator;
using TrustStar.ViewModels.PersonalPanel;
using TrustStar.ViewModels.Yiciyuan;
using TrustStar.Views;
using TrustStar.Views.ChildSession;
using TrustStar.Views.Controls;
using TrustStar.Views.Controls.DungeonMonitor;
using TrustStar.Views.Pages;
using TrustStar.Views.Pages.Automation;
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
            // 抓包引擎：同时以 IDpsEngine 与自动网卡模式接口暴露同一个单例
            services.AddSingleton<DpsCaptureService>();
            services.AddSingleton<IDpsEngine>(sp => sp.GetRequiredService<DpsCaptureService>());
            services.AddSingleton<ICaptureDeviceAutoMode>(sp => sp.GetRequiredService<DpsCaptureService>());
            // 模组计算器：复用抓包 SyncContainerData 事件维护模组库存，原生核心负责组合评分计算
            services.AddSingleton<IModuleInventoryService, ModuleInventoryService>();
            services.AddSingleton<IModuleOptimizerNative, NativeModuleOptimizer>();
            services.AddSingleton<IModuleOptimizerService, ModuleOptimizerService>();
            services.AddSingleton<ICaptureEngineService, CaptureEngineService>();
            // 截图引擎业务生命周期：引擎停止时统一终止实时触发/问答/副本监控等业务模块
            services.AddSingleton<CaptureBusinessLifecycleService>();
            // 玩家状态：场景目录（SceneTable + 副本总目录）+ 当前地图/副本/分线/世界坐标聚合
            services.AddSingleton<ISceneCatalogService, SceneCatalogService>();
            services.AddSingleton<IPlayerStateService, PlayerStateService>();
            // 战斗历史：自动归档每轮结束/打桩完成的快照（场地 ID、Boss 名、玩家数据），默认保留最近 5 份
            services.AddSingleton<IBattleHistoryService, BattleHistoryService>();
            // 主界面判断：6 个模板各自 ROI 匹配，命中任意 3 个即判定玩家在主界面（只判断 + DEBUG 日志）
            services.AddSingleton<IMainInterfaceService, MainInterfaceService>();
            // 截图引擎启动后，判断到主界面时一次性输出角色资料与当前场景坐标（每次启动最多一次）
            services.AddSingleton<MainInterfacePlayerInfoLogger>();
            // 游戏自救：全模板匹配 → ESC ×12 → 双 ESC ×12 → P ×12 → 保存截图/OCR → 杀游戏窗口重启（最多 2 次）
            services.AddSingleton<ISelfRescueService, SelfRescueService>();
            // 分辨率归一化：帧统一到 1920×1080 标准帧（截图/OCR/实时触发共用），逻辑坐标按当前视口还原
            services.AddSingleton<IRenderContextManager, RenderContextManager>();
            services.AddSingleton<ICoordinateMapper, CoordinateMapper>();
            services.AddSingleton<IUpdateService, UpdateService>();
            services.AddSingleton<IWindowService, WindowService>();
            services.AddSingleton<IDialogService, DialogService>();
            services.AddSingleton<IFileDialogService, FileDialogService>();
            // 启动页内部跳转：引导窗点击「前往截图引擎配置」时导航到启动页并定位截图器卡片
            services.AddSingleton<IStartPageNavigator, StartPageNavigator>();
            // 设置页内部跳转：排行窗口点击设置按钮时导航到设置页并定位「DPS 统计与排行显示」卡片
            services.AddSingleton<ISettingsNavigator, SettingsNavigator>();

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

            // 游星岛 · 异次元惩戒：自动化状态机（判位 → 地图导航 → 按 F 报名 → 进场 → 自动攻击 → 出场冷却循环）
            services.AddSingleton<IYiciyuanAutomationService, YiciyuanAutomationService>();

            // 自动化：宿主上下文（窗口/客户区/标准帧）、键鼠输入路由、定位与玩家朝向、脚本引擎、宏回放、任务车道
            services.AddSingleton<AutomationService>();
            services.AddSingleton<IInputRouter, InputRouter>();
            services.AddSingleton<IPositionService, PlayerPositionService>();
            services.AddSingleton<IPlayerHeadingService, PlayerHeadingService>();
            services.AddSingleton<ScriptEngineService>();
            services.AddTransient<MacroPlayer>();
            services.AddSingleton<TaskLaneCoordinator>();
            services.AddSingleton<SchedulerService>();

            // 软弹弹问答时间：窗口句柄绑定（独立封装，可复用）+ 问答状态机 + 语音播报
            services.AddSingleton<IGameWindowBindingService, GameWindowBindingService>();
            services.AddSingleton<ISoftballQuizService, SoftballQuizService>();
            services.AddSingleton<ISoftballQuizVoiceService, SoftballQuizVoiceService>();

            // 实时触发：输入模拟 + 语音提醒 + 执行引擎（坐标/模板匹配/队伍协议状态机）
            services.AddSingleton<IInputSimulationService, InputSimulationService>();
            // 窗口前台保护：所有按键/点击统一入口（判断前台 → 按玩家设置暂停等待或临时置顶 → 执行后只释放置顶、不归还焦点）
            services.AddSingleton<IForegroundInputGuard, ForegroundInputGuard>();
            // 点击效果校验：按 ROI 新帧确认模板消失/出现等预期效果，与输入注入校验分层
            services.AddSingleton<IClickEffectVerifier, ClickEffectVerifier>();
            // 键鼠驱动测试：启动页卡片上的点击 / OCR / 模板测试，统一走截图引擎与前台输入保护
            services.AddSingleton<IDriverTestService, DriverTestService>();
            services.AddSingleton<IRealtimeTriggerVoiceService, RealtimeTriggerVoiceService>();
            services.AddSingleton<IRealtimeTriggerService, RealtimeTriggerService>();
            // 自动 C 本：抓包副本读秒/开场通知 → 开场瞬间自动按人物面板键开/关人物页
            services.AddSingleton<IDungeonOpeningService, DungeonOpeningService>();

            // 冒险索引：不稳定空间 / 自动钓鱼 / 任务追踪 / 自动采集 / 首领讨伐
            // 任务追踪：手动加载解包任务库 + 抓包识别当前任务/步骤/距离 + 主界面按住 V 3 秒追踪
            services.AddSingleton<IQuestTrackingVoiceService, QuestTrackingVoiceService>();
            services.AddSingleton<QuestTrackingService>();
            services.AddSingleton<IQuestTrackingService>(sp => sp.GetRequiredService<QuestTrackingService>());
            services.AddSingleton<IAdventureModuleService>(sp => sp.GetRequiredService<QuestTrackingService>());
            services.AddSingleton<UnstableSpaceService>();
            services.AddSingleton<IUnstableSpaceService>(sp => sp.GetRequiredService<UnstableSpaceService>());
            services.AddSingleton<IAdventureModuleService>(sp => sp.GetRequiredService<UnstableSpaceService>());
            services.AddSingleton<IAdventureModuleService, AutoFishingService>();
            services.AddSingleton<IAdventureModuleService, AutoGatherService>();
            services.AddSingleton<IAdventureModuleService, BossHuntService>();
            services.AddSingleton<IAdventureIndexService, AdventureIndexService>();

            // 副本监控（可复用）：自由定位遮罩区域宿主（点击穿透 + ALT 拖动）+ 副本监控状态机（副本差异按 Dungeons\&lt;副本名&gt;\profile.json 分类）+ 豆包音色语音播报
            services.AddSingleton<IOverlayRegionHost, OverlayRegionHostService>();
            services.AddSingleton<IDungeonMonitorService, DungeonMonitorService>();
            services.AddSingleton<IDungeonMonitorVoiceService, DungeonMonitorVoiceService>();
            // 副本监控：赛季副本目录（dungeon_seasons.json，S5 → S1）+ 卡片收藏/喜欢用户状态
            services.AddSingleton<IDungeonSeasonCatalogService, DungeonSeasonCatalogService>();
            services.AddSingleton<IDungeonFavoriteStateService, DungeonFavoriteStateService>();
            services.AddSingleton<IDungeonBroadcastSettingsService, DungeonBroadcastSettingsService>();
            services.AddSingleton<IDungeonAutoIdentifyService, DungeonAutoIdentifyService>();

            // 工具箱 · 开发者工具（移植自 TrustNTE）：取色器 / 截图器 / 图像编辑器 / 悬浮放大镜
            services.AddSingleton<TrustStar.Services.DevTools.MagnifierService>();
            services.AddSingleton<TrustStar.Services.DevTools.ImageEditorWindowService>();
            services.AddSingleton<TrustStar.Services.DevTools.DevToolsWindowService>();
            services.AddSingleton<TrustStar.ViewModels.DevTools.ScreenshotEditorViewModel>();
            services.AddSingleton<TrustStar.ViewModels.DevTools.DevToolsWindowViewModel>();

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
            services.AddSingleton<NotifyIconViewModel>();
            services.AddSingleton<StartPageViewModel>();
            services.AddSingleton<ChildSessionCardViewModel>();
            services.AddSingleton<DriverTestViewModel>();
            services.AddSingleton<RealtimeTriggerViewModel>();
            services.AddSingleton<AdventureIndexViewModel>();
            services.AddSingleton<UnstableSpaceViewModel>();
            services.AddSingleton<AutoFishingViewModel>();
            services.AddSingleton<QuestTrackingViewModel>();
            services.AddSingleton<AutoGatherViewModel>();
            services.AddSingleton<BossHuntViewModel>();
            services.AddSingleton<RankingViewModel>();
            services.AddTransient<BattleHistoryViewModel>();
            services.AddSingleton<CaptureEngineViewModel>();
            services.AddTransient<PlayerDetailViewModel>();
            // 版本活动页 VM 订阅全局目录/状态/问答单例事件；改为单例后页面每次导航复用同一份数据，
            // 不会因为页面每次新建而遗留永远不会退订的 VM 和活动项。
            services.AddSingleton<TrustStar.ViewModels.VersionActivity.VersionActivityPageViewModel>();
            services.AddTransient<TrustStar.ViewModels.Toolbox.ToolboxPageViewModel>();
            services.AddTransient<ModuleCalculatorViewModel>();
            services.AddTransient<PersonalPanelViewModel>();
            services.AddTransient<BattleMonitorOverlayViewModel>();
            services.AddSingleton<SoftballQuizOverlayViewModel>();
            services.AddSingleton<SoftballQuizViewModel>();
            services.AddSingleton<YiciyuanOverlayViewModel>();
            services.AddSingleton<YiciyuanViewModel>();
            services.AddSingleton<DungeonMonitorEnemyOverlayViewModel>();
            services.AddSingleton<DungeonMonitorTeamOverlayViewModel>();
            services.AddSingleton<DungeonMonitorViewModel>();
            services.AddSingleton<SettingsViewModel>();
            // 自动化页面 VM：单例承接热键与录制会话，页面切换不丢状态
            services.AddSingleton<SchedulerViewModel>();
            services.AddSingleton<JsScriptViewModel>();
            services.AddSingleton<RecordPageViewModel>();
            services.AddSingleton<MapTrackingPageViewModel>();
            services.AddSingleton<HotKeySettingsPageViewModel>();
            services.AddTransient<LogWindowViewModel>();
            services.AddTransient<ChildSessionWindowViewModel>();
            services.AddTransient<ChildSessionDiagnosticsWindowViewModel>();

            // Views
            services.AddSingleton<MainWindow>();
            services.AddTransient<StartPage>();
            services.AddTransient<RealtimeTriggerPage>();
            services.AddTransient<AdventureIndexPage>();
            services.AddTransient<VersionActivityPage>();
            services.AddTransient<ToolboxPage>();
            services.AddTransient<SoftballQuizPage>();
            services.AddTransient<YiciyuanPage>();
            services.AddTransient<SoftballQuizOverlayView>();
            services.AddSingleton<YiciyuanOverlayView>();
            services.AddTransient<OverlayHostWindow>();
            // 副本监控：两套遮罩视图常驻单例（遮罩宿主复用同一实例），页面每次导航新建
            services.AddSingleton<DungeonMonitorEnemyOverlayView>();
            services.AddSingleton<DungeonMonitorTeamOverlayView>();
            services.AddTransient<DungeonMonitorPage>();
            services.AddTransient<SettingsPage>();
            services.AddTransient<HotKeySettingsPage>();
            services.AddTransient<SchedulerPage>();
            services.AddTransient<JsScriptPage>();
            services.AddTransient<MapTrackingPage>();
            services.AddTransient<RecordPage>();
            services.AddTransient<LogWindow>();
            services.AddTransient<ChildSessionWindow>();
            services.AddTransient<ChildSessionDiagnosticsWindow>();
            services.AddTransient<ModuleCalculatorWindow>();
            services.AddTransient<PersonalPanelWindow>();
            services.AddTransient<TrustStar.Views.Controls.BattleMonitor.BattleAttributeOverlayView>();
            services.AddTransient<TrustStar.Views.Controls.BattleMonitor.BattleWillOverlayView>();
            services.AddTransient<TrustStar.Views.Controls.BattleMonitor.BattleTeamWillOverlayView>();
            services.AddTransient<TrustStar.Views.Controls.BattleMonitor.BattleCooldownOverlayView>();
            services.AddTransient<TrustStar.Views.Controls.BattleMonitor.BattleSeasonMarkOverlayView>();
            services.AddTransient<TrustStar.Views.Controls.BattleMonitor.BattleKeyTriggerOverlayView>();

            return services;
        }
    }
}