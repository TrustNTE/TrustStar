using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 问答语音播报实现：
    /// 1) 优先播放 voice 目录下 correct/wrong 语音文件（WPF MediaPlayer，支持 mp3/wav/m4a/wma，在 UI 线程播放）；
    /// 2) 文件缺失且开启兜底时，后台线程调用 SAPI.SpVoice 同步朗读（不阻塞 UI / 抓包线程）。
    /// </summary>
    public sealed class SoftballQuizVoiceService : ISoftballQuizVoiceService
    {
        private static readonly string[] SupportedExtensions = { ".mp3", ".wav", ".m4a", ".wma" };

        private readonly ILogService _log;
        private readonly object _playerGate = new();
        private MediaPlayer? _player;
        private int _ttsBusy;
        private bool _disposed;

        public SoftballQuizVoiceService(IConfigService config, ILogService log)
        {
            _log = log;
            IsEnabled = config.Current.SoftballQuizVoiceEnabled;
            IsTtsFallbackEnabled = config.Current.SoftballQuizVoiceTtsFallback;
            VoiceDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", "softball", "voice");
        }

        public bool IsEnabled { get; set; }
        public bool IsTtsFallbackEnabled { get; set; }
        public string VoiceDirectory { get; }

        public event Action<string>? CuePlayed;

        public void Play(SoftballQuizVoiceCue cue)
        {
            if (_disposed || !IsEnabled) return;

            string key = cue == SoftballQuizVoiceCue.Correct ? "correct" : "wrong";
            string fallbackText = cue == SoftballQuizVoiceCue.Correct ? "回答正确" : "回答错误";

            string? file = FindCueFile(key);
            if (file != null)
            {
                PlayFile(file);
                CuePlayed?.Invoke($"语音文件 {Path.GetFileName(file)}");
                return;
            }

            if (IsTtsFallbackEnabled)
            {
                PlayTts(fallbackText);
                return;
            }

            _log.LogDebug($"[QUIZ-VOICE] 未找到 {key} 语音文件且已关闭 TTS 兜底，跳过播报");
        }

        public void Stop()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                try { _player?.Stop(); } catch { }
            }));
        }

        public string DescribeCueSource(SoftballQuizVoiceCue cue)
        {
            string key = cue == SoftballQuizVoiceCue.Correct ? "correct" : "wrong";
            string fallbackText = cue == SoftballQuizVoiceCue.Correct ? "回答正确" : "回答错误";
            string? file = FindCueFile(key);
            if (file != null) return $"语音文件 {Path.GetFileName(file)}";
            return IsTtsFallbackEnabled ? $"系统 TTS「{fallbackText}」" : "未找到语音文件（已关闭 TTS 兜底）";
        }

        private string? FindCueFile(string key)
        {
            try
            {
                foreach (var ext in SupportedExtensions)
                {
                    string path = Path.Combine(VoiceDirectory, key + ext);
                    if (File.Exists(path)) return path;
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[QUIZ-VOICE] 查找语音文件失败：{ex.Message}");
            }
            return null;
        }

        private void PlayFile(string filePath)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    lock (_playerGate)
                    {
                        if (_player == null)
                        {
                            _player = new MediaPlayer();
                            _player.MediaFailed += (_, args) =>
                                _log.LogWarning($"[QUIZ-VOICE] 语音文件播放失败：{args.ErrorException?.Message}");
                        }
                        _player.Stop();
                        _player.Open(new Uri(filePath, UriKind.Absolute));
                        _player.Volume = 1.0;
                        _player.Play();
                    }
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[QUIZ-VOICE] 播放语音文件失败：{ex.Message}");
                }
            }));
        }

        private void PlayTts(string text)
        {
            // 同一时间只保留一段 TTS，避免「正确→错误」快速切换时叠音
            if (Interlocked.CompareExchange(ref _ttsBusy, 1, 0) != 0) return;

            CuePlayed?.Invoke($"系统 TTS「{text}」");
            _ = Task.Run(() =>
            {
                try
                {
                    // 走 COM 晚期绑定（SAPI.SpVoice），不额外引入 System.Speech 依赖；
                    // 同步朗读放在后台线程，不阻塞 UI / 抓包线程。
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
                catch (Exception ex)
                {
                    _log.LogDebug($"[QUIZ-VOICE] 系统 TTS 播报失败：{ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _ttsBusy, 0);
                }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                lock (_playerGate)
                {
                    try { _player?.Stop(); _player?.Close(); } catch { }
                    _player = null;
                }
            }));
        }
    }
}