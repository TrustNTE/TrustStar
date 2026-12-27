using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Helpers;
using TrustStar.Models.ChildSession;
using TrustStar.Services.Interfaces;
using TrustStar.Views.ChildSession;

namespace TrustStar.Services.ChildSession
{
    /// <summary>
    /// 桌面分身的核心生命周期管理。
    /// RDP 子会话由系统提供，这里负责创建/复用窗口、连接与重试、设置变更后的自动重连，以及退出前注销子会话。
    /// </summary>
    public sealed class ChildSessionService : IChildSessionService
    {
        private static readonly System.Drawing.Size DefaultDesktopSize = new(1920, 1080);
        private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(60);
        private const int InitialConnectionRetryCount = 3;
        private const int RdpSettingsReconnectRetryCount = 2;
        private const int ErrorTimeout = 1460;

        private readonly IServiceProvider _serviceProvider;
        private readonly IConfigService _configService;
        private readonly ChildSessionConfig _config;
        private readonly ILogService _logger;
        private readonly DispatcherTimer _statusTimer;
        private readonly SemaphoreSlim _launchSemaphore = new(1, 1);
        private readonly CancellationTokenSource _disposeCancellationTokenSource = new();

        private ChildSessionWindow? _desktopWindow;
        private bool _autoLaunchSelfPending;
        private TaskCompletionSource<bool>? _connectionAttemptCompletionSource;
        private ChildSessionConnectionFailedEventArgs? _lastConnectionFailure;
        private int _initialConnectionRetriesRemaining;
        private bool _connectionRetryInProgress;
        private RdpSettingChange _pendingRdpSettingChanges;
        private int _rdpSettingsReconnectRetriesRemaining;
        private bool _rdpSettingsReconnectRetryInProgress;
        private bool _statusTickInProgress;
        private bool _disposed;
        private string? _lastOperationMessage;
        private IReadOnlyList<ChildSessionEnvironmentCheck.Issue> _environmentIssues = [];

        public event EventHandler? StateChanged;
        public event EventHandler<ChildSessionConnectionFailedEventArgs>? ConnectionFailed;
        public event EventHandler? SystemShortcutsReconnectCompleted;
        public event EventHandler? AudioReconnectCompleted;

        public string StatusText { get; private set; } = "桌面分身尚未启动";
        public bool IsDesktopVisible => _desktopWindow?.IsVisible == true;
        public int ConnectedState { get; private set; }
        public uint? ChildSessionId { get; private set; }
        public bool SendSystemShortcutsToRemote { get; private set; } = true;
        public bool TopmostEnabled => _config.TopmostEnabled;
        public bool SmartSizingEnabled => _config.SmartSizingEnabled;
        public bool KeepAspectRatio => _config.KeepAspectRatio;
        public bool AudioMuted => _config.AudioMuted;
        public bool WatchModeEnabled => _config.WatchModeEnabled;

        public WindowPositionConfig? NormalWindowPosition
        {
            get => _config.NormalWindowPosition;
            set
            {
                _config.NormalWindowPosition = value;
                SaveConfig();
            }
        }

        public WindowPositionConfig? SmallWindowPosition
        {
            get => _config.SmallWindowPosition;
            set
            {
                _config.SmallWindowPosition = value;
                SaveConfig();
            }
        }

        public bool IsRdpWrapperEnabled()
        {
            return ChildSessionEnvironmentCheck.IsServiceDllHijacked(ChildSessionEnvironmentCheck.ReadServiceDll());
        }

        public bool HasEnvironmentIssue => _environmentIssues.Count > 0;

        public string EnvironmentIssueSummary => ChildSessionEnvironmentCheck.BuildSummary(_environmentIssues);

        public bool HasActiveChildSession()
        {
            // 子实例本身不需要再开分身，也不参与退出保护，避免嵌套会话卡住程序关闭。
            if (App.IsChildSessionInstance) return false;
            RefreshState();
            return ChildSessionId is not null;
        }

        public ChildSessionService(IServiceProvider serviceProvider, IConfigService configService, ILogService logger)
        {
            _serviceProvider = serviceProvider;
            _configService = configService;
            _logger = logger;
            _config = configService.Current.ChildSession;
            SendSystemShortcutsToRemote = _config.SendSystemShortcutsToRemote;
            _statusTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            _statusTimer.Tick += OnStatusTimerTick;
            // 子实例不需要再管理/展示自己的桌面分身状态，省掉每 500ms 的轮询，避免和主实例重复查询系统会话。
            if (!App.IsChildSessionInstance)
                _statusTimer.Start();
            RefreshState();
        }

