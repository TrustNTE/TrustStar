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
    /// 自动更新服务（固定引导器模型，参考 TrustNTE）：
    /// 主程序只负责检查 notice.json 并用 HMAC 签名令牌唤起同目录的 StarTrustDPS.update.exe，由更新器整包替换主程序。
    /// 更新器是稳定引导器，永不自我更新（版本固定 0.0.10）：CI 构建期先编更新器、算哈希，
    /// 再通过 -p:UpdaterSha256 注入主程序程序集元数据；发布版主程序启动更新器前强制校验其 SHA256（fail-closed）。
    /// 本地开发构建没有注入该元数据（GetPinnedUpdaterHash 返回 null），跳过校验便于调试。
    /// </summary>
    public sealed class UpdateService : IUpdateService
    {
        private const string UpdaterExeName = "StarTrustDPS.update.exe";
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

        private readonly ILogService _log;
        private readonly IConfigService _config;

        public string CurrentMainVersion { get; }
        public string UpdaterExePath { get; }

        public UpdateService(ILogService log, IConfigService config)
        {
            _log = log;
            _config = config;
            CurrentMainVersion = ReadVersion(typeof(UpdateService).Assembly.GetName().Version);
            UpdaterExePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, UpdaterExeName);
        }

        private static string ReadVersion(Version? v) => v == null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";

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

        /// <summary>读取 CI 构建期注入的更新器 SHA256；本地开发构建没有该特性，返回 null 表示跳过校验。</summary>
        private static string? GetPinnedUpdaterHash()
        {
            var attr = typeof(UpdateService).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "UpdaterSha256");
            return string.IsNullOrWhiteSpace(attr?.Value) ? null : attr!.Value;
        }

        public async Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default)
        {
            string feedUrl = _config.Current.UpdateFeedUrl;
            var baseResult = new UpdateCheckResult { CurrentMainVersion = CurrentMainVersion };

            try
            {
                if (!Uri.TryCreate(feedUrl, UriKind.Absolute, out _))
                    return new UpdateCheckResult
                    {
                        Success = false, Error = "更新地址无效，请在设置中填写 notice.json 地址。",
                        CurrentMainVersion = CurrentMainVersion
                    };

                _log.LogInfo($"[UPDATE] 检查更新：{feedUrl}");
                using var resp = await Http.GetAsync(feedUrl, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    string err = $"更新服务器返回 HTTP {(int)resp.StatusCode}";
                    _log.LogWarning($"[UPDATE] {err}");
                    return new UpdateCheckResult
                    {
                        Success = false, Error = err, CurrentMainVersion = CurrentMainVersion
                    };
                }

                string json = await resp.Content.ReadAsStringAsync(ct);
                var manifest = NoticeManifest.Parse(json);
                if (manifest == null || string.IsNullOrWhiteSpace(manifest.Version))
                    return new UpdateCheckResult
                    {
                        Success = false, Error = "更新清单格式错误。", CurrentMainVersion = CurrentMainVersion
                    };

                string mainUrl = manifest.MainDownloadUrl ?? string.Empty;
                string mainSha = manifest.MainSha256 ?? string.Empty;
                bool mainValid = UpdateToken.IsAllowedUrl(mainUrl) && UpdateToken.IsValidSha256(mainSha);
                bool hasMain = mainValid && IsNewer(manifest.Version, CurrentMainVersion);

                _log.LogInfo($"[UPDATE] 主程序：{CurrentMainVersion} → {manifest.Version}（{(hasMain ? "可更新" : "已是最新")}）");

                return new UpdateCheckResult
                {
                    Success = true,
                    CurrentMainVersion = CurrentMainVersion,
                    LatestMainVersion = manifest.Version,
                    MainDownloadUrl = mainUrl,
                    MainSha256 = mainSha,
                    ReleaseNote = manifest.ReleaseNote ?? string.Empty,
                    HasMainUpdate = hasMain
                };
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[UPDATE] 检查更新失败：{ex.Message}");
                return new UpdateCheckResult
                {
                    Success = false, Error = ex.Message, CurrentMainVersion = CurrentMainVersion
                };
            }
        }

        public Task LaunchMainUpdaterAsync(UpdateCheckResult result, CancellationToken ct = default)
        {
            if (!result.HasMainUpdate || string.IsNullOrWhiteSpace(result.MainDownloadUrl))
                throw new InvalidOperationException("没有可用的主程序更新。");
            if (!File.Exists(UpdaterExePath))
                throw new FileNotFoundException("更新程序不存在，请重新下载完整安装包。", UpdaterExePath);

            // 只有发布构建（CI 注入了 UpdaterSha256）才做更新器哈希校验，失败即拒绝启动（fail-closed）。
            string? pinned = GetPinnedUpdaterHash();
            if (pinned != null)
            {
                try
                {
                    using var fs = File.OpenRead(UpdaterExePath);
                    string actual = Convert.ToHexString(SHA256.HashData(fs));
                    if (!string.Equals(actual, pinned, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("更新程序校验失败，请重新下载完整安装包。");
                }
                catch (InvalidOperationException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"无法校验更新程序：{ex.Message}", ex);
                }
            }
            else
            {
                _log.LogInfo("[UPDATE] 本地开发构建未注入 UpdaterSha256，跳过更新器哈希校验。");
            }

            string token = UpdateToken.Create(
                result.LatestMainVersion ?? string.Empty,
                result.MainDownloadUrl!,
                result.MainSha256!,
                TimeSpan.FromMinutes(30));

            string args = $"--manifest={token} --restart-from-pid={Environment.ProcessId}";
            _log.LogInfo($"[UPDATE] 启动更新器更新主程序：{result.CurrentMainVersion} → {result.LatestMainVersion}");
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = UpdaterExePath,
                    Arguments = args,
                    UseShellExecute = false,
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
                };
                using var proc = Process.Start(psi);
                if (proc == null || proc.HasExited)
                    throw new InvalidOperationException("更新程序启动失败！");
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"启动更新程序失败：{ex.Message}", ex);
            }
            return Task.CompletedTask;
        }
    }
}