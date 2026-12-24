using System.Text.Json;
using System.Text.Json.Serialization;

namespace StarTrustDPS.Shared.Updating
{
    /// <summary>
    /// 远端更新清单（notice.json）。主程序与更新器共用：
    /// version / download_url_template / sha256 描述主程序整包更新。
    /// 更新器是固定不变的稳定引导器（永不自我更新），因此清单没有 updater 节点。
    /// </summary>
    public sealed class NoticeManifest
    {
        [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
        [JsonPropertyName("release_note")] public string ReleaseNote { get; set; } = string.Empty;
        [JsonPropertyName("download_url_template")] public string? DownloadUrlTemplate { get; set; }
        [JsonPropertyName("sha256")] public Dictionary<string, string>? Sha256 { get; set; }

        [JsonIgnore]
        public string? MainDownloadUrl => DownloadUrlTemplate?.Replace("{version}", Version);

        [JsonIgnore]
        public string? MainSha256 =>
            Sha256 != null && Sha256.TryGetValue(Version, out var s) ? s : null;

        public static NoticeManifest? Parse(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<NoticeManifest>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch
            {
                return null;
            }
        }
    }
}