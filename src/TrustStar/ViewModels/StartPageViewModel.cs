using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels.ChildSession;
using TrustStar.ViewModels.DriverTest;

namespace TrustStar.ViewModels
{
    /// <summary>
    /// 「启动」页 ViewModel：轮播横幅、截图器（含抓包引擎选择）、桌面分身、同时启动星痕共鸣（WeGame）、日志设置。
    /// 抓包已并入截图器的「启动」按钮；日志相关逻辑按 partial 拆分到 StartPageViewModel.Log.cs。
    /// </summary>
    public partial class StartPageViewModel : ObservableObject, ILogCollectionProvider, IDisposable
    {
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IWindowService _windows;
        private readonly IDialogService _dialog;
        private readonly IFileDialogService _fileDialog;
        private readonly ILogBufferService _logBuffer;
        private readonly ILogOverlayService _logOverlay;
        private readonly DispatcherTimer _carouselTimer;
        private readonly string _logDir;

        private int _carouselIndex;
        private bool _isInitializing = true;

        // 4 张轮播图（Assets\Star01.png ~ Star04.png），横幅文字固定为 TrustStar与你同在
        private static readonly string[] BannerImages =
        {
            "/Assets/Star01.png",
            "/Assets/Star02.png",
            "/Assets/Star03.png",
            "/Assets/Star04.png"
        };

        // 复用的现有 ViewModel
        public CaptureEngineViewModel CaptureEngine { get; }
        public ChildSessionCardViewModel ChildSessionCard { get; }
        public DriverTestViewModel DriverTest { get; }

        [ObservableProperty] private string _currentBannerImage = "/Assets/Star01.png";
        [ObservableProperty] private string _statusText = "准备就绪，点击启动即可";

        // ───────────── 同时启动星痕共鸣（通过 WeGame /StartFor=2001991 打开星痕共鸣页） ─────────────
        [ObservableProperty] private bool _startGameTogether = true;
        [ObservableProperty] private string _gamePath = string.Empty;

        public StartPageViewModel(
            CaptureEngineViewModel captureEngine,
            ChildSessionCardViewModel childSessionCard,
            IConfigService config,
            ILogService log,
            IWindowService windows,
            IDialogService dialog,
            IFileDialogService fileDialog,
            ILogBufferService logBuffer,
            ILogOverlayService logOverlay,
            DriverTestViewModel driverTest)
        {
            CaptureEngine = captureEngine;
            ChildSessionCard = childSessionCard;
            DriverTest = driverTest;
            _config = config;
            _log = log;
            _windows = windows;
            _dialog = dialog;
            _fileDialog = fileDialog;
            _logBuffer = logBuffer;
            _logOverlay = logOverlay;
            _logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Logs");

            InitializeLogSettings();

            var c = _config.Current;
            StartGameTogether = c.StartGameTogether;
            GamePath = c.GamePath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(GamePath))
            {
                // 与 TrustNTE 一致：首次启动时从注册表自动补全 WeGame 路径并落盘
                var detected = RegistryHelper.FindWeGamePath();
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    GamePath = detected;
                    c.GamePath = detected;
                    _config.Save();
                    _log.LogInfo($"[启动器] 已自动从注册表获取 WeGame 路径：{detected}");
                }
            }

            ApplySlide(0);
            _carouselTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _carouselTimer.Tick += OnCarouselTick;
            _carouselTimer.Start();

            CaptureEngine.PropertyChanged += OnCaptureEnginePropertyChanged;
            UpdateStatusText();
            _isInitializing = false;
        }

        // ───────────── 轮播图 ─────────────

        public double Dot0Opacity => _carouselIndex == 0 ? 1.0 : 0.4;
        public double Dot1Opacity => _carouselIndex == 1 ? 1.0 : 0.4;
        public double Dot2Opacity => _carouselIndex == 2 ? 1.0 : 0.4;
        public double Dot3Opacity => _carouselIndex == 3 ? 1.0 : 0.4;

        private void OnCarouselTick(object? sender, EventArgs e)
        {
            ApplySlide((_carouselIndex + 1) % BannerImages.Length);
        }

        private void ApplySlide(int index)
        {
            _carouselIndex = index;
            CurrentBannerImage = BannerImages[index];
            OnPropertyChanged(nameof(Dot0Opacity));
            OnPropertyChanged(nameof(Dot1Opacity));
            OnPropertyChanged(nameof(Dot2Opacity));
            OnPropertyChanged(nameof(Dot3Opacity));
        }

        [RelayCommand]
        private void DotClick(string indexStr)
        {
            if (!int.TryParse(indexStr, out int index) || index < 0 || index >= BannerImages.Length) return;
            ApplySlide(index);
            _carouselTimer.Stop();
            _carouselTimer.Start();
        }

        // ───────────── 同时启动星痕共鸣 ─────────────

        partial void OnStartGameTogetherChanged(bool value)
        {
            if (_isInitializing) return;
            _config.Current.StartGameTogether = value;
            _config.Save();
            _log.LogInfo($"[设置] 同时启动星痕共鸣：{(value ? "开启" : "关闭")}");
        }

        partial void OnGamePathChanged(string value)
        {
            if (_isInitializing) return;
            _config.Current.GamePath = value?.Trim() ?? string.Empty;
            _config.Save();
        }

        // ───────────── 底部状态栏 ─────────────

        private void OnCaptureEnginePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(CaptureEngineViewModel.IsRunning)
                or nameof(CaptureEngineViewModel.IsStarting)
                or nameof(CaptureEngineViewModel.CaptureStatusText))
                UpdateStatusText();
        }

        private void UpdateStatusText()
        {
            string engine = CaptureEngine.IsRunning ? "运行中" : CaptureEngine.IsStarting ? "启动中" : "未运行";
            StatusText = $"抓包：{CaptureEngine.CaptureStatusText} · 截图引擎：{engine}";
        }

        public void Dispose()
        {
            DisposeLogOverlay();
            _carouselTimer.Stop();
            _carouselTimer.Tick -= OnCarouselTick;
            CaptureEngine.PropertyChanged -= OnCaptureEnginePropertyChanged;
            ChildSessionCard.Dispose();
        }
    }
}