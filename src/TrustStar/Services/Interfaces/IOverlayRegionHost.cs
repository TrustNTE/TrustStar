using System.Windows;

namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 可复用的「自由定位遮罩区域」宿主：按区域 Key 管理多个 DraggableOverlayWindow（点击穿透 + ALT 拖动 + 默认贴客户区右边）。
    /// 副本监控的队友列表区 / 敌人技能倒计时区用它；其他副本、其他功能也可以直接 Show(自己的区域Key, 内容, 默认顶部偏移) 叠局部遮罩。
    /// </summary>
    public interface IOverlayRegionHost
    {
        /// <summary>
        /// 显示区域：首次调用创建宿主窗口并注入内容，之后复用。
        /// defaultTopDip 只在区域没有自定义位置时生效；defaultLeftDip=null 时默认贴客户区右边，指定后默认贴 clientLeft。
        /// </summary>
        /// <param name="showOnlyWhenGameForeground">true 时仅游戏窗口处于前台才显示，切走/最小化/隐藏立即消失，切回自动恢复。</param>
        void Show(string regionKey, FrameworkElement content, double defaultTopDip, double? defaultLeftDip = null, bool showOnlyWhenGameForeground = false);

        /// <summary>隐藏区域（宿主窗口保留，下次 Show 复用）。</summary>
        void Hide(string regionKey);

        /// <summary>隐藏全部区域。</summary>
        void HideAll();

        /// <summary>内容尺寸变化后刷新区域的位置/大小（无变化时跳过）。</summary>
        void Refresh(string regionKey);

        /// <summary>设置区域自定义位置（相对游戏客户区左上角 DIP）；传 null 回到默认（贴右边）。</summary>
        void SetCustomOffset(string regionKey, double? xDip, double? yDip);

        /// <summary>用户拖动结束后报告新的自定义偏移（相对游戏客户区左上角 DIP），用于持久化到配置。</summary>
        event Action<string, double, double>? OffsetCommitted;

        /// <summary>区域当前是否处于显示状态。</summary>
        bool IsShown(string regionKey);
    }
}