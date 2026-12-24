using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IUpdateService
    {
        string CurrentMainVersion { get; }
        string? CurrentUpdaterVersion { get; }
        string UpdaterExePath { get; }

        /// <summary>拉取 notice.json 并比对主程序 / 更新器版本。</summary>
        Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default);

        /// <summary>主程序更新：用签名令牌启动更新器去替换主程序文件（更新器更新主程序）。</summary>
        Task LaunchMainUpdaterAsync(UpdateCheckResult result, CancellationToken ct = default);

        /// <summary>更新器更新：主程序直接下载新版更新器可执行文件并原子替换（主程序更新更新器）。</summary>
        Task UpdateUpdaterAsync(UpdateCheckResult result, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default);
    }
}