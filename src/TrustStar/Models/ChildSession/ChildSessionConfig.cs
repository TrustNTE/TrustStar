namespace TrustStar.Models.ChildSession
{
    /// <summary>
    /// 桌面分身窗口的持久化设置。
    /// 将窗口位置与显示偏好独立成配置对象，避免与主界面设置混杂，也便于子实例共享同一份配置。
    /// </summary>
    public sealed class ChildSessionConfig
    {
        /// <summary>普通窗口模式的屏幕物理像素位置，用于下次打开时恢复布局。</summary>
        public WindowPositionConfig? NormalWindowPosition { get; set; }

        /// <summary>小窗模式的屏幕物理像素位置，和普通窗口分别记忆，切换模式时不会互相覆盖。</summary>
        public WindowPositionConfig? SmallWindowPosition { get; set; }

        /// <summary>桌面分身窗口是否处于小窗口模式；窗口控制中心与启动页卡片共享并持久化该状态。</summary>
        public bool SmallWindowModeEnabled { get; set; }

        public const string CaptureStopBehaviorAutoStop = "自动停止";
        public const string CaptureStopBehaviorPrompt = "弹窗提示";

        /// <summary>截图引擎停止时对桌面分身的处理方式：自动停止 / 弹窗提示，默认弹窗提示。</summary>
        public string CaptureStopBehavior { get; set; } = CaptureStopBehaviorPrompt;

        /// <summary>桌面分身窗口是否置顶；需要一边看分身画面一边操作主界面时保持置顶更方便。</summary>
        public bool TopmostEnabled { get; set; }

        /// <summary>RDP 画面是否随窗口大小自适应缩放；关闭时按 1:1 显示。</summary>
        public bool SmartSizingEnabled { get; set; } = true;

        /// <summary>窗口是否保持 16:9 宽高比，避免窗口被拖成非常规比例后游戏画面变形。</summary>
        public bool KeepAspectRatio { get; set; } = true;

        /// <summary>Alt+Tab、Windows 键等系统组合键是否发送到桌面分身；关闭后这些按键在本机生效。</summary>
        public bool SendSystemShortcutsToRemote { get; set; } = true;

        /// <summary>桌面分身的远程音频是否静音；只影响分身，不影响本机其他程序的声音。</summary>
        public bool AudioMuted { get; set; }

        /// <summary>观看模式：只显示画面、不把本机键鼠送进桌面分身，适合只查看状态时避免误操作。</summary>
        public bool WatchModeEnabled { get; set; }

        /// <summary>RDP 桌面分辨率宽度（仅使用 16:9 预设档位）；切换时会自动重连 RDP 而不注销子会话。</summary>
        public int DesktopWidth { get; set; } = 1920;

        /// <summary>RDP 桌面分辨率高度。</summary>
        public int DesktopHeight { get; set; } = 1080;

        /// <summary>桌面分身窗口是否以无边框全屏显示。</summary>
        public bool FullScreenEnabled { get; set; }
    }

    /// <summary>窗口在屏幕上的物理像素位置。</summary>
    public sealed class WindowPositionConfig
    {
        public int Left { get; set; }
        public int Top { get; set; }

        public WindowPositionConfig()
        {
        }

        public WindowPositionConfig(int left, int top)
        {
            Left = left;
            Top = top;
        }
    }
}