using System.IO;
using System.Media;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 任务追踪语音播报：播放随程序分发的豆包音色 WAV（quest_unreachable.wav）。
    /// 文件位于 Assets\Data\AdventureIndex\QuestTracking\Voice\，由 csproj 的 Assets\Data\**\* 规则复制到输出目录。
    /// 播放放在后台线程（SoundPlayer.Load + PlaySync），不占用 UI 线程；素材缺失或播放失败写 WARNING/DEBUG。
    /// </summary>
    public sealed class QuestTrackingVoiceService : IQuestTrackingVoiceService
    {
        private const string LogPrefix = "[任务追踪]";
        private static readonly string UnreachableVoicePath = Path.Combine(
            AppContext.BaseDirectory, "Assets", "Data", "AdventureIndex", "QuestTracking", "Voice", "quest_unreachable.wav");

        private readonly ILogService _log;

        public QuestTrackingVoiceService(ILogService log)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task PlayUnreachableReminderAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(UnreachableVoicePath))
            {
                _log.LogWarning($"{LogPrefix} 无法到达语音素材缺失：{UnreachableVoicePath}");
                return;
            }

            try
            {
                await Task.Run(() =>
                {
                    using var player = new SoundPlayer(UnreachableVoicePath);
                    player.Load();
                    player.PlaySync();
                }, cancellationToken).ConfigureAwait(false);
                _log.LogDebug($"{LogPrefix} 已播放豆包音色语音提醒：该任务无法自动到达，请手动前往");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
            {
                _log.LogWarning($"{LogPrefix} 播放无法到达语音失败：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"{LogPrefix} 播放无法到达语音异常堆栈：{ex}");
            }
        }
    }
}
