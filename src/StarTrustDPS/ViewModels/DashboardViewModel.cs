using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.Views.Pages;

namespace StarTrustDPS.ViewModels
{
    public partial class DashboardViewModel : ObservableObject, IDisposable
    {
        private readonly IDpsEngine _engine;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IWindowService _windows;
        private readonly IDialogService _dialog;

        public RankingViewModel Ranking { get; }
        public ObservableCollection<CaptureDeviceInfo> Devices { get; } = new();
        public ObservableCollection<string> RecentLogs { get; } = new();

        [ObservableProperty] private CaptureDeviceInfo? _selectedDevice;
        [ObservableProperty] private bool _isCapturing;
        /// <summary>抓包启动/停止切换按钮文案（样式与 TrustNTE 截图引擎的启动/停止按钮一致）。</summary>
        public string StartButtonText => IsCapturing ? "停止抓包" : "开始抓包";
        [ObservableProperty] private string _captureStatusText = "未抓包";
        [ObservableProperty] private string _teamRealtimeDpsText = "0";
        [ObservableProperty] private string _teamMaxRealtimeDpsText = "0";
        [ObservableProperty] private string _teamTotalDamageText = "0";
        [ObservableProperty] private string _teamRealtimeHpsText = "0";
        [ObservableProperty] private string _teamTotalHealingText = "0";
        [ObservableProperty] private string _combatDurationText = "00:00";
        [ObservableProperty] private string _currentPlayerUidText = "未识别";
        [ObservableProperty] private string _currentPlayerSchoolText = "未识别";
        [ObservableProperty] private string _dummyTimerText = "打桩计时：未开始";
        [ObservableProperty] private double _dummyProgressPercent;
        [ObservableProperty] private bool _dummyTimerCompleted;

        public DashboardViewModel(IDpsEngine engine, IConfigService config, ILogService log, IWindowService windows,
            IDialogService dialog, RankingViewModel ranking)
        {
            _engine = engine;
            _config = config;
            _log = log;
            _windows = windows;
            _dialog = dialog;
            Ranking = ranking;

            _engine.StatsUpdated += OnStatsUpdated;
            _engine.StateChanged += OnStateChanged;
            _log.OnLogReceived += OnLogReceived;
            RefreshDevices();
        }

        [RelayCommand]
        private void RefreshDevices()
        {
            string? previous = SelectedDevice?.Name ?? _config.Current.SelectedDeviceName;
            Devices.Clear();
            foreach (var d in _engine.GetDevices()) Devices.Add(d);
            SelectedDevice = Devices.FirstOrDefault(d => d.Name == previous) ?? Devices.FirstOrDefault();
            if (SelectedDevice != null) _config.Current.SelectedDeviceName = SelectedDevice.Name;
        }

        partial void OnIsCapturingChanged(bool value)
        {
            OnPropertyChanged(nameof(StartButtonText));
        }

        /// <summary>切换抓包：与 TrustNTE 截图引擎的启动/停止按钮一致，一个按钮切换开始/停止。</summary>
        [RelayCommand]
        private void ToggleCapture()
        {
            if (IsCapturing) StopCapture();
            else StartCapture();
        }

        [RelayCommand]
        private void StartCapture()
        {
            if (IsCapturing) return;
            if (Devices.Count == 0) RefreshDevices();
            if (SelectedDevice == null)
            {
                _dialog.ShowInfo("开始抓包", "没有可用的网卡：请确认已安装 Npcap 并以管理员身份运行。");
                return;
            }
            try
            {
                _engine.DummyTimerSeconds = _config.Current.DummyTimerSeconds;
                _engine.Start(SelectedDevice.Name);
                _config.Current.SelectedDeviceName = SelectedDevice.Name;
                _config.Save();
                IsCapturing = true;
                CaptureStatusText = $"抓包中：{SelectedDevice.Description}";
            }
            catch (Exception ex)
            {
                IsCapturing = false;
                CaptureStatusText = "未抓包";
                _log.LogError($"[DPS] 启动抓包失败：{ex.Message}");
                _dialog.ShowError("启动抓包失败", ex.Message);
            }
        }

