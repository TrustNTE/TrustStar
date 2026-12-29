using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models.ChildSession;
using TrustStar.Services.ChildSession;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Windows;

namespace TrustStar.ViewModels.ChildSession
{
    /// <summary>
    /// 启动页「桌面分身，启动！」卡片 ViewModel。
    /// 桌面分身的连接、注销和窗口生命周期由 IChildSessionService 统一管理，
    /// 这里只把卡片按钮/快捷键的启停意图转成服务调用，并监听服务状态保持按钮与进度环同步，
    /// 这样无论从卡片、快捷键、主窗口还是桌面分身窗口本身启停，各处状态都一致。
    /// </summary>
    public partial class ChildSessionCardViewModel : ObservableObject, IDisposable
    {
        private readonly IChildSessionService _childSession;
        private readonly ILogService _log;
        private bool _startInFlight;
        private bool _isStopping;
        private bool _disposed;

        [ObservableProperty]
        private bool _isRunning;

        [ObservableProperty]
        private string _startButtonText = "启动";

        [ObservableProperty]
        private string _statusText = "未启动";

        [ObservableProperty]
        private bool _isExpanded;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(WindowSizeModeButtonText))]
        [NotifyPropertyChangedFor(nameof(WindowSizeModeButtonToolTip))]
        private bool _isSmallWindowMode;

        [ObservableProperty]
        private string _selectedCaptureStopBehavior = ChildSessionConfig.CaptureStopBehaviorPrompt;

        public ObservableCollection<string> CaptureStopBehaviorOptions { get; } = new()
        {
            ChildSessionConfig.CaptureStopBehaviorAutoStop,
            ChildSessionConfig.CaptureStopBehaviorPrompt
        };

        public string WindowSizeModeButtonText => IsSmallWindowMode ? "还原窗口" : "小窗口模式";

        public string WindowSizeModeButtonToolTip => IsSmallWindowMode
            ? "将桌面分身窗口还原至默认大小"
            : "将桌面分身窗口缩放为小窗口布局；窗口隐藏或尚未打开时在下次打开生效";

        /// <summary>子实例运行在桌面分身内部，不再展示启动页入口，避免在第一层分身里再开第二层。</summary>
        public bool IsAvailable => !App.IsChildSessionInstance;

        public ChildSessionCardViewModel(IChildSessionService childSession, ILogService log)
        {
            _childSession = childSession;
            _log = log;
            _childSession.StateChanged += OnChildSessionStateChanged;
            SyncState();
        }

        private bool CanToggle => IsAvailable && !_disposed;

        [RelayCommand(CanExecute = nameof(CanToggle))]
        private void Toggle()
        {
            if (!CanToggle || _isStopping) return;

            if (IsRunning)
            {
                _log.LogDebug("[桌面分身] 启动页点击：停止桌面分身");
                _ = StopAsync();
                return;
            }

            _log.LogDebug("[桌面分身] 启动页点击：启动桌面分身");
            _ = StartAsync();
        }

        [RelayCommand(CanExecute = nameof(CanToggle))]
        private void OpenWindow()
        {
            if (!CanToggle) return;

            try
            {
                _childSession.ShowWindow();
            }
            catch (Exception exception)
            {
                _log.LogError($"[桌面分身] 打开桌面分身窗口失败：{exception.GetBaseException().Message}");
            }
        }

        [RelayCommand(CanExecute = nameof(CanToggle))]
        private void ShowHelp() => DocViewerWindow.ShowDoc(
            "桌面分身使用说明",
            "child-session-guide.md",
            "桌面分身使用说明文档缺失，请检查 Assets\\Docs\\child-session-guide.md。");

        [RelayCommand(CanExecute = nameof(CanToggle))]
        private void ToggleSmallWindowMode()
        {
            if (!CanToggle) return;

            try
            {
                var enabled = !IsSmallWindowMode;
                _childSession.SetSmallWindowMode(enabled);
                _log.LogDebug($"[桌面分身] 启动页切换窗口模式：{(enabled ? "小窗口模式" : "还原窗口")}");
            }
            catch (Exception exception)
            {
                _log.LogError($"[桌面分身] 切换小窗口模式失败：{exception.GetBaseException().Message}");
            }

            SyncState();
        }

        partial void OnSelectedCaptureStopBehaviorChanged(string value)
        {
            if (_disposed || !IsAvailable || string.IsNullOrWhiteSpace(value)) return;
            if (string.Equals(_childSession.CaptureStopBehavior, value, StringComparison.Ordinal)) return;

            try
            {
                _childSession.SetCaptureStopBehavior(value);
            }
            catch (Exception exception)
            {
                _log.LogError($"[桌面分身] 设置截图引擎停止后的处理方式失败：{exception.GetBaseException().Message}");
                SelectedCaptureStopBehavior = _childSession.CaptureStopBehavior;
            }
        }

        private async Task StartAsync()
        {
            _startInFlight = true;
            SyncState();
            try
            {
                await _childSession.StartAsync();
            }
            catch (Exception exception)
            {
                _log.LogError($"[桌面分身] 启动桌面分身失败：{exception.GetBaseException().Message}");
            }
            finally
            {
                _startInFlight = false;
                SyncState();
            }
        }

        private async Task StopAsync()
        {
            _isStopping = true;
            SyncState();
            try
            {
                // 连接过程中再次点击也走同一套注销流程：服务会取消等待并断开 RDP，
                // 因此按钮在“启动中”同样保持为“停止”，不会把用户锁在 60 秒连接等待里。
                await _childSession.LogoffAndHideAsync();
            }
            catch (Exception exception)
            {
                _log.LogError($"[桌面分身] 停止桌面分身失败：{exception.GetBaseException().Message}");
            }
            finally
            {
                _isStopping = false;
                SyncState();
            }
        }

        private void OnChildSessionStateChanged(object? sender, EventArgs e)
        {
            if (_disposed) return;

            if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
            {
                _ = dispatcher.BeginInvoke(SyncState);
                return;
            }

            SyncState();
        }

        private void SyncState()
        {
            if (_disposed) return;

            if (!IsAvailable)
            {
                IsRunning = false;
                StartButtonText = "启动";
                StatusText = "桌面分身不可用";
                return;
            }

            IsSmallWindowMode = _childSession.SmallWindowModeEnabled;
            var captureStopBehavior = _childSession.CaptureStopBehavior;
            if (!string.Equals(SelectedCaptureStopBehavior, captureStopBehavior, StringComparison.Ordinal))
                SelectedCaptureStopBehavior = captureStopBehavior;

            var connectedState = _childSession.ConnectedState;
            var hasSession = _childSession.IsOwnedChildSessionActive;
            var hasForeignSession = !hasSession && _childSession.ChildSessionId is not null;
            var running = _startInFlight || _isStopping || hasSession || connectedState != 0;

            IsRunning = running;
            StartButtonText = running ? "停止" : "启动";

            if (_isStopping)
            {
                StatusText = "正在停止桌面分身…";
            }
            else if (_startInFlight)
            {
                StatusText = "正在启动桌面分身…";
            }
            else if (connectedState == 1)
            {
                StatusText = "已连接";
            }
            else if (connectedState == 2)
            {
                StatusText = "正在连接桌面分身…";
            }
            else if (hasSession)
            {
                StatusText = "桌面分身已启动，等待 RDP 连接";
            }
            else if (hasForeignSession)
            {
                StatusText = "检测到其他程序启动的桌面分身，点击启动仅建立连接";
            }
            else
            {
                StatusText = "未启动";
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _childSession.StateChanged -= OnChildSessionStateChanged;
        }
    }
}