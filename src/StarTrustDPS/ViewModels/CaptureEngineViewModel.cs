using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 截图引擎卡片 ViewModel：移植自 TrustNTE StartPage 的截图器配置与预览/画中画交互。
    /// 抓帧与 Mat→BitmapSource 均在后台线程，UI 线程只接收最新一帧（等待中的旧帧被新帧覆盖，不积压）。
    /// </summary>
    public partial class CaptureEngineViewModel : ObservableObject, IDisposable
    {
        private const int PipShowDelayMs = 500;

        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IDialogService _dialog;
        private readonly IWindowService _windows;
        private readonly ICaptureEngineService _capture;

        private bool _isInitializing = true;
        private int _frameCount;
        private readonly DispatcherTimer _fpsTimer;
        private readonly DispatcherTimer _pipTimer;

        private volatile bool _pipVisible;
        private DateTime? _pipBackgroundSince;
        private bool _pipEngineNotified;

        // 预览只显示最新一帧（不排队、不积压）：UI 线程忙时，等待上屏的帧会被更新的帧直接覆盖
        private int _isRendering;
        private BitmapSource? _pendingPreviewFrame;
        private long _pendingPreviewShotAtMs;

        public ObservableCollection<string> CaptureModes { get; } = new(ScreenCapturer.EngineDisplayNames);

        [ObservableProperty] private string _selectedCaptureMode = ScreenCapturer.EngineDisplayNames[0];
        [ObservableProperty] private string _triggerInterval = "50";
        [ObservableProperty] private bool _isCaptureExpanderExpanded = true;

        [ObservableProperty] private bool _isRunning;
        [ObservableProperty] private string _startButtonText = "启动";
        [ObservableProperty] private string _statusText = "未运行";
        [ObservableProperty] private string _fpsText = "0 FPS";

        [ObservableProperty] private bool _showPreviewWindow;
        [ObservableProperty] private BitmapSource? _screenSource;
        [ObservableProperty] private string _previewButtonText = "打开预览";

        [ObservableProperty] private bool _isPipEnabled;
        [ObservableProperty] private int _selectedPipPositionIndex = 1;

        public Visibility PreviewPlaceholderVisibility => (!IsRunning || ScreenSource == null) ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PipPlaceholderVisibility => ScreenSource == null ? Visibility.Visible : Visibility.Collapsed;
        public string PipTitleText => "星痕共鸣（后台画中画）";

        private bool PreviewDemand => ShowPreviewWindow || _pipVisible;

        public CaptureEngineViewModel(IConfigService config, ILogService log, IDialogService dialog,
            IWindowService windows, ICaptureEngineService capture)
        {
            _config = config;
            _log = log;
            _dialog = dialog;
            _windows = windows;
            _capture = capture;

            var c = _config.Current;
            SelectedCaptureMode = ScreenCapturer.ModeDisplayName(c.CaptureMode);
            TriggerInterval = Math.Clamp(c.CaptureIntervalMs, 10, 5000).ToString();
            IsCaptureExpanderExpanded = c.CaptureCardExpanded;
            IsPipEnabled = c.PipEnabled;
            SelectedPipPositionIndex = Math.Clamp(c.PipPosition, 0, 3);

            _capture.UpdateCaptureMode(SelectedCaptureMode);
            _capture.UpdateInterval(c.CaptureIntervalMs);
            _capture.FrameCaptured += OnFrameCaptured;

            _fpsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _fpsTimer.Tick += (_, _) =>
            {
                if (IsRunning) { FpsText = $"{_frameCount} FPS"; _frameCount = 0; }
                else FpsText = "0 FPS";
            };
            _fpsTimer.Start();

            _pipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _pipTimer.Tick += (_, _) => UpdatePipVisibility();
            _pipTimer.Start();

            _isInitializing = false;
        }

        partial void OnSelectedCaptureModeChanged(string value)
        {
            if (_isInitializing) return;
            _config.Current.CaptureMode = value;
            _config.Save();
            _capture.UpdateCaptureMode(value);

            string normalized = ScreenCapturer.NormalizeMode(value);
            if (normalized is "BitBlt" or "DWM")
            {
                bool ok = BitBltRegistryHelper.TrySetDirectXUserGlobalSettings();
                if (ok)
                    _log.LogWarning("[截图引擎] BitBlt/DWM 读取的是窗口重定向表面：已写入 Win11 窗口优化兼容项（SwapEffectUpgradeEnable=0），需重启游戏后生效；若仍只有一帧请改用 ① WGC");
                else
                    _log.LogWarning("[截图引擎] 写入 Win11 窗口优化兼容项失败（权限/注册表异常），BitBlt/DWM 可能只截到第一帧，建议改用 ① WGC");
            }
        }

        partial void OnTriggerIntervalChanged(string value)
        {
            if (_isInitializing) return;
            if (!int.TryParse(value.Trim(), out int ms)) return;
            int clamped = Math.Clamp(ms, 10, 5000);
            _config.Current.CaptureIntervalMs = clamped;
            _config.Save();
            _capture.UpdateInterval(clamped);
            _log.LogInfo($"[设置] 抓帧间隔：{clamped}ms（{(IsRunning ? "已实时生效" : "下次启动生效")}）");
        }

        partial void OnIsCaptureExpanderExpandedChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.CaptureCardExpanded = value;
            _config.Save();
        }

        partial void OnIsRunningChanged(bool value)
        {
            StartButtonText = value ? "停止" : "启动";
            OnPropertyChanged(nameof(PreviewPlaceholderVisibility));
        }

        partial void OnIsPipEnabledChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.PipEnabled = value;
            _config.Save();
            _log.LogInfo(value ? "[设置] 画中画窗口已开启：游戏切到后台约 0.5 秒后显示" : "[设置] 画中画窗口已关闭");
            if (!value) SetPipVisible(false);
        }

        partial void OnSelectedPipPositionIndexChanged(int value)
        {
            if (_isInitializing) return;
            _config.Current.PipPosition = Math.Clamp(value, 0, 3);
            _config.Save();
            _pipBackgroundSince = null;
            if (_pipVisible) _windows.ShowCapturePipWindow(this, value, _capture.GameWindowHandle);
        }

        partial void OnShowPreviewWindowChanged(bool value)
        {
            if (value)
            {
                PreviewButtonText = "关闭预览";
                _windows.ShowCapturePreviewWindow(this);
            }
            else
            {
                PreviewButtonText = "打开预览";
                _windows.CloseCapturePreviewWindow();
                if (!_pipVisible) ScreenSource = null;
                OnPropertyChanged(nameof(PreviewPlaceholderVisibility));
            }
            UpdatePreviewDemand();
        }

        /// <summary>预览窗口被用户点右上角关闭时回调，保持按钮/属性状态一致。</summary>
        public void NotifyPreviewWindowClosed()
        {
            if (!ShowPreviewWindow) return;
            ShowPreviewWindow = false;
        }

        [RelayCommand]
        private void ToggleCapture()
        {
            if (IsRunning)
            {
                _capture.Stop();
                IsRunning = false;
                StatusText = "未运行";
                SetPipVisible(false);
                if (ShowPreviewWindow) ShowPreviewWindow = false;
                FpsText = "0 FPS";
                ScreenSource = null;
                OnPropertyChanged(nameof(PreviewPlaceholderVisibility));
                OnPropertyChanged(nameof(PipPlaceholderVisibility));
                return;
            }

            _config.Save();
            if (_capture.Start())
            {
                IsRunning = true;
                StatusText = $"运行中 · {ScreenCapturer.DescribeEngine(SelectedCaptureMode)} · {_capture.GameWindowHandle.ToInt64():X}";
                UpdatePreviewDemand();
            }
            else
            {
                IsRunning = false;
                StatusText = "未找到游戏窗口：请先打开《星痕共鸣》";
            }
        }

        [RelayCommand]
        private void TogglePreviewWindow() => ShowPreviewWindow = !ShowPreviewWindow;

        [RelayCommand]
        private void ShowCaptureHelp() => _dialog.ShowInfo("截图引擎选择指南",
            "① WGC（默认）：窗口被遮挡也能截，推荐后台使用；窗口最小化时截不到。\n" +
            "② PrintWindow：兼容性好，窗口被遮挡也能截；每帧开销通常比 WGC 大。\n" +
            "③ DXGI（屏幕直读）：开销最小，但游戏窗口必须露在最前面，被其他窗口挡住时截到的是遮挡窗口。\n" +
            "④ BitBlt：开销很小，取决于游戏画面呈现方式，部分游戏只能截到第一帧。\n" +
            "⑤ DWM：与 BitBlt 使用同一份窗口画面副本，限制相同。\n\n" +
            "切换引擎后立即生效，无需重启截图引擎。");

        [RelayCommand]
        private void ShowTriggerIntervalHelp() => _dialog.ShowInfo("抓帧间隔说明",
            "抓帧间隔 = 两张截图之间的最小间隔（毫秒），每秒抓帧数 ≈ 1000 ÷ 间隔。\n" +
            "默认 50（约 20 张/秒，推荐）；支持运行中实时修改，最低 10。\n" +
            "低于 10 会强制按 10 处理：截图调用本身有 5~10ms 下限，调太低只会抢 CPU 并导致游戏掉帧。");

        [RelayCommand]
        private void ShowPipHelp() => _dialog.ShowInfo("截图画面预览与画中画",
            "截图画面预览用于确认软件是否拿到游戏画面。\n" +
            "开启画中画后，截图引擎运行中且游戏切到后台约 0.5 秒，会在桌面置顶显示游戏画面小窗；切回游戏、关闭引擎或关闭开关后立即隐藏。\n" +
            "画中画不抢焦点、不进任务栏和 Alt+Tab，位置可选左下/右下/左上/右上。\n" +
            "③ DXGI 为屏幕直读，游戏被遮挡时画中画里看到的是遮挡它的窗口；后台画面请用 ① WGC 或 ② PrintWindow。");

        private void UpdatePreviewDemand() => _capture.PreviewDemand = PreviewDemand;

        private void UpdatePipVisibility()
        {
            bool shouldShow = false;
            if (IsRunning && IsPipEnabled)
            {
                IntPtr hwnd = _capture.GameWindowHandle;
                if (hwnd != IntPtr.Zero && !GameWindowFinder.IsForeground(hwnd))
                {
                    _pipBackgroundSince ??= DateTime.UtcNow;
                    shouldShow = (DateTime.UtcNow - _pipBackgroundSince.Value).TotalMilliseconds >= PipShowDelayMs;
                }
                else
                {
                    _pipBackgroundSince = null;
                }
            }
            else
            {
                _pipBackgroundSince = null;
                _pipEngineNotified = false;
            }
            SetPipVisible(shouldShow);
        }

        private void SetPipVisible(bool visible)
        {
            if (_pipVisible == visible) return;
            _pipVisible = visible;
            if (visible)
            {
                _windows.ShowCapturePipWindow(this, SelectedPipPositionIndex, _capture.GameWindowHandle);
                if (!_pipEngineNotified)
                {
                    _pipEngineNotified = true;
                    if (ScreenCapturer.NormalizeMode(SelectedCaptureMode) == "Screen")
                        _log.LogWarning("[画中画] 当前截图引擎为 ③ DXGI（屏幕直读）：游戏被遮挡时会显示遮挡窗口，后台观看请改用 ① WGC 或 ② PrintWindow");
                }
            }
            else
            {
                _windows.HideCapturePipWindow();
            }
            UpdatePreviewDemand();
            OnPropertyChanged(nameof(PipPlaceholderVisibility));
        }

        private void OnFrameCaptured(BitmapSource bmp, long shotAtMs)
        {
            if (!PreviewDemand) return;
            if (Application.Current == null || Application.Current.Dispatcher.HasShutdownStarted) return;

            _pendingPreviewShotAtMs = shotAtMs;
            Volatile.Write(ref _pendingPreviewFrame, bmp);
            if (Interlocked.Exchange(ref _isRendering, 1) == 1) return;
            Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ShowPendingPreview));
        }

        private void ShowPendingPreview()
        {
            try
            {
                var latest = Volatile.Read(ref _pendingPreviewFrame);
                Volatile.Write(ref _pendingPreviewFrame, null);
                if (latest != null && IsRunning && PreviewDemand)
                {
                    ScreenSource = latest;
                    StatusText = $"抓图中: {latest.PixelWidth}x{latest.PixelHeight}";
                    OnPropertyChanged(nameof(PreviewPlaceholderVisibility));
                    OnPropertyChanged(nameof(PipPlaceholderVisibility));
                    _frameCount++;
                }
            }
            catch { }
            finally
            {
                if (Volatile.Read(ref _pendingPreviewFrame) != null)
                    Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(ShowPendingPreview));
                else
                    Interlocked.Exchange(ref _isRendering, 0);
            }
        }

        public void Dispose()
        {
            _capture.FrameCaptured -= OnFrameCaptured;
            _fpsTimer.Stop();
            _pipTimer.Stop();
            SetPipVisible(false);
            if (ShowPreviewWindow) ShowPreviewWindow = false;
        }
    }
}