        /// <summary>
        /// 启动桌面分身：确保 Windows 已启用子会话能力，再建立 RDP 连接并等待登录完成。
        /// 环境问题由用户主动打开诊断面板检查，避免在启动阶段被误判挡住可用环境。
        /// </summary>
        public async Task StartAsync()
        {
            ThrowIfDisposed();
            EnsureChildSessionsEnabled();
            RefreshState();

            if (ConnectedState == 1) return;

            var completionSource = _connectionAttemptCompletionSource;
            if (completionSource is null || completionSource.Task.IsCompleted)
            {
                completionSource = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _connectionAttemptCompletionSource = completionSource;
                _lastConnectionFailure = null;

                try
                {
                    ConnectCore("正在启动 TrustStar 桌面分身");
                }
                catch
                {
                    _autoLaunchSelfPending = false;
                    _initialConnectionRetriesRemaining = 0;
                    completionSource.TrySetResult(false);
                    _connectionAttemptCompletionSource = null;
                    throw;
                }
            }

            try
            {
                await completionSource.Task.WaitAsync(ConnectionTimeout, _disposeCancellationTokenSource.Token);
            }
            catch (TimeoutException)
            {
                if (!completionSource.Task.IsCompleted)
                {
                    _autoLaunchSelfPending = false;
                    _initialConnectionRetriesRemaining = 0;
                    CompleteConnectionFailure(CreateConnectionTimeoutFailure());
                    TryDisconnectRdpHost();
                }
            }
            finally
            {
                if (ReferenceEquals(_connectionAttemptCompletionSource, completionSource))
                    _connectionAttemptCompletionSource = null;
            }
        }

        public void ShowWindow()
        {
            ThrowIfDisposed();
            ShowDesktopWindow(EnsureDesktopWindow());
            RefreshState();
        }

        public void HideWindow()
        {
            ThrowIfDisposed();
            _desktopWindow?.Hide();
            RefreshState("已隐藏 TrustStar 桌面分身，RDP 连接保持不变");
        }

        public void ShowChildSessionDesktop()
        {
            ThrowIfDisposed();
            var window = EnsureDesktopWindow();
            ShowDesktopWindow(window);
            window.RdpHost.SendShowDesktopShortcut();
            RefreshState("已向 TrustStar 桌面分身发送 Win+D");
        }

        public void ShowChildSessionTaskView()
        {
            ThrowIfDisposed();
            var window = EnsureDesktopWindow();
            ShowDesktopWindow(window);
            window.RdpHost.SendTaskViewShortcut();
            RefreshState("已向 TrustStar 桌面分身发送 Win+Tab");
        }

        public void SetSmartSizing(bool enabled)
        {
            ThrowIfDisposed();
            EnsureDesktopWindow().RdpHost.SetSmartSizing(enabled);
            _config.SmartSizingEnabled = enabled;
            SaveConfig();
            RefreshState(enabled ? "窗口显示模式已切换为自适应" : "窗口显示模式已切换为 1:1");
        }

        public void SetKeepAspectRatio(bool enabled)
        {
            ThrowIfDisposed();
            _config.KeepAspectRatio = enabled;
            SaveConfig();
            RefreshState(enabled ? "桌面分身窗口将保持宽高比" : "桌面分身窗口不再保持宽高比");
        }

        public void SetTopmost(bool enabled)
        {
            ThrowIfDisposed();
            _config.TopmostEnabled = enabled;
            SaveConfig();
            RefreshState(enabled ? "桌面分身窗口已置顶" : "桌面分身窗口已取消置顶");
        }

        public bool SetSendSystemShortcutsToRemote(bool enabled)
        {
            ThrowIfDisposed();
            if (SendSystemShortcutsToRemote == enabled) return false;

            SendSystemShortcutsToRemote = enabled;
            _config.SendSystemShortcutsToRemote = enabled;
            SaveConfig();
            var window = EnsureDesktopWindow();
            window.RdpHost.SetSendSystemShortcutsToRemote(enabled);
            var target = enabled ? "桌面分身" : "本机";
            return ReconnectForRdpSettingChange(window, RdpSettingChange.SystemShortcuts, $"系统组合键已改为在{target}生效");
        }

