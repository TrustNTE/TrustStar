using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 软弹弹问答语音播报：按判定结果播放「回答正确 / 回答错误」。
    /// 优先播放 Assets\Data\softball\voice\correct|wrong.(mp3|wav|m4a|wma) 语音文件；
    /// 语音文件缺失时可回退到 Windows 系统 TTS（SAPI）。后续拿到用户提供的语音后只需替换文件即可。
    /// </summary>
    public interface ISoftballQuizVoiceService : IDisposable
    {
        bool IsEnabled { get; set; }

        /// <summary>没有语音文件时是否用系统 TTS 兜底。</summary>
        bool IsTtsFallbackEnabled { get; set; }

        string VoiceDirectory { get; }

        /// <summary>实际使用的音源说明（例如「语音文件 correct.mp3」「系统 TTS「回答正确」」）。</summary>
        event Action<string>? CuePlayed;

        void Play(SoftballQuizVoiceCue cue);

        void Stop();

        /// <summary>查询某个播报项当前会使用的音源说明（给页面展示/排查）。</summary>
        string DescribeCueSource(SoftballQuizVoiceCue cue);
    }
}