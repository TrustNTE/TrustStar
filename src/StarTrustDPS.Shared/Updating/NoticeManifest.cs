using System.Text.Json;
using System.Text.Json.Serialization;

namespace StarTrustDPS.Shared.Updating
{
    /// <summary>
    /// 远端更新清单（notice.json）。主程序与更新器共用：
    /// version / download_url_template / sha256 描述主程序更新，
    /// updater 节点描述更新器自身的更新（主程序据此更新更新器）。
    /// </summary>
    public sealed class NoticeManifest
    {
        [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
        [JsonPropertyName("release_note")] public string ReleaseNote { get; set; } = string.Empty;
        [JsonPropertyName("download_url_template")] public string? DownloadUrlTemplate { get; set; }
        [JsonPropertyName("sha256")] public Dictionary<string, string>? Sha256 { get; set; }
        [JsonPropertyName("updater")] public UpdaterChannel? Updater { get; set; }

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

    public sealed class UpdaterChannel
    {
        [JsonPropertyName("version")] public string Version { get; set; } = string.Empty;
        [JsonPropertyName("download_url")] public string? DownloadUrl { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
        [JsonPropertyName("mandatory")] public bool Mandatory { get; set; }
    }
}