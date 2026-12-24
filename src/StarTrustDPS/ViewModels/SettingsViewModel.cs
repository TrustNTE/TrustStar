using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    public partial class SettingsViewModel : ObservableObject
    {
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IDpsEngine _engine;
        private readonly IWindowService _windows;

        [ObservableProperty] private string _updateFeedUrl = string.Empty;
        [ObservableProperty] private bool _autoCheckUpdate = true;
        [ObservableProperty] private int _dummyTimerSeconds = 180;
        [ObservableProperty] private bool _enableDebugLog;
        [ObservableProperty] private bool _enableTraceLog;
        [ObservableProperty] private bool _selfOnlyMode;
        [ObservableProperty] private string _dummyTimerHint = "默认 180 秒（3 分钟），从出现第一条伤害开始计时";
        [ObservableProperty] private string _saveStatusText = string.Empty;

        public CaptureEngineViewModel CaptureEngine { get; }

        public SettingsViewModel(IConfigService config, ILogService log, IDpsEngine engine, IWindowService windows,
            CaptureEngineViewModel captureEngine)
        {
            _config = config;
            _log = log;
            _engine = engine;
            _windows = windows;
            CaptureEngine = captureEngine;
            LoadFromConfig();
        }

        private void LoadFromConfig()
        {
            var c = _config.Current;
            UpdateFeedUrl = c.UpdateFeedUrl;
            AutoCheckUpdate = c.AutoCheckUpdate;
            DummyTimerSeconds = c.DummyTimerSeconds;
            EnableDebugLog = c.EnableDebugLog;
            EnableTraceLog = c.EnableTraceLog;
            SelfOnlyMode = c.SelfOnlyMode;
            UpdateDummyHint();
        }

        partial void OnDummyTimerSecondsChanged(int value) => UpdateDummyHint();

        private void UpdateDummyHint()
        {
            int s = Math.Clamp(DummyTimerSeconds, 10, 7200);
            int minutes = s / 60, seconds = s % 60;
            DummyTimerHint = $"默认 180 秒（3 分钟），从出现第一条伤害开始计时 · 当前：{minutes} 分 {seconds} 秒";
        }

        [RelayCommand]
        private void Save()
        {
            if (DummyTimerSeconds < 10 || DummyTimerSeconds > 7200)
            {
                SaveStatusText = "打桩计时需在 10 ~ 7200 秒之间";
                return;
            }

            var c = _config.Current;
            c.UpdateFeedUrl = UpdateFeedUrl.Trim();
            c.AutoCheckUpdate = AutoCheckUpdate;
            c.DummyTimerSeconds = DummyTimerSeconds;
            c.EnableDebugLog = EnableDebugLog;
            c.EnableTraceLog = EnableTraceLog;
            c.SelfOnlyMode = SelfOnlyMode;
            _config.Save();

            _log.VerboseEnabled = EnableDebugLog;
            _log.TraceEnabled = EnableTraceLog;
            _engine.DummyTimerSeconds = DummyTimerSeconds;
            SaveStatusText = $"已保存（{DateTime.Now:HH:mm:ss}）";
            _log.LogInfo($"[CONFIG] 设置已保存：打桩计时 {DummyTimerSeconds} 秒，自动检查更新={AutoCheckUpdate}，只看自己={SelfOnlyMode}，DEBUG={EnableDebugLog}，TRACE={EnableTraceLog}");
        }

        [RelayCommand]
        private void CheckUpdate() => _windows.ShowUpdateWindow();
    }
}