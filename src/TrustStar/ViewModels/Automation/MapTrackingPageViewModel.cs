using System;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Services.Automation;

namespace TrustStar.ViewModels.Automation
{
    /// <summary>
    /// 地图追踪页：UI 结构完整保留，玩家朝向卡片基于玩家状态实时计算朝向；
    /// 抓包定位与录制追踪内容暂以 TODO 占位，后续接入。
    /// </summary>
    public partial class MapTrackingPageViewModel : ObservableObject
    {
        private readonly IPlayerHeadingService _headingService;

        [ObservableProperty]
        private bool _isHeadingDetectionEnabled;

        [ObservableProperty]
        private string _headingStatus = "玩家朝向未开启";

        [ObservableProperty]
        private string _headingConfidenceText = "来源：玩家状态";

        [ObservableProperty]
        private string _headingDegreesText = "--";

        public string PositionStatus => "TODO";
        public string PositionCoordinates => "TODO";
        public bool IsPositionCaptureEnabled => false;

        [ObservableProperty]
        private bool _isPathTrackingExpanded;

        public MapTrackingPageViewModel(IPlayerHeadingService headingService)
        {
            _headingService = headingService;
            _headingService.HeadingChanged += OnHeadingChanged;
            _headingService.StatusChanged += OnStatusChanged;
            RefreshHeadingText();
        }

        partial void OnIsHeadingDetectionEnabledChanged(bool value)
        {
            if (value) _headingService.Start();
            else _headingService.Stop();
            RefreshHeadingText();
        }

        [RelayCommand]
        private void DetectHeadingOnce() => RefreshHeadingText();

        [RelayCommand]
        private void OpenPositionMap()
        {
            // TODO：打开地图窗口
        }

        private void OnHeadingChanged(PlayerHeading heading)
        {
            var dispatcher = Application.Current?.Dispatcher;
            void Apply()
            {
                HeadingDegreesText = $"{heading.HeadingDegrees:F1}°";
                HeadingStatus = "已获取玩家朝向";
            }
            if (dispatcher == null || dispatcher.CheckAccess()) Apply();
            else dispatcher.BeginInvoke(Apply);
        }

        private void OnStatusChanged(string text)
        {
            var dispatcher = Application.Current?.Dispatcher;
            void Apply() => HeadingStatus = text;
            if (dispatcher == null || dispatcher.CheckAccess()) Apply();
            else dispatcher.BeginInvoke(Apply);
        }

        private void RefreshHeadingText()
        {
            var latest = _headingService.Latest;
            if (latest != null && _headingService.IsRunning)
            {
                HeadingDegreesText = $"{latest.HeadingDegrees:F1}°";
                HeadingStatus = "已获取玩家朝向";
            }
            else
            {
                HeadingDegreesText = "--";
                HeadingStatus = _headingService.IsRunning ? "等待玩家朝向数据…" : "玩家朝向未开启";
            }
        }
    }
}