        public bool SetAudioMuted(bool muted)
        {
            ThrowIfDisposed();
            if (AudioMuted == muted) return false;

            _config.AudioMuted = muted;
            SaveConfig();
            var window = EnsureDesktopWindow();
            window.RdpHost.SetAudioMuted(muted);
            return ReconnectForRdpSettingChange(window, RdpSettingChange.Audio, muted ? "桌面分身声音已关闭" : "桌面分身声音已开启");
        }

        public void SetWatchModeEnabled(bool enabled)
        {
            ThrowIfDisposed();
            _config.WatchModeEnabled = enabled;
            SaveConfig();
            _desktopWindow?.RdpHost.SetInputBlocked(enabled);
            RefreshState(enabled
                ? "已进入观看模式，本机鼠标和键盘不会进入桌面分身"
                : "已退出观看模式，可以操作桌面分身");
        }

        public Task LaunchSelfAsync()
        {
            ThrowIfDisposed();
            return LaunchSelfCoreAsync(isAutomatic: false);
        }

        public async Task LaunchWeGameAsync()
        {
            ThrowIfDisposed();
            var childSessionId = GetRequiredChildSessionId();
            var weGamePath = _configService.Current.GamePath?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(weGamePath) || !File.Exists(weGamePath))
                weGamePath = RegistryHelper.FindWeGamePath();
            if (string.IsNullOrWhiteSpace(weGamePath) || !File.Exists(weGamePath))
                throw new InvalidOperationException("未找到 WeGame，请先在启动页「同时启动星痕共鸣」中选择 wegame.exe。");

            await _launchSemaphore.WaitAsync();
            try
            {
                RefreshState("正在桌面分身中启动《星痕共鸣》");
                await ChildSessionProcessLauncher.LaunchElevatedAsync(
                    childSessionId, weGamePath, GameConstants.StartForArgument);
                RefreshState($"已在桌面分身（会话 {childSessionId}）中启动 WeGame");
            }
            finally
            {
                _launchSemaphore.Release();
            }
        }

        public async Task LaunchExecutableAsync(string executablePath)
        {
            ThrowIfDisposed();
            var childSessionId = GetRequiredChildSessionId();

            await _launchSemaphore.WaitAsync();
            try
            {
                RefreshState($"正在以管理员权限启动 {Path.GetFileName(executablePath)}");
                await ChildSessionProcessLauncher.LaunchElevatedAsync(childSessionId, executablePath);
                RefreshState(
                    $"已在桌面分身（会话 {childSessionId}）中以管理员权限启动 {Path.GetFileName(executablePath)}");
            }
            finally
            {
                _launchSemaphore.Release();
            }
        }

        public async Task LogoffAndHideAsync(uint? expectedSessionId = null)
        {
            ThrowIfDisposed();

            await _launchSemaphore.WaitAsync();
            try
            {
                var activeSessionId = ChildSessionNativeMethods.TryGetChildSessionId();
                if (expectedSessionId is { } expected
                    && activeSessionId is { } active
                    && active != expected)
                {
                    throw new InvalidOperationException(
                        $"桌面分身会话已从 {expected} 变更为 {active}，已取消注销操作。");
                }

                // 完成目标会话校验后再取消连接和重试状态，避免旧菜单项误伤刚刚创建的新会话。
                _autoLaunchSelfPending = false;
                _initialConnectionRetriesRemaining = 0;
                _pendingRdpSettingChanges = RdpSettingChange.None;
                _rdpSettingsReconnectRetriesRemaining = 0;
                _connectionAttemptCompletionSource?.TrySetResult(false);

                TryDisconnectRdpHost();
                RefreshState("正在断开 RDP 并注销 TrustStar 桌面分身");

                var terminatedSessionId = await Task.Run(() =>
                    expectedSessionId is { } targetSessionId
                        ? ChildSessionNativeMethods.TerminateChildSession(targetSessionId)
                        : ChildSessionNativeMethods.TerminateChildSession());
                _desktopWindow?.Hide();
                RefreshState(terminatedSessionId is null
                    ? "当前没有桌面分身会话，桌面分身窗口已隐藏"
                    : $"桌面分身会话 {terminatedSessionId.Value} 已注销，桌面分身窗口已隐藏");
            }
            finally
            {
                _launchSemaphore.Release();
            }
        }

