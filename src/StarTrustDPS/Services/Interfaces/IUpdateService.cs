using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IUpdateService
    {
        string CurrentMainVersion { get; }
        string UpdaterExePath { get; }

        /// <summary>拉取 notice.json 并比对主程序版本。</summary>
        Task<UpdateCheckResult> CheckAsync(CancellationToken ct = default);

        /// <summary>用签名令牌启动固定引导器更新器，整包替换主程序文件。</summary>
        Task LaunchMainUpdaterAsync(UpdateCheckResult result, CancellationToken ct = default);
    }
}