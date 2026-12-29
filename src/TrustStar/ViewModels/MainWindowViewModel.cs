using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    public partial class MainWindowViewModel : ObservableObject
    {
        private readonly IUpdateService _update;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IDialogService _dialog;
        private readonly IWindowService _windows;
        private bool _isTrayUpdateChecking;

        [ObservableProperty] private string _versionText;
        [ObservableProperty] private string _versionBadgeText;

        public MainWindowViewModel(
            IUpdateService update,
            IConfigService config,
            ILogService log,
            IDialogService dialog,
            IWindowService windows)
        {
            _update = update;
            _config = config;
            _log = log;
            _dialog = dialog;
            _windows = windows;
            _versionText = $"v{update.CurrentMainVersion}";
            _versionBadgeText = FormatVersionBadge(update.HasNewVersion);
            _update.UpdateStatusChanged += OnUpdateStatusChanged;
        }

        private static string FormatVersionBadge(bool hasNewVersion)
            => hasNewVersion ? "发现新版本" : "最新版本";

        private void OnUpdateStatusChanged(object? sender, EventArgs e)
            => VersionBadgeText = FormatVersionBadge(_update.HasNewVersion);

        /// <summary>主窗口加载后调用：延迟 3 秒自动检查更新。</summary>
        public async Task RunStartupTasksAsync()
        {
            await Task.Delay(3000);
            try
            {
                var result = await _update.CheckUpdateAsync(
                    new UpdateOption { Trigger = UpdateTrigger.Auto, Channel = UpdateChannel.Stable });
                if (!result.NeedPrompt) return;

                var vm = new UpdateWindowViewModel(result, _update, _config, _log, _dialog, _windows);
                _windows.ShowUpdateWindow(vm);
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[UPDATE] 启动自动检查更新失败：{ex.Message}");
            }
        }

        /// <summary>从系统托盘手动检查更新。</summary>
        [RelayCommand]
        private async Task CheckUpdateFromTrayAsync()
        {
            if (_isTrayUpdateChecking) return;
            _isTrayUpdateChecking = true;
            try
            {
                var result = await _update.CheckUpdateAsync(
                    new UpdateOption { Trigger = UpdateTrigger.Manual, Channel = UpdateChannel.Stable });

                if (result.NeedPrompt)
                {
                    var vm = new UpdateWindowViewModel(result, _update, _config, _log, _dialog, _windows);
                    _windows.ShowUpdateWindow(vm);
                }
                else if (result.ShowUpToDateMessage)
                {
                    _dialog.ShowInfo("检查更新", $"当前已是最新版本！({result.CurrentVersion})");
                }
            }
            catch (Exception ex)
            {
                _dialog.ShowError("检查更新失败", ex.Message);
            }
            finally
            {
                _isTrayUpdateChecking = false;
            }
        }

        /// <summary>左侧「伤害排行」：直接打开独立弹窗，不切换主窗口内容页。</summary>
        [RelayCommand]
        private void OpenRanking() => _windows.ShowRankingWindow();
    }
}