        public void RefreshState(string? operationMessage = null)
        {
            if (_disposed) return;

            if (!string.IsNullOrWhiteSpace(operationMessage))
                _lastOperationMessage = operationMessage;

            try
            {
                var enabled = ChildSessionNativeMethods.IsChildSessionsEnabled();
                ChildSessionId = ChildSessionNativeMethods.TryGetChildSessionId();
                ConnectedState = _desktopWindow?.RdpHost.ConnectedState ?? 0;

                var connectionText = ConnectedState switch
                {
                    0 => "未连接",
                    1 => "已连接",
                    2 => "正在连接",
                    _ => $"未知连接状态 {ConnectedState}"
                };
                var sessionText = ChildSessionId?.ToString() ?? "无";
                var mainText = _lastOperationMessage ?? connectionText;

                StatusText = $"{mainText} | RDP：{connectionText} | 桌面分身会话：{sessionText} | 功能已启用：{enabled}";
            }
            catch (Exception exception) when (IsExpectedChildSessionException(exception))
            {
                StatusText = exception.GetBaseException().Message;
            }

            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            _statusTimer.Stop();
            _statusTimer.Tick -= OnStatusTimerTick;
            _disposeCancellationTokenSource.Cancel();
            _autoLaunchSelfPending = false;
            _connectionAttemptCompletionSource?.TrySetCanceled();
            _connectionAttemptCompletionSource = null;
            _initialConnectionRetriesRemaining = 0;
            _pendingRdpSettingChanges = RdpSettingChange.None;
            _rdpSettingsReconnectRetriesRemaining = 0;

            if (_desktopWindow is not null)
            {
                _desktopWindow.IsVisibleChanged -= OnDesktopWindowVisibilityChanged;
                _desktopWindow.RdpHost.ConnectionFailed -= OnRdpConnectionFailed;
                _desktopWindow.RdpHost.LoginCompleted -= OnRdpLoginCompleted;
                TryDisconnectRdpHost();
            }

            if (!App.IsChildSessionInstance)
            {
                try
                {
                    _ = ChildSessionNativeMethods.TerminateChildSession(wait: false);
                }
                catch (Exception exception) when (IsExpectedChildSessionException(exception))
                {
                    // 应用正在退出，子会话清理失败不应阻止主程序关闭。
                }
            }

            if (_desktopWindow is not null)
            {
                _desktopWindow.AllowClose = true;
                _desktopWindow.Close();
                _desktopWindow = null;
            }

            _launchSemaphore.Dispose();
            _disposeCancellationTokenSource.Dispose();
        }

        private void ConnectCore(string operationMessage)
        {
            var existingSessionId = ChildSessionNativeMethods.TryGetChildSessionId();
            var window = EnsureDesktopWindow();
            ShowDesktopWindow(window);

            if (window.RdpHost.ConnectedState == 0)
            {
                _autoLaunchSelfPending = existingSessionId is null;
                _initialConnectionRetriesRemaining = _autoLaunchSelfPending ? InitialConnectionRetryCount : 0;
                window.RdpHost.ConnectToChildSession(DefaultDesktopSize);
            }

            RefreshState(operationMessage);
        }

        private ChildSessionWindow EnsureDesktopWindow()
        {
            if (_desktopWindow is not null) return _desktopWindow;

            _desktopWindow = _serviceProvider.GetRequiredService<ChildSessionWindow>();
            _desktopWindow.IsVisibleChanged += OnDesktopWindowVisibilityChanged;
            _desktopWindow.RdpHost.ConnectionFailed += OnRdpConnectionFailed;
            _desktopWindow.RdpHost.LoginCompleted += OnRdpLoginCompleted;
            _desktopWindow.RdpHost.SetSmartSizing(_config.SmartSizingEnabled);
            _desktopWindow.RdpHost.SetSendSystemShortcutsToRemote(SendSystemShortcutsToRemote);
            _desktopWindow.RdpHost.SetAudioMuted(AudioMuted);
            return _desktopWindow;
        }

