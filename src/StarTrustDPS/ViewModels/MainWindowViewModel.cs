using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    public partial class MainWindowViewModel : ObservableObject
    {
        private readonly IUpdateService _update;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IWindowService _windows;

        [ObservableProperty] private string _versionText;

        public MainWindowViewModel(IUpdateService update, IConfigService config, ILogService log, IWindowService windows)
        {
            _update = update;
            _config = config;
            _log = log;
            _windows = windows;
            _versionText = $"v{update.CurrentMainVersion}";
        }

        /// <summary>主窗口加载后调用：延迟 3 秒自动检查更新（可关）。</summary>
        public async Task RunStartupTasksAsync()
        {
            await Task.Delay(3000);
            try
            {
                if (!_config.Current.AutoCheckUpdate) return;
                var result = await _update.CheckAsync();
                if (!result.Success) return;

                bool mainNotify = result.HasMainUpdate && result.LatestMainVersion != _config.Current.SkippedVersion;
                if (mainNotify || result.HasUpdaterUpdate)
                    _windows.ShowUpdateWindow();
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[UPDATE] 启动自动检查更新失败：{ex.Message}");
            }
        }

        [RelayCommand]
        private void CheckUpdateFromTray() => _windows.ShowUpdateWindow();

        /// <summary>左侧「伤害排行」：直接打开独立弹窗，不切换主窗口内容页。</summary>
        [RelayCommand]
        private void OpenRanking() => _windows.ShowRankingWindow();
    }
}