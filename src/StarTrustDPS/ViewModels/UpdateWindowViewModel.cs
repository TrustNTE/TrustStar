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

        /// <summary>请求关闭更新窗口（跳过 / 取消 / 已启动更新器）。</summary>
        public event Action? RequestClose;

        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private bool _isChecked;
        [ObservableProperty] private string _statusText = "正在检查更新...";
        [ObservableProperty] private string _releaseNote = string.Empty;
        [ObservableProperty] private string _currentMainVersionText = string.Empty;
        [ObservableProperty] private string _latestMainVersionText = "-";
        [ObservableProperty] private bool _hasMainUpdate;

        public UpdateWindowViewModel(IUpdateService update, IConfigService config, ILogService log, IDialogService dialog)
        {
            _update = update;
            _config = config;
            _log = log;
            _dialog = dialog;
            CurrentMainVersionText = $"v{update.CurrentMainVersion}";
        }

        [RelayCommand]
        private async Task CheckAsync()
        {
            if (IsBusy) return;
            IsBusy = true;
            IsChecked = false;
            StatusText = "正在检查更新...";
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
                CurrentMainVersionText = $"v{result.CurrentMainVersion}";
                HasMainUpdate = result.HasMainUpdate;
                ReleaseNote = string.IsNullOrWhiteSpace(result.ReleaseNote) ? "（无更新说明）" : result.ReleaseNote;
                StatusText = result.HasMainUpdate ? "发现新版本" : "当前已是最新版本";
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

        /// <summary>立即更新：生成签名令牌启动固定引导器更新器，随后主程序退出。</summary>
        [RelayCommand]
        private async Task UpdateNowAsync()
        {
            if (IsBusy || _result == null) return;
            if (!_result.HasMainUpdate)
            {
                StatusText = "当前已是最新版本";
                return;
            }

            IsBusy = true;
            try
            {
                StatusText = "正在启动更新器更新主程序...";
                await _update.LaunchMainUpdaterAsync(_result);
                _log.LogInfo("[UPDATE] 更新器已启动，主程序即将退出以释放文件");
                RequestClose?.Invoke();
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                _log.LogError($"[UPDATE] 更新失败：{ex.Message}");
                StatusText = $"更新失败：{ex.Message}";
                _dialog.ShowError("更新失败", ex.Message);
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