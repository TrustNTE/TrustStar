using TrustStar.Models.ChildSession;

namespace TrustStar.Services.ChildSession
{
    /// <summary>
    /// 桌面分身服务：管理 RDP 子会话的创建、连接、设置应用与注销。
    /// </summary>
    public interface IChildSessionService : IDisposable
    {
        event EventHandler? StateChanged;
        event EventHandler<ChildSessionConnectionFailedEventArgs>? ConnectionFailed;
        event EventHandler? SystemShortcutsReconnectCompleted;
        event EventHandler? AudioReconnectCompleted;
        event EventHandler? ResolutionReconnectCompleted;

        string StatusText { get; }
        bool IsDesktopVisible { get; }
        int ConnectedState { get; }
        uint? ChildSessionId { get; }

        /// <summary>当前子会话是否由本程序创建并负责清理；其他工具创建的分身不应被退出流程或注销操作误杀。</summary>
        bool IsOwnedChildSessionActive { get; }

        bool SendSystemShortcutsToRemote { get; }
        bool TopmostEnabled { get; }
        bool SmartSizingEnabled { get; }
        bool KeepAspectRatio { get; }
        bool AudioMuted { get; }
        bool WatchModeEnabled { get; }
        bool FullScreenEnabled { get; }
        bool SmallWindowModeEnabled { get; }
        string CaptureStopBehavior { get; }
        int DesktopWidth { get; }
        int DesktopHeight { get; }

        bool HasSavedCredential { get; }
        string? SavedCredentialUserName { get; }

        WindowPositionConfig? NormalWindowPosition { get; set; }
        WindowPositionConfig? SmallWindowPosition { get; set; }

        bool HasEnvironmentIssue { get; }
        string EnvironmentIssueSummary { get; }

        /// <summary>当前是否有由本程序管理的活动桌面分身会话；主程序退出时可据此同步清理。</summary>
        bool HasActiveChildSession();

        bool IsRdpWrapperEnabled();

        Task StartAsync();
        void ShowWindow();
        void HideWindow();
        void ShowChildSessionDesktop();
        void ShowChildSessionTaskView();
        void SetSmartSizing(bool enabled);
        void SetKeepAspectRatio(bool enabled);
        void SetTopmost(bool enabled);
        void SetFullScreen(bool enabled);
        bool SetDesktopResolution(int width, int height);
        bool SetSendSystemShortcutsToRemote(bool enabled);
        bool SetAudioMuted(bool muted);
        void SetWatchModeEnabled(bool enabled);
        void SetSmallWindowMode(bool enabled);
        void SetCaptureStopBehavior(string behavior);

        /// <summary>弹出 Windows 凭据输入框并保存自动登录凭据；用户取消返回 false。</summary>
        bool PromptAndSaveCredential(IntPtr ownerWindowHandle);

        /// <summary>清除已保存的自动登录凭据。</summary>
        bool ClearSavedCredential();

        /// <summary>在桌面分身的子会话中启动当前程序。</summary>
        Task LaunchSelfAsync();

        /// <summary>在桌面分身的子会话中通过 WeGame 打开《星痕共鸣》启动页。</summary>
        Task LaunchWeGameAsync();

        /// <summary>在桌面分身的子会话中以管理员权限启动任意 .exe 程序。</summary>
        Task LaunchExecutableAsync(string executablePath);

        /// <summary>断开 RDP、注销归属于本程序的桌面分身会话并隐藏分身窗口。</summary>
        Task LogoffAndHideAsync(uint? expectedSessionId = null);

        /// <summary>断开 RDP、注销归属于本程序的桌面分身会话并关闭分身窗口（点击窗口关闭按钮时使用）。</summary>
        Task LogoffForWindowCloseAsync(uint? expectedSessionId = null);

        /// <summary>命令行启动时追加给子实例的参数。</summary>
        string? ExtraChildSessionArguments { get; set; }

        /// <summary>子实例中的 TrustStar 退出后，自动注销桌面分身（用于命令行无人值守任务）。</summary>
        bool AutoLogoffWhenChildTrustStarExits { get; set; }

        void RefreshState(string? operationMessage = null);
        void RefreshEnvironmentCheck();
    }
}