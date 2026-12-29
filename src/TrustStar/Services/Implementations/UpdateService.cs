using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;
using TrustStar.Shared.Updating;

namespace TrustStar.Services.Implementations
{
    /// <summary>更新服务：notice.json 灰度发布 + 文件级增量清单字段 + Mirror酱 + 固定引导器更新器。</summary>
    public sealed class UpdateService : IUpdateService
    {
        private const string NoticeUrlGithub = "https://raw.githubusercontent.com/TrustNTE/TrustStar/main/notice.json";
        private const string NoticeUrlCnb = "https://cnb.cool/TrustNTE/TrustStar/-/git/raw/main/notice.json";
        private const string DefaultCnbDownloadUrlTemplate =
            "https://cnb.cool/TrustNTE/TrustStar/-/releases/download/v{version}/TrustStar_v{version}.zip";

        private static readonly (string Name, string Url)[] NoticeSources =
        {
            ("CNB", NoticeUrlCnb),
            ("GitHub", NoticeUrlGithub)
        };

        private const string UpdaterExeName = "TrustStar.update.exe";

        // Mirror酱：一期只支持全量 ZIP（os=win / arch 留空 / channel=stable）
        private const string MirrorApiUrl =
            "https://mirrorchyan.com/api/resources/TrustStar/latest?current_version=&os=win&arch=&channel=stable&user_agent=TrustStar&cdk={0}";

        private readonly HttpClient _httpClient;
        private readonly ILogService _log;
        private readonly IConfigService _config;

        public string CurrentMainVersion { get; }
        public string UpdaterExePath { get; }
        public bool HasNewVersion { get; private set; }
        public event EventHandler? UpdateStatusChanged;

        private void SetHasNewVersion(bool value)
        {
            if (HasNewVersion == value) return;
            HasNewVersion = value;
            UpdateStatusChanged?.Invoke(this, EventArgs.Empty);
        }

        public UpdateService(ILogService log, IConfigService config)
        {
            _log = log;
            _config = config;
            CurrentMainVersion = ReadVersion(typeof(UpdateService).Assembly.GetName().Version);
            UpdaterExePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, UpdaterExeName);
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            _httpClient.DefaultRequestHeaders.Add("User-Agent", "TrustStar-Updater");
        }

        private static string ReadVersion(Version? v) => v == null ? "0.0.1" : $"{v.Major}.{v.Minor}.{v.Build}";

