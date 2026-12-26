namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 游戏内日志遮罩与快捷键提示的统一调度服务：
    /// 管理悬浮日志窗、快捷键提示窗的创建、显隐、配置应用、位置跟随和 ALT 拖动状态。
    /// 默认遮罩开启，绑定游戏窗口后自动显示在左侧预设位置；仅有截图引擎启动期间才显示，停止截图后隐藏。
    /// </summary>
    public interface ILogOverlayService : IDisposable
    {
        /// <summary>把当前配置（位置/透明度/显示级别/开关/快捷键提示参数）应用到遮罩窗口。</summary>
        void RefreshFromConfig();

        /// <summary>切换 ALT 移动模式（勾选后允许 ALT + 左键拖动日志位置，3 分钟自动取消由界面页控制）。</summary>
        void SetMoveMode(bool enabled);

        /// <summary>重新收集已绑定的快捷键并刷新快捷键提示遮罩。</summary>
        void RefreshHotkeyHints();
    }
}