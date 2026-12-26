using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.Shared.Updating;

namespace StarTrustDPS.ViewModels
{
    /// <summary>更新提示窗口 VM：GitHub / Mirror酱 / 网盘 / QQ群多通道更新 + 跳过/不再提示。</summary>
    public partial class UpdateWindowViewModel : ObservableObject
    {
        private readonly IUpdateService _updateService;
        private readonly IConfigService _configService;
        private readonly ILogService _logService;
        private readonly IDialogService _dialogService;
        private readonly IWindowService _windowService;
        private readonly string _remoteVersion;
        private readonly string? _downloadUrl;
        private readonly string? _sha256;
        private readonly string? _manifestUrl;
        private readonly string? _manifestSha256;

        [ObservableProperty] private string _windowTitle = string.Empty;
        [ObservableProperty] private string _releaseNote = string.Empty;

        public bool? DialogResult { get; private set; }

        public event EventHandler? CloseRequested;
        public event EventHandler? CloseApplicationRequested;

        public UpdateWindowViewModel(
            UpdateCheckResult result,
            IUpdateService updateService,
            IConfigService configService,
            ILogService logService,
            IDialogService dialogService,
            IWindowService windowService)
        {
            _remoteVersion = result.RemoteVersion;
            _downloadUrl = result.DownloadUrl;
            _sha256 = result.Sha256;
            _manifestUrl = result.ManifestUrl;
            _manifestSha256 = result.ManifestSha256;
            _updateService = updateService;
            _configService = configService;
            _logService = logService;
            _dialogService = dialogService;
            _windowService = windowService;

            WindowTitle = $"TrustStar ! 发现新版本 {result.RemoteVersion}";
            string finalReleaseNote = result.ReleaseNote;
            string localTxtPath = Path.Combine(AppContext.BaseDirectory, "Assets", "TrustStar.update.txt");
            if (File.Exists(localTxtPath))
            {
                try { finalReleaseNote = File.ReadAllText(localTxtPath); } catch { }
            }
            ReleaseNote = string.IsNullOrWhiteSpace(finalReleaseNote)
                ? "更新内容：\n暂无详细说明。"
                : $"更新内容：\n{finalReleaseNote}";
        }

        // ===== GitHub 更新 =====
        [RelayCommand]
        private async Task UpdateFromGithubAsync()
        {
            bool confirmed = _dialogService.Confirm("警告", "国外服务器下载可能较慢，确定继续吗？");
            if (!confirmed) return;
            if (string.IsNullOrWhiteSpace(_downloadUrl))
            {
                _dialogService.ShowInfo("提示", "未从服务器获取到下载地址，请稍后重试。");
                return;
            }
            string args;
            try { args = BuildUpdaterArgs("github"); }
            catch (Exception ex) { _dialogService.ShowError("错误", ex.Message); return; }
            if (_updateService.TryLaunchUpdater(args, out string? error))
            {
                _logService.LogInfo($"[UPDATE] 已选择 GitHub 更新到 v{_remoteVersion}");
                CloseApplicationRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                _dialogService.ShowError("错误", error ?? "启动更新程序失败！");
            }
        }

