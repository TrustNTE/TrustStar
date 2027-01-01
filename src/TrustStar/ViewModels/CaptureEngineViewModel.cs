using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Helpers.Presentation;
using TrustStar.Models.ChildSession;
using TrustStar.Models.Input;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Capture;
using TrustStar.Services.ChildSession;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Windows;

namespace TrustStar.ViewModels
{
    /// <summary>
    /// 截图引擎卡片 ViewModel：移植自 TrustNTE StartPage 的截图器配置与预览/画中画交互，
    /// 并按 TrustSP「同时启用抓包工具」在「启动」按钮下方提供抓包引擎（启用/禁用）与网卡选择。
    /// 抓帧与 Mat→BitmapSource 均在后台线程，UI 线程只接收最新一帧（等待中的旧帧被新帧覆盖，不积压）。
    /// </summary>
    public partial class CaptureEngineViewModel : ObservableObject, IDisposable
    {
        private const int PipShowDelayMs = 500;
        // 等待截图引擎停止收尾的上限，略大于引擎侧看门狗（5 秒），保证看门狗强制恢复后还能补一次启动
        private const int StopRetryTimeoutMs = 6000;

        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IDialogService _dialog;
        private readonly IWindowService _windows;
        private readonly ICaptureEngineService _capture;
        private readonly IGameLauncherService _launcher;
        private readonly IGameAutoStartService _autoStart;
        private readonly IWeGameAutoStartService _weGameAutoStart;
        private readonly IDpsEngine _dps;
        private readonly ICaptureDeviceAutoMode _autoDeviceMode;
        private readonly IPlayerStateService _playerState;
        private readonly IChildSessionService _childSession;
        private string? _capturingDeviceName;
        private CancellationTokenSource? _autoStartCts;
        // 停止收尾期间点了启动：非空表示已登记“收尾完成后自动补启动”，用户主动停止或取消自动启动时取消
        private volatile CancellationTokenSource? _startRetryCts;
        // 同一次启动流程只弹一次 Npcap 缺失引导，避免自动启动链路重复弹窗
        private bool _npcapPromptConsumed;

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
        [ObservableProperty] private string _selectedMouseDrive = InputDriveTypeExtensions.PhysicalLabel;
        [ObservableProperty] private string _triggerInterval = "50";
        [ObservableProperty] private bool _isCaptureExpanderExpanded;
        [ObservableProperty] private CaptureDeviceInfo? _selectedDevice;
        [ObservableProperty] private bool _autoSelectCaptureDevice;
        [ObservableProperty] private string _selectedCaptureWithEngine = "启用";
        [ObservableProperty] private bool _isPacketCapturing;
        [ObservableProperty] private string _captureStatusText = "未抓包";

        [ObservableProperty] private bool _isRunning;
        [ObservableProperty] private bool _isStarting;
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
        /// <summary>截图卡片按钮是否处于可停止状态（截图引擎运行中、自动启动等待中或抓包中）；不参与任何功能入口判断。</summary>
        public bool IsToggleActive => IsRunning || IsStarting || IsPacketCapturing;
        public string PipTitleText => "星痕共鸣（后台画中画）";

        private bool PreviewDemand => ShowPreviewWindow || _pipVisible;

        public CaptureEngineViewModel(IConfigService config, ILogService log, IDialogService dialog,
            IWindowService windows, ICaptureEngineService capture, IGameLauncherService launcher,
            IGameAutoStartService autoStart, IWeGameAutoStartService weGameAutoStart, IDpsEngine dps,
            ICaptureDeviceAutoMode autoDeviceMode, IPlayerStateService playerState, IChildSessionService childSession)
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
            _autoDeviceMode = autoDeviceMode;
            _playerState = playerState;
            _childSession = childSession;