        private static void ShowDesktopWindow(Window window)
        {
            if (!window.IsVisible) window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        private void OnStatusTimerTick(object? sender, EventArgs e)
        {
            if (_statusTickInProgress || _disposed) return;

            _statusTickInProgress = true;
            try
            {
                RefreshState();
            }
            catch (Exception exception) when (IsExpectedChildSessionException(exception))
            {
                RefreshState(exception.GetBaseException().Message);
            }
            finally
            {
                _statusTickInProgress = false;
            }
        }

        private async Task LaunchSelfCoreAsync(bool isAutomatic)
        {
            await _launchSemaphore.WaitAsync();
            try
            {
                // 子实例会读取同一份 config.json，先把防抖/待写配置落盘，避免新实例读到旧值。
                SaveConfig();
                var childSessionId = GetRequiredChildSessionId();
                RefreshState(isAutomatic
                    ? "桌面分身已加载，正在自动启动 TrustStar"
                    : "正在桌面分身中启动 TrustStar");
                await ChildSessionProcessLauncher.LaunchSelfAsync(childSessionId);
                RefreshState($"已在桌面分身（会话 {childSessionId}）中启动 TrustStar");
            }
            finally
            {
                _launchSemaphore.Release();
            }
        }

        private uint GetRequiredChildSessionId()
        {
            var childSessionId = ChildSessionNativeMethods.TryGetChildSessionId();
            if (childSessionId is null)
                throw new InvalidOperationException("当前没有可用的桌面分身，请先启动桌面分身。");
            return childSessionId.Value;
        }

        public void RefreshEnvironmentCheck()
        {
            ThrowIfDisposed();
            _environmentIssues = ChildSessionEnvironmentCheck.Collect();

            foreach (var issue in _environmentIssues)
                _logger.LogWarning($"[桌面分身] 环境检查：{issue.Title}。{issue.Summary}");
        }

        private void EnsureChildSessionsEnabled()
        {
            if (!ChildSessionNativeMethods.IsChildSessionsEnabled())
                ChildSessionNativeMethods.EnableChildSessions();
        }

        private void OnDesktopWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => RefreshState();

        private void OnRdpConnectionFailed(object? sender, ChildSessionConnectionFailedEventArgs e)
        {
            _lastConnectionFailure = e;

            if (_pendingRdpSettingChanges != RdpSettingChange.None)
            {
                if (_rdpSettingsReconnectRetryInProgress) return;
                if (_rdpSettingsReconnectRetriesRemaining > 0)
                {
                    RetryRdpSettingsReconnectAsync(e);
                    return;
                }
                _pendingRdpSettingChanges = RdpSettingChange.None;
            }

            if (_autoLaunchSelfPending && _initialConnectionRetriesRemaining > 0 && !_connectionRetryInProgress)
            {
                RetryInitialConnectionAsync(e);
                return;
            }

            CompleteConnectionFailure(e);
        }

        private async void OnRdpLoginCompleted(object? sender, EventArgs e)
        {
            _lastConnectionFailure = null;
            _initialConnectionRetriesRemaining = 0;
            _connectionRetryInProgress = false;
            _connectionAttemptCompletionSource?.TrySetResult(true);

            // 输入窗口每次连接都会新建，观看模式需要重新作用到新窗口上。
            _desktopWindow?.RdpHost.SetInputBlocked(WatchModeEnabled);

            var completedSettingChanges = _pendingRdpSettingChanges;
            if (completedSettingChanges != RdpSettingChange.None)
            {
                _pendingRdpSettingChanges = RdpSettingChange.None;
                _rdpSettingsReconnectRetriesRemaining = 0;
                _rdpSettingsReconnectRetryInProgress = false;
                RefreshState("自动重新连接完成，RDP 设置已生效");

                if (completedSettingChanges.HasFlag(RdpSettingChange.SystemShortcuts))
                    SystemShortcutsReconnectCompleted?.Invoke(this, EventArgs.Empty);
                if (completedSettingChanges.HasFlag(RdpSettingChange.Audio))
                    AudioReconnectCompleted?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                RefreshState("桌面分身登录初始化完成");
            }

            if (!_autoLaunchSelfPending) return;

            _autoLaunchSelfPending = false;
            await Task.Yield();
            if (_disposed) return;

            try
            {
                RefreshState();
                if (ConnectedState == 1 && ChildSessionId is not null)
                    await LaunchSelfCoreAsync(isAutomatic: true);
            }
            catch (Exception exception) when (IsExpectedChildSessionException(exception))
            {
                RefreshState($"自动启动 TrustStar 失败：{exception.GetBaseException().Message}");
            }
        }

        private async void RetryRdpSettingsReconnectAsync(ChildSessionConnectionFailedEventArgs firstFailure)
        {
            _rdpSettingsReconnectRetryInProgress = true;
            ChildSessionConnectionFailedEventArgs? retryFailure = null;
            var retryNumber = RdpSettingsReconnectRetryCount - _rdpSettingsReconnectRetriesRemaining + 1;
            _rdpSettingsReconnectRetriesRemaining--;
            var retryDelay = TimeSpan.FromSeconds(1 << retryNumber);

            _logger.LogWarning(
                $"[桌面分身] RDP 设置切换后的自动重连失败，{retryDelay.TotalSeconds:0} 秒后进行第 {retryNumber} 次重试。"
                + $"错误：{firstFailure.Message}，错误代码：{firstFailure.ErrorCode}，扩展代码：{firstFailure.ExtendedErrorCode}");
            RefreshState($"RDP 自动重连暂未成功，{retryDelay.TotalSeconds:0} 秒后重试（{retryNumber}/{RdpSettingsReconnectRetryCount}）");

            try
            {
                await Task.Delay(retryDelay, _disposeCancellationTokenSource.Token);
                if (_disposed || _pendingRdpSettingChanges == RdpSettingChange.None) return;

                RefreshState($"正在重试 RDP 自动连接（{retryNumber}/{RdpSettingsReconnectRetryCount}）");
                _rdpSettingsReconnectRetryInProgress = false;
                EnsureDesktopWindow().RdpHost.ReconnectToChildSession(DefaultDesktopSize);
            }
            catch (OperationCanceledException) when (_disposed)
            {
            }
            catch (Exception exception) when (IsExpectedChildSessionException(exception))
            {
                var actualException = exception.GetBaseException();
                var errorCode = actualException is COMException comException ? comException.ErrorCode : 0;
                retryFailure = new ChildSessionConnectionFailedEventArgs($"RDP 自动重新连接失败：{actualException.Message}", errorCode);
            }
            finally
            {
                _rdpSettingsReconnectRetryInProgress = false;
            }

            if (retryFailure is not null) OnRdpConnectionFailed(this, retryFailure);
        }

        private async void RetryInitialConnectionAsync(ChildSessionConnectionFailedEventArgs firstFailure)
        {
            _connectionRetryInProgress = true;
            ChildSessionConnectionFailedEventArgs? retryFailure = null;
            var retryNumber = InitialConnectionRetryCount - _initialConnectionRetriesRemaining + 1;
            _initialConnectionRetriesRemaining--;
            var retryDelay = TimeSpan.FromSeconds(1 << (retryNumber - 1));

            _logger.LogWarning(
                $"[桌面分身] 首次初始化连接失败，{retryDelay.TotalSeconds:0} 秒后进行第 {retryNumber} 次重试。"
                + $"错误：{firstFailure.Message}，错误代码：{firstFailure.ErrorCode}，扩展代码：{firstFailure.ExtendedErrorCode}");
            RefreshState($"桌面分身首次初始化尚未完成，{retryDelay.TotalSeconds:0} 秒后自动重试（{retryNumber}/{InitialConnectionRetryCount}）");

            try
            {
                await Task.Delay(retryDelay, _disposeCancellationTokenSource.Token);
                if (_disposed || !_autoLaunchSelfPending) return;

                RefreshState();
                if (_desktopWindow is null) return;

                RefreshState($"正在重试桌面分身连接（{retryNumber}/{InitialConnectionRetryCount}）");
                _connectionRetryInProgress = false;
                // 登录错误触发后 ActiveX 可能仍处于连接状态，必须先断开再重连，否则真实错误会被连接超时覆盖。
                _desktopWindow.RdpHost.ReconnectToChildSession(DefaultDesktopSize);
            }
            catch (OperationCanceledException) when (_disposed)
            {
            }
            catch (Exception exception) when (IsExpectedChildSessionException(exception))
            {
                var actualException = exception.GetBaseException();
                var errorCode = actualException is COMException comException ? comException.ErrorCode : 0;
                retryFailure = new ChildSessionConnectionFailedEventArgs($"重试桌面分身连接失败：{actualException.Message}", errorCode);
            }
            finally
            {
                _connectionRetryInProgress = false;
            }

            if (retryFailure is not null) OnRdpConnectionFailed(this, retryFailure);
        }

        private void CompleteConnectionFailure(ChildSessionConnectionFailedEventArgs e)
        {
            var diagnosed = new ChildSessionConnectionFailedEventArgs(
                $"{e.Message}{BuildFailureDiagnosis()}",
                e.ErrorCode,
                e.ExtendedErrorCode);
            _lastConnectionFailure = diagnosed;
            _autoLaunchSelfPending = false;
            _initialConnectionRetriesRemaining = 0;
            _connectionAttemptCompletionSource?.TrySetResult(false);
            _logger.LogError(
                $"[桌面分身] RDP 连接失败：{diagnosed.Message}，错误代码：{diagnosed.ErrorCode}，扩展代码：{diagnosed.ExtendedErrorCode}");
            RefreshState(diagnosed.Message);
            ConnectionFailed?.Invoke(this, diagnosed);
        }

        private ChildSessionConnectionFailedEventArgs CreateConnectionTimeoutFailure()
        {
            var timeoutMessage = $"桌面分身连接及登录初始化未能在 {ConnectionTimeout.TotalSeconds:0} 秒内完成。";
            var lastDiagnostic = _desktopWindow?.RdpHost.LastConnectionDiagnostic ?? _lastConnectionFailure;
            if (lastDiagnostic is null)
                return new ChildSessionConnectionFailedEventArgs($"{timeoutMessage}\n\nRDP ActiveX 未报告更具体的失败原因。", ErrorTimeout);

            return new ChildSessionConnectionFailedEventArgs(
                $"{timeoutMessage}\n\nRDP ActiveX 最后报告：\n{lastDiagnostic.Message}",
                lastDiagnostic.ErrorCode,
                lastDiagnostic.ExtendedErrorCode);
        }

        private string BuildFailureDiagnosis()
        {
            var builder = new StringBuilder();

            if (ChildSessionNativeMethods.TryGetChildSessionId() is null)
            {
                builder.AppendLine().AppendLine();
                builder.Append("诊断：当前没有可用的桌面分身会话，说明 Windows 未能建立 RDP 会话。"
                    + "请结合上面的 RDP ActiveX 错误信息，或打开「诊断与修复」检查环境。");
            }

            if (_environmentIssues.Count > 0)
            {
                builder.AppendLine().AppendLine();
                builder.Append(ChildSessionEnvironmentCheck.BuildSummary(_environmentIssues));
            }

            return builder.ToString();
        }

        private void TryDisconnectRdpHost()
        {
            try
            {
                _desktopWindow?.RdpHost.DisconnectSession();
            }
            catch (Exception exception) when (exception is COMException or TargetInvocationException)
            {
                // ActiveX 正在自行断开时可能返回 COM 错误，仍可继续注销子会话。
            }
        }

        private static bool IsExpectedChildSessionException(Exception exception)
        {
            return exception is Win32Exception
                or COMException
                or EntryPointNotFoundException
                or TargetInvocationException
                or InvalidCastException
                or InvalidOperationException
                or FileNotFoundException
                or ArgumentException;
        }

        private void ThrowIfDisposed()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        private bool ReconnectForRdpSettingChange(ChildSessionWindow window, RdpSettingChange settingChange, string operationMessage)
        {
            RefreshState();
            if (window.RdpHost.ConnectedState == 0 && ChildSessionId is null)
            {
                RefreshState($"{operationMessage}，将在下次 RDP 连接后应用");
                return false;
            }

            var previousSettingChanges = _pendingRdpSettingChanges;
            _pendingRdpSettingChanges |= settingChange;
            _rdpSettingsReconnectRetriesRemaining = RdpSettingsReconnectRetryCount;
            try
            {
                window.RdpHost.ReconnectToChildSession(DefaultDesktopSize);
            }
            catch
            {
                _pendingRdpSettingChanges = previousSettingChanges;
                if (_pendingRdpSettingChanges == RdpSettingChange.None)
                    _rdpSettingsReconnectRetriesRemaining = 0;
                throw;
            }

            RefreshState($"{operationMessage}，正在自动重新连接 RDP");
            return true;
        }

        private void SaveConfig()
        {
            try
            {
                _configService.Save();
            }
            catch (Exception ex)
            {
                _logger.LogWarning($"[桌面分身] 保存窗口设置失败：{ex.Message}");
            }
        }

        [Flags]
        private enum RdpSettingChange
        {
            None = 0,
            SystemShortcuts = 1,
            Audio = 2
        }
    }
}