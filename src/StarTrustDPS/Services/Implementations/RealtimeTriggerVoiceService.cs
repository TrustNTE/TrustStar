using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>实时触发语音：固定播报优先播放随程序分发的预生成 WAV，未命中时回退到系统 SAPI 朗读。</summary>
    public sealed class RealtimeTriggerVoiceService : IRealtimeTriggerVoiceService
    {
        private const string OutOfRangeVoiceFile = "unstable_space_out_of_range.wav";
        private readonly ILogService _log;
        private int _busy;

        public RealtimeTriggerVoiceService(ILogService log)
        {
            _log = log;
        }

        public void Speak(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return;

            _ = Task.Run(() =>
            {
                try
                {
                    if (text.Contains("不在不稳定空间坐标范围内", StringComparison.Ordinal) && TryPlayOutOfRangeVoice())
                        return;

                    SpeakWithSapi(text);
                }
                catch (Exception ex)
                {
                    _log.LogDebug($"[实时触发] 语音播报失败：{ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }
            });
        }

        private bool TryPlayOutOfRangeVoice()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "RealtimeTriggers", "Voice", OutOfRangeVoiceFile);
            if (!File.Exists(path)) return false;

            using var player = new SoundPlayer(path);
            player.Load();
            player.PlaySync();
            return true;
        }

        private void SpeakWithSapi(string text)
        {
            var voiceType = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (voiceType == null) return;
            object voice = Activator.CreateInstance(voiceType)!;
            try
            {
                voiceType.InvokeMember("Speak", BindingFlags.InvokeMethod, null, voice, new object[] { text, 0 });
            }
            finally
            {
                if (Marshal.IsComObject(voice)) Marshal.FinalReleaseComObject(voice);
            }
        }
    }
}