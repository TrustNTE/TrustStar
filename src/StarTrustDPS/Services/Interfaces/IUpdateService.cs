using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IUpdateService
    {
        string CurrentMainVersion { get; }
        string UpdaterExePath { get; }

        /// <summary>拉取远端更新清单并比对版本（支持灰度、增量清单字段、忽略版本）。</summary>
        Task<UpdateCheckResult> CheckUpdateAsync(UpdateOption option);

        /// <summary>查询 Mirror酱 CDK 对应的最新安装包。</summary>
        Task<MirrorChyanResponse> CheckMirrorAsync(string cdk);

        /// <summary>校验并启动固定引导器更新器；成功返回 true，否则 error 给出原因。</summary>
        bool TryLaunchUpdater(string baseArgs, out string? error);
    }
}