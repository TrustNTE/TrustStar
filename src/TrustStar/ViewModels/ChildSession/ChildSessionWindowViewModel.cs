using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using TrustStar.Helpers.Presentation;
using TrustStar.Models.ChildSession;
using TrustStar.Services.ChildSession;
using TrustStar.Services.Interfaces;
using TrustStar.Views.ChildSession;
using Wpf.Ui.Controls;

namespace TrustStar.ViewModels.ChildSession
{
    /// <summary>
    /// 桌面分身窗口的视图模型。
    /// 连接、重试、会话生命周期全部由服务层负责，这里只维护界面状态并把用户操作转成服务调用，
    /// 使窗口关闭或隐藏后服务仍能独立保持 RDP 会话。
    /// </summary>
    public partial class ChildSessionWindowViewModel : ObservableObject, IDisposable
    {
        private const double DefaultWindowWidth = 1280d;
        private const double SmallWindowWidth = 500d;

        private readonly IChildSessionService _childSessionService;
        private readonly IWindowService _windowService;
        private readonly DispatcherTimer _notificationTimer;
        private bool _startRequested;
        private ChildSessionDiagnosticsWindow? _diagnosticsWindow;
        private bool _disposed;

        [ObservableProperty]
        private bool _isDiagnosticsSuggested;

        [ObservableProperty]
        private Brush _connectionStatusBrush = Brushes.Red;

        [ObservableProperty]
        private string _connectionStatusToolTip = "桌面分身未启动";

        [ObservableProperty]
        private string _connectionStatusTitle = "桌面分身尚未启动";

        [ObservableProperty]
        private string _connectionStatusDescription = "点击“启动并连接”，TrustStar 将创建独立桌面并建立 RDP 连接。";

        [ObservableProperty]
        private string _rdpStatusText = "RDP 未连接";

        [ObservableProperty]
        private string _childSessionStatusText = "桌面分身会话未创建";

        [ObservableProperty]
        private bool _isRdpConnected;

