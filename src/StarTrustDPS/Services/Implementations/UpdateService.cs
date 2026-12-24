using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.Shared.Updating;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 双向更新服务：
    /// ① 更新主程序：主程序生成签名令牌并启动 StarTrustDPS.update.exe，由更新器替换主程序（更新器更新主程序）。
    /// ② 更新更新器：主程序自己下载新版更新器可执行文件、校验 SHA256 并替换（主程序更新更新器）。
    /// </summary>
    public sealed class UpdateService : IUpdateService
    {
        private const string UpdaterExeName = "StarTrustDPS.update.exe";
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

        private readonly ILogService _log;
        private readonly IConfigService _config;

        public string CurrentMainVersion { get; }
        public string? CurrentUpdaterVersion { get; private set; }
        public string UpdaterExePath { get; }

        public UpdateService(ILogService log, IConfigService config)
        {
            _log = log;
            _config = config;
            CurrentMainVersion = ReadVersion(typeof(UpdateService).Assembly.GetName().Version);
            UpdaterExePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, UpdaterExeName);
            CurrentUpdaterVersion = ReadUpdaterFileVersion();
        }

        private static string ReadVersion(Version? v) => v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";

        private string? ReadUpdaterFileVersion()
        {
            try
            {
                if (!File.Exists(UpdaterExePath)) return null;
                var ver = FileVersionInfo.GetVersionInfo(UpdaterExePath).FileVersion;
                return string.IsNullOrWhiteSpace(ver) ? null : NormalizeVersion(ver);
            }
            catch { return null; }
        }

        private static string NormalizeVersion(string v)
        {
            v = v.Trim().TrimStart('v', 'V');
            int dash = v.IndexOfAny(new[] { '-', '+' });
            if (dash > 0) v = v.Substring(0, dash);
            var parts = v.Split('.');
            return parts.Length >= 3 ? string.Join('.', parts.Take(3)) : v;
        }

        private static bool IsNewer(string? latest, string? current)
        {
            if (string.IsNullOrWhiteSpace(latest)) return false;
            if (string.IsNullOrWhiteSpace(current)) return true;
            return Version.TryParse(NormalizeVersion(latest), out var lv)
                   && Version.TryParse(NormalizeVersion(current), out var cv)
                   && lv > cv;
        }

        public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
        {
            string currentUpdater = ReadUpdaterFileVersion() ?? "0.0.0";
            CurrentUpdaterVersion = File.Exists(UpdaterExePath) ? currentUpdater : null;
            string feedUrl = _config.Current.UpdateFeedUrl;
            var baseResult = new UpdateCheckResult
            {
                CurrentMainVersion = CurrentMainVersion,
                CurrentUpdaterVersion = CurrentUpdaterVersion
            };

            try
            {
                if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out _))
                    return new UpdateCheckResult
                    {
                        Success = false, Error = "更新地址无效，请在设置中填写 notice.json 地址。",
                        CurrentMainVersion = CurrentMainVersion, CurrentUpdaterVersion = CurrentUpdaterVersion
                    };

                _log.LogInfo($"[UPDATE] 检查更新：{feedUrl}");
                using var resp = await Http.GetAsync(feedUrl, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    string err = $"更新服务器返回 HTTP {(int)resp.StatusCode}";
                    _log.LogWarning($"[UPDATE] {err}");
                    return new UpdateCheckResult
                    {
                        Success = false, Error = err,
                        CurrentMainVersion = CurrentMainVersion, CurrentUpdaterVersion = CurrentUpdaterVersion
                    };
                }

                string json = await resp.Content.ReadAsStringAsync(ct);
                var manifest = NoticeManifest.Parse(json);
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Version))
                    return new UpdateCheckResult
                    {
                        Success = false, Error = "更新清单格式错误。",
                        CurrentMainVersion = CurrentMainVersion, CurrentUpdaterVersion = CurrentUpdaterVersion
                    };

                string mainUrl = manifest.MainDownloadUrl ?? string.Empty;
                string mainSha = manifest.MainSha256 ?? string.Empty;
                bool mainValid = UpdateToken.IsAllowedUrl(mainUrl) && UpdateToken.IsValidSha256(mainSha);
                bool hasMain = mainValid && IsNewer(manifest.Version, CurrentMainVersion);

                bool hasUpdater = false;
                bool updaterValid = false;
                if (manifest.Updater != null && !string.IsNullOrWhiteSpace(manifest.Updater.Version))
                {
                    updaterValid = UpdateToken.IsAllowedUrl(manifest.Updater.DownloadUrl)
                                   && UpdateToken.IsValidSha256(manifest.Updater.Sha256);
                    hasUpdater = updaterValid && IsNewer(manifest.Updater.Version, File.Exists(UpdaterExePath) ? currentUpdater : null);
                }

                _log.LogInfo($"[UPDATE] 主程序：{CurrentMainVersion} → {manifest.Version}（{(hasMain ? "可更新" : "已是最新")}）；" +
                             $"更新器：{CurrentUpdaterVersion ?? "未安装"} → {manifest.Updater?.Version ?? "-"}（{(hasUpdater ? "可更新" : "已是最新")}）");

                return new UpdateCheckResult
                {
                    Success = true,
                    CurrentMainVersion = CurrentMainVersion,
                    CurrentUpdaterVersion = CurrentUpdaterVersion,
                    LatestMainVersion = manifest.Version,
                    MainDownloadUrl = mainUrl,
                    MainSha256 = mainSha,
                    ReleaseNote = manifest.ReleaseNote ?? string.Empty,
                    LatestUpdaterVersion = manifest.Updater?.Version,
                    UpdaterDownloadUrl = manifest.Updater?.DownloadUrl,
                    UpdaterSha256 = manifest.Updater?.Sha256,
                    UpdaterMandatory = manifest.Updater?.Mandatory ?? false,
                    HasMainUpdate = hasMain,
                    HasUpdaterUpdate = hasUpdater
                };
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[UPDATE] 检查更新失败：{ex.Message}");
                return new UpdateCheckResult
                {
                    Success = false, Error = ex.Message,
                    CurrentMainVersion = CurrentMainVersion, CurrentUpdaterVersion = CurrentUpdaterVersion
                };
            }
        }

        public Task LaunchMainUpdaterAsync(UpdateCheckResult result, CancellationToken ct = default)
        {
            if (!result.HasMainUpdate || string.IsNullOrWhiteSpace(result.MainDownloadUrl))
                throw new InvalidOperationException("没有可用的主程序更新。");
            if (!File.Exists(UpdaterExePath))
                throw new FileNotFoundException("未找到更新器 StarTrustDPS.update.exe。", UpdaterExePath);

            string token = UpdateToken.Create(
                result.LatestMainVersion ?? string.Empty,
                result.MainDownloadUrl!,
                result.MainSha256!,
                TimeSpan.FromMinutes(30),
                result.HasUpdaterUpdate ? result.LatestUpdaterVersion : null,
                result.HasUpdaterUpdate ? result.UpdaterDownloadUrl : null,
                result.HasUpdaterUpdate ? result.UpdaterSha256 : null);

            string args = $"--manifest={token} --pid={Environment.ProcessId}";
            _log.LogInfo($"[UPDATE] 启动更新器更新主程序：{result.CurrentMainVersion} → {result.LatestMainVersion}");
            Process.Start(new ProcessStartInfo
            {
                FileName = UpdaterExePath,
                Arguments = args,
                UseShellExecute = false,
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            });
            return Task.CompletedTask;
        }

        public async Task UpdateUpdaterAsync(UpdateCheckResult result, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
        {
            if (!result.HasUpdaterUpdate || string.IsNullOrWhiteSpace(result.UpdaterDownloadUrl) || string.IsNullOrWhiteSpace(result.UpdaterSha256))
                throw new InvalidOperationException("没有可用的更新器更新。");
            if (!UpdateToken.IsAllowedUrl(result.UpdaterDownloadUrl))
                throw new InvalidOperationException("更新器下载地址不在白名单内。");

            string cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StarTrustDPS", "UpdaterUpdate");
            Directory.CreateDirectory(cacheDir);
            string tempPath = Path.Combine(cacheDir, UpdaterExeName + ".download");

            _log.LogInfo($"[UPDATE] 主程序开始更新更新器：{result.CurrentUpdaterVersion ?? "未安装"} → {result.LatestUpdaterVersion}");
            progress?.Report(new UpdateProgress { Percent = 0, Message = "正在下载新版本更新器..." });

            using (var resp = await Http.GetAsync(result.UpdaterDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!resp.IsSuccessStatusCode)
                    throw new InvalidOperationException($"下载更新器失败：HTTP {(int)resp.StatusCode}");
                long total = resp.Content.Headers.ContentLength ?? -1;
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(tempPath);
                var buffer = new byte[81920];
                long readTotal = 0;
                int n;
                while ((n = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, n), ct);
                    readTotal += n;
                    if (total > 0)
                        progress?.Report(new UpdateProgress { Percent = readTotal * 100.0 / total, Message = $"正在下载更新器... {readTotal / 1024.0 / 1024.0:0.0} MB" });
                }
            }

            string sha;
            await using (var fs = File.OpenRead(tempPath))
            {
                sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            }
            if (!string.Equals(sha, result.UpdaterSha256, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(tempPath); } catch { }
                throw new InvalidOperationException("更新器 SHA256 校验失败，已中止更新。");
            }

            // 启动中的旧更新器会占用自身 exe，需要先结束它
            foreach (var p in Process.GetProcessesByName("StarTrustDPS.update"))
            {
                try { p.Kill(true); p.WaitForExit(3000); } catch { }
            }

            if (File.Exists(UpdaterExePath))
            {
                string backup = UpdaterExePath + ".bak";
                try { if (File.Exists(backup)) File.Delete(backup); } catch { }
                File.Move(UpdaterExePath, backup);
            }
            File.Move(tempPath, UpdaterExePath);
            CurrentUpdaterVersion = ReadUpdaterFileVersion();
            _log.LogInfo($"[UPDATE] 更新器已更新到 {result.LatestUpdaterVersion}（{UpdaterExePath}）");
            progress?.Report(new UpdateProgress { Percent = 100, Message = "更新器更新完成" });
        }
    }
}