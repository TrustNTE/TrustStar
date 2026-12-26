using System;

namespace StarTrustDPS.ViewModels
{
    public partial class StartPageViewModel
    {
        private bool _pendingCaptureFocus;

        /// <summary>需要把启动页滚动并展开到截图器配置时触发；页面已加载时直接响应。</summary>
        public event Action? CaptureFocusRequested;

        /// <summary>处理来自引导窗、文档等组件的内部跳转指令。</summary>
        public void HandleAppNavigation(string target)
        {
            switch (target)
            {
                case "goto-interval":
                case "goto-engine":
                    // 目标为抓帧间隔/截图引擎时展开截图设置面板并定位到截图器卡片
                    if (!CaptureEngine.IsCaptureExpanderExpanded)
                        CaptureEngine.IsCaptureExpanderExpanded = true;
                    _pendingCaptureFocus = true;
                    CaptureFocusRequested?.Invoke();
                    break;
            }
        }

        /// <summary>页面加载时取走导航前挂起的聚焦请求，避免首次导航时事件早于页面创建而丢失。</summary>
        public bool ConsumeCaptureFocusRequest()
        {
            bool pending = _pendingCaptureFocus;
            _pendingCaptureFocus = false;
            return pending;
        }
    }
}