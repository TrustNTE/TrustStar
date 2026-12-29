using System.Text.Json.Serialization;

namespace TrustStar.Models
{
    public enum UpdateTrigger
    {
        Auto,
        Manual
    }

    public enum UpdateChannel
    {
        Stable,
        Alpha
    }

    public sealed class UpdateOption
    {
        public UpdateTrigger Trigger { get; set; } = UpdateTrigger.Auto;
        public UpdateChannel Channel { get; set; } = UpdateChannel.Stable;
    }

    /// <summary>检查更新后的结构化结果，供调用方决定如何展示。</summary>
    public sealed class UpdateCheckResult
    {
        public string RemoteVersion { get; init; } = string.Empty;
        public string CurrentVersion { get; init; } = string.Empty;
        public string ReleaseNote { get; init; } = string.Empty;
        public string? TencentUrl { get; init; }
        public string? DownloadUrl { get; init; }
        /// <summary>CNB 国内镜像下载地址（完整包 zip）。</summary>
        public string? CnbDownloadUrl { get; init; }
        public string? Sha256 { get; init; }
        /// <summary>文件级增量清单地址（为空则回退整包下载）。</summary>
        public string? ManifestUrl { get; init; }
        public string? ManifestSha256 { get; init; }
        public UpdateOption Option { get; init; } = new();
        /// <summary>是否需要弹窗提示；false 表示已是最新或用户已忽略该版本。</summary>
        public bool NeedPrompt { get; init; }
        /// <summary>手动触发且无新版本时为 true，用于提示“已是最新版本”。</summary>
        public bool ShowUpToDateMessage { get; init; }
    }

    /// <summary>Mirror酱 /latest 接口响应外层。</summary>
    public class MirrorChyanResponse
    {
        [JsonPropertyName("code")] public int Code { get; set; }
        [JsonPropertyName("msg")] public string Msg { get; set; } = string.Empty;
        [JsonPropertyName("data")] public MirrorChyanData? Data { get; set; }
    }

    public class MirrorChyanData
    {
        [JsonPropertyName("version_name")] public string? VersionName { get; set; }
        [JsonPropertyName("release_note")] public string? ReleaseNote { get; set; }
        [JsonPropertyName("url")] public string? Url { get; set; }
        [JsonPropertyName("sha256")] public string? Sha256 { get; set; }
        [JsonPropertyName("filesize")] public long FileSize { get; set; }
        [JsonPropertyName("update_type")] public string? UpdateType { get; set; }
        [JsonPropertyName("channel")] public string? Channel { get; set; }
        [JsonPropertyName("os")] public string? Os { get; set; }
        [JsonPropertyName("arch")] public string? Arch { get; set; }
        [JsonPropertyName("custom_data")] public string? CustomData { get; set; }
        [JsonPropertyName("cdk_expired_time")] public long CdkExpiredTime { get; set; }
    }
}