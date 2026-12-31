using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Services.DevTools;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.Toolbox
{
    /// <summary>工具箱页：集中放置常用工具入口（DPS 统计、模组计算器、战斗监控台、开发者工具）。</summary>
    public partial class ToolboxPageViewModel : ObservableObject
    {
        private readonly IWindowService _windows;
        private readonly DevToolsWindowService _devTools;

        [ObservableProperty]
        private string _statusText = "选择一个工具开始使用";

        public ToolboxPageViewModel(IWindowService windows, DevToolsWindowService devTools)
        {
            _windows = windows;
            _devTools = devTools;
        }

        /// <summary>DPS 统计：复用已有的伤害排行独立窗口（含截图引擎前置校验）。</summary>
        [RelayCommand]
        private void OpenDpsStatistics()
        {
            _windows.ShowRankingWindow();
        }

        /// <summary>模组计算器：打开独立窗口，读取抓包模组库存并计算最优搭配。</summary>
        [RelayCommand]
        private void OpenModuleCalculator()
        {
            _windows.ShowModuleCalculatorWindow();
        }

        /// <summary>战斗监控台：打开集成的「战斗监控台」大窗口（人物属性、职业流派、Buff / 技能 / 赛季因子监控、副本监控）。</summary>
        [RelayCommand]
        private void OpenMonitorDisplay()
        {
            _windows.ShowPersonalPanelWindow();
        }

        /// <summary>开发者工具（移植自 TrustNTE 工具箱）：取色器 / 截图器 / 图像编辑器独立窗口，依赖截图引擎。</summary>
        [RelayCommand]
        private void OpenDevTools()
        {
            _devTools.ShowDevTools();
        }
    }
}
