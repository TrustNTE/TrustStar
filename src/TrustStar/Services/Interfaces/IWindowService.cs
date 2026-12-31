using System.Windows;
using TrustStar.Models;

namespace TrustStar.Services.Interfaces
{
    public interface IWindowService
    {
        void ShowLogWindow(Action? onClosed = null);
        void CloseLogWindow();
        bool? ShowUpdateWindow(ViewModels.UpdateWindowViewModel viewModel);
        bool ShowMirrorDisclaimerDialog();
        string? ShowMirrorCdkInputDialog();
        void ShowMainWindow();
        void HideMainWindow();
        void ExitApplication();

        /// <summary>打开「关于 TrustStar」窗口（移植自 TrustSP 设置页）。</summary>
        void ShowAboutWindow();

        /// <summary>打开字体包下载进度窗口（移植自 TrustSP 设置页）。</summary>
        void ShowFontDownloadDialog(ViewModels.FontDownloadWindowViewModel viewModel);
        void ShowPlayerDetailWindow(PlayerStatData player, RankingMetric metric, int rank);
        void ShowRankingWindow();

        /// <summary>打开独立战斗历史窗口（排行顶栏「历史」入口）：查看已保存的场地 ID / Boss 名 / 玩家数据。</summary>
        void ShowBattleHistoryWindow();

        /// <summary>打开独立的模组计算器窗口（不挂 Owner，作为顶层窗口存在并显示任务栏按钮）。</summary>
        void ShowModuleCalculatorWindow();

        /// <summary>
        /// 打开「战斗监控台」独立窗口（工具箱「战斗监控台」卡片直接进入）：
        /// 信息面板（人物属性 / 职业流派）、Buff 监控、技能监控、赛季因子监控、副本监控（队友列表 / 敌人技能倒计时）。
        /// </summary>
        void ShowPersonalPanelWindow();

        void ShowCapturePreviewWindow(ViewModels.CaptureEngineViewModel viewModel);
        void CloseCapturePreviewWindow();
        void ShowCapturePipWindow(ViewModels.CaptureEngineViewModel viewModel, int corner, IntPtr gameHwnd);
        void HideCapturePipWindow();

        /// <summary>在已绑定的游戏窗口客户区内显示软弹弹问答遮罩（复用 OverlayHostWindow）。</summary>
        void ShowSoftballQuizOverlay();

        /// <summary>隐藏软弹弹问答遮罩。</summary>
        void HideSoftballQuizOverlay();

        /// <summary>设置软弹弹问答遮罩在游戏客户区内的停靠位置（左上/中上/右上/正中/左下/中下/右下）。</summary>
        void SetSoftballQuizOverlayAnchor(OverlayAnchor anchor);

        /// <summary>题目内容变化后刷新遮罩卡片尺寸与位置（只覆盖卡片所需区域，非全屏遮罩）。</summary>
        void RefreshSoftballQuizOverlay();

        Task ShowPageAsync(Type pageType);

        /// <summary>用软件内文档阅读器打开 Markdown 说明文档；可指定宿主窗口，避免置顶的分身窗口挡住阅读器。</summary>
        void ShowDocViewerDialog(string title, string markdown, Window? owner = null);
    }

    public interface IDialogService
    {
        bool Confirm(string title, string message);
        void ShowInfo(string title, string message);

        /// <summary>异步信息提示框（Task 包装，供 async ViewModel 使用）。</summary>
        Task ShowInfoAsync(string title, string message);
        void ShowError(string title, string message);

        /// <summary>弹出取色对话框，返回 #RRGGBB；用户取消时返回 null。</summary>
        string? PickColor(string currentHex);

        /// <summary>异步确认框（Task 包装，供 async ViewModel 使用）；返回 true = 用户点了主按钮。</summary>
        Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消");

        /// <summary>弹出文本输入框（重命名等场景）；用户确认返回输入文本，取消返回 null。</summary>
        Task<string?> ShowInputAsync(string title, string? initialText = null);
    }
}