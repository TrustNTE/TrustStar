using System.Windows;
using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IWindowService
    {
        void ShowLogWindow();
        void ShowUpdateWindow();
        void ShowMainWindow();
        void ShowPlayerDetailWindow(PlayerStatData player);
        void ShowRankingWindow();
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
    }

    public interface IDialogService
    {
        bool Confirm(string title, string message);
        void ShowInfo(string title, string message);
        void ShowError(string title, string message);
    }
}