namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 游戏窗口客户区在屏幕上的位置与可见状态（坐标均为屏幕物理像素；DpiScale = DPI / 96）。
    /// </summary>
    public readonly record struct WindowClientBounds(
        int Left,
        int Top,
        int Width,
        int Height,
        double DpiScale,
        bool IsVisible,
        bool IsForeground)
    {
        public static WindowClientBounds Empty { get; } = new(0, 0, 0, 0, 1.0, false, false);
    }

    /// <summary>
    /// 游戏窗口句柄绑定服务：单独封装「查找/绑定《星痕共鸣》窗口 → 持续跟踪客户区矩形/DPI/最小化/前台状态」，
    /// 供游戏内遮罩、定位、画中画等其他功能直接复用，不需要各自重复 P/Invoke 轮询。
    /// 实现内部使用后台轮询，事件可能在后台线程触发，订阅方需自行切回 UI 线程。
    /// </summary>
    public interface IGameWindowBindingService : IDisposable
    {
        /// <summary>当前绑定的窗口句柄；未绑定或窗口已关闭时为 IntPtr.Zero。</summary>
        IntPtr Handle { get; }

        bool IsBound { get; }

        /// <summary>窗口存在且可见、未最小化。</summary>
        bool IsGameVisible { get; }

        bool IsGameForeground { get; }

        string WindowTitle { get; }

        WindowClientBounds ClientBounds { get; }

        /// <summary>游戏窗口客户区宽度（屏幕物理像素；未绑定或不可见时为 0）。供遮罩定位/自适应布局直接取用。</summary>
        int ClientWidth { get; }

        /// <summary>游戏窗口客户区高度（屏幕物理像素；未绑定或不可见时为 0）。供遮罩定位/自适应布局直接取用。</summary>
        int ClientHeight { get; }

        /// <summary>绑定句柄变化（绑定成功 / 解除绑定 / 目标窗口关闭）。</summary>
        event Action? BindingChanged;

        /// <summary>窗口位置、尺寸、DPI、可见性或前台状态发生变化。</summary>
        event Action? BoundsChanged;

        /// <summary>绑定指定窗口句柄；句柄无效或窗口不存在时返回 false。</summary>
        bool Bind(IntPtr hwnd);

        /// <summary>
        /// 自动查找《星痕共鸣》窗口（进程 Star / 类名 UnityWndClass / 标题「星痕共鸣」）并绑定。
        /// quiet=true 时未找到窗口不写 WARN 日志（供定时自动绑定探测使用）。
        /// </summary>
        bool BindToGameWindow(bool quiet = false);

        /// <summary>解除绑定并停止跟踪。</summary>
        void Unbind();

        /// <summary>立即刷新一次窗口状态（绑定后立刻取到矩形）。</summary>
        void Refresh();

        /// <summary>尝试把已绑定的游戏窗口切回前台（必要时恢复最小化），返回最终是否处于前台。</summary>
        bool ActivateGameWindow();

        /// <summary>
        /// 临时强制置顶并激活游戏窗口（最小化/隐藏则先恢复），用于物理按键、点击前防止窗口不在最前导致输入失效；
        /// 返回最终是否处于前台。只是临时置顶：操作完成后必须调用 <see cref="ReleaseTopMost"/> 释放，不要一直强占窗口置顶。
        /// </summary>
        bool ForceTopMostForeground();

        /// <summary>释放 <see cref="ForceTopMostForeground"/> 加的临时置顶（窗口原本就已置顶时不会取消其置顶）。</summary>
        void ReleaseTopMost();
    }
}