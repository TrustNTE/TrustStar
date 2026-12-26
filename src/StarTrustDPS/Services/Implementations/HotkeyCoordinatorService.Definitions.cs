using StarTrustDPS.Models.Hotkey;
using StarTrustDPS.ViewModels;
using StarTrustDPS.ViewModels.DungeonMonitor;
using StarTrustDPS.Views.Pages;

namespace StarTrustDPS.Services.Implementations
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
        }

        private static HotKeySettingModel Item(string id, string name, Action action) => new(name, id, action);

        private void Navigate(Type pageType)
        {
            RunOnUi(() => _ = _windows.ShowPageAsync(pageType));
        }
    }
}