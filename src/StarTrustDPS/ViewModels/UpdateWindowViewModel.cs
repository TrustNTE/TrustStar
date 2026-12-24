using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    public partial class UpdateWindowViewModel : ObservableObject
    {
        private readonly IUpdateService _update;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly IDialogService _dialog;

        private UpdateCheckResult? _result;

        /// <summary>请求关闭更新窗口（取消 / 跳过 / 已启动更新器）。</summary>
        public event Action? RequestClose;

        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private bool _isChecked;
        [ObservableProperty] private string _statusText = "正在检查更新...";
        [ObservableProperty] private string _releaseNote = string.Empty;
        [ObservableProperty] private string _currentMainVersionText = string.Empty;
        [ObservableProperty] private string _latestMainVersionText = "-";
        [ObservableProperty] private string _currentUpdaterVersionText = string.Empty;
        [ObservableProperty] private string _latestUpdaterVersionText = "-";
        [ObservableProperty] private bool _hasMainUpdate;
        [ObservableProperty] private bool _hasUpdaterUpdate;
        [ObservableProperty] private string _progressText = string.Empty;
        [ObservableProperty] private double _progressPercent;

        public UpdateWindowViewModel(IUpdateService update, IConfigService config, ILogService log, IDialogService dialog)
        {
            _update = update;
            _config = config;
            _log = log;
            _dialog = dialog;
            CurrentMainVersionText = $"v{update.CurrentMainVersion}";
            CurrentUpdaterVersionText = string.IsNullOrEmpty(update.CurrentUpdaterVersion) ? "未安装" : $"v{update.CurrentUpdaterVersion}";
        }

        [RelayCommand]
        private async Task CheckAsync()
        {
            if (IsBusy) return;
            IsBusy = true;
            IsChecked = false;
            StatusText = "正在检查更新...";
            ProgressText = string.Empty;
            ProgressPercent = 0;
            try
            {
                var result = await _update.CheckAsync();
                _result = result;
                if (!result.Success)
                {
                    StatusText = $"检查更新失败：{result.Error}";
                    return;
                }

                LatestMainVersionText = string.IsNullOrEmpty(result.LatestMainVersion) ? "-" : $"v{result.LatestMainVersion}";
                LatestUpdaterVersionText = string.IsNullOrEmpty(result.LatestUpdaterVersion) ? "-" : $"v{result.LatestUpdaterVersion}";
                CurrentMainVersionText = $"v{result.CurrentMainVersion}";
                CurrentUpdaterVersionText = string.IsNullOrEmpty(result.CurrentUpdaterVersion) ? "未安装" : $"v{result.CurrentUpdaterVersion}";
                HasMainUpdate = result.HasMainUpdate;
                HasUpdaterUpdate = result.HasUpdaterUpdate;
                ReleaseNote = string.IsNullOrWhiteSpace(result.ReleaseNote) ? "（无更新说明）" : result.ReleaseNote;

                StatusText = result.HasAnyUpdate
                    ? (result.HasMainUpdate && result.HasUpdaterUpdate ? "发现主程序与更新器新版本"
                        : result.HasMainUpdate ? "发现主程序新版本" : "发现更新器新版本")
                    : "当前已是最新版本";
                IsChecked = true;
            }
            catch (Exception ex)
            {
                StatusText = $"检查更新失败：{ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>立即更新：双向更新入口（有主程序更新时启动更新器；仅更新器更新时主程序直接替换）。</summary>
        [RelayCommand]
        private async Task UpdateNowAsync()
        {
            if (IsBusy || _result == null) return;
            if (!_result.HasAnyUpdate)
            {
                StatusText = "当前已是最新版本";
                return;
            }

            IsBusy = true;
            try
            {
                if (_result.HasUpdaterUpdate)
                {
                    ProgressText = "正在更新更新器...";
                    var progress = new Progress<UpdateProgress>(p =>
                    {
                        ProgressPercent = p.Percent;
                        ProgressText = p.Message;
                        StatusText = p.Message;
                    });
                    await _update.UpdateUpdaterAsync(_result, progress);
                    CurrentUpdaterVersionText = $"v{_update.CurrentUpdaterVersion}";
                    HasUpdaterUpdate = false;
                }

                if (_result.HasMainUpdate)
                {
                    StatusText = "正在启动更新器更新主程序...";
                    ProgressText = "更新器将替换主程序文件并重新启动";
                    await _update.LaunchMainUpdaterAsync(_result);
                    _log.LogInfo("[UPDATE] 更新器已启动，主程序即将退出以释放文件");
                    RequestClose?.Invoke();
                    Application.Current.Shutdown();
                    return;
                }

                StatusText = "更新器已更新到最新版本";
                ProgressPercent = 100;
                _dialog.ShowInfo("更新完成", "更新器已更新到最新版本。");
            }
            catch (Exception ex)
            {
                _log.LogError($"[UPDATE] 更新失败：{ex.Message}");
                StatusText = $"更新失败：{ex.Message}";
                _dialog.ShowError("更新失败", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>跳过版本：记录跳过的主程序版本，后续启动不再提示该版本。</summary>
        [RelayCommand]
        private void SkipVersion()
        {
            string? ver = _result?.LatestMainVersion;
            if (!string.IsNullOrWhiteSpace(ver))
            {
                _config.Current.SkippedVersion = ver;
                _config.Save();
                _log.LogInfo($"[UPDATE] 已跳过版本 v{ver}");
            }
            RequestClose?.Invoke();
        }

        [RelayCommand]
        private void Cancel() => RequestClose?.Invoke();
    }
}