        // ===== Mirror酱 更新：声明 → CDK 输入 → 校验 → 启动更新器 =====
        [RelayCommand]
        private async Task UpdateFromMirrorAsync()
        {
            if (!_windowService.ShowMirrorDisclaimerDialog()) return;

            string? cdk = _windowService.ShowMirrorCdkInputDialog();
            if (string.IsNullOrWhiteSpace(cdk)) return;

            MirrorChyanResponse resp;
            try { resp = await _updateService.CheckMirrorAsync(cdk); }
            catch (TimeoutException tex) { _dialogService.ShowError("错误", tex.Message); return; }
            catch (Exception ex) { _dialogService.ShowError("错误", $"查询 Mirror酱 失败：{ex.Message}"); return; }

            if (resp.Code != 0)
            {
                _dialogService.ShowInfo("提示", $"Mirror酱：{resp.Msg}（code={resp.Code}）");
                return;
            }

            var data = resp.Data;
            if (data == null || string.IsNullOrWhiteSpace(data.VersionName))
            {
                _dialogService.ShowInfo("提示", "Mirror酱 未返回版本号，请稍后重试。");
                return;
            }

            string mirrorVer = data.VersionName.TrimStart('v', 'V');
            string remoteVer = _remoteVersion.TrimStart('v', 'V');
            if (VersionHelper.IsNewVersion(remoteVer, mirrorVer))
            {
                _dialogService.ShowInfo("提示", $"Mirror酱尚未同步到 {remoteVer}，当前镜像版本：{mirrorVer}。");
                return;
            }
            if (string.IsNullOrWhiteSpace(data.Url))
            {
                _dialogService.ShowInfo("提示", "CDK 无效、已过期或次数用尽，未获取到下载地址。");
                return;
            }
            if (string.IsNullOrWhiteSpace(data.Sha256))
            {
                _dialogService.ShowInfo("提示", "下载地址或校验值缺失，已取消更新。");
                return;
            }
            if (!string.Equals(data.UpdateType, "full", StringComparison.OrdinalIgnoreCase))
            {
                _dialogService.ShowInfo("提示", "Mirror酱 当前提供的是增量包，本版本暂不支持，请使用 GitHub 更新。");
                return;
            }

            string args;
            try
            {
                string manifest = UpdateToken.Create(mirrorVer, data.Url, data.Sha256, TimeSpan.FromMinutes(30));
                args = $"-I --source mirror --manifest=\"{manifest}\"";
            }
            catch (Exception ex)
            {
                _dialogService.ShowError("错误", ex.Message);
                return;
            }

            if (_updateService.TryLaunchUpdater(args, out string? error))
            {
                _logService.LogInfo($"[UPDATE] 已选择 Mirror酱更新到 v{mirrorVer}");
                CloseApplicationRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                _dialogService.ShowError("错误", error ?? "启动更新程序失败！");
            }
        }

        // ===== 网盘 / QQ 群 / 跳过 / 忽略 / 取消 =====
        [RelayCommand]
        private void OpenLanZou() => OpenUrl("https://www.ilanzou.com/s/Wu1ypoHc1");

        [RelayCommand]
        private void OpenQuark() => OpenUrl("https://pan.quark.cn/s/efefad6d7475");

        [RelayCommand]
        private void OpenBaidu() => OpenUrl("https://pan.baidu.com/s/1qGPoVe8ODdm3_Chkh7Iasw?pwd=ibrz");

        [RelayCommand]
        private void JoinQQGroup()
        {
            try
            {
                string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs", "Web", "Nte_QQGroup.html");
                if (File.Exists(htmlPath))
                    Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true });
                else
                    OpenUrl("https://qm.qq.com/q/LOFjdqvQI2");
            }
            catch (Exception ex)
            {
                _dialogService.ShowInfo("提示", $"无法打开群组页面: {ex.Message}");
            }
        }

        [RelayCommand]
        private void SkipVersion()
        {
            DialogResult = false;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private void IgnoreVersion()
        {
            _configService.Current.NotShowNewVersionNoticeEndVersion = _remoteVersion;
            _configService.Save();
            _logService.LogInfo($"[UPDATE] 已忽略 v{_remoteVersion} 及之前的更新提示");
            DialogResult = false;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private void Cancel()
        {
            DialogResult = false;
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { }
        }

        private string BuildUpdaterArgs(string source)
        {
            // 优先走文件级增量：清单地址 + 清单哈希放进签名令牌，更新器只下载变化的文件；
            // notice.json 未配置清单时自动回退整包 zip 下载
            if (!string.IsNullOrWhiteSpace(_manifestUrl) && UpdateToken.IsValidSha256(_manifestSha256))
            {
                string manifestToken = UpdateToken.Create(_remoteVersion, _manifestUrl!, _manifestSha256!, TimeSpan.FromMinutes(30));
                return $"-I --source {source} --manifest=\"{manifestToken}\"";
            }

            if (string.IsNullOrWhiteSpace(_downloadUrl) || !UpdateToken.IsValidSha256(_sha256))
                throw new InvalidOperationException("更新地址或 SHA256 校验值缺失，已取消更新。");

            string manifest = UpdateToken.Create(_remoteVersion, _downloadUrl, _sha256!, TimeSpan.FromMinutes(30));
            return $"-I --source {source} --manifest=\"{manifest}\"";
        }
    }
}