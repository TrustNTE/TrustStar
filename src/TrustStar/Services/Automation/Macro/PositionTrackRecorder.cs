using System;
using System.Collections.Generic;
using System.Diagnostics;
using TrustStar.Models.Automation;
using TrustStar.Models.Automation.Macro;

namespace TrustStar.Services.Automation.Macro
{
    /// <summary>
    /// 定位轨迹录制器：只订阅 IPositionService.PositionChanged，事件驱动、不去重、双时间戳。
    /// 与 MacroSession 完全独立（不装全局钩子），由 RecordPageViewModel 按录制模式编排启停。
    /// </summary>
    public sealed class PositionTrackRecorder : IDisposable
    {
        private readonly IPositionService? _positionService;
        private readonly IPlayerHeadingService? _headingService;
        private readonly Stopwatch _stopwatch = new();
        private readonly object _lock = new();
        private readonly List<PositionTrackPoint> _points = new();
        private bool _disposed;

        /// <summary>已采集轨迹点数（线程安全）。</summary>
        public int Count
        {
            get { lock (_lock) return _points.Count; }
        }

        public PositionTrackRecorder(IPositionService? positionService, IPlayerHeadingService? headingService = null)
        {
            _positionService = positionService;
            _headingService = headingService;
            _stopwatch.Start();
            // 种子：把录制开始瞬间的最新样本记为 0ms 起点
            if (positionService?.Latest is { } latest)
                Add(latest);
            if (positionService != null)
                positionService.PositionChanged += OnPositionChanged;
        }

        private void OnPositionChanged(PositionSample sample) => Add(sample);

        private void Add(PositionSample sample)
        {
            var point = new PositionTrackPoint
            {
                TimeMs = (int)_stopwatch.ElapsedMilliseconds,
                Position = PositionSnapshot.From(sample) ?? new PositionSnapshot()
            };
            var heading = _headingService?.Latest;
            if (heading != null)
            {
                point.HeadingDeg = heading.HeadingDegrees;
                point.HeadingConf = heading.Confidence;
                var ageMs = (DateTime.Now - heading.Timestamp).TotalMilliseconds;
                point.HeadingAgeMs = (long)Math.Max(0, ageMs);
            }
            lock (_lock) _points.Add(point);
        }

        /// <summary>取轨迹副本（保存用）。不清空，可重复调用。</summary>
        public List<PositionTrackPoint> Snapshot()
        {
            lock (_lock) return new List<PositionTrackPoint>(_points);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_positionService != null)
                _positionService.PositionChanged -= OnPositionChanged;
            _stopwatch.Stop();
        }
    }
}