using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TrustStar.Models.Automation;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation
{
    /// <summary>
    /// 定位服务：把玩家状态快照中的世界坐标转换为定位样本并发布。
    /// 数据链路：抓包（玩家状态服务）→ 世界坐标（米 → 厘米）→ PositionChanged。
    /// 无地图数据，MapPx/MapPy 恒为 0。
    /// </summary>
    public sealed class PlayerPositionService : IPositionService
    {
        private readonly IPlayerStateService _playerState;
        private readonly IDpsEngine _dps;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly object _sync = new();
        private readonly HashSet<string> _leases = new();
        private PositionSample? _latest;
        private int _frameCount;
        private bool _startedByService;

        public PlayerPositionService(IPlayerStateService playerState, IDpsEngine dps, IConfigService config, ILogService log)
        {
            _playerState = playerState;
            _dps = dps;
            _config = config;
            _log = log;
            _playerState.StateChanged += OnStateChanged;
        }

        public event Action<PositionSample>? PositionChanged;
        public event Action<string>? StatusChanged;

        public bool IsRunning => _dps.IsCapturing;
        public int FrameCount => Volatile.Read(ref _frameCount);
        public PositionSample? Latest => _latest;
        public string? DeviceName => _dps.IsCapturing ? _config.Current.SelectedDeviceName : null;
        public string ProfileText => "玩家状态坐标";

        private void OnStateChanged(PlayerStateSnapshot snapshot)
        {
            if (!snapshot.HasPosition) return;
            var sample = new PositionSample(
                snapshot.X * 100.0,
                snapshot.Z * 100.0,
                snapshot.Y * 100.0,
                0,
                0,
                0,
                snapshot.DisplayLocation,
                snapshot.UpdatedAt.LocalDateTime,
                snapshot.SceneId.ToString(CultureInfo.InvariantCulture));
            _latest = sample;
            Interlocked.Increment(ref _frameCount);
            try { PositionChanged?.Invoke(sample); } catch (Exception ex) { _log.LogDebug($"[定位] 事件广播异常：{ex.Message}"); }
        }

        public void Start()
        {
            if (_dps.IsCapturing) return;
            var devices = _dps.GetDevices();
            if (devices.Count == 0)
                throw new InvalidOperationException("未找到可用网卡，请确认已安装 Npcap 并以管理员身份运行。");
            var device = devices.FirstOrDefault(d => d.Name == _config.Current.SelectedDeviceName) ?? devices[0];
            _dps.Start(device.Name);
            _startedByService = true;
            _config.Current.SelectedDeviceName = device.Name;
            _config.Save();
            RaiseStatus($"抓包中：{device.Description}");
        }

        public void Stop()
        {
            if (!_startedByService) return;
            _startedByService = false;
            try { _dps.Stop(); } catch (Exception ex) { _log.LogWarning($"[定位] 停止抓包失败：{ex.Message}"); }
            _latest = null;
            RaiseStatus("未抓包");
        }

        public void Acquire(string owner)
        {
            lock (_sync) { _leases.Add(owner); }
            try { Start(); }
            catch (Exception ex)
            {
                _log.LogWarning($"[定位] 启动抓包失败：{ex.Message}");
            }
        }

        public void Release(string owner)
        {
            bool empty;
            lock (_sync)
            {
                _leases.Remove(owner);
                empty = _leases.Count == 0;
            }
            if (empty) Stop();
        }

        private void RaiseStatus(string text)
        {
            try { StatusChanged?.Invoke(text); } catch { }
        }
    }
}