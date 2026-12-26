using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using StarTrustDPS.Models.DungeonMonitor;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 副本监控语音播报：
    /// 1) 优先播放该副本自己的语音目录 Assets\Data\DungeonMonitor\Dungeons\&lt;副本名&gt;\voice 下与 ClipKey 同名的音频
    ///    （豆包音色素材，wav/mp3/m4a/wma，UI 线程 MediaPlayer 播放，等 MediaEnded 再播下一条）；找不到再退到旧版平铺 voice 目录；
    /// 2) 素材缺失且开启兜底时，后台线程调 SAPI.SpVoice 朗读 Text；
    /// 3) 单工作线程顺序播放，避免叠音；队列积压超过上限时丢最旧的请求。
    /// </summary>
    public sealed class DungeonMonitorVoiceService : IDungeonMonitorVoiceService, IDisposable
    {
        private static readonly string[] SupportedExtensions = { ".wav", ".mp3", ".m4a", ".wma" };
        private const int MaxQueuedCues = 6;
        private const int PlaybackTimeoutMs = 12000;

        private readonly ILogService _log;
        private readonly ConcurrentQueue<DungeonMonitorVoiceCue> _queue = new();
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _worker;
        private readonly object _playerGate = new();

        private MediaPlayer? _player;
        private TaskCompletionSource<bool>? _playCompletion;
        private bool _disposed;

        public bool IsEnabled { get; set; }
        public bool IsTtsFallbackEnabled { get; set; }
        public string VoiceDirectory { get; }

        public event Action<string>? CuePlayed;

        public DungeonMonitorVoiceService(IConfigService config, ILogService log)
        {
            _log = log;
            IsEnabled = config.Current.DungeonMonitorVoiceEnabled;
            IsTtsFallbackEnabled = config.Current.DungeonMonitorVoiceTtsFallback;
            VoiceDirectory = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", "DungeonMonitor", "voice");
            _worker = Task.Run(() => WorkerLoopAsync(_cts.Token));
        }

        public void Enqueue(DungeonMonitorVoiceCue cue)
        {
            if (_disposed || !IsEnabled || cue == null) return;
            while (_queue.Count >= MaxQueuedCues && _queue.TryDequeue(out _)) { }
            _queue.Enqueue(cue);
            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
        }

        public void StopAll()
        {
            while (_queue.TryDequeue(out _)) { }
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                try { _player?.Stop(); } catch { }
                var tcs = Interlocked.Exchange(ref _playCompletion, null);
                tcs?.TrySetResult(false);
            }));
        }

        private async Task WorkerLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { await _signal.WaitAsync(500, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }

                while (!token.IsCancellationRequested && _queue.TryDequeue(out var cue))
                {
                    try
                    {
                        await PlayOneAsync(cue, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        _log.LogDebug($"[DUNGEON-VOICE] 播报失败：{ex.Message}");
                    }
                }
            }
        }

        private async Task PlayOneAsync(DungeonMonitorVoiceCue cue, CancellationToken token)
        {
            if (!IsEnabled) return;

            string? file = FindClipFile(cue.ClipKey, cue.ProfileId);
            if (file != null)
            {
                _log.LogDebug($"[DUNGEON-VOICE] 豆包音色播报 {Path.GetFileName(file)}：{cue.Text}");
                CuePlayed?.Invoke($"豆包音色 {Path.GetFileName(file)}");
                await PlayFileAsync(file, token).ConfigureAwait(false);
                return;
            }

            if (!string.IsNullOrWhiteSpace(cue.Text) && IsTtsFallbackEnabled)
            {
                CuePlayed?.Invoke($"系统 TTS「{cue.Text}」");
                await SpeakTtsAsync(cue.Text).ConfigureAwait(false);
                return;
            }

            _log.LogDebug($"[DUNGEON-VOICE] 未找到语音素材 {cue.ClipKey} 且关闭了 TTS 兜底，跳过播报");
        }

        private string? FindClipFile(string? clipKey, string? profileId)
        {
            if (string.IsNullOrWhiteSpace(clipKey)) return null;
            try
            {
                // 只取文件名部分，避免素材键带出目录分隔符
                string key = Path.GetFileName(clipKey.Trim());
                var directories = new List<string>(2);
                // 先找副本自己的 voice 目录（Dungeons\<副本名>\voice），再兼容旧版平铺 voice 目录
                string? profileVoiceDir = DungeonProfileStore.GetVoiceDirectory(profileId);
                if (!string.IsNullOrWhiteSpace(profileVoiceDir)) directories.Add(profileVoiceDir);
                if (!directories.Contains(VoiceDirectory, StringComparer.OrdinalIgnoreCase)) directories.Add(VoiceDirectory);
                foreach (var dir in directories)
                {
                    foreach (var ext in SupportedExtensions)
                    {
                        string path = Path.Combine(dir, key + ext);
                        if (File.Exists(path)) return path;
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[DUNGEON-VOICE] 查找语音素材失败：{ex.Message}");
            }
            return null;
        }

        private async Task PlayFileAsync(string filePath, CancellationToken token)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted) return;

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            await dispatcher.InvokeAsync(() =>
            {
                try
                {
                    lock (_playerGate)
                    {
                        if (_disposed) { tcs.TrySetResult(false); return; }
                        EnsurePlayerLocked();
                        _player!.Stop();
                        _player.Open(new Uri(filePath, UriKind.Absolute));
                        _player.Volume = 1.0;
                        Interlocked.Exchange(ref _playCompletion, tcs);
                        _player.Play();
                    }
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[DUNGEON-VOICE] 播放语音文件失败：{ex.Message}");
                    tcs.TrySetResult(false);
                }
            });

            // MediaEnded 正常会先到；超时（或损坏文件不触发事件）时停掉当前播放继续下一条
            var timeout = Task.Delay(PlaybackTimeoutMs, token);
            await Task.WhenAny(tcs.Task, timeout).ConfigureAwait(false);
            Interlocked.CompareExchange(ref _playCompletion, null, tcs);
            if (!tcs.Task.IsCompleted)
            {
                try
                {
                    await dispatcher.InvokeAsync(() => { try { _player?.Stop(); } catch { } });
                }
                catch { }
            }
            token.ThrowIfCancellationRequested();
        }

        private void EnsurePlayerLocked()
        {
            if (_player != null) return;
            _player = new MediaPlayer();
            _player.MediaEnded += (_, _) =>
            {
                var tcs = Interlocked.Exchange(ref _playCompletion, null);
                tcs?.TrySetResult(true);
            };
            _player.MediaFailed += (_, args) =>
            {
                _log.LogWarning($"[DUNGEON-VOICE] 语音文件播放失败：{args.ErrorException?.Message}");
                var tcs = Interlocked.Exchange(ref _playCompletion, null);
                tcs?.TrySetResult(false);
            };
        }

        private Task SpeakTtsAsync(string text)
        {
            return Task.Run(() =>
            {
                try
                {
                    // COM 晚期绑定 SAPI.SpVoice，不额外引入 System.Speech 依赖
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
                    _log.LogDebug($"[DUNGEON-VOICE] 系统 TTS 播报失败：{ex.Message}");
                }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch { }
            while (_queue.TryDequeue(out _)) { }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted)
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    lock (_playerGate)
                    {
                        try { _player?.Stop(); _player?.Close(); } catch { }
                        _player = null;
                    }
                }));
            }
            _cts.Dispose();
            _signal.Dispose();
        }
    }
}