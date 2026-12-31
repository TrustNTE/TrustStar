using System;

namespace TrustStar.ViewModels
{
    public partial class SettingsViewModel
    {
        private bool _pendingDpsRankingDisplayFocus;

        /// <summary>需要展开并定位到「DPS 统计与排行显示」卡片时触发；设置页已加载时直接响应。</summary>
        public event Action? DpsRankingDisplayFocusRequested;

        /// <summary>请求设置页展开并滚动到「DPS 统计与排行显示」卡片。</summary>
        public void RequestDpsRankingDisplayFocus()
        {
            _pendingDpsRankingDisplayFocus = true;
            DpsRankingDisplayFocusRequested?.Invoke();
        }

        /// <summary>页面加载或事件响应时取走挂起的聚焦请求，避免请求早于页面创建而丢失。</summary>
        public bool ConsumeDpsRankingDisplayFocus()
        {
            bool pending = _pendingDpsRankingDisplayFocus;
            _pendingDpsRankingDisplayFocus = false;
            return pending;
        }
    }
}