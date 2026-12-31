using OpenCvSharp;
using TrustStar.Models;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.MainInterface
{
    /// <summary>
    /// 截图引擎启动后的玩家信息日志：
    /// 1) 引擎运行期间每秒抓一帧判断主界面，确认在主界面后立即按当前已拿到的信息输出一次（缺的字段不写）；
    /// 2) 引擎运行期间订阅 IPlayerStateService.StateChanged，场景身份发生变化时按当前已拿到的信息输出一次。
    /// INFO 只写角色资料与场景名；UID、场景 ID、分线、SceneUuid 与坐标等细节只写 DEBUG。
    /// 每次截图引擎启动主界面输出一次，停止再启动重新计数；场景变化每次截图引擎运行期间都可输出。
    /// </summary>
    public sealed class MainInterfacePlayerInfoLogger : IDisposable
    {
        private const string LogPrefix = "[截图引擎]";
        private const int PollIntervalMs = 1000;

        private readonly ICaptureEngineService _capture;
        private readonly IMainInterfaceService _mainInterface;
        private readonly IDpsEngine _dps;
        private readonly IPlayerStateService _playerState;
        private readonly ILogService _log;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loopTask;
        private bool _reportedForRun;
        private string? _lastSceneKey;
        private bool _disposed;

        public MainInterfacePlayerInfoLogger(
            ICaptureEngineService capture,
            IMainInterfaceService mainInterface,
            IDpsEngine dps,
            IPlayerStateService playerState,
            ILogService log)
        {
            _capture = capture;
            _mainInterface = mainInterface;
            _dps = dps;
            _playerState = playerState;
            _log = log;
            _lastSceneKey = BuildSceneKey(_playerState.GetCurrent());

            _capture.StateChanged += OnCaptureStateChanged;
            _playerState.StateChanged += OnPlayerStateChanged;
            _loopTask = Task.Run(() => PollLoopAsync(_cts.Token));
        }

        private void OnCaptureStateChanged()
        {
            bool running = _capture.IsRunning;
            lock (_gate)
            {
                if (running)
                {
                    // 每次截图引擎启动都重新获得一次主界面输出机会；场景变化以启动时的场景为基线
                    _reportedForRun = false;
                    _lastSceneKey = BuildSceneKey(_playerState.GetCurrent());
                }
                else
                {
                    _lastSceneKey = null;
                }
            }
        }

        private void OnPlayerStateChanged(PlayerStateSnapshot state)
        {
            if (!_capture.IsRunning || !state.HasSceneInfo) return;

            string? key = BuildSceneKey(state);
            if (key == null) return;

            bool changed = false;
            lock (_gate)
            {
                if (_lastSceneKey == null)
                {
                    // 启动时场景未知，之后第一次拿到场景信息也输出一次
                    _lastSceneKey = key;
                    changed = true;
                }
                else if (!string.Equals(_lastSceneKey, key, StringComparison.Ordinal))
                {
                    _lastSceneKey = key;
                    changed = true;
                }
            }

            if (changed)
            {
                PlayerIdentitySnapshot? identity = _dps.GetCurrentPlayerIdentity();
                LogPlayerInfo("场景变化", identity, state);
            }
        }

        private static string? BuildSceneKey(PlayerStateSnapshot state)
        {
            if (!state.HasSceneInfo) return null;
            // 以场景表 ID 为场景身份；忽略分线/实例 UUID 补充字段的先后到达，避免同一次切图重复打印
            if (state.SceneId > 0) return $"id:{state.SceneId}";
            string name = state.SceneName?.Trim() ?? string.Empty;
            if (name.Length == 0 || name == "未知场景") return null;
            return $"name:{name}";
        }

        private async Task PollLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { PollOnce(); }
                catch (Exception ex) { _log.LogDebug($"{LogPrefix} 主界面玩家信息检测异常：{ex.Message}"); }

                try { await Task.Delay(PollIntervalMs, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }

        private void PollOnce()
        {
            if (!_capture.IsRunning) return;

            lock (_gate)
            {
                if (_reportedForRun) return;
            }

            using Mat? frame = _capture.CaptureOneFrame();
            if (frame == null || frame.Empty()) return;

            if (!_mainInterface.IsMainInterface(frame)) return;

            lock (_gate)
            {
                if (_reportedForRun) return;
                _reportedForRun = true;
            }

            // 拿到哪些信息就打印哪些信息，不再等待角色资料/坐标齐全
            PlayerIdentitySnapshot? identity = _dps.GetCurrentPlayerIdentity();
            PlayerStateSnapshot state = _playerState.GetCurrent();
            LogPlayerInfo("已在主界面", identity, state);
        }

        private void LogPlayerInfo(string action, PlayerIdentitySnapshot? identity, PlayerStateSnapshot state)
        {
            string available = BuildAvailablePlayerInfo(identity, state);
            if (available.Length > 0)
                _log.LogInfo($"{LogPrefix} {action}，玩家信息：{available}");
            else
                _log.LogInfo($"{LogPrefix} {action}");

            string name = string.IsNullOrWhiteSpace(identity?.Name) ? "未识别" : identity!.Name!.Trim();
            string profession = string.IsNullOrWhiteSpace(identity?.ProfessionName) ? "未识别" : identity!.ProfessionName!.Trim();
            string school = string.IsNullOrWhiteSpace(identity?.SchoolName) ? "未识别" : identity!.SchoolName!.Trim();
            string scene = state.HasSceneInfo ? state.DisplayLocation : "未知场景";
            string position = state.HasPosition
                ? $"X={state.X:F2} Y={state.Y:F2} Z={state.Z:F2}"
                : "坐标未知";

            _log.LogDebug($"{LogPrefix} 玩家信息详情（{action}）：UID={identity?.Uid ?? state.PlayerUid} | 名字={name} | 职业={profession}（ID={identity?.ProfessionId ?? 0}） | 流派={school}（ID={identity?.SchoolId ?? 0}，阶段ID={identity?.StageCfgId ?? 0}，推断={identity?.SchoolInferred ?? false}） | 当前场景={scene}（场景ID={state.SceneId}，分线={state.Channel}，SceneUuid={state.SceneUuid}） | 当前坐标 {position}");
        }

        private static string BuildAvailablePlayerInfo(PlayerIdentitySnapshot? identity, PlayerStateSnapshot state)
        {
            var parts = new List<string>(4);
            if (identity != null)
            {
                if (!string.IsNullOrWhiteSpace(identity.Name)) parts.Add($"名字={identity.Name!.Trim()}");
                if (!string.IsNullOrWhiteSpace(identity.ProfessionName)) parts.Add($"职业={identity.ProfessionName!.Trim()}");
                if (!string.IsNullOrWhiteSpace(identity.SchoolName)) parts.Add($"流派={identity.SchoolName!.Trim()}");
            }
            if (state.HasSceneInfo && !string.IsNullOrWhiteSpace(state.DisplayLocation))
                parts.Add($"当前场景={state.DisplayLocation}");
            return string.Join("，", parts);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _capture.StateChanged -= OnCaptureStateChanged;
            _playerState.StateChanged -= OnPlayerStateChanged;
            try { _cts.Cancel(); } catch { }
            try { _loopTask.Wait(1000); } catch { }
            _cts.Dispose();
        }
    }
}