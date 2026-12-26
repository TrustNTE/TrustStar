using StarTrustDPS.Models.DungeonMonitor;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 副本监控语音播报（豆包音色）：
    /// 1) 优先播放该副本自己的语音目录 Assets\Data\DungeonMonitor\Dungeons\&lt;副本名&gt;\voice 下与 ClipKey 同名的音频（wav/mp3/m4a/wma，WPF MediaPlayer 播放），找不到再退到旧版平铺 voice 目录；
    /// 2) 素材缺失且开启兜底时，用系统 TTS 朗读 Text；
    /// 3) 单工作线程顺序播报，避免多条播报叠音；队列积压过多时丢弃最旧的请求。
    /// </summary>
    public interface IDungeonMonitorVoiceService
    {
        bool IsEnabled { get; set; }
        bool IsTtsFallbackEnabled { get; set; }
        string VoiceDirectory { get; }

        /// <summary>播报来源描述（如「豆包音色 skill_6600408.wav」「系统 TTS」），供页面显示最近播报。</summary>
        event Action<string>? CuePlayed;

        /// <summary>请求播报（线程安全，任意线程可调用）。</summary>
        void Enqueue(DungeonMonitorVoiceCue cue);

        /// <summary>清空队列并停止当前播放。</summary>
        void StopAll();
    }
}