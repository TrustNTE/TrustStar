using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models.Input;
using StarTrustDPS.Models.PlayerState;
using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 截图引擎卡片 ViewModel：移植自 TrustNTE StartPage 的截图器配置与预览/画中画交互，
    /// 并按 TrustSP「同时启用抓包工具」在「启动」按钮下方提供抓包引擎（启用/禁用）与网卡选择。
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
        private readonly IGameLauncherService _launcher;
        private readonly IGameAutoStartService _autoStart;
        private readonly IWeGameAutoStartService _weGameAutoStart;
        private readonly IDpsEngine _dps;
        private readonly IPlayerStateService _playerState;
        private string? _capturingDeviceName;
        private CancellationTokenSource? _autoStartCts;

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
        public ObservableCollection<string> MouseDriveTypes { get; } = new(InputDriveTypeExtensions.DisplayNames);

        // 抓包引擎（与 TrustSP 的「同时启用抓包工具」一致：放在截图器卡片的「启动」下面选择/网卡选择）
        public ObservableCollection<CaptureDeviceInfo> Devices { get; } = new();
        public ObservableCollection<string> CaptureWithEngineOptions { get; } = new() { "启用", "禁用" };

        [ObservableProperty] private string _selectedCaptureMode = ScreenCapturer.EngineDisplayNames[0];
        [ObservableProperty] private string _selectedMouseDrive = InputDriveTypeExtensions.TrickLabel;
        [ObservableProperty] private string _triggerInterval = "50";
        [ObservableProperty] private bool _isCaptureExpanderExpanded = true;
        [ObservableProperty] private CaptureDeviceInfo? _selectedDevice;
        [ObservableProperty] private string _selectedCaptureWithEngine = "启用";
        [ObservableProperty] private bool _isPacketCapturing;
        [ObservableProperty] private string _captureStatusText = "未抓包";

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
            IWindowService windows, ICaptureEngineService capture, IGameLauncherService launcher,
            IGameAutoStartService autoStart, IWeGameAutoStartService weGameAutoStart, IDpsEngine dps,
            IPlayerStateService playerState)
        {
            _config = config;
            _log = log;
            _dialog = dialog;
            _windows = windows;
            _capture = capture;
            _launcher = launcher;
            _autoStart = autoStart;
            _weGameAutoStart = weGameAutoStart;
            _dps = dps;
            _playerState = playerState;

            var c = _config.Current;
            SelectedCaptureMode = ScreenCapturer.ModeDisplayName(c.CaptureMode);
            InputDriveType savedDrive = InputDriveTypeExtensions.Parse(c.MouseDriveType);
            SelectedMouseDrive = savedDrive.ToConfigString();
            if (!string.Equals(c.MouseDriveType, SelectedMouseDrive, StringComparison.Ordinal))
            {
                c.MouseDriveType = SelectedMouseDrive;
                _config.Save();
            }
            TriggerInterval = Math.Clamp(c.CaptureIntervalMs, 10, 5000).ToString();
            IsCaptureExpanderExpanded = c.CaptureCardExpanded;
            IsPipEnabled = c.PipEnabled;
            SelectedPipPositionIndex = Math.Clamp(c.PipPosition, 0, 3);
            SelectedCaptureWithEngine = c.StartCaptureWithEngine ? "启用" : "禁用";
            RefreshDevices();

            _capture.UpdateCaptureMode(SelectedCaptureMode);
            _capture.UpdateInterval(c.CaptureIntervalMs);
            _capture.FrameCaptured += OnFrameCaptured;
            _capture.StateChanged += OnCaptureStateChanged;
            _dps.StateChanged += OnDpsStateChanged;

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
            if (_capture.IsRunning) SyncCaptureRuntimeState();
            if (_dps.IsCapturing)
            {
                IsPacketCapturing = true;
                _capturingDeviceName = SelectedDevice?.Name;
                CaptureStatusText = $"抓包中：{SelectedDevice?.Description ?? "已连接"}";
            }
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
                    _log.LogCapture("[截图引擎] BitBlt/DWM 读取的是窗口重定向表面：已写入 Win11 窗口优化兼容项（SwapEffectUpgradeEnable=0），需重启游戏后生效；若仍只有一帧请改用 ① WGC");
                else
                    _log.LogCapture("[截图引擎] 写入 Win11 窗口优化兼容项失败（权限/注册表异常），BitBlt/DWM 可能只截到第一帧，建议改用 ① WGC");
            }
        }

        partial void OnSelectedMouseDriveChanged(string value)
        {
            if (_isInitializing) return;
            string normalized = InputDriveTypeExtensions.Parse(value).ToConfigString();
            _config.Current.MouseDriveType = normalized;
            _config.Save();
            _log.LogInfo($"[设置] 键鼠驱动：{normalized}");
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

        // ───────────── 抓包引擎（同时启用抓包工具） ─────────────

        partial void OnSelectedCaptureWithEngineChanged(string value)
        {
            if (_isInitializing) return;
            bool enabled = value == "启用";
            _config.Current.StartCaptureWithEngine = enabled;
            _config.Save();
            _log.LogInfo($"[设置] 同时启用抓包工具：{(enabled ? "开启" : "关闭")}");

            if (!IsRunning) return;
            if (enabled) { if (!IsPacketCapturing) StartPacketCapture(); }
            else if (IsPacketCapturing) StopPacketCapture();
        }

        partial void OnSelectedDeviceChanged(CaptureDeviceInfo? value)
        {
            if (_isInitializing) return;
            if (value == null) return;
            _config.Current.SelectedDeviceName = value.Name;
            _config.Save();
            // 抓包运行中换网卡：立即用新网卡重启抓包
            if (IsPacketCapturing && _capturingDeviceName != value.Name) StartPacketCapture();
        }

        [RelayCommand]
        private void RefreshDevices()
        {
            string? previous = SelectedDevice?.Name ?? _config.Current.SelectedDeviceName;
            Devices.Clear();
            foreach (var d in _dps.GetDevices()) Devices.Add(d);
            SelectedDevice = Devices.FirstOrDefault(d => d.Name == previous) ?? Devices.FirstOrDefault();
            if (SelectedDevice != null) _config.Current.SelectedDeviceName = SelectedDevice.Name;
        }

        private void StartPacketCapture()
        {
            if (Devices.Count == 0) RefreshDevices();
            if (SelectedDevice == null)
            {
                IsPacketCapturing = false;
                CaptureStatusText = "未抓包（未找到可用网卡）";
                _log.LogWarning("[DPS] 未找到可用网卡：请确认已安装 Npcap 并以管理员身份运行。");
                return;
            }
            try
            {
                _dps.DummyTimerSeconds = _config.Current.DummyTimerSeconds;
                _dps.Start(SelectedDevice.Name);
                _capturingDeviceName = SelectedDevice.Name;
                IsPacketCapturing = true;
                _config.Current.SelectedDeviceName = SelectedDevice.Name;
                _config.Save();
                CaptureStatusText = $"抓包中：{SelectedDevice.Description}";
            }
            catch (Exception ex)
            {
                _capturingDeviceName = null;
                IsPacketCapturing = false;
                CaptureStatusText = "未抓包";
                _log.LogError($"[DPS] 启动抓包失败：{ex.Message}");
                _dialog.ShowError("启动抓包失败", ex.Message);
            }
        }

        private void StopPacketCapture()
        {
            if (!IsPacketCapturing) return;
            _dps.Stop();
            _capturingDeviceName = null;
            IsPacketCapturing = false;
            CaptureStatusText = "未抓包";
        }

        private void OnCaptureStateChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) SyncCaptureRuntimeState();
            else dispatcher.BeginInvoke(new Action(SyncCaptureRuntimeState));
        }

        /// <summary>截图引擎可能被实时触发服务在后台自动启动/停止，这里同步启动页的按钮、状态和预览占位。</summary>
        private void SyncCaptureRuntimeState()
        {
            bool running = _capture.IsRunning;
            if (IsRunning != running) IsRunning = running;
            if (running)
            {
                SetRunningStatus();
            }
            else
            {
                StatusText = "未运行";
                FpsText = "0 FPS";
                ScreenSource = null;
            }
            OnPropertyChanged(nameof(PreviewPlaceholderVisibility));
            OnPropertyChanged(nameof(PipPlaceholderVisibility));
        }

        private void OnDpsStateChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                bool capturing = _dps.IsCapturing;
                if (IsPacketCapturing != capturing)
                {
                    IsPacketCapturing = capturing;
                    if (!capturing)
                    {
                        _capturingDeviceName = null;
                        CaptureStatusText = "未抓包";
                    }
                }
            }));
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
            // 自动启动流程进行中再点一次：取消自动启动；若截图/抓包已提前启动，一并停止（按钮始终只有 启动/停止 两态）
            if (_autoStartCts != null)
            {
                CancelAutoStart();
                if (!IsRunning && !IsPacketCapturing)
                {
                    StatusText = "未运行";
                    return;
                }
                StopCaptureAndPacket();
                return;
            }

            if (IsRunning || IsPacketCapturing)
            {
                StopCaptureAndPacket();
                return;
            }

            _config.Save();

            if (!_config.Current.StartGameTogether)
            {
                StartCaptureNow();
                return;
            }

            // 「同时启动星痕共鸣」：已捕获到游戏窗口则先启动截图并读取玩家状态；没有捕获到窗口直接启动 WeGame
            IntPtr gameHwnd = GameWindowFinder.FindGameWindow();
            bool gameProcessRunning = _launcher.IsGameRunning();
            _log.LogDebug($"[自动启动] 点击启动（同时启动星痕共鸣）：游戏窗口={(gameHwnd == IntPtr.Zero ? "未捕获" : $"0x{gameHwnd.ToInt64():X}")}，游戏进程运行中={gameProcessRunning}，截图引擎={SelectedCaptureMode}，同时抓包={SelectedCaptureWithEngine}");

            if (gameHwnd != IntPtr.Zero)
            {
                // 路径 1~4：已捕获到游戏窗口，先启动截图（顺带按设置开启抓包），不等待，直接读玩家状态
                StartCaptureNow();

                PlayerStateSnapshot state = _playerState.GetCurrent();
                _log.LogDebug($"[自动启动] 启动截图后直接读取玩家状态：{state.FormatSummary()} | UID={state.PlayerUid} HasSceneInfo={state.HasSceneInfo} HasPosition={state.HasPosition}");
                if (HasPlayerData(state))
                {
                    LogPlayerInfo(state);
                    return;
                }

                _log.LogDebug("[自动启动] 暂未获取到玩家信息，调用游戏窗口界面检测流程。");
                BeginAutoStartFlow(clickWeGameStart: false, freshlyLaunched: false, captureStartedFirst: IsRunning);
                return;
            }

            // 路径 5：没有捕获到游戏窗口 → 直接启动 WeGame，不等待
            _log.LogInfo("[自动启动] 游戏未启动，直接启动 WeGame");
            BeginAutoStartFlow(clickWeGameStart: true, freshlyLaunched: true, captureStartedFirst: false);
        }

        /// <summary>获取到玩家信息后输出简洁的 INFO，其余细节写 DEBUG。</summary>
        private void LogPlayerInfo(PlayerStateSnapshot state)
        {
            string pos = state.HasPosition ? $"坐标 X={state.X:F1} Y={state.Y:F1} Z={state.Z:F1}" : "坐标未知";
            _log.LogInfo($"[自动启动] 已获取到玩家信息 玩家ID={state.PlayerUid} UID={state.PlayerUid} 当前场景={state.DisplayLocation} {pos}");
            _log.LogDebug($"[自动启动] 玩家信息详情：{state.FormatSummary()} | SceneId={state.SceneId} Channel={state.Channel} SceneUuid={state.SceneUuid}");
        }

        /// <summary>玩家状态快照是否已识别到有效数据（场景信息或世界坐标任一）。</summary>
        private static bool HasPlayerData(PlayerStateSnapshot state)
        {
            return state != null && (state.HasSceneInfo || state.HasPosition);
        }

        private void StopCaptureAndPacket()
        {
            StopPacketCapture();
            _capture.Stop();
            IsRunning = false;
            StatusText = "未运行";
            SetPipVisible(false);
            if (ShowPreviewWindow) ShowPreviewWindow = false;
            FpsText = "0 FPS";
            ScreenSource = null;
            OnPropertyChanged(nameof(PreviewPlaceholderVisibility));
            OnPropertyChanged(nameof(PipPlaceholderVisibility));
        }

        private void SetRunningStatus()
        {
            StatusText = $"运行中 · {ScreenCapturer.DescribeEngine(SelectedCaptureMode)} · {_capture.GameWindowHandle.ToInt64():X}";
        }

        private void StartCaptureNow()
        {
            bool started = _capture.Start();
            _log.LogDebug($"[自动启动] StartCaptureNow：截图启动成功={started}");
            if (started)
            {
                IsRunning = true;
                SetRunningStatus();
                UpdatePreviewDemand();

                // 启动截图器时顺带开启网卡抓包
                if (SelectedCaptureWithEngine == "启用") StartPacketCapture();
            }
            else
            {
                IsRunning = false;
                StartButtonText = "启动";
                StatusText = "未找到游戏窗口：请先打开《星痕共鸣》";
            }
        }

        /// <summary>
        /// 设置页开启「启动程序时自动启动截图引擎」时，由程序启动流程调用一次。
        /// 复用「启动」按钮的启动流程：只启动截图引擎，按「同时启用抓包工具」决定是否顺带抓包，不自动拉起游戏。
        /// </summary>
        public void AutoStartCaptureOnProgramStart()
        {
            if (!_config.Current.AutoStartCaptureOnProgramStart) return;
            if (_capture.IsRunning) return;
            _log.LogInfo("[启动] 已开启「启动程序时自动启动截图引擎」，正在自动启动截图引擎");
            StartCaptureNow();
        }

        private void BeginAutoStartFlow(bool clickWeGameStart, bool freshlyLaunched, bool captureStartedFirst)
        {
            var cts = new CancellationTokenSource();
            _autoStartCts = cts;
            StatusText = clickWeGameStart ? "正在自动启动星痕共鸣…" : "正在检测游戏状态…";
            _log.LogDebug(clickWeGameStart
                ? "[自动启动] 流程：WeGame OCR 自动启动（打开 WeGame 启动页 → OCR 识别并物理点击「启动」→ 游戏界面检测）。"
                : "[自动启动] 流程：游戏窗口界面检测（连接开始 / 进入游戏 / 已在主界面）。");
            _log.LogDebug($"[自动启动] 流程参数：clickWeGameStart={clickWeGameStart} freshlyLaunched={freshlyLaunched} captureStartedFirst={captureStartedFirst} IsRunning={IsRunning} IsPacketCapturing={IsPacketCapturing}");

            _ = Task.Run(async () =>
            {
                bool ready = false;
                string failStatus = "未完成自动启动：请手动进入游戏后再点启动";
                try
                {
                    if (clickWeGameStart)
                    {
                        // 路径 5：直接调用 WeGame（打开星痕共鸣启动页 → OCR 点「启动」）
                        bool launchRequested;
                        try
                        {
                            launchRequested = _launcher.TryLaunchGame(_config.Current.GamePath);
                        }
                        catch (Exception ex)
                        {
                            _log.LogWarning($"[自动启动] 调用启动 WeGame 失败：{ex.Message}");
                            launchRequested = false;
                        }
                        _log.LogDebug($"[自动启动] 启动 WeGame 请求结果：{launchRequested}，游戏进程运行中={_launcher.IsGameRunning()}");

                        if (!launchRequested)
                        {
                            failStatus = "未完成自动启动：无法打开 WeGame 启动页";
                            _log.LogWarning(failStatus);
                        }
                        else if (_launcher.IsGameRunning())
                        {
                            _log.LogDebug("[自动启动] 游戏进程已在运行，跳过 WeGame 页面点击，直接检测游戏窗口。");
                            ready = await _autoStart.RunAsync(freshlyLaunched, cts.Token).ConfigureAwait(false);
                        }
                        else
                        {
                            bool clicked = await _weGameAutoStart.ClickStartButtonAsync(cts.Token).ConfigureAwait(false);
                            _log.LogDebug($"[自动启动] WeGame OCR 点击结果：{clicked}");
                            if (!clicked)
                            {
                                failStatus = "未完成自动启动：未点击到 WeGame「启动」按钮";
                            }
                            else
                            {
                                ready = await _autoStart.RunAsync(freshlyLaunched, cts.Token).ConfigureAwait(false);
                            }
                        }
                    }
                    else
                    {
                        ready = await _autoStart.RunAsync(freshlyLaunched, cts.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[自动启动] 自动启动流程异常：{ex.Message}");
                }

                _log.LogDebug($"[自动启动] 后台流程结束：ready={ready} failStatus=\"{failStatus}\"，准备回 UI 线程收尾");

                if (Application.Current == null || Application.Current.Dispatcher.HasShutdownStarted)
                {
                    cts.Dispose();
                    return;
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_autoStartCts, cts))
                    {
                        _autoStartCts = null;
                        if (ready)
                        {
                            if (IsRunning)
                            {
                                SetRunningStatus();
                                _log.LogDebug("[自动启动] 截图已提前启动，保持运行并刷新状态栏。");
                            }
                            else
                            {
                                _log.LogDebug("[自动启动] 自动流程完成，开始启动截图引擎。");
                                StartCaptureNow();
                            }
                        }
                        else
                        {
                            if (captureStartedFirst && (IsRunning || IsPacketCapturing))
                            {
                                _log.LogDebug("[自动启动] 自动检测未完成，停止已提前启动的截图/抓包。");
                                StopCaptureAndPacket();
                            }
                            StatusText = failStatus;
                        }
                    }
                    cts.Dispose();
                });
            });
        }

        private void CancelAutoStart()
        {
            var cts = _autoStartCts;
            if (cts == null) return;
            _autoStartCts = null;
            try { cts.Cancel(); } catch { }
            _log.LogInfo("[自动启动] 已取消自动启动。");
            _log.LogDebug($"[自动启动] 取消自动启动：IsRunning={IsRunning} IsPacketCapturing={IsPacketCapturing}");
        }

        [RelayCommand]
        private void TogglePreviewWindow() => ShowPreviewWindow = !ShowPreviewWindow;

        [RelayCommand]
        private void ShowMouseDriveHelp()
        {
            string path = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs", "mouse-drive.md");
            string content = System.IO.File.Exists(path)
                ? System.IO.File.ReadAllText(path)
                : "键鼠驱动说明文档缺失，请检查 Assets\\Docs\\mouse-drive.md。";
            _windows.ShowDocViewerDialog("键鼠驱动说明", content);
        }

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
            var cts = _autoStartCts;
            _autoStartCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            _capture.FrameCaptured -= OnFrameCaptured;
            _capture.StateChanged -= OnCaptureStateChanged;
            _dps.StateChanged -= OnDpsStateChanged;
            StopPacketCapture();
            _fpsTimer.Stop();
            _pipTimer.Stop();
            SetPipVisible(false);
            if (ShowPreviewWindow) ShowPreviewWindow = false;
        }
    }
}