        [ObservableProperty]
        private bool _isConnectionPromptVisible = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsSessionInteractionEnabled))]
        private bool _isSessionClosing;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(TopmostButtonToolTip))]
        private bool _isTopmost;

        [ObservableProperty]
        private bool _isAdaptive = true;

        [ObservableProperty]
        private bool _isOneToOne;

        [ObservableProperty]
        private bool _keepAspectRatio = true;

        [ObservableProperty]
        private WindowPositionConfig? _normalWindowPosition;

        [ObservableProperty]
        private WindowPositionConfig? _smallWindowPosition;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(WindowSizeModeMenuHeader))]
        [NotifyPropertyChangedFor(nameof(WindowSizeModeMenuToolTip))]
        [NotifyPropertyChangedFor(nameof(WindowResizeTargetWidth))]
        private bool _isSmallWindowMode;

        [ObservableProperty]
        private bool _sendSystemShortcutsToRemote = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(WatchModeMenuHeader))]
        [NotifyPropertyChangedFor(nameof(WatchModeMenuToolTip))]
        private bool _isWatchModeEnabled;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(AudioButtonToolTip))]
        private bool _isAudioMuted;

        [ObservableProperty]
        private bool _isNotificationOpen;

        [ObservableProperty]
        private string _notificationTitle = "";

        [ObservableProperty]
        private string _notificationMessage = "";

        [ObservableProperty]
        private InfoBarSeverity _notificationSeverity = InfoBarSeverity.Informational;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ToggleSendSystemShortcutsToRemoteCommand))]
        private bool _isSystemShortcutsReconnectPending;

        [ObservableProperty]
        [NotifyCanExecuteChangedFor(nameof(ToggleAudioMutedCommand))]
        private bool _isAudioReconnectPending;

        [ObservableProperty]
        private bool _isResolutionReconnectPending;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(FullScreenMenuHeader))]
        private bool _isFullScreen;

        [ObservableProperty]
        private bool _hasSavedCredential;

        public ObservableCollection<ChildSessionResolutionOption> ResolutionOptions { get; } = [];

        public string FullScreenMenuHeader => IsFullScreen ? "退出全屏（F11）" : "全屏模式（F11）";

        public string TopmostButtonToolTip => IsTopmost ? "取消置顶" : "置顶";

        public string AudioButtonToolTip => IsAudioMuted
            ? "开启桌面分身声音，不影响主桌面的其他程序；切换时会自动重新连接 RDP"
            : "关闭桌面分身声音，不影响主桌面的其他程序；切换时会自动重新连接 RDP";

        public string WindowSizeModeMenuHeader => IsSmallWindowMode ? "还原窗口" : "小窗口模式";

        public string WindowSizeModeMenuToolTip => IsSmallWindowMode
            ? "将桌面分身窗口还原至默认大小"
            : "将桌面分身窗口缩放至窄窗口布局，并按 16:9 比例同步缩小高度";

        public string WatchModeMenuHeader => IsWatchModeEnabled ? "控制模式" : "观看模式";

        public string WatchModeMenuToolTip => IsWatchModeEnabled
            ? "退出观看模式"
            : "桌面分身画面仅可观看，键鼠不会生效";

        public double WindowResizeTargetWidth => IsSmallWindowMode
            ? SmallWindowWidth
            : DefaultWindowWidth;

        public bool HasChildSession => _childSessionService.IsOwnedChildSessionActive;

        public bool IsSessionInteractionEnabled => !IsSessionClosing;

        public ChildSessionWindowViewModel(IChildSessionService childSessionService, IWindowService windowService)
        {
            _childSessionService = childSessionService;
            _windowService = windowService;
            _isTopmost = _childSessionService.TopmostEnabled;
            _isAdaptive = _childSessionService.SmartSizingEnabled;
            _isOneToOne = !_isAdaptive;
            _keepAspectRatio = _childSessionService.KeepAspectRatio;
            _normalWindowPosition = _childSessionService.NormalWindowPosition;
            _smallWindowPosition = _childSessionService.SmallWindowPosition;
            _isSmallWindowMode = _childSessionService.SmallWindowModeEnabled;
            _sendSystemShortcutsToRemote = _childSessionService.SendSystemShortcutsToRemote;
            _isAudioMuted = _childSessionService.AudioMuted;
            _isWatchModeEnabled = _childSessionService.WatchModeEnabled;
            _isFullScreen = _childSessionService.FullScreenEnabled;
            _hasSavedCredential = _childSessionService.HasSavedCredential;

            foreach (var preset in ChildSessionResolution.Presets)
            {
                ResolutionOptions.Add(new ChildSessionResolutionOption(preset, SelectResolution));
            }
            SyncResolutionSelection();

            _notificationTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _notificationTimer.Tick += OnNotificationTimerTick;

            _childSessionService.StateChanged += OnChildSessionStateChanged;
            _childSessionService.ConnectionFailed += OnChildSessionConnectionFailed;
            _childSessionService.SystemShortcutsReconnectCompleted += OnSystemShortcutsReconnectCompleted;
            _childSessionService.AudioReconnectCompleted += OnAudioReconnectCompleted;
            _childSessionService.ResolutionReconnectCompleted += OnResolutionReconnectCompleted;
            UpdateConnectionStatus();
        }

        partial void OnNormalWindowPositionChanged(WindowPositionConfig? value)
        {
            if (_disposed) return;
            _childSessionService.NormalWindowPosition = value;
        }

        partial void OnSmallWindowPositionChanged(WindowPositionConfig? value)
        {
            if (_disposed) return;
            _childSessionService.SmallWindowPosition = value;
        }

        public Task LogoffAndHideAsync() =>
            LogoffCoreAsync(() => _childSessionService.LogoffAndHideAsync());

        public Task LogoffForCloseAsync() =>
            LogoffCoreAsync(() => _childSessionService.LogoffForWindowCloseAsync());

        private async Task LogoffCoreAsync(Func<Task> logoffAction)
        {
            if (IsSessionClosing) return;

            IsSessionClosing = true;
            UpdateConnectionStatus();
            try
            {
                // 先让“正在关闭”状态完成一次渲染，再执行可能耗时的注销操作，避免界面看起来无响应。
                await Dispatcher.Yield(DispatcherPriority.Render);
                await logoffAction();
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
            finally
            {
                IsSessionClosing = false;
                UpdateConnectionStatus();
            }
        }

        [RelayCommand]
        private async Task StartAsync()
        {
            // 环境检查只在用户主动打开诊断面板时执行，避免把本来可以正常连接的机器挡在启动之前。
            IsDiagnosticsSuggested = false;
            _startRequested = true;
            IsConnectionPromptVisible = false;

            try
            {
                await Dispatcher.Yield(DispatcherPriority.Background);
                await ExecuteAsync(_childSessionService.StartAsync, suggestDiagnosticsOnError: true);
            }
            finally
            {
                _startRequested = false;
                UpdateConnectionStatus();
            }
        }

        [RelayCommand]
        private void Hide() => Execute(_childSessionService.HideWindow);

        [RelayCommand]
        private void SwitchWindow() => Execute(_childSessionService.ShowChildSessionTaskView);

        [RelayCommand]
        private Task LaunchSelfAsync() => ExecuteAsync(_childSessionService.LaunchSelfAsync);

        [RelayCommand]
        private Task LaunchWeGameAsync() => ExecuteAsync(_childSessionService.LaunchWeGameAsync);

        [RelayCommand]
        private void ToggleFullScreen() => IsFullScreen = !IsFullScreen;

        partial void OnIsFullScreenChanged(bool value)
        {
            if (_disposed) return;
            try
            {
                _childSessionService.SetFullScreen(value);
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        [RelayCommand]
        private void ConfigureSavedCredential()
        {
            try
            {
                var owner = Application.Current.Windows.OfType<ChildSessionWindow>().FirstOrDefault();
                var ownerHandle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
                if (!_childSessionService.PromptAndSaveCredential(ownerHandle)) return;

                HasSavedCredential = true;
                ShowNotification(
                    "已保存自动登录密码",
                    "下次连接桌面分身时会自动使用已保存的凭据登录；密码保存在 Windows 凭据管理器中，不会写入配置文件。",
                    InfoBarSeverity.Success);
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        [RelayCommand]
        private void ClearSavedCredential()
        {
            try
            {
                if (!_childSessionService.ClearSavedCredential())
                {
                    HasSavedCredential = false;
                    return;
                }

                HasSavedCredential = false;
                ShowNotification(
                    "已清除自动登录密码",
                    "之后连接桌面分身时将使用 Windows 默认登录流程。",
                    InfoBarSeverity.Informational);
            }
            catch (Exception exception)
            {
                ShowError(exception);
            }
        }

        private void SelectResolution(ChildSessionResolution resolution)
        {
            try
            {
                var reconnectStarted = _childSessionService.SetDesktopResolution(resolution.Width, resolution.Height);
                IsResolutionReconnectPending = reconnectStarted;
                SyncResolutionSelection();
                UpdateConnectionStatus();
                ShowNotification(
                    reconnectStarted ? "正在切换桌面分辨率" : "桌面分辨率已保存",
                    reconnectStarted
                        ? $"正在切换到 {resolution.DisplayText}，RDP 会自动重新连接，分身里的程序不会退出。"
                        : $"当前没有桌面分身连接，将在下次连接时使用 {resolution.DisplayText}。",
                    InfoBarSeverity.Informational);
            }
            catch (Exception exception)
            {
                IsResolutionReconnectPending = false;
                SyncResolutionSelection();
                ShowError(exception);
            }
        }

        private void SyncResolutionSelection()
        {
            var currentWidth = _childSessionService.DesktopWidth;
            var currentHeight = _childSessionService.DesktopHeight;
            foreach (var option in ResolutionOptions)
            {
                option.IsSelected = option.Resolution.Width == currentWidth
                                    && option.Resolution.Height == currentHeight;
            }
        }

        private void OnResolutionReconnectCompleted(object? sender, EventArgs e)
        {
            if (_disposed) return;

            _ = Application.Current.Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                new Action(() =>
                {
                    if (_disposed) return;
                    IsResolutionReconnectPending = false;
                    SyncResolutionSelection();
                    UpdateConnectionStatus();
                    ShowNotification(
                        "桌面分辨率已生效",
                        $"当前桌面分身分辨率为 {_childSessionService.DesktopWidth} × {_childSessionService.DesktopHeight}。",
                        InfoBarSeverity.Success);
                }));
        }

        [RelayCommand]
        private void UseAdaptive()
        {
            if (!Execute(() => _childSessionService.SetSmartSizing(true))) return;

            IsAdaptive = true;
            IsOneToOne = false;
            OnPropertyChanged(nameof(IsAdaptive));
            OnPropertyChanged(nameof(IsOneToOne));
        }

        [RelayCommand]
        private void UseOneToOne()
        {
            if (!Execute(() => _childSessionService.SetSmartSizing(false))) return;

            IsAdaptive = false;
            IsOneToOne = true;
            OnPropertyChanged(nameof(IsAdaptive));
            OnPropertyChanged(nameof(IsOneToOne));
        }

        [RelayCommand]
        private void ToggleSmallWindowMode()
        {
            if (!Execute(() => _childSessionService.SetSmallWindowMode(!_childSessionService.SmallWindowModeEnabled))) return;
            IsSmallWindowMode = _childSessionService.SmallWindowModeEnabled;
        }

        [RelayCommand]
        private void ToggleKeepAspectRatio()
        {
            if (!Execute(() => _childSessionService.SetKeepAspectRatio(!KeepAspectRatio))) return;
            KeepAspectRatio = _childSessionService.KeepAspectRatio;
        }

        [RelayCommand(CanExecute = nameof(CanToggleSendSystemShortcutsToRemote))]
        private void ToggleSendSystemShortcutsToRemote()
        {
            try
            {
                var reconnectStarted = _childSessionService.SetSendSystemShortcutsToRemote(!SendSystemShortcutsToRemote);
                SendSystemShortcutsToRemote = _childSessionService.SendSystemShortcutsToRemote;
                IsSystemShortcutsReconnectPending = reconnectStarted;
                UpdateConnectionStatus();

                ShowNotification(
                    reconnectStarted ? "正在应用设置" : "设置已保存",
                    reconnectStarted
                        ? "RDP 正在自动重新连接，连接完成后系统组合键设置生效。"
                        : "当前没有桌面分身会话，系统组合键设置将在下次连接时生效。",
                    InfoBarSeverity.Informational);
            }
            catch (Exception exception)
            {
                IsSystemShortcutsReconnectPending = false;
                SendSystemShortcutsToRemote = _childSessionService.SendSystemShortcutsToRemote;
                ShowNotification(
                    "设置切换失败",
                    exception.GetBaseException().Message,
                    InfoBarSeverity.Error,
                    TimeSpan.FromSeconds(8));
                UpdateConnectionStatus();
            }
        }

        private bool CanToggleSendSystemShortcutsToRemote() => !IsSystemShortcutsReconnectPending;

        [RelayCommand]
        private void ToggleWatchMode()
        {
            var enabled = !IsWatchModeEnabled;
            if (!Execute(() => _childSessionService.SetWatchModeEnabled(enabled)))
            {
                IsWatchModeEnabled = _childSessionService.WatchModeEnabled;
                return;
            }

            IsWatchModeEnabled = _childSessionService.WatchModeEnabled;
            ShowNotification(
                enabled ? "观看模式已开启" : "观看模式已关闭",
                enabled
                    ? "本机键鼠不会对桌面分身生效，但控制中心的组合键仍然生效。"
                    : "本机键鼠恢复操作桌面分身。",
                enabled ? InfoBarSeverity.Informational : InfoBarSeverity.Success);
        }

        [RelayCommand(CanExecute = nameof(CanToggleAudioMuted))]
        private void ToggleAudioMuted()
        {
            try
            {
                var reconnectStarted = _childSessionService.SetAudioMuted(!IsAudioMuted);
                IsAudioMuted = _childSessionService.AudioMuted;
                IsAudioReconnectPending = reconnectStarted;
                UpdateConnectionStatus();

                ShowNotification(
                    reconnectStarted ? "正在应用音频设置" : "音频设置已保存",
                    reconnectStarted
                        ? "RDP 正在自动重新连接，连接完成后音频设置生效。"
                        : IsAudioMuted
                            ? "桌面分身将在下次连接时保持静音。"
                            : "桌面分身将在下次连接时播放声音。",
                    InfoBarSeverity.Informational);
            }
            catch (Exception exception)
            {
                IsAudioReconnectPending = false;
                IsAudioMuted = _childSessionService.AudioMuted;
                ShowNotification(
                    "音频设置切换失败",
                    exception.GetBaseException().Message,
                    InfoBarSeverity.Error,
                    TimeSpan.FromSeconds(8));
                UpdateConnectionStatus();
            }
        }

        private bool CanToggleAudioMuted() => !IsAudioReconnectPending;

        [RelayCommand]
        private void ShowDesktop() => Execute(_childSessionService.ShowChildSessionDesktop);

        [RelayCommand]
        private void ShowTaskView() => Execute(_childSessionService.ShowChildSessionTaskView);

        [RelayCommand]
        private async Task LaunchExecutableAsync()
        {
            var fileDialog = new OpenFileDialog
            {
                Title = "选择要在 TrustStar 桌面分身中以管理员权限启动的程序",
                Filter = "Windows 程序 (*.exe)|*.exe",
                CheckFileExists = true,
                CheckPathExists = true,
                DereferenceLinks = true,
                Multiselect = false
            };

            if (fileDialog.ShowDialog() != true) return;

            var executablePath = Path.GetFullPath(fileDialog.FileName);
            await ExecuteAsync(() => _childSessionService.LaunchExecutableAsync(executablePath));
        }

        [RelayCommand]
        private void ToggleTopmost()
        {
            if (!Execute(() => _childSessionService.SetTopmost(!IsTopmost))) return;
            IsTopmost = _childSessionService.TopmostEnabled;
        }

        [RelayCommand]
        private void ShowHelp()
        {
            // 文档放在程序输出目录的 Assets\Docs 下，使用软件内阅读器打开，
            // 这样不依赖系统默认程序，也能保证说明与当前版本一起发布。
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs", "child-session-guide.md");
            var content = File.Exists(path)
                ? File.ReadAllText(path)
                : "桌面分身使用说明文档缺失，请检查 Assets\\Docs\\child-session-guide.md。";
            var owner = Application.Current.Windows.OfType<ChildSessionWindow>().FirstOrDefault();
            _windowService.ShowDocViewerDialog("桌面分身使用说明", content, owner);
        }

        [RelayCommand]
        private void OpenDiagnostics()
        {
            if (_disposed) return;

            if (_diagnosticsWindow is { IsLoaded: true } existing)
            {
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                existing.Activate();
                return;
            }

            if (App.Services.GetService(typeof(ChildSessionDiagnosticsWindow)) is not ChildSessionDiagnosticsWindow window)
                return;

            // 诊断面板属于当前桌面分身窗口，关闭分身容器时随之关闭，避免留下孤立窗口。
            window.Owner = Application.Current.Windows.OfType<ChildSessionWindow>().FirstOrDefault()
                           ?? Application.Current.MainWindow;
            window.Closed += OnDiagnosticsWindowClosed;
            _diagnosticsWindow = window;
            window.Show();
        }

        private void OnDiagnosticsWindowClosed(object? sender, EventArgs e)
        {
            if (_diagnosticsWindow is not null)
                _diagnosticsWindow.Closed -= OnDiagnosticsWindowClosed;
            _diagnosticsWindow = null;
        }

        private async Task ExecuteAsync(Func<Task> action, bool suggestDiagnosticsOnError = false)
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                if (suggestDiagnosticsOnError)
                    SuggestDiagnosticsOnFailure();
                ShowError(exception);
            }
            finally
            {
                UpdateConnectionStatus();
            }
        }

        private bool Execute(Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception exception)
            {
                ShowError(exception);
                return false;
            }
            finally
            {
                UpdateConnectionStatus();
            }
        }

        private void OnChildSessionStateChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;

            if (Application.Current?.Dispatcher is { } dispatcher)
            {
                if (dispatcher.CheckAccess()) UpdateConnectionStatus();
                else _ = dispatcher.BeginInvoke(UpdateConnectionStatus);
            }
            else
            {
                UpdateConnectionStatus();
            }
        }

        private void SuggestDiagnosticsOnFailure() => IsDiagnosticsSuggested = true;

        private void OnChildSessionConnectionFailed(object? sender, ChildSessionConnectionFailedEventArgs e)
        {
            if (_disposed) return;

            _ = Application.Current.Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                new Action(() =>
                {
                    if (_disposed) return;
                    IsSystemShortcutsReconnectPending = false;
                    IsAudioReconnectPending = false;
                    IsResolutionReconnectPending = false;
                    UpdateConnectionStatus();
                    ShowNotification(
                        "RDP 连接失败",
                        e.Message,
                        InfoBarSeverity.Error,
                        TimeSpan.FromSeconds(10));
                    SuggestDiagnosticsOnFailure();
                }));
        }

        private void OnSystemShortcutsReconnectCompleted(object? sender, EventArgs e)
        {
            if (_disposed) return;

            _ = Application.Current.Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                new Action(() =>
                {
                    if (_disposed) return;
                    IsSystemShortcutsReconnectPending = false;
                    UpdateConnectionStatus();
                    ShowNotification(
                        "设置已生效",
                        SendSystemShortcutsToRemote
                            ? "系统组合键现在会发送到桌面分身。"
                            : "系统组合键现在会在本机生效。",
                        InfoBarSeverity.Success);
                }));
        }

        private void OnAudioReconnectCompleted(object? sender, EventArgs e)
        {
            if (_disposed) return;

            _ = Application.Current.Dispatcher.BeginInvoke(
                DispatcherPriority.Normal,
                new Action(() =>
                {
                    if (_disposed) return;
                    IsAudioReconnectPending = false;
                    IsAudioMuted = _childSessionService.AudioMuted;
                    UpdateConnectionStatus();
                    ShowNotification(
                        IsAudioMuted ? "桌面分身已静音" : "桌面分身声音已开启",
                        IsAudioMuted
                            ? "仅桌面分身的声音已关闭，主桌面其他程序不受影响。"
                            : "桌面分身的声音已恢复。",
                        InfoBarSeverity.Success);
                }));
        }

        private void ShowNotification(
            string title,
            string message,
            InfoBarSeverity severity,
            TimeSpan? duration = null)
        {
            _notificationTimer.Stop();
            NotificationTitle = title;
            NotificationMessage = message;
            NotificationSeverity = severity;
            IsNotificationOpen = true;
            _notificationTimer.Interval = duration ?? TimeSpan.FromSeconds(5);
            _notificationTimer.Start();
        }

        private void OnNotificationTimerTick(object? sender, EventArgs e)
        {
            _notificationTimer.Stop();
            IsNotificationOpen = false;
        }

        private bool _lastNotifiedHasChildSession;

        private void NotifyHasChildSessionIfChanged()
        {
            bool value = HasChildSession;
            if (_lastNotifiedHasChildSession == value) return;
            _lastNotifiedHasChildSession = value;
            OnPropertyChanged(nameof(HasChildSession));
        }

        private void UpdateConnectionStatus()
        {
            if (_disposed) return;

            var connectedState = _childSessionService.ConnectedState;
            var childSessionId = _childSessionService.ChildSessionId;

            IsTopmost = _childSessionService.TopmostEnabled;
            IsAdaptive = _childSessionService.SmartSizingEnabled;
            IsOneToOne = !IsAdaptive;
            KeepAspectRatio = _childSessionService.KeepAspectRatio;
            IsSmallWindowMode = _childSessionService.SmallWindowModeEnabled;
            SendSystemShortcutsToRemote = _childSessionService.SendSystemShortcutsToRemote;
            IsWatchModeEnabled = _childSessionService.WatchModeEnabled;
            IsAudioMuted = _childSessionService.AudioMuted;
            IsFullScreen = _childSessionService.FullScreenEnabled;
            IsRdpConnected = connectedState == 1;
            IsConnectionPromptVisible = IsSessionClosing || connectedState == 0 && !_startRequested;
            SyncResolutionSelection();

            if (IsSessionClosing)
            {
                ConnectionStatusBrush = Brushes.Orange;
                ConnectionStatusTitle = "正在关闭桌面分身";
                ConnectionStatusDescription = "正在断开 RDP 并注销桌面分身会话，此过程可能需要一些时间。";
                RdpStatusText = connectedState == 0 ? "RDP 已断开" : "正在断开 RDP";
                ChildSessionStatusText = childSessionId is null
                    ? "正在确认桌面分身会话已注销"
                    : $"正在注销桌面分身会话 {childSessionId.Value}";
                ConnectionStatusToolTip = "关闭期间已暂停桌面分身操作，完成后会自动更新状态。";
                NotifyHasChildSessionIfChanged();
                return;
            }

            if (IsRdpConnected)
            {
                IsDiagnosticsSuggested = false;
                ConnectionStatusBrush = Brushes.LimeGreen;
                ConnectionStatusTitle = "桌面分身已连接";
                ConnectionStatusDescription = "RDP 连接正常，可以直接在桌面分身中操作。";
            }
            else if (connectedState == 2)
            {
                ConnectionStatusBrush = childSessionId is null ? Brushes.Red : Brushes.DodgerBlue;
                ConnectionStatusTitle = "正在连接桌面分身";
                ConnectionStatusDescription = "正在创建或恢复 RDP 连接，请稍候。";
            }
            else if (childSessionId is not null)
            {
                ConnectionStatusBrush = Brushes.DodgerBlue;
                ConnectionStatusTitle = "桌面分身已启动，等待连接";
                ConnectionStatusDescription = "桌面分身会话仍在运行，点击“启动并连接”可重新建立 RDP 连接。";
            }
            else
            {
                ConnectionStatusBrush = Brushes.Red;
                ConnectionStatusTitle = "桌面分身尚未启动";
                ConnectionStatusDescription = "点击“启动并连接”，TrustStar 将创建独立桌面并建立 RDP 连接。";
            }

            RdpStatusText = connectedState switch
            {
                0 => "RDP 未连接",
                1 => "RDP 已连接",
                2 => "RDP 正在连接",
                _ => $"RDP 状态未知（{connectedState}）"
            };
            ChildSessionStatusText = childSessionId is null
                ? "桌面分身会话未创建"
                : $"桌面分身会话 {childSessionId.Value}";
            ConnectionStatusToolTip = _childSessionService.StatusText;
            NotifyHasChildSessionIfChanged();
        }

        private void ShowError(Exception exception)
        {
            var actualException = exception.GetBaseException();
            var suggestion = actualException is Win32Exception { NativeErrorCode: 5 }
                ? Environment.NewLine + Environment.NewLine + "操作被系统拒绝，请确认 TrustStar 正在以管理员权限运行。"
                : string.Empty;
            var owner = Application.Current.Windows.OfType<ChildSessionWindow>().FirstOrDefault();
            UiMessageBox.Error("TrustStar 桌面分身", $"{actualException.Message}{suggestion}", owner: owner);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _notificationTimer.Stop();
            _notificationTimer.Tick -= OnNotificationTimerTick;
            _childSessionService.StateChanged -= OnChildSessionStateChanged;
            _childSessionService.ConnectionFailed -= OnChildSessionConnectionFailed;
            _childSessionService.SystemShortcutsReconnectCompleted -= OnSystemShortcutsReconnectCompleted;
            _childSessionService.AudioReconnectCompleted -= OnAudioReconnectCompleted;
            _childSessionService.ResolutionReconnectCompleted -= OnResolutionReconnectCompleted;

            if (_diagnosticsWindow is not null)
            {
                _diagnosticsWindow.Closed -= OnDiagnosticsWindowClosed;
                _diagnosticsWindow = null;
            }
        }
    }
}