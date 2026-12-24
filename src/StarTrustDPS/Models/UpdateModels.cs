namespace StarTrustDPS.Models
{
    public sealed class UpdateCheckResult
    {
        public bool Success { get; init; }
        public string Error { get; init; } = string.Empty;

        public string CurrentMainVersion { get; init; } = string.Empty;

        public string? LatestMainVersion { get; init; }
        public string? MainDownloadUrl { get; init; }
        public string? MainSha256 { get; init; }
        public string ReleaseNote { get; init; } = string.Empty;

        public bool HasMainUpdate { get; init; }

        public bool HasAnyUpdate => HasMainUpdate;
    }
}