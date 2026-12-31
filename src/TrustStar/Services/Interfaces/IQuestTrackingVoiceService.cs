using System.Threading;
using System.Threading.Tasks;

namespace TrustStar.Services.Interfaces
{
    /// <summary>任务追踪语音服务：长按 V 连续 2 次无法到达任务目标时用豆包音色语音提醒手动前往。</summary>
    public interface IQuestTrackingVoiceService
    {
        /// <summary>播放“该任务无法自动到达，请手动前往”的豆包音色 WAV；不阻塞 UI 线程。</summary>
        Task PlayUnreachableReminderAsync(CancellationToken cancellationToken = default);
    }
}