        [RelayCommand]
        private void StopCapture()
        {
            if (!IsCapturing) return;
            _engine.Stop();
            IsCapturing = false;
            CaptureStatusText = "未抓包";
        }

        [RelayCommand]
        private void ClearData()
        {
            _engine.Clear();
            _log.LogInfo("[DPS] 已手动清空统计数据");
        }

        [RelayCommand]
        private void OpenLog() => _windows.ShowLogWindow();

        [RelayCommand]
        private void OpenUpdate() => _windows.ShowUpdateWindow();

        [RelayCommand]
        private void OpenRanking() => _windows.ShowRankingWindow();

        private void OnStateChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                string? uid = _engine.CurrentPlayerUid;
                CurrentPlayerUidText = string.IsNullOrEmpty(uid) ? "未识别" : uid!;
                bool capturing = _engine.IsCapturing;
                if (IsCapturing != capturing)
                {
                    IsCapturing = capturing;
                    if (!capturing) CaptureStatusText = "未抓包";
                }
            }));
        }

        private void OnStatsUpdated(DpsSnapshot snapshot)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) ApplySnapshot(snapshot);
            else dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
        }

        private void ApplySnapshot(DpsSnapshot snapshot)
        {
            TeamRealtimeDpsText = RankFormatter.FormatNumber(snapshot.TeamRealtimeDps);
            TeamMaxRealtimeDpsText = RankFormatter.FormatNumber(snapshot.TeamMaxRealtimeDps);
            TeamTotalDamageText = RankFormatter.FormatNumber(snapshot.TeamTotalDamage);
            TeamRealtimeHpsText = RankFormatter.FormatNumber(snapshot.TeamRealtimeHps);
            TeamTotalHealingText = RankFormatter.FormatNumber(snapshot.TeamTotalHealing);
            CombatDurationText = RankFormatter.FormatDuration(TimeSpan.FromSeconds(snapshot.CombatDurationSeconds));
            CurrentPlayerUidText = string.IsNullOrEmpty(snapshot.CurrentPlayerUid) ? "未识别" : snapshot.CurrentPlayerUid!;
            var self = snapshot.Players.FirstOrDefault(p => p.IsCurrentPlayer);
            CurrentPlayerSchoolText = self?.SchoolName == null
                ? "未识别"
                : (self.SchoolInferred ? self.SchoolName + "（推断）" : self.SchoolName);
            if (!IsCapturing) IsCapturing = snapshot.IsCapturing;

            var timer = snapshot.DummyTimer;
            DummyTimerCompleted = timer.IsCompleted;
            DummyProgressPercent = timer.DurationSeconds > 0
                ? Math.Min(100, timer.ElapsedSeconds / timer.DurationSeconds * 100.0)
                : 0;
            string durationText = RankFormatter.FormatDuration(TimeSpan.FromSeconds(timer.DurationSeconds));
            if (timer.IsCompleted)
                DummyTimerText = $"打桩完成（{durationText}）· 总伤害 {RankFormatter.FormatNumber(timer.FrozenTotalDamage)} · 平均 DPS {RankFormatter.FormatNumber(timer.FrozenTotalDps)}";
            else if (timer.IsRunning)
                DummyTimerText = $"打桩计时中 {RankFormatter.FormatDuration(TimeSpan.FromSeconds(timer.ElapsedSeconds))} / {durationText}";
            else
                DummyTimerText = $"打桩计时：{durationText}（出现伤害后自动开始）";
        }

        private void OnLogReceived(string line)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                RecentLogs.Add(line);
                while (RecentLogs.Count > 200) RecentLogs.RemoveAt(0);
            }));
        }

        public void Dispose()
        {
            _engine.StatsUpdated -= OnStatsUpdated;
            _engine.StateChanged -= OnStateChanged;
            _log.OnLogReceived -= OnLogReceived;
        }
    }
}