        private static string? GetPinnedUpdaterHash()
        {
            var attr = typeof(UpdateService).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "UpdaterSha256");
            return string.IsNullOrWhiteSpace(attr?.Value) ? null : attr!.Value;
        }

        public async Task<UpdateCheckResult> CheckUpdateAsync(UpdateOption option)
        {
            try
            {
                var (remoteVersion, releaseNote, downloadUrl, cnbDownloadUrl, sha256, manifestUrl, manifestSha256) =
                    await GetLatestVersionInfoAsync(option);
                string currentVersion = CurrentMainVersion;

                if (string.IsNullOrEmpty(remoteVersion))
                {
                    return new UpdateCheckResult
                    {
                        CurrentVersion = currentVersion,
                        Option = option,
                        NeedPrompt = false,
                        ShowUpToDateMessage = option.Trigger == UpdateTrigger.Manual
                    };
                }

                if (!VersionHelper.IsNewVersion(remoteVersion, currentVersion))
                {
                    SetHasNewVersion(false);
                    return new UpdateCheckResult
                    {
                        RemoteVersion = remoteVersion,
                        CurrentVersion = currentVersion,
                        ReleaseNote = releaseNote ?? string.Empty,
                        DownloadUrl = downloadUrl,
                        CnbDownloadUrl = cnbDownloadUrl,
                        Sha256 = sha256,
                        ManifestUrl = manifestUrl,
                        ManifestSha256 = manifestSha256,
                        Option = option,
                        NeedPrompt = false,
                        ShowUpToDateMessage = option.Trigger == UpdateTrigger.Manual
                    };
                }

                SetHasNewVersion(true);

                bool needPrompt = true;
                if (option.Trigger == UpdateTrigger.Auto)
                {
                    string? ignoredEnd = _config.Current.NotShowNewVersionNoticeEndVersion;
                    if (!string.IsNullOrEmpty(ignoredEnd)
                        && !VersionHelper.IsNewVersion(remoteVersion, ignoredEnd))
                    {
                        needPrompt = false;
                    }
                }

                return new UpdateCheckResult
                {
                    RemoteVersion = remoteVersion,
                    CurrentVersion = currentVersion,
                    ReleaseNote = releaseNote ?? string.Empty,
                    DownloadUrl = downloadUrl,
                    CnbDownloadUrl = cnbDownloadUrl,
                    Sha256 = sha256,
                    ManifestUrl = manifestUrl,
                    ManifestSha256 = manifestSha256,
                    Option = option,
                    NeedPrompt = needPrompt,
                    ShowUpToDateMessage = false
                };
            }
            catch (TaskCanceledException)
            {
                throw new TimeoutException("连接更新服务器超时，请检查网络连接。");
            }
        }

        private async Task<(string? version, string? releaseNote, string? downloadUrl, string? cnbDownloadUrl, string? sha256, string? manifestUrl, string? manifestSha256)>
            GetLatestVersionInfoAsync(UpdateOption option)
        {
            Exception? lastError = null;
            foreach (var source in NoticeSources)
            {
                try
                {
                    _log.LogDebug($"[UPDATE] 检查更新：{source.Name} {source.Url}");
                    string response;
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                    {
                        response = await _httpClient.GetStringAsync(source.Url, cts.Token);
                    }
                    return ParseNotice(response);
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    _log.LogDebug($"[UPDATE] 更新源 {source.Name} 检查失败，尝试下一个源：{ex.Message}");
                }
            }

            if (lastError is OperationCanceledException || lastError is TimeoutException)
                throw new TimeoutException("连接更新服务器超时，请检查网络连接。");
            throw new InvalidOperationException("无法获取更新信息（CNB / GitHub 均失败），请检查网络后重试。", lastError);
        }

        private static (string? version, string? releaseNote, string? downloadUrl, string? cnbDownloadUrl, string? sha256, string? manifestUrl, string? manifestSha256)
            ParseNotice(string response)
        {
            using var doc = JsonDocument.Parse(response);
            var root = doc.RootElement;

            int gray = root.TryGetProperty("gray", out var grayProp) && grayProp.ValueKind == JsonValueKind.Number
                ? grayProp.GetInt32()
                : 100;
            if (gray < 100)
            {
                string deviceId = DeviceIdHelper.GetDeviceId();
                var hash = MD5.HashData(Encoding.UTF8.GetBytes(deviceId));
                var bucket = BitConverter.ToUInt32(hash, 0) % 100;
                if (bucket >= gray)
                {
                    return (null, null, null, null, null, null, null);
                }
            }

            string version = root.GetProperty("version").GetString() ?? "";
            string releaseNote = "";
            if (root.TryGetProperty("release_note", out var noteProp))
                releaseNote = noteProp.GetString() ?? "";

            string? templateUrl = null;
            if (root.TryGetProperty("download_url_template", out var urlProp))
                templateUrl = urlProp.GetString()?.Replace("{version}", version);

            string? githubDownloadUrl = null;
            string? cnbDownloadUrl = null;
            if (root.TryGetProperty("download_urls", out var urlsProp)
                && urlsProp.ValueKind == JsonValueKind.Object)
            {
                if (urlsProp.TryGetProperty("github", out var ghProp))
                    githubDownloadUrl = ghProp.GetString()?.Replace("{version}", version);
                if (urlsProp.TryGetProperty("cnb", out var cnbMapProp))
                    cnbDownloadUrl = cnbMapProp.GetString()?.Replace("{version}", version);
            }
            if (string.IsNullOrWhiteSpace(cnbDownloadUrl)
                && root.TryGetProperty("cnb_download_url_template", out var cnbUrlProp))
            {
                cnbDownloadUrl = cnbUrlProp.GetString()?.Replace("{version}", version);
            }
            if (string.IsNullOrWhiteSpace(cnbDownloadUrl))
                cnbDownloadUrl = DefaultCnbDownloadUrlTemplate.Replace("{version}", version);

            // 国内 CNB 镜像优先作为主下载地址，GitHub Releases 仅作浏览器外链入口
            string? downloadUrl = !string.IsNullOrWhiteSpace(cnbDownloadUrl)
                ? cnbDownloadUrl
                : (templateUrl ?? githubDownloadUrl);

            string? sha256 = null;
            if (root.TryGetProperty("sha256", out var shaProp)
                && shaProp.ValueKind == JsonValueKind.Object
                && shaProp.TryGetProperty(version, out var versionSha))
            {
                sha256 = versionSha.GetString();
            }

            // CNB 旁路清单：manifest.url 指向 updates 分支固定 commit 的 files.json，sha256 锁定清单内容；
            // 同时兼容旧的 manifest_url_template / manifest_sha256 字段
            string? manifestUrl = null;
            string? manifestSha256 = null;
            if (root.TryGetProperty("manifest", out var manifestProp)
                && manifestProp.ValueKind == JsonValueKind.Object)
            {
                string? url = manifestProp.TryGetProperty("url", out var muProp) ? muProp.GetString() : null;
                string? sha = manifestProp.TryGetProperty("sha256", out var msProp) ? msProp.GetString() : null;
                if (!string.IsNullOrWhiteSpace(url) && UpdateToken.IsValidSha256(sha))
                {
                    manifestUrl = url.Replace("{version}", version);
                    manifestSha256 = sha!.ToLowerInvariant();
                }
            }
            if (manifestUrl == null
                && root.TryGetProperty("manifest_url_template", out var manifestUrlProp))
            {
                manifestUrl = manifestUrlProp.GetString()?.Replace("{version}", version);
            }
            if (manifestSha256 == null
                && root.TryGetProperty("manifest_sha256", out var manifestShaProp)
                && manifestShaProp.ValueKind == JsonValueKind.Object
                && manifestShaProp.TryGetProperty(version, out var manifestVersionSha))
            {
                manifestSha256 = manifestVersionSha.GetString();
            }

            return (version, releaseNote, downloadUrl, cnbDownloadUrl, sha256, manifestUrl, manifestSha256);
        }

        // Mirror酱在 HTTP 403 / 404 等状态下也会返回 JSON 错误体（code=7001~7005 等），
        // 不能直接 GetStringAsync，必须先 GetAsync 再 ReadAsStringAsync。
        public async Task<MirrorChyanResponse> CheckMirrorAsync(string cdk)
        {
            string url = string.Format(MirrorApiUrl, Uri.EscapeDataString(cdk));
            try
            {
                using var resp = await _httpClient.GetAsync(url);
                string body = await resp.Content.ReadAsStringAsync();

                MirrorChyanResponse? parsed;
                try
                {
                    parsed = JsonSerializer.Deserialize<MirrorChyanResponse>(body,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                catch (JsonException)
                {
                    throw new Exception($"Mirror酱 返回数据无法解析 (HTTP {(int)resp.StatusCode})。");
                }

                return parsed ?? throw new Exception("Mirror酱 返回空数据。");
            }
            catch (TaskCanceledException)
            {
                throw new TimeoutException("连接 Mirror酱 服务器超时，请检查网络连接。");
            }
        }

        public bool TryLaunchUpdater(string baseArgs, out string? error)
        {
            error = null;
            if (!File.Exists(UpdaterExePath))
            {
                error = "更新程序不存在，请重新下载完整安装包。";
                return false;
            }

            // 只有发布构建（CI 注入了 UpdaterSha256）才做更新器哈希校验；本地开发构建跳过
            string? pinned = GetPinnedUpdaterHash();
            if (pinned is not null)
            {
                try
                {
                    using var sha = SHA256.Create();
                    using var fs = File.OpenRead(UpdaterExePath);
                    string actual = Convert.ToHexString(sha.ComputeHash(fs));
                    if (!string.Equals(actual, pinned, StringComparison.OrdinalIgnoreCase))
                    {
                        error = "更新程序校验失败，请重新下载完整安装包。";
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    error = $"无法校验更新程序：{ex.Message}";
                    return false;
                }
            }
            else
            {
                _log.LogDebug("[UPDATE] 本地开发构建未注入 UpdaterSha256，跳过更新器哈希校验。");
            }

            string fullArgs = $"{baseArgs} --restart-from-pid={Environment.ProcessId}";
            try
            {
                var psi = new ProcessStartInfo(UpdaterExePath, fullArgs)
                {
                    UseShellExecute = false,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                using var proc = Process.Start(psi);
                if (proc == null || proc.HasExited)
                {
                    error = "更新程序启动失败！";
                    return false;
                }
                _log.LogInfo("[UPDATE] 已启动更新器");
                _log.LogDebug($"[UPDATE] 更新器参数：{baseArgs}");
                return true;
            }
            catch (Exception ex)
            {
                error = $"启动更新程序失败：{ex.Message}";
                return false;
            }
        }
    }
}