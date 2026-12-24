namespace StarTrustDPS.Models
{
    public sealed class UpdateCheckResult
    {
        public bool Success { get; init; }
        public string Error { get; init; } = string.Empty;

        public string CurrentMainVersion { get; init; } = string.Empty;
        public string? CurrentUpdaterVersion { get; init; }

        public string? LatestMainVersion { get; init; }
        public string? MainDownloadUrl { get; init; }
        public string? MainSha256 { get; init; }
        public string ReleaseNote { get; init; } = string.Empty;

        public string? LatestUpdaterVersion { get; init; }
        public string? UpdaterDownloadUrl { get; init; }
        public string? UpdaterSha256 { get; init; }
        public bool UpdaterMandatory { get; init; }

        public bool HasMainUpdate { get; init; }
        public bool HasUpdaterUpdate { get; init; }

        public bool HasAnyUpdate => HasMainUpdate || HasUpdaterUpdate;
    }

    public sealed class UpdateProgress
    {
        public double Percent { get; init; }
        public string Message { get; init; } = string.Empty;
    }
}