            var c = _config.Current;
            SelectedCaptureMode = ScreenCapturer.ModeDisplayName(c.CaptureMode);
            InputDriveType savedDrive = InputDriveTypeExtensions.Parse(c.MouseDriveType);
            if (savedDrive != InputDriveType.Physical)
                savedDrive = InputDriveType.Physical;
            SelectedMouseDrive = savedDrive.ToConfigString();
            if (!string.Equals(c.MouseDriveType, SelectedMouseDrive, StringComparison.Ordinal))
            {
                c.MouseDriveType = SelectedMouseDrive;
                _config.Save();
            }
            TriggerInterval = Math.Clamp(c.CaptureIntervalMs, 10, 5000).ToString();
            IsPipEnabled = c.PipEnabled;
            SelectedPipPositionIndex = Math.Clamp(c.PipPosition, 0, 3);
            SelectedCaptureWithEngine = c.StartCaptureWithEngine ? "启用" : "禁用";
            AutoSelectCaptureDevice = c.AutoSelectCaptureDevice;
            _autoDeviceMode.AutoSelectDevice = c.AutoSelectCaptureDevice;
            RefreshDevices();

            _capture.UpdateCaptureMode(SelectedCaptureMode);
            _capture.UpdateInterval(c.CaptureIntervalMs);
            _capture.FrameCaptured += OnFrameCaptured;
            _capture.StateChanged += OnCaptureStateChanged;
            _dps.StateChanged += OnDpsStateChanged;
            _autoDeviceMode.ActiveDeviceChanged += OnActiveCaptureDeviceChanged;
            _config.Changed += OnConfigChanged;

            _fpsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _fpsTimer.Tick += OnFpsTimerTick;

            _pipTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _pipTimer.Tick += OnPipTimerTick;

            _isInitializing = false;
            if (_capture.IsRunning) SyncCaptureRuntimeState();
            UpdateRuntimeTimers();
            if (_dps.IsCapturing)
            {
                IsPacketCapturing = true;
                _capturingDeviceName = _autoDeviceMode.ActiveDeviceName ?? SelectedDevice?.Name;
                CaptureStatusText = FormatCaptureStatus(_autoDeviceMode.ActiveDeviceDescription ?? SelectedDevice?.Description ?? "已连接");
            }
        }

        /// <summary>自动识别抓包网卡：开启后由抓包引擎自动在物理网卡、梯子虚拟网卡与系统代理回环之间切换。</summary>
        partial void OnAutoSelectCaptureDeviceChanged(bool value)
        {
            if (_isInitializing) return;
            if (_config.Current.AutoSelectCaptureDevice == value) return;
            _config.Current.AutoSelectCaptureDevice = value;
            _config.Save();
            _autoDeviceMode.AutoSelectDevice = value;
        }

