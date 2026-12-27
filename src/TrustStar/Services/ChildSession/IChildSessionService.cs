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

        string StatusText { get; }
        bool IsDesktopVisible { get; }
        int ConnectedState { get; }
        uint? ChildSessionId { get; }

        bool SendSystemShortcutsToRemote { get; }
        bool TopmostEnabled { get; }
        bool SmartSizingEnabled { get; }
        bool KeepAspectRatio { get; }
        bool AudioMuted { get; }
        bool WatchModeEnabled { get; }

        WindowPositionConfig? NormalWindowPosition { get; set; }
        WindowPositionConfig? SmallWindowPosition { get; set; }

        bool HasEnvironmentIssue { get; }
        string EnvironmentIssueSummary { get; }

        /// <summary>当前是否已有活动的桌面分身会话；主程序退出前依靠它保证先关分身再退主程序。</summary>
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
        bool SetSendSystemShortcutsToRemote(bool enabled);
        bool SetAudioMuted(bool muted);
        void SetWatchModeEnabled(bool enabled);

        /// <summary>在桌面分身的子会话中启动当前程序。</summary>
        Task LaunchSelfAsync();

        /// <summary>在桌面分身的子会话中通过 WeGame 打开《星痕共鸣》启动页。</summary>
        Task LaunchWeGameAsync();

        /// <summary>在桌面分身的子会话中以管理员权限启动任意 .exe 程序。</summary>
        Task LaunchExecutableAsync(string executablePath);

        /// <summary>断开 RDP、注销桌面分身会话并隐藏分身窗口。</summary>
        Task LogoffAndHideAsync(uint? expectedSessionId = null);

        void RefreshState(string? operationMessage = null);
        void RefreshEnvironmentCheck();
    }
}