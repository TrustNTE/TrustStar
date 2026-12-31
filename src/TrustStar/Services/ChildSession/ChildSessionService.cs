using System.ComponentModel;
using System.Diagnostics;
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
        private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(60);
        private const int InitialConnectionRetryCount = 3;
        private const int RdpSettingsReconnectRetryCount = 2;
        private const int ErrorTimeout = 1460;

        private readonly IServiceProvider _serviceProvider;
        private readonly IConfigService _configService;
        private readonly ChildSessionConfig _config;
        private readonly ILogService _logger;
        // 子实例不参与归属读写，避免删除主实例的 ownership.json 或误认自身所在会话。
        private readonly ChildSessionOwnership _ownership = new(!App.IsChildSessionInstance);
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
        private volatile bool _logoffInProgress;
        private bool _disposed;
        private string? _lastOperationMessage;
        private string? _lastNotifiedStateKey;
        private CancellationTokenSource? _childTrustStarExitWatcherCts;
        private IReadOnlyList<ChildSessionEnvironmentCheck.Issue> _environmentIssues = [];

        public event EventHandler? StateChanged;
        public event EventHandler<ChildSessionConnectionFailedEventArgs>? ConnectionFailed;
        public event EventHandler? SystemShortcutsReconnectCompleted;
        public event EventHandler? AudioReconnectCompleted;
        public event EventHandler? ResolutionReconnectCompleted;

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
        public bool FullScreenEnabled => _config.FullScreenEnabled;
        public bool SmallWindowModeEnabled => _config.SmallWindowModeEnabled;
        public string CaptureStopBehavior => NormalizeCaptureStopBehavior(_config.CaptureStopBehavior);
        public int DesktopWidth => _config.DesktopWidth;
        public int DesktopHeight => _config.DesktopHeight;
        public bool IsOwnedChildSessionActive => _ownership.Owns(ChildSessionId);

        public bool HasSavedCredential
        {
            get
            {
                try
                {
                    return ChildSessionCredentialStore.Exists();
                }
                catch (Exception exception) when (IsExpectedChildSessionException(exception))
                {
                    _logger.LogDebug($"[桌面分身] 读取已保存凭据状态失败：{exception.GetBaseException().Message}");
                    return false;
                }
            }
        }

        public string? SavedCredentialUserName
        {
            get
            {
                try
                {
                    using var credential = ChildSessionCredentialStore.TryRead();
                    return credential?.UserName;
                }
                catch (Exception exception) when (IsExpectedChildSessionException(exception))
                {
                    return null;
                }
            }
        }

        public string? ExtraChildSessionArguments { get; set; }
        public bool AutoLogoffWhenChildTrustStarExits { get; set; }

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
            // 只把本程序创建并负责清理的会话算作自己的活动分身，避免其他工具的分身卡住退出。
            return IsOwnedChildSessionActive;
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
            _logger.LogInfo("[桌面分身] 开始启动桌面分身");
            _logger.LogDebug(
                $"[桌面分身] 启动前状态：已连接={ConnectedState}，当前会话={ChildSessionId?.ToString() ?? "无"}，"
                + $"自动启动重试剩余={_initialConnectionRetriesRemaining}");

            try
            {
                EnsureChildSessionsEnabled();
            }
            catch (Exception exception) when (IsExpectedChildSessionException(exception))
            {
                LogStartFailure("启用子会话", exception);
                throw;
            }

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
                catch (Exception exception) when (IsExpectedChildSessionException(exception))
                {
                    _autoLaunchSelfPending = false;
                    _initialConnectionRetriesRemaining = 0;
                    completionSource.TrySetResult(false);
                    _connectionAttemptCompletionSource = null;
                    LogStartFailure("建立 RDP 连接", exception);
                    throw;
                }
            }

            try
            {
                await completionSource.Task.WaitAsync(ConnectionTimeout, _disposeCancellationTokenSource.Token);
            }
            catch (OperationCanceledException) when (_disposed)
            {
                // 退出流程取消了连接等待，不需要再弹失败提示。
            }
            catch (ObjectDisposedException) when (_disposed)
            {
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

        public void SetFullScreen(bool enabled)
        {
            ThrowIfDisposed();
            if (_config.FullScreenEnabled == enabled) return;
            _config.FullScreenEnabled = enabled;
            SaveConfig();
            RefreshState(enabled ? "桌面分身已进入全屏模式" : "桌面分身已退出全屏模式");
        }

        public void SetSmallWindowMode(bool enabled)
        {
            ThrowIfDisposed();
            if (_config.SmallWindowModeEnabled == enabled) return;
            _config.SmallWindowModeEnabled = enabled;
            SaveConfig();
            RefreshState(enabled ? "桌面分身已切换为小窗口模式" : "桌面分身已还原窗口");
        }

        public void SetCaptureStopBehavior(string behavior)
        {
            ThrowIfDisposed();
            var normalized = NormalizeCaptureStopBehavior(behavior);
            if (string.Equals(_config.CaptureStopBehavior, normalized, StringComparison.Ordinal)) return;
            _config.CaptureStopBehavior = normalized;
            SaveConfig();
            _logger.LogInfo($"[桌面分身] 截图引擎停止时的处理方式已设为：{normalized}");
        }

        private static string NormalizeCaptureStopBehavior(string? behavior) =>
            string.Equals(behavior, ChildSessionConfig.CaptureStopBehaviorAutoStop, StringComparison.Ordinal)
                ? ChildSessionConfig.CaptureStopBehaviorAutoStop
                : ChildSessionConfig.CaptureStopBehaviorPrompt;

        public bool SetDesktopResolution(int width, int height)
        {
            ThrowIfDisposed();
            var resolution = ChildSessionResolution.Normalize(width, height);
            if (_config.DesktopWidth == resolution.Width && _config.DesktopHeight == resolution.Height)
            {
                RefreshState($"桌面分辨率保持为 {resolution.DisplayText}");
                return false;
            }

            _config.DesktopWidth = resolution.Width;
            _config.DesktopHeight = resolution.Height;
            SaveConfig();
            var window = EnsureDesktopWindow();
            return ReconnectForRdpSettingChange(
                window,
                RdpSettingChange.Resolution,
                $"桌面分辨率已改为 {resolution.DisplayText}");
        }

        public bool PromptAndSaveCredential(IntPtr ownerWindowHandle)
        {
            ThrowIfDisposed();
            using (var existing = ChildSessionCredentialStore.TryRead())
            using (var credential = ChildSessionCredentialStore.Prompt(
                       ownerWindowHandle,
                       existing?.UserName ?? ChildSessionCredentialStore.GetDefaultUserName()))
            {
                if (credential is null)
                    return false;

                ChildSessionCredentialStore.Save(credential);
            }

            _logger.LogDebug("[桌面分身] 已保存自动登录凭据到 Windows 凭据管理器");
            RefreshState("已保存自动登录凭据，下次连接桌面分身时自动使用");
            return true;
        }

        public bool ClearSavedCredential()
        {
            ThrowIfDisposed();
            if (!ChildSessionCredentialStore.Exists())
            {
                RefreshState("当前没有已保存的自动登录凭据");
                return false;
            }

            ChildSessionCredentialStore.Delete();
            _logger.LogDebug("[桌面分身] 已清除 Windows 凭据管理器中的自动登录凭据");
            RefreshState("已清除已保存的自动登录凭据");
            return true;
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

            var guardResult = await Task.Run(() => WeGameSessionGuard.EnsureCanLaunch(
                checked((int)childSessionId),
                weGamePath,
                "[桌面分身]",
                _logger));
            if (guardResult == WeGameSessionLaunchGuardResult.Cancelled)
            {
                RefreshState("已取消在桌面分身中启动 WeGame");
                return;
            }
            if (guardResult == WeGameSessionLaunchGuardResult.CleanupFailed)
                throw new InvalidOperationException("另一个桌面正在运行的 WeGame 未能关闭，请手动退出后再试。");

            await AcquireLaunchGateAsync();
            try
            {
                RefreshState("正在桌面分身中启动《星痕共鸣》");
                await ChildSessionProcessLauncher.LaunchElevatedAsync(
                    childSessionId, weGamePath, GameConstants.StartForArgument);
                RefreshState($"已在桌面分身（会话 {childSessionId}）中启动 WeGame");
            }
            finally
            {
                ReleaseLaunchGate();
            }
        }

        public async Task LaunchExecutableAsync(string executablePath)
        {
            ThrowIfDisposed();
            var childSessionId = GetRequiredChildSessionId();

            await AcquireLaunchGateAsync();
            try
            {
                RefreshState($"正在以管理员权限启动 {Path.GetFileName(executablePath)}");
                await ChildSessionProcessLauncher.LaunchElevatedAsync(childSessionId, executablePath);
                RefreshState(
                    $"已在桌面分身（会话 {childSessionId}）中以管理员权限启动 {Path.GetFileName(executablePath)}");
            }
            finally
            {
                ReleaseLaunchGate();
            }
        }

        public Task LogoffAndHideAsync(uint? expectedSessionId = null) =>
            LogoffCoreAsync(expectedSessionId, hideWindow: true);

        public Task LogoffForWindowCloseAsync(uint? expectedSessionId = null) =>
            LogoffCoreAsync(expectedSessionId, hideWindow: false);

        private async Task LogoffCoreAsync(uint? expectedSessionId, bool hideWindow)
        {
            ThrowIfDisposed();

            await AcquireLaunchGateAsync();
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
                CancelChildTrustStarExitWatcher();
                AutoLogoffWhenChildTrustStarExits = false;

                // 先断开 RDP 再注销子会话：保持 RDP ActiveX 先进入 Disconnected 状态，
                // 避免子会话销毁过程中 ActiveX 仍停在 Connecting/Connected 状态影响下一次连接。
                TryDisconnectRdpHost();

                if (activeSessionId is null)
                {
                    _ownership.CancelConnection();
                    if (hideWindow) _desktopWindow?.Hide();
                    RefreshState(hideWindow
                        ? "当前没有桌面分身会话，桌面分身窗口已隐藏"
                        : "当前没有桌面分身会话，桌面分身窗口已关闭");
                    return;
                }

                // 连接过程中刚创建的子会话可能还没被状态轮询认领；这里先同步一次，避免把自己的分身当成别人的。
                _ownership.Update(activeSessionId);
                if (!_ownership.Owns(activeSessionId))
                {
                    // 不是 TrustStar 创建的分身只能断开连接，不能注销其他程序正在使用的子会话。
                    if (hideWindow) _desktopWindow?.Hide();
                    RefreshState(
                        $"检测到桌面分身会话 {activeSessionId.Value} 不是由 TrustStar 创建，已仅断开 RDP 连接并"
                        + (hideWindow ? "隐藏窗口" : "关闭窗口")
                        + "，不会注销该会话");
                    return;
                }

                _logoffInProgress = true;
                try
                {
                    RefreshState("正在断开 RDP 并注销 TrustStar 桌面分身");
                    var targetSessionId = expectedSessionId ?? activeSessionId.Value;
                    uint? terminatedSessionId = null;
                    Exception? terminationFailure = null;
                    try
                    {
                        terminatedSessionId = await Task.Run(() =>
                            ChildSessionNativeMethods.TerminateChildSession(targetSessionId));
                    }
                    catch (Exception exception) when (IsExpectedChildSessionException(exception))
                    {
                        // 注销 API 在 TermService 重启或会话销毁途中仍可能返回临时 RPC 错误；
                        // 这里吸收可恢复错误并继续收尾，避免一次关闭操作就弹出未处理异常、跳过释放归属和隐藏窗口。
                        terminationFailure = exception;
                        _logger.LogWarning(
                            $"[桌面分身] 注销会话时出现可恢复错误：{exception.GetBaseException().Message}");
                    }
                    finally
                    {
                        // 无论注销 API 返回成功还是可恢复错误，都必须释放归属并收尾窗口，
                        // 否则卡片会一直停在“正在停止/运行中”，下次启动也会被旧归属记录误判。
                        _ownership.Release(activeSessionId);
                        if (hideWindow) _desktopWindow?.Hide();
                    }

                    var windowResult = hideWindow ? "桌面分身窗口已隐藏" : "桌面分身窗口已关闭";
                    if (terminationFailure is not null)
                    {
                        RefreshState(
                            $"{windowResult}，注销会话时遇到临时错误：{terminationFailure.GetBaseException().Message}");
                    }
                    else
                    {
                        // WTSGetChildSessionId 在会话刚注销时可能还返回旧 ID，不能再用它判断归属是否清掉，
                        // 否则归属文件残留会让启动页卡片一直停留在“运行中”。
                        RefreshState(terminatedSessionId is null
                            ? $"当前没有桌面分身会话，{windowResult}"
                            : $"桌面分身会话 {terminatedSessionId.Value} 已注销，{windowResult}");
                    }
                }
                finally
                {
                    _logoffInProgress = false;
                }
            }
            finally
            {
                ReleaseLaunchGate();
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
                // 只有主实例参与归属同步；子实例的 _ownership 已禁用，不会误删父实例记录。
                _ownership.Update(ChildSessionId);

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

            // 500ms 轮询大部分时候状态完全没变，只在关键字段或文案变化时通知界面，
            // 避免后台挂机时持续触发分身窗口和启动页卡片的整轮刷新。
            var stateKey = $"{ChildSessionId}|{ConnectedState}|{IsOwnedChildSessionActive}|{StatusText}";
            if (string.Equals(stateKey, _lastNotifiedStateKey, StringComparison.Ordinal))
                return;

            _lastNotifiedStateKey = stateKey;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose()
        {
            if (_disposed) return;

            _disposed = true;
            _statusTimer.Stop();
            _statusTimer.Tick -= OnStatusTimerTick;
            _disposeCancellationTokenSource.Cancel();
            // 重新连接时也重置去重键，确保新订阅方或新连接状态能收到下一次状态通知。
            _lastNotifiedStateKey = null;
            CancelChildTrustStarExitWatcher();
            _autoLaunchSelfPending = false;
            _connectionAttemptCompletionSource?.TrySetCanceled();
            _connectionAttemptCompletionSource = null;
            _initialConnectionRetriesRemaining = 0;
            _pendingRdpSettingChanges = RdpSettingChange.None;
            _rdpSettingsReconnectRetriesRemaining = 0;

            if (_desktopWindow is not null)
            {
                _desktopWindow.Closed -= OnDesktopWindowClosed;
                _desktopWindow.IsVisibleChanged -= OnDesktopWindowVisibilityChanged;
                _desktopWindow.RdpHost.ConnectionFailed -= OnRdpConnectionFailed;
                _desktopWindow.RdpHost.LoginCompleted -= OnRdpLoginCompleted;
            }

            // 先注销会话再断开 RDP/关窗口：退出流程里窗口可能已经被 WPF 先关闭，
            // 若把注销放在后面会被窗口清理阻塞或跳过，留下仍在运行的桌面分身。
            TerminateOwnedChildSessionOnExit();

            if (_desktopWindow is not null)
            {
                TryDisconnectRdpHost();
                _desktopWindow.AllowClose = true;
                _desktopWindow.Close();
                _desktopWindow = null;
            }

            // SemaphoreSlim 在未访问 AvailableWaitHandle 时只占托管内存；退出时在飞的启动任务可能刚释放信号量，
            // 直接 Dispose 会与 Release/WaitAsync 竞争抛 ObjectDisposedException，因此交给 GC 回收更安全。
            _disposeCancellationTokenSource.Dispose();
        }

        private void TerminateOwnedChildSessionOnExit()
        {
            if (App.IsChildSessionInstance) return;

            try
            {
                var activeSessionId = ChildSessionNativeMethods.TryGetChildSessionId();
                if (activeSessionId is null)
                {
                    // 退出时系统已没有子会话，顺手清掉可能残留的旧归属文件，避免下次启动一直显示有分身。
                    _ownership.Release(null);
                    return;
                }

                // 启动后还没等到状态轮询认领就被退出时，这里补一次归属同步，避免漏杀自己刚创建的分身。
                _ownership.Update(activeSessionId);
                if (!_ownership.Owns(activeSessionId))
                {
                    _logger.LogDebug($"[桌面分身] 退出程序：会话 {activeSessionId.Value} 不属于本程序，不注销");
                    return;
                }

                ChildSessionNativeMethods.TerminateChildSession(activeSessionId.Value, false);
                _ownership.Release(activeSessionId);
                _logger.LogDebug($"[桌面分身] 退出程序：已注销桌面分身会话 {activeSessionId.Value}");
            }
            catch (Exception exception) when (IsExpectedChildSessionException(exception))
            {
                // 应用正在退出，子会话清理失败不应阻止主程序关闭；归属文件留给下次启动识别残留。
                _logger.LogDebug($"[桌面分身] 退出程序注销桌面分身失败：{exception.GetBaseException().Message}");
            }
        }

        private void ConnectCore(string operationMessage)
        {
            var existingSessionId = ChildSessionNativeMethods.TryGetChildSessionId();
            _ownership.BeginConnection(existingSessionId);
            var window = EnsureDesktopWindow();
            ShowDesktopWindow(window);

            // 已有子会话说明桌面分身可能还在运行，这里只恢复 RDP 连接，不再自动启动第二个子实例；
            // 没有子会话才标记为等待 RDP 创建新会话并允许自动启动。
            _autoLaunchSelfPending = existingSessionId is null;
            _initialConnectionRetriesRemaining = _autoLaunchSelfPending ? InitialConnectionRetryCount : 0;
            _logger.LogDebug(
                $"[桌面分身] 准备建立 RDP 连接：已有会话={existingSessionId?.ToString() ?? "无"}，"
                + $"ActiveX 状态={window.RdpHost.ConnectedState}，自动启动={_autoLaunchSelfPending}，"
                + $"首次连接重试次数={_initialConnectionRetriesRemaining}");

            if (window.RdpHost.ConnectedState == 0)
            {
                window.RdpHost.ConnectToChildSession(GetDesktopSize());
            }
            else
            {
                _logger.LogDebug($"[桌面分身] RDP ActiveX 不处于空闲状态，跳过 Connect，等待下一次状态刷新");
            }

            RefreshState(operationMessage);
        }

        private ChildSessionWindow EnsureDesktopWindow()
        {
            if (_desktopWindow is not null) return _desktopWindow;

            _desktopWindow = _serviceProvider.GetRequiredService<ChildSessionWindow>();
            _desktopWindow.Closed += OnDesktopWindowClosed;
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
            await AcquireLaunchGateAsync();
            try
            {
                // 子实例会读取同一份 config.json，先把防抖/待写配置落盘，避免新实例读到旧值。
                SaveConfig();
                var childSessionId = GetRequiredChildSessionId();
                RefreshState(isAutomatic
                    ? "桌面分身已加载，正在自动启动 TrustStar"
                    : "正在桌面分身中启动 TrustStar");
                var extraArguments = ExtraChildSessionArguments;
                ExtraChildSessionArguments = null;
                await ChildSessionProcessLauncher.LaunchSelfAsync(childSessionId, extraArguments);
                if (AutoLogoffWhenChildTrustStarExits)
                    StartChildTrustStarExitWatcher(childSessionId);
                RefreshState($"已在桌面分身（会话 {childSessionId}）中启动 TrustStar");
            }
            finally
            {
                ReleaseLaunchGate();
            }
        }

        /// <summary>
        /// 进入启动/注销临界区：支持退出时取消等待，避免在退出阶段弹窗或吞掉任务后信号量泄漏。
        /// </summary>
        private async Task AcquireLaunchGateAsync()
        {
            ThrowIfDisposed();
            try
            {
                await _launchSemaphore.WaitAsync(_disposeCancellationTokenSource.Token);
            }
            catch (OperationCanceledException) when (_disposed)
            {
                throw new ObjectDisposedException(nameof(ChildSessionService));
            }
            catch (ObjectDisposedException)
            {
                throw new ObjectDisposedException(nameof(ChildSessionService));
            }

            if (_disposed)
            {
                ReleaseLaunchGate();
                throw new ObjectDisposedException(nameof(ChildSessionService));
            }
        }

        private void ReleaseLaunchGate()
        {
            try
            {
                _launchSemaphore.Release();
            }
            catch (ObjectDisposedException)
            {
                // 退出流程已结束，忽略孤儿任务的释放。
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

        private void OnDesktopWindowClosed(object? sender, EventArgs e)
        {
            if (sender is not ChildSessionWindow window) return;

            window.Closed -= OnDesktopWindowClosed;
            window.IsVisibleChanged -= OnDesktopWindowVisibilityChanged;
            window.RdpHost.ConnectionFailed -= OnRdpConnectionFailed;
            window.RdpHost.LoginCompleted -= OnRdpLoginCompleted;

            // 关闭按钮会真正销毁窗口；清空引用，确保下次从托盘“桌面分身”打开时重新创建窗口和视图模型。
            if (!ReferenceEquals(_desktopWindow, window)) return;
            _desktopWindow = null;
            RefreshState();
        }

        private void OnRdpConnectionFailed(object? sender, ChildSessionConnectionFailedEventArgs e)
        {
            if (_logoffInProgress)
            {
                // 注销桌面分身时 RDP ActiveX 会收到会话断开/连接失败回调；
                // 此时关闭流程正在进行，忽略这些回调避免覆盖“正在注销”状态或弹出误导性的失败提示。
                _logger.LogDebug($"[桌面分身] 注销期间忽略 RDP 连接断开回调：{e.Message}");
                return;
            }

            _lastConnectionFailure = e;

            if (_pendingRdpSettingChanges != RdpSettingChange.None)
            {
                if (_rdpSettingsReconnectRetryInProgress) return;
                if (_rdpSettingsReconnectRetriesRemaining > 0)
                {
                    _ = RetryRdpSettingsReconnectCoreAsync(e);
                    return;
                }
                _pendingRdpSettingChanges = RdpSettingChange.None;
            }

            if (_autoLaunchSelfPending && _initialConnectionRetriesRemaining > 0 && !_connectionRetryInProgress)
            {
                _ = RetryInitialConnectionCoreAsync(e);
                return;
            }

            CompleteConnectionFailure(e);
        }

        private async void OnRdpLoginCompleted(object? sender, EventArgs e)
        {
            if (_logoffInProgress)
                return;

            try
            {
                await HandleRdpLoginCompletedAsync();
            }
            catch (Exception exception)
            {
                // 事件处理位于 async void 中，未捕获异常会直接终止进程；这里兜底并保持状态可恢复。
                _logger.LogError($"[桌面分身] 处理登录完成事件失败：{exception.GetBaseException().Message}");
                if (!_disposed)
                {
                    _connectionAttemptCompletionSource?.TrySetResult(false);
                    RefreshState($"桌面分身登录后处理失败：{exception.GetBaseException().Message}");
                }
            }
        }

        private async Task HandleRdpLoginCompletedAsync()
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
                if (completedSettingChanges.HasFlag(RdpSettingChange.Resolution))
                    ResolutionReconnectCompleted?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                RefreshState("桌面分身登录初始化完成");
                _logger.LogInfo("[桌面分身] 桌面分身连接成功");
                _logger.LogDebug(
                    $"[桌面分身] 连接详情：会话={ChildSessionId?.ToString() ?? "无"}，RDP 状态={ConnectedState}，待自动启动={_autoLaunchSelfPending}");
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

        private async Task RetryRdpSettingsReconnectCoreAsync(ChildSessionConnectionFailedEventArgs firstFailure)
        {
            try
            {
                await RetryRdpSettingsReconnectAsync(firstFailure);
            }
            catch (Exception exception)
            {
                _rdpSettingsReconnectRetryInProgress = false;
                _logger.LogWarning($"[桌面分身] RDP 设置重连重试异常终止：{exception.GetBaseException().Message}");
            }
        }

        private async Task RetryRdpSettingsReconnectAsync(ChildSessionConnectionFailedEventArgs firstFailure)
        {
            _rdpSettingsReconnectRetryInProgress = true;
            ChildSessionConnectionFailedEventArgs? retryFailure = null;
            var retryNumber = RdpSettingsReconnectRetryCount - _rdpSettingsReconnectRetriesRemaining + 1;
            _rdpSettingsReconnectRetriesRemaining--;
            var retryDelay = TimeSpan.FromSeconds(1 << retryNumber);

            _logger.LogDebug(
                $"[桌面分身] RDP 设置切换后的自动重连失败，{retryDelay.TotalSeconds:0} 秒后进行第 {retryNumber} 次重试。"
                + $"原因：{SummarizeFailureReason(firstFailure.Message)}，"
                + $"错误代码：{firstFailure.ErrorCode}，扩展代码：{firstFailure.ExtendedErrorCode?.ToString() ?? "无"}");
            RefreshState($"RDP 自动重连暂未成功，{retryDelay.TotalSeconds:0} 秒后重试（{retryNumber}/{RdpSettingsReconnectRetryCount}）");

            try
            {
                await Task.Delay(retryDelay, _disposeCancellationTokenSource.Token);
                if (_disposed || _pendingRdpSettingChanges == RdpSettingChange.None) return;

                RefreshState($"正在重试 RDP 自动连接（{retryNumber}/{RdpSettingsReconnectRetryCount}）");
                _rdpSettingsReconnectRetryInProgress = false;
                EnsureDesktopWindow().RdpHost.ReconnectToChildSession(GetDesktopSize());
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

        private async Task RetryInitialConnectionCoreAsync(ChildSessionConnectionFailedEventArgs firstFailure)
        {
            try
            {
                await RetryInitialConnectionAsync(firstFailure);
            }
            catch (Exception exception)
            {
                _connectionRetryInProgress = false;
                _logger.LogWarning($"[桌面分身] 首次连接重试异常终止：{exception.GetBaseException().Message}");
            }
        }

        private async Task RetryInitialConnectionAsync(ChildSessionConnectionFailedEventArgs firstFailure)
        {
            _connectionRetryInProgress = true;
            ChildSessionConnectionFailedEventArgs? retryFailure = null;
            var retryNumber = InitialConnectionRetryCount - _initialConnectionRetriesRemaining + 1;
            _initialConnectionRetriesRemaining--;
            var retryDelay = TimeSpan.FromSeconds(1 << (retryNumber - 1));

            _logger.LogDebug(
                $"[桌面分身] 首次初始化连接失败，{retryDelay.TotalSeconds:0} 秒后进行第 {retryNumber} 次重试。"
                + $"原因：{SummarizeFailureReason(firstFailure.Message)}，"
                + $"错误代码：{firstFailure.ErrorCode}，扩展代码：{firstFailure.ExtendedErrorCode?.ToString() ?? "无"}");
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
                _desktopWindow.RdpHost.ReconnectToChildSession(GetDesktopSize());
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
            _ownership.CancelConnection();
            _autoLaunchSelfPending = false;
            _initialConnectionRetriesRemaining = 0;
            _connectionAttemptCompletionSource?.TrySetResult(false);

            // ERROR 只保留一眼能看懂的失败原因和错误码，详细诊断放 DEBUG，避免日志被多行说明淹没。
            var summary = SummarizeFailureReason(e.Message);
            _logger.LogError(
                $"[桌面分身] 启动失败：{summary}（错误代码：{e.ErrorCode}，扩展代码：{e.ExtendedErrorCode?.ToString() ?? "无"}）");
            _logger.LogDebug($"[桌面分身] 启动失败详情：{diagnosed.Message}");

            RefreshState(diagnosed.Message);
            ConnectionFailed?.Invoke(this, diagnosed);
        }

        private void LogStartFailure(string stage, Exception exception)
        {
            var actualException = exception.GetBaseException();
            var summary = SummarizeFailureReason(actualException.Message);
            _logger.LogError($"[桌面分身] 启动失败（{stage}）：{summary}");
            _logger.LogDebug($"[桌面分身] 启动失败详情（{stage}）：{actualException}");
        }

        private static string SummarizeFailureReason(string message)
        {
            foreach (var line in message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (trimmed.Length > 0)
                    return trimmed;
            }

            return "未知错误";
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
                window.RdpHost.ReconnectToChildSession(GetDesktopSize());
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

        private System.Drawing.Size GetDesktopSize()
        {
            var resolution = ChildSessionResolution.Normalize(_config.DesktopWidth, _config.DesktopHeight);
            return new System.Drawing.Size(resolution.Width, resolution.Height);
        }

        private void StartChildTrustStarExitWatcher(uint childSessionId)
        {
            CancelChildTrustStarExitWatcher();
            var cts = new CancellationTokenSource();
            _childTrustStarExitWatcherCts = cts;
            var token = cts.Token;
            var processName = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "TrustStar");

            _ = Task.Run(async () =>
            {
                var seenChildProcess = false;
                var waitStartedAt = Environment.TickCount64;
                while (!token.IsCancellationRequested && !_disposed)
                {
                    try
                    {
                        if (ChildSessionNativeMethods.TryGetChildSessionId() != childSessionId)
                            return;

                        var hasChildProcess = false;
                        foreach (var process in Process.GetProcessesByName(processName))
                        {
                            using (process)
                            {
                                try
                                {
                                    if (process.SessionId == (int)childSessionId)
                                    {
                                        hasChildProcess = true;
                                        break;
                                    }
                                }
                                catch (InvalidOperationException)
                                {
                                    // 进程在读取 SessionId 前已退出，忽略即可。
                                }
                            }
                        }

                        if (hasChildProcess)
                        {
                            seenChildProcess = true;
                        }
                        else if (seenChildProcess
                                 || Environment.TickCount64 - waitStartedAt > 15_000)
                        {
                            // 子实例退出（或启动后 15 秒内仍未找到进程）意味着本次无人值守流程已结束，
                            // 由主实例注销分身并保留主实例在托盘。
                            AutoLogoffWhenChildTrustStarExits = false;
                            var application = Application.Current;
                            if (application is null || application.Dispatcher.HasShutdownStarted || application.Dispatcher.HasShutdownFinished)
                                return;
                            await application.Dispatcher.InvokeAsync(async () =>
                            {
                                try
                                {
                                    if (!_disposed)
                                        await LogoffAndHideAsync(childSessionId);
                                }
                                catch (Exception exception) when (IsExpectedChildSessionException(exception)
                                                                      || exception is ObjectDisposedException)
                                {
                                    _logger.LogWarning($"[桌面分身] 子实例退出后自动注销桌面分身失败：{exception.GetBaseException().Message}");
                                }
                            });
                            return;
                        }
                    }
                    catch (Exception exception) when (exception is Win32Exception
                                                          or InvalidOperationException
                                                          or ObjectDisposedException)
                    {
                        _logger.LogDebug($"[桌面分身] 监听子实例退出状态失败：{exception.Message}");
                    }

                    try
                    {
                        await Task.Delay(500, token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }, token);
        }

        private void CancelChildTrustStarExitWatcher()
        {
            var cts = _childTrustStarExitWatcherCts;
            _childTrustStarExitWatcherCts = null;
            if (cts is null) return;
            try { cts.Cancel(); } catch { }
            cts.Dispose();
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
            Audio = 2,
            Resolution = 4
        }
    }
}