        partial void OnSelectedCaptureModeChanged(string value)
        {
            if (_isInitializing) return;
            _config.Current.CaptureMode = value;
            _config.Save();
            _capture.UpdateCaptureMode(value);
            if (IsRunning) SetRunningStatus();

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

        /// <summary>
        /// 配置保存后同步启动页「截图引擎选择」：设置页切换「抓帧方式」（GPU → ① WGC / CPU → ② PrintWindow）
        /// 或其他入口改动截图引擎时，下拉框跟随更新；这里不反写配置，也不重复应用引擎。
        /// </summary>
        private void OnConfigChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) SyncCaptureModeFromConfig();
            else dispatcher.BeginInvoke(new Action(SyncCaptureModeFromConfig));
        }

        private void SyncCaptureModeFromConfig()
        {
            string mode = ScreenCapturer.ModeDisplayName(_config.Current.CaptureMode);
            if (string.Equals(SelectedCaptureMode, mode, StringComparison.Ordinal)) return;

            bool wasInitializing = _isInitializing;
            _isInitializing = true;
            try { SelectedCaptureMode = mode; }
            finally { _isInitializing = wasInitializing; }
            // 设置页切换抓帧方式时引擎由设置页直接热切换，这里同步下拉后刷新运行状态栏里的引擎名称
            if (IsRunning) SetRunningStatus();
        }

        partial void OnSelectedMouseDriveChanged(string value)
        {
            if (_isInitializing) return;

            InputDriveType drive = InputDriveTypeExtensions.Parse(value);
            if (drive != InputDriveType.Physical)
            {
                // 星痕共鸣不支持通用 / 后台驱动：立即恢复物理键鼠，再弹图文提示引导使用桌面分身
                _log.LogInfo($"[设置] 星痕共鸣不支持{drive.ToDisplayName()}，已切换回物理键鼠");
                SelectedMouseDrive = InputDriveTypeExtensions.PhysicalLabel;
                UiMessageBox.InfoWithImageAndLink(
                    "键鼠驱动提示",
                    "星痕共鸣不支持 通用驱动 后台驱动\n想要使用后台挂机功能请使用桌面分身功能",
                    "pack://application:,,,/Assets/image_prompt.png",
                    "点击链接查看桌面分身教程",
                    "https://www.trustgo.top/",
                    "https://www.trustgo.top/");
                return;
            }

            _config.Current.MouseDriveType = drive.ToConfigString();
            _config.Save();
            _log.LogInfo($"[设置] 键鼠驱动：{drive.ToConfigString()}");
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

        partial void OnIsRunningChanged(bool value)
        {
            OnPropertyChanged(nameof(PreviewPlaceholderVisibility));
            UpdateRuntimeTimers();
            RefreshToggleState();
        }

        partial void OnIsStartingChanged(bool value) => RefreshToggleState();

        partial void OnIsPacketCapturingChanged(bool value) => RefreshToggleState();

        private void RefreshToggleState()
        {
            OnPropertyChanged(nameof(IsToggleActive));
            string text = IsToggleActive ? "停止" : "启动";
            if (StartButtonText != text) StartButtonText = text;
        }

        private void OnFpsTimerTick(object? sender, EventArgs e)
        {
            if (IsRunning)
            {
                FpsText = $"{Interlocked.Exchange(ref _frameCount, 0)} FPS";
            }
            else
            {
                FpsText = "0 FPS";
            }
        }

        private void OnPipTimerTick(object? sender, EventArgs e) => UpdatePipVisibility();

        /// <summary>
        /// FPS 只在截图运行中才需要每秒刷新；画中画检测只在运行中且开启画中画时才需要 100ms 轮询。
        /// 停表后后台挂机不再持有常驻 UI 定时器。
        /// </summary>
        private void UpdateRuntimeTimers()
        {
            bool running = IsRunning;
            if (running)
            {
                if (!_fpsTimer.IsEnabled) _fpsTimer.Start();
            }
            else
            {
                if (_fpsTimer.IsEnabled) _fpsTimer.Stop();
                FpsText = "0 FPS";
            }

            bool pipMonitoring = running && IsPipEnabled;
            if (pipMonitoring)
            {
                if (!_pipTimer.IsEnabled) _pipTimer.Start();
            }
            else if (_pipTimer.IsEnabled)
            {
                _pipTimer.Stop();
            }
        }

        partial void OnIsPipEnabledChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.PipEnabled = value;
            _config.Save();
            _log.LogInfo(value ? "[设置] 画中画窗口已开启：游戏切到后台约 0.5 秒后显示" : "[设置] 画中画窗口已关闭");
            if (!value) SetPipVisible(false);
            _pipBackgroundSince = null;
            UpdateRuntimeTimers();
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

            if (!IsToggleActive) return;
            if (enabled)
            {
                _npcapPromptConsumed = false;
                if (!IsPacketCapturing) StartPacketCapture();
            }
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
            if (!NpcapDetector.IsInstalled())
            {
                IsPacketCapturing = false;
                CaptureStatusText = "未抓包（未安装 Npcap）";
                if (_npcapPromptConsumed) return;
                _npcapPromptConsumed = true;
                _log.LogWarning("[DPS] 未检测到 Npcap 抓包驱动，无法开启抓包。");
                ShowNpcapMissingDialog();
                return;
            }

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
                _dps.DummyTimerEnabled = _config.Current.DummyTimerEnabled;
                _dps.Start(SelectedDevice.Name);
                _capturingDeviceName = _autoDeviceMode.ActiveDeviceName ?? SelectedDevice.Name;
                IsPacketCapturing = true;
                _config.Current.SelectedDeviceName = SelectedDevice.Name;
                _config.Save();
                CaptureStatusText = FormatCaptureStatus(_autoDeviceMode.ActiveDeviceDescription ?? SelectedDevice.Description);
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

        private void ShowNpcapMissingDialog()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (!dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(ShowNpcapMissingDialog));
                return;
            }

            bool openDownload = UiMessageBox.Confirm(
                "缺少 Npcap 抓包驱动",
                "未检测到 Npcap，DPS 抓包无法开启。\n是否前往官网下载？安装时请勾选「WinPcap API 兼容模式」。",
                "前往下载", "暂不");
            if (!openDownload) return;

            try
            {
                Process.Start(new ProcessStartInfo(NpcapDetector.DownloadUrl) { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ObjectDisposedException)
            {
                _log.LogWarning($"[DPS] 打开 Npcap 下载页失败：{ex.Message}");
                UiMessageBox.Error("无法打开下载页", "请手动访问 https://npcap.com/#download 下载安装 Npcap。");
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
            // 运行态唯一以截图引擎服务真实状态为准，不再保留点击后的乐观状态；自动启动等待阶段由 IsStarting 单独表达。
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
                SetPipVisible(false);
            }
            UpdateRuntimeTimers();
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
                if (capturing) SyncCaptureStatusFromActiveDevice();
            }));
        }

        private void OnActiveCaptureDeviceChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            void Apply()
            {
                if (_dps.IsCapturing) SyncCaptureStatusFromActiveDevice();
            }
            if (dispatcher.CheckAccess()) Apply();
            else dispatcher.BeginInvoke(new Action(Apply));
        }

        private void SyncCaptureStatusFromActiveDevice()
        {
            string? description = _autoDeviceMode.ActiveDeviceDescription;
            if (string.IsNullOrWhiteSpace(description)) return;
            _capturingDeviceName = _autoDeviceMode.ActiveDeviceName;
            CaptureStatusText = FormatCaptureStatus(description);
        }

        private string FormatCaptureStatus(string description)
        {
            return _autoDeviceMode.AutoSelectDevice
                ? $"抓包中：{description}（自动）"
                : $"抓包中：{description}";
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

            _npcapPromptConsumed = false;
            _config.Save();

            if (!_config.Current.StartGameTogether)
            {
                StartCaptureNow();
                return;
            }

            // 「同时启动星痕共鸣」：已捕获到游戏窗口则先启动截图并读取玩家状态；没有捕获到窗口直接启动 WeGame
            IntPtr gameHwnd = GameWindowFinder.FindGameWindow();
            bool gameProcessRunning = _launcher.IsGameRunning();
            _log.LogInfo("[自动启动] 点击启动（同时启动星痕共鸣）");
            _log.LogDebug($"[自动启动] 启动详情：游戏窗口={(gameHwnd == IntPtr.Zero ? "未捕获" : $"0x{gameHwnd.ToInt64():X}")}，游戏进程运行中={gameProcessRunning}，截图引擎={SelectedCaptureMode}，同时抓包={SelectedCaptureWithEngine}");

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
                BeginAutoStartFlow(clickWeGameStart: false, freshlyLaunched: false, captureStartedFirst: _capture.IsRunning);
                return;
            }

            // 路径 5：没有捕获到游戏窗口 → 直接启动 WeGame，不等待
            _log.LogDebug("[自动启动] 游戏未启动，直接启动 WeGame");
            // 登录阶段服务端会下发一次完整的 SyncContainerData（含模组容器），
            // 必须在游戏启动前开启抓包，否则进入游戏后再开抓包会错过该数据包。
            if (SelectedCaptureWithEngine == "启用" && !IsPacketCapturing)
            {
                _log.LogDebug("[自动启动] 提前启动抓包，以捕获登录阶段的容器数据。");
                StartPacketCapture();
            }
            BeginAutoStartFlow(clickWeGameStart: true, freshlyLaunched: true, captureStartedFirst: false);
        }

        /// <summary>获取到玩家信息后仅输出脱敏后的 INFO，坐标与内部标识只写 DEBUG。</summary>
        private void LogPlayerInfo(PlayerStateSnapshot state)
        {
            _log.LogInfo($"[自动启动] 已获取到玩家信息（当前场景={state.DisplayLocation}）");
            _log.LogDebug($"[自动启动] 玩家信息详情：UID={state.PlayerUid} | {state.FormatSummary()} | SceneId={state.SceneId} Channel={state.Channel} SceneUuid={state.SceneUuid}");
        }

        /// <summary>玩家状态快照是否已识别到有效数据（场景信息或世界坐标任一）。</summary>
        private static bool HasPlayerData(PlayerStateSnapshot state)
        {
            return state != null && (state.HasSceneInfo || state.HasPosition);
        }

        private void StopCaptureAndPacket()
        {
            // 用户主动停止：撤销可能还在等待的“停止收尾后自动补启动”，避免停止后又被自动拉起
            CancelPendingStartRetry();
            var captureWasRunning = _capture.IsRunning;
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
            if (captureWasRunning) HandleChildSessionAfterCaptureStop();
        }

        /// <summary>
        /// 截图引擎停止后按设置处理桌面分身：自动停止，或弹窗询问是否停止；仅在归属本程序的分身仍在运行时处理，
        /// 避免没有桌面分身时停止截图也被无意义弹窗打断。
        /// </summary>
        private void HandleChildSessionAfterCaptureStop()
        {
            // 子实例本身运行在桌面分身里，不能自己注销掉宿主会话。
            if (App.IsChildSessionInstance || !_childSession.HasActiveChildSession()) return;

            if (string.Equals(_childSession.CaptureStopBehavior,
                    ChildSessionConfig.CaptureStopBehaviorAutoStop, StringComparison.Ordinal))
            {
                _log.LogInfo("[桌面分身] 截图引擎已停止：按设置自动停止桌面分身");
                _ = StopChildSessionAfterCaptureStopAsync();
                return;
            }

            try
            {
                var stopChildSession = UiMessageBox.Confirm(
                    "截图引擎已停止",
                    "截图引擎已停止，桌面分身仍在运行。是否停止桌面分身？",
                    "停止桌面分身",
                    "保持运行");
                _log.LogInfo($"[桌面分身] 截图引擎已停止：弹窗提示，用户选择{(stopChildSession ? "停止桌面分身" : "保持桌面分身运行")}");
                if (stopChildSession)
                    _ = StopChildSessionAfterCaptureStopAsync();
            }
            catch (Exception exception)
            {
                _log.LogWarning($"[桌面分身] 截图引擎停止后弹出桌面分身提示失败：{exception.GetBaseException().Message}");
            }
        }

        private async Task StopChildSessionAfterCaptureStopAsync()
        {
            try
            {
                await _childSession.LogoffAndHideAsync();
            }
            catch (Exception exception)
            {
                _log.LogWarning($"[桌面分身] 停止截图引擎后关闭桌面分身失败：{exception.GetBaseException().Message}");
            }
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
                ApplyCaptureStarted();
                return;
            }

            IsRunning = false;
            if (_capture.IsStopping)
            {
                // 引擎还在停止收尾：不算失败，登记一次“收尾结束后自动补启动”，并给出与原因一致的提示
                if (_startRetryCts == null)
                {
                    var retryCts = new CancellationTokenSource();
                    _startRetryCts = retryCts;
                    StatusText = "截图引擎正在停止收尾，稍候自动启动…";
                    _log.LogDebug("[自动启动] 截图引擎上一次停止仍在收尾，已登记停止收尾完成后自动重试启动");
                    _ = RetryStartAfterStopAsync(retryCts);
                }
                return;
            }
            StatusText = "未找到游戏窗口：请先打开《星痕共鸣》";
        }

        /// <summary>截图引擎启动成功后的统一状态同步：运行标志、状态栏、预览需求与顺带抓包。</summary>
        private void ApplyCaptureStarted()
        {
            IsRunning = true;
            SetRunningStatus();
            UpdatePreviewDemand();

            // 启动截图器时顺带开启网卡抓包
            if (SelectedCaptureWithEngine == "启用" && !IsPacketCapturing) StartPacketCapture();
        }

        /// <summary>取消已登记的“停止收尾后自动补启动”（用户主动停止或取消自动启动时调用）。</summary>
        private void CancelPendingStartRetry()
        {
            var cts = _startRetryCts;
            if (cts == null) return;
            _startRetryCts = null;
            try { cts.Cancel(); }
            catch (ObjectDisposedException) { /* 重试任务已结束并释放了令牌，无需再取消 */ }
            catch (Exception ex) { _log.LogDebug($"[自动启动] 取消停止收尾重试异常：{ex.Message}"); }
        }

        /// <summary>等待截图引擎停止收尾结束后自动补一次启动；令牌被取消时静默放弃，不覆盖用户手动操作后的界面状态。</summary>
        private async Task RetryStartAfterStopAsync(CancellationTokenSource retryCts)
        {
            try
            {
                bool stopped = await _capture.WaitForStopCompletedAsync(StopRetryTimeoutMs).ConfigureAwait(false);
                if (retryCts.IsCancellationRequested) return;

                if (!stopped)
                {
                    _log.LogWarning($"[自动启动] 等待截图引擎停止收尾超时（{StopRetryTimeoutMs}ms），自动重试启动取消");
                    await InvokeOnUiAsync(() =>
                    {
                        if (retryCts.IsCancellationRequested) return;
                        StatusText = "截图引擎停止收尾超时，请稍后再点击启动";
                    }).ConfigureAwait(false);
                    return;
                }

                await InvokeOnUiAsync(() =>
                {
                    if (retryCts.IsCancellationRequested) return;
                    if (_capture.IsRunning)
                    {
                        // 等待期间已由其他入口启动成功，只需同步界面状态
                        ApplyCaptureStarted();
                        return;
                    }
                    bool retried = _capture.Start();
                    _log.LogDebug($"[自动启动] 停止收尾完成，自动重试启动截图：成功={retried}");
                    if (retried)
                    {
                        ApplyCaptureStarted();
                        return;
                    }
                    IsRunning = false;
                    StatusText = _capture.IsStopping
                        ? "截图引擎仍在停止收尾，请稍后再点击启动"
                        : "未找到游戏窗口：请先打开《星痕共鸣》";
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogError($"[自动启动] 停止收尾完成后自动重试启动异常：{ex.Message}");
            }
            finally
            {
                if (ReferenceEquals(_startRetryCts, retryCts)) _startRetryCts = null;
                retryCts.Dispose();
            }
        }

        /// <summary>把动作切回 UI 线程执行；没有界面线程时直接在当前线程执行。</summary>
        private static Task InvokeOnUiAsync(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.CheckAccess())
            {
                action();
                return Task.CompletedTask;
            }
            return dispatcher.InvokeAsync(action).Task;
        }

        /// <summary>
        /// 设置页开启「启动程序时自动启动截图引擎」时，由程序启动流程调用一次。
        /// 复用「启动」按钮的启动流程：只启动截图引擎，按「同时启用抓包工具」决定是否顺带抓包，不自动拉起游戏。
        /// </summary>
        public void AutoStartCaptureOnProgramStart()
        {
            if (!_config.Current.AutoStartCaptureOnProgramStart) return;
            if (_capture.IsRunning) return;
            _log.LogDebug("[启动] 已开启「启动程序时自动启动截图引擎」，正在自动启动截图引擎");
            StartCaptureNow();
        }

        private void BeginAutoStartFlow(bool clickWeGameStart, bool freshlyLaunched, bool captureStartedFirst)
        {
            var cts = new CancellationTokenSource();
            _autoStartCts = cts;
            IsStarting = true;
            StatusText = clickWeGameStart ? "正在自动启动星痕共鸣…" : "正在检测游戏状态…";
            _log.LogDebug(clickWeGameStart
                ? "[自动启动] 流程：WeGame OCR 自动启动（打开 WeGame 启动页 → OCR 识别并物理点击「启动」→ 游戏界面检测）。"
                : "[自动启动] 流程：游戏窗口界面检测（连接开始 / 进入游戏 / 已在主界面）。");
            _log.LogDebug($"[自动启动] 流程参数：clickWeGameStart={clickWeGameStart} freshlyLaunched={freshlyLaunched} captureStartedFirst={captureStartedFirst} IsRunning={IsRunning} IsStarting={IsStarting} IsPacketCapturing={IsPacketCapturing}");

            // 只要检测到游戏窗口就立即启动截图引擎，不等主界面 OCR/界面检测完成；界面检测只负责自动点击与流程收尾。
            _ = WaitForGameWindowAndStartCaptureAsync(cts);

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

                // 自动启动被上一轮流程占用而跳过时，不能提示“请手动进入游戏后再点启动”，要说明真实原因
                if (!ready && _autoStart.LastRunSkippedBusy)
                    failStatus = "未完成自动启动：上一轮检测流程仍在收尾，请稍后重试";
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
                            if (_capture.IsRunning)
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
                            if (IsRunning || IsPacketCapturing || _capture.IsRunning)
                            {
                                _log.LogDebug("[自动启动] 自动检测未完成，停止截图/抓包并恢复启动按钮。");
                                StopCaptureAndPacket();
                            }
                            StatusText = failStatus;
                        }
                        IsStarting = false;
                    }
                    cts.Dispose();
                });
            });
        }

        /// <summary>
        /// 自动启动等待期间：一旦检测到《星痕共鸣》游戏窗口就立即启动截图引擎。
        /// 截图引擎只需要窗口句柄即可运行，不等待进入主界面；进入游戏界面的 OCR 检测仍由 GameAutoStartService 继续完成。
        /// </summary>
        private async Task WaitForGameWindowAndStartCaptureAsync(CancellationTokenSource flowCts)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(180);
            try
            {
                while (DateTime.UtcNow < deadline
                       && !flowCts.IsCancellationRequested
                       && ReferenceEquals(_autoStartCts, flowCts)
                       && !_capture.IsRunning)
                {
                    if (GameWindowFinder.FindGameWindow() != IntPtr.Zero)
                    {
                        var app = Application.Current;
                        if (app == null || app.Dispatcher.HasShutdownStarted) return;
                        await app.Dispatcher.InvokeAsync(() =>
                        {
                            if (!ReferenceEquals(_autoStartCts, flowCts) || _capture.IsRunning) return;
                            _log.LogDebug("[自动启动] 已检测到游戏窗口，提前启动截图引擎（不等待进入游戏画面）。");
                            StartCaptureNow();
                        });
                        return;
                    }
                    await Task.Delay(500, flowCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[自动启动] 等待游戏窗口提前启动截图引擎异常：{ex.Message}");
            }
        }

        private void CancelAutoStart()
        {
            CancelPendingStartRetry();
            var cts = _autoStartCts;
            if (cts == null) return;
            _autoStartCts = null;
            IsStarting = false;
            try { cts.Cancel(); } catch { }
            _log.LogInfo("[自动启动] 已取消自动启动。");
            _log.LogDebug($"[自动启动] 取消自动启动：IsRunning={IsRunning} IsStarting={IsStarting} IsPacketCapturing={IsPacketCapturing}");
        }

        [RelayCommand]
        private void TogglePreviewWindow() => ShowPreviewWindow = !ShowPreviewWindow;

        [RelayCommand]
        private void ShowMouseDriveHelp() => DocViewerWindow.ShowDoc(
            "键鼠驱动说明",
            "mouse-drive.md",
            "键鼠驱动说明文档缺失，请检查 Assets\\Docs\\mouse-drive.md。");

        [RelayCommand]
        private void ShowCaptureHelp() => DocViewerWindow.ShowDoc(
            "截图引擎选择说明",
            "capture-engine-guide.md",
            "截图引擎选择说明文档缺失，请检查 Assets\\Docs\\capture-engine-guide.md。");

        [RelayCommand]
        private void ShowTriggerIntervalHelp() => DocViewerWindow.ShowDoc(
            "抓帧间隔说明",
            "capture-interval-guide.md",
            "抓帧间隔说明文档缺失，请检查 Assets\\Docs\\capture-interval-guide.md。");

        [RelayCommand]
        private void ShowPipHelp() => DocViewerWindow.ShowDoc(
            "截图画面预览与画中画说明",
            "capture-pip-guide.md",
            "截图画面预览与画中画说明文档缺失，请检查 Assets\\Docs\\capture-pip-guide.md。");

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
            // FPS 统计放在原始抓帧入口，不依赖预览窗口是否打开。
            Interlocked.Increment(ref _frameCount);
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
            CancelPendingStartRetry();
            var cts = _autoStartCts;
            _autoStartCts = null;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }
            _capture.FrameCaptured -= OnFrameCaptured;
            _capture.StateChanged -= OnCaptureStateChanged;
            _dps.StateChanged -= OnDpsStateChanged;
            _autoDeviceMode.ActiveDeviceChanged -= OnActiveCaptureDeviceChanged;
            _config.Changed -= OnConfigChanged;
            StopPacketCapture();
            _fpsTimer.Stop();
            _fpsTimer.Tick -= OnFpsTimerTick;
            _pipTimer.Stop();
            _pipTimer.Tick -= OnPipTimerTick;
            SetPipVisible(false);
            if (ShowPreviewWindow) ShowPreviewWindow = false;
        }
    }
}