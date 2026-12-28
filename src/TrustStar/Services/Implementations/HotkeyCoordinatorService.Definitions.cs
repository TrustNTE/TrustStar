using TrustStar.Models.Hotkey;
using TrustStar.ViewModels;
using TrustStar.Services.DevTools;
using TrustStar.ViewModels.DevTools;
using TrustStar.ViewModels.ChildSession;
using TrustStar.ViewModels.DungeonMonitor;
using TrustStar.Views.Pages;

namespace TrustStar.Services.Implementations
{
    public sealed partial class HotkeyCoordinatorService
    {
        private void BuildTree()
        {
            // 根级：一键启停抓包
            HotKeys.Add(Item("StartStop", "启动 / 停止抓包", () =>
            {
                var vm = LazyGet<CaptureEngineViewModel>();
                if (vm.ToggleCaptureCommand.CanExecute(null))
                    vm.ToggleCaptureCommand.Execute(null);
            }));

            // 根级：一键启停桌面分身；子实例内部隐藏入口，不注册不可用的快捷键项
            if (!App.IsChildSessionInstance)
            {
                HotKeys.Add(Item("ChildSessionToggle", "启动 / 停止桌面分身", () =>
                {
                    var vm = LazyGet<ChildSessionCardViewModel>();
                    if (vm.ToggleCommand.CanExecute(null))
                        vm.ToggleCommand.Execute(null);
                }));
            }

            // 启动控制
            var startControl = new HotKeySettingModel("启动控制");
            startControl.Children.Add(Item("OpenLog", "打开日志窗口", () =>
            {
                var cmd = LazyGet<StartPageViewModel>().OpenLogWindowCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            startControl.Children.Add(Item("OpenMaskLog", "打开遮罩日志", () =>
            {
                var cmd = LazyGet<StartPageViewModel>().ToggleMaskCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            startControl.Children.Add(Item("OpenLogDirectory", "打开日志目录", () =>
            {
                var cmd = LazyGet<StartPageViewModel>().OpenLogDirectoryCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            startControl.Children.Add(Item("OpenRanking", "打开伤害排行", () =>
            {
                var cmd = LazyGet<MainWindowViewModel>().OpenRankingCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            startControl.Children.Add(Item("CheckUpdate", "检查更新", () =>
            {
                var cmd = LazyGet<MainWindowViewModel>().CheckUpdateFromTrayCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            HotKeys.Add(startControl);

            // 实时触发：按下切换对应总开关
            var realtime = new HotKeySettingModel("实时触发");
            realtime.Children.Add(Item("RealtimeAutoStory", "自动剧情：开关", () =>
            {
                var vm = LazyGet<RealtimeTriggerViewModel>();
                vm.AutoStoryEnabled = !vm.AutoStoryEnabled;
                _log.LogInfo($"[快捷键] 自动剧情：{(vm.AutoStoryEnabled ? "开启" : "关闭")}");
            }));
            realtime.Children.Add(Item("RealtimeUnstableSpace", "不稳定空间：开关", () =>
            {
                var vm = LazyGet<RealtimeTriggerViewModel>();
                vm.UnstableSpaceEnabled = !vm.UnstableSpaceEnabled;
                _log.LogInfo($"[快捷键] 不稳定空间：{(vm.UnstableSpaceEnabled ? "开启" : "关闭")}");
            }));
            HotKeys.Add(realtime);

            // 自动化：录制回放与 JS 脚本
            var automation = new HotKeySettingModel("自动化");
            automation.Children.Add(Item("RecordStart", "开始录制", () =>
            {
                var vm = LazyGet<TrustStar.ViewModels.Automation.RecordPageViewModel>();
                if (!vm.IsRecording && vm.ToggleRecordCommand.CanExecute(null))
                    vm.ToggleRecordCommand.Execute(null);
            }));
            automation.Children.Add(Item("RecordStop", "停止录制", () =>
            {
                var vm = LazyGet<TrustStar.ViewModels.Automation.RecordPageViewModel>();
                if (vm.IsRecording && vm.ToggleRecordCommand.CanExecute(null))
                    vm.ToggleRecordCommand.Execute(null);
            }));
            automation.Children.Add(Item("JsScriptRun", "JS 脚本：运行", () =>
            {
                var cmd = LazyGet<TrustStar.ViewModels.Automation.JsScriptViewModel>().RunCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            automation.Children.Add(Item("JsScriptStop", "JS 脚本：停止", () =>
            {
                var cmd = LazyGet<TrustStar.ViewModels.Automation.JsScriptViewModel>().StopCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            HotKeys.Add(automation);

            // 页面导航
            var navigation = new HotKeySettingModel("页面导航");
            navigation.Children.Add(Item("NavStart", "启动页", () => Navigate(typeof(StartPage))));
            navigation.Children.Add(Item("NavRealtimeTrigger", "实时触发页", () => Navigate(typeof(RealtimeTriggerPage))));
            navigation.Children.Add(Item("NavVersionActivity", "版本活动页", () => Navigate(typeof(VersionActivityPage))));
            navigation.Children.Add(Item("NavBuffMonitor", "Buff 监控页", () => Navigate(typeof(BuffMonitorPage))));
            navigation.Children.Add(Item("NavDungeonMonitor", "副本监控页", () => Navigate(typeof(DungeonMonitorPage))));
            navigation.Children.Add(Item("NavSettings", "设置页", () => Navigate(typeof(SettingsPage))));
            HotKeys.Add(navigation);

            // 版本活动：软弹弹问答时间
            var activity = new HotKeySettingModel("版本活动");
            activity.Children.Add(Item("SoftballQuizToggle", "软弹弹问答时间：启动 / 停止", () =>
            {
                var vm = LazyGet<SoftballQuizViewModel>();
                if (vm.IsActivityRunning)
                {
                    vm.StopActivity();
                    _log.LogInfo("[快捷键] 软弹弹问答时间：已停止");
                }
                else
                {
                    if (vm.StartActivity())
                        _log.LogInfo("[快捷键] 软弹弹问答时间：已启动");
                }
            }));
            activity.Children.Add(Item("SoftballQuizPreview", "软弹弹问答时间：预览遮罩", () =>
            {
                var cmd = LazyGet<SoftballQuizViewModel>().PreviewOverlayCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            activity.Children.Add(Item("SoftballQuizReloadBank", "软弹弹问答时间：重新加载题库", () =>
            {
                var cmd = LazyGet<SoftballQuizViewModel>().ReloadBankCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            activity.Children.Add(Item("SoftballQuizReset", "软弹弹问答时间：清除当前题目", () =>
            {
                var cmd = LazyGet<SoftballQuizViewModel>().ResetQuizCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            HotKeys.Add(activity);

            // 副本监控
            var dungeon = new HotKeySettingModel("副本监控");
            dungeon.Children.Add(Item("DungeonPreview", "显示 / 隐藏遮罩", () =>
            {
                var cmd = LazyGet<DungeonMonitorViewModel>().TogglePreviewCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            dungeon.Children.Add(Item("DungeonResetPositions", "重置遮罩位置", () =>
            {
                var cmd = LazyGet<DungeonMonitorViewModel>().ResetOverlayPositionsCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            dungeon.Children.Add(Item("DungeonClearState", "清除状态", () =>
            {
                var cmd = LazyGet<DungeonMonitorViewModel>().ClearStateCommand;
                if (cmd.CanExecute(null)) cmd.Execute(null);
            }));
            HotKeys.Add(dungeon);

            // 工具箱 · 开发者工具（移植自 TrustNTE 工具箱 → 开发者工具）：
            // 截图热键 + 图片编辑器各工具热键；编辑器未打开时静默跳过，不抢焦点。
            var toolkit = new HotKeySettingModel("工具箱");
            var devTools = new HotKeySettingModel("开发者工具");
            devTools.Children.Add(Item("ToolkitScreenshot", "截图", TriggerToolkitScreenshot));
            var imgEditor = new HotKeySettingModel("图片编辑器");
            imgEditor.Children.Add(Item("EditorMoveCanvas", "移动画布", () => EditorAction("移动画布", vm => vm.SetToolByHotkey(EditorTool.Move))));
            imgEditor.Children.Add(Item("EditorMoveSelection", "移动选区", () => EditorAction("移动选区", vm => vm.SetToolByHotkey(EditorTool.MoveSelection))));
            imgEditor.Children.Add(Item("EditorRectSelect", "矩形选框", () => EditorAction("矩形选框", vm => vm.SetToolByHotkey(EditorTool.Rect))));
            imgEditor.Children.Add(Item("EditorCircleSelect", "圆形选框", () => EditorAction("圆形选框", vm => vm.SetToolByHotkey(EditorTool.Circle))));
            imgEditor.Children.Add(Item("EditorMagicWand", "魔术棒", () => EditorAction("魔术棒", vm => vm.SetToolByHotkey(EditorTool.MagicWand))));
            imgEditor.Children.Add(Item("EditorBrush", "画笔工具", () => EditorAction("画笔工具", vm => vm.SetToolByHotkey(EditorTool.Brush))));
            imgEditor.Children.Add(Item("EditorFillBucket", "油漆桶", () => EditorAction("油漆桶", vm => vm.SetToolByHotkey(EditorTool.Fill))));
            imgEditor.Children.Add(Item("EditorPickColor", "吸管", () => EditorAction("吸管", vm => vm.SetToolByHotkey(EditorTool.Pick))));
            imgEditor.Children.Add(Item("EditorZoomIn", "放大", () => EditorAction("放大", vm => vm.ZoomInCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorZoomOut", "缩小", () => EditorAction("缩小", vm => vm.ZoomOutCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorZoomActual", "1:1", () => EditorAction("1:1", vm => vm.ZoomActualSizeCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorAutoCrop", "剪裁", () => EditorAction("剪裁", vm => vm.AutoCropCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorDeleteOutside", "删选区外", () => EditorAction("删选区外", vm => vm.DeleteOutsideCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorClearSel", "取消选区", () => EditorAction("取消选区", vm => vm.ClearSelCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorUndo", "撤销", () => EditorAction("撤销", vm => vm.UndoCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorRedo", "重做", () => EditorAction("重做", vm => vm.RedoCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorRevert", "还原", () => EditorAction("还原", vm => vm.RevertCommand.Execute(null))));
            imgEditor.Children.Add(Item("EditorCapture", "截图到编辑器", TriggerEditorCapture));
            devTools.Children.Add(imgEditor);
            toolkit.Children.Add(devTools);
            HotKeys.Add(toolkit);
        }

        private static HotKeySettingModel Item(string id, string name, Action action) => new(name, id, action);

        private void Navigate(Type pageType)
        {
            RunOnUi(() => _ = _windows.ShowPageAsync(pageType));
        }
        // ────────────── 工具箱 · 开发者工具热键动作 ──────────────

        /// <summary>工具箱截图热键：只探测不弹窗；引擎未就绪静默跳过，直接交给单例 VM 后台抓帧按截图器设置落盘。</summary>
        private void TriggerToolkitScreenshot()
        {
            try
            {
                if (!EngineGuard.IsReady)
                {
                    _log.LogDebug("[热键] 工具箱截图跳过：截图引擎未就绪（静默，不弹引导窗）");
                    return;
                }
                LazyGet<DevToolsWindowViewModel>().AutoScreenshotFromHotkey();
            }
            catch (Exception ex)
            {
                _log.LogError($"[热键] 工具箱截图失败: {ex.Message}");
            }
        }

        /// <summary>编辑器截图热键：编辑器没开 → 静默跳过；开着 → 抓最新游戏帧换入画布。</summary>
        private void TriggerEditorCapture()
        {
            try
            {
                if (!LazyGet<ImageEditorWindowService>().IsOpen)
                {
                    _log.LogDebug("[热键] 截图到编辑器跳过：编辑器未打开（静默）");
                    return;
                }
                if (!EngineGuard.IsReady)
                {
                    _log.LogDebug("[热键] 截图到编辑器跳过：截图引擎未就绪（静默）");
                    return;
                }
                LazyGet<DevToolsWindowViewModel>().CaptureToEditorFromHotkey();
            }
            catch (Exception ex)
            {
                _log.LogError($"[热键] 截图到编辑器失败: {ex.Message}");
            }
        }

        /// <summary>图片编辑器热键统一入口：编辑器没开 → 静默跳过；开着 → 执行与按钮同款的操作。</summary>
        private void EditorAction(string name, Action<ScreenshotEditorViewModel> act)
        {
            try
            {
                if (!LazyGet<ImageEditorWindowService>().IsOpen)
                {
                    _log.LogDebug($"[热键] 图片编辑器[{name}] 跳过：编辑器未打开（静默）");
                    return;
                }
                act(LazyGet<ScreenshotEditorViewModel>());
            }
            catch (Exception ex)
            {
                _log.LogError($"[热键] 图片编辑器[{name}] 执行失败: {ex.Message}");
            }
        }
    }
}