using System;
using TrustStar.Models.PlayerState;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation
{
    /// <summary>一次玩家朝向读数：朝向角（度，0 = 正北/地图上方，顺时针增大）、置信度（0..1）、时间戳。</summary>
    public sealed record PlayerHeading(double HeadingDegrees, double Confidence, DateTime Timestamp);

    /// <summary>玩家朝向服务契约：根据角色坐标与朝向前点计算朝向，供录制回放与地图追踪页使用。</summary>
    public interface IPlayerHeadingService
    {
        /// <summary>朝向更新（仅计算出有效朝向时触发，可能来自抓包线程）。</summary>
        event Action<PlayerHeading>? HeadingChanged;

        /// <summary>状态文本变化。</summary>
        event Action<string>? StatusChanged;

        /// <summary>是否正在监听玩家朝向。</summary>
        bool IsRunning { get; }

        /// <summary>最近一次有效朝向；尚未取得时为 null。</summary>
        PlayerHeading? Latest { get; }

        /// <summary>开始监听（幂等）。</summary>
        void Start();

        /// <summary>停止监听（幂等）。</summary>
        void Stop();
    }

    /// <summary>
    /// 玩家朝向服务：订阅玩家状态快照，用坐标与前向点在同一水平面的夹角计算朝向角。
    /// 朝向角 0° 指向 -Z（地图正北），90° 指向 +X（地图正东）。
    /// </summary>
    public sealed class PlayerHeadingService : IPlayerHeadingService
    {
        private readonly IPlayerStateService _playerState;
        private readonly ILogService _log;
        private readonly object _sync = new();
        private bool _listening;
        private PlayerHeading? _latest;

        public PlayerHeadingService(IPlayerStateService playerState, ILogService log)
        {
            _playerState = playerState;
            _log = log;
        }

        public event Action<PlayerHeading>? HeadingChanged;
        public event Action<string>? StatusChanged;

        public bool IsRunning { get { lock (_sync) return _listening; } }
        public PlayerHeading? Latest => _latest;

        public void Start()
        {
            lock (_sync)
            {
                if (_listening) return;
                _listening = true;
            }
            _playerState.StateChanged += OnStateChanged;
            RaiseStatus("等待玩家朝向数据…");
            var current = _playerState.Current;
            if (current.HasForward) OnStateChanged(current);
        }

        public void Stop()
        {
            lock (_sync)
            {
                if (!_listening) return;
                _listening = false;
            }
            _playerState.StateChanged -= OnStateChanged;
            _latest = null;
            RaiseStatus("已停止");
        }

        private void OnStateChanged(PlayerStateSnapshot snapshot)
        {
            if (!snapshot.HasPosition || !snapshot.HasForward) return;
            double dx = snapshot.ForwardX - snapshot.X;
            double dz = snapshot.ForwardZ - snapshot.Z;
            if (Math.Abs(dx) < 1e-6 && Math.Abs(dz) < 1e-6) return;

            double degrees = Math.Atan2(dx, -dz) * 180.0 / Math.PI;
            if (degrees < 0) degrees += 360.0;
            var heading = new PlayerHeading(degrees, 1.0, DateTime.Now);
            _latest = heading;
            RaiseStatus($"朝向 {degrees:F1}°");
            try { HeadingChanged?.Invoke(heading); } catch (Exception ex) { _log.LogDebug($"[朝向] 事件广播异常：{ex.Message}"); }
        }

        private void RaiseStatus(string text)
        {
            try { StatusChanged?.Invoke(text); } catch { }
        }
    }
}