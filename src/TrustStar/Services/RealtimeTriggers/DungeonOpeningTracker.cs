using TrustStar.Models;

namespace TrustStar.Services.RealtimeTriggers
{
    public enum DungeonOpeningDecisionKind
    {
        None = 0,
        ReadyLatched = 1,
        StartOpening = 2,
        Cancelled = 3
    }

    /// <summary>一次有效开场（读秒 + 开场两次通知都通过校验）。</summary>
    public sealed class DungeonOpeningSessionSpec
    {
        public long SceneId { get; init; }
        public long ReadySeconds { get; init; }
        public long PlaySeconds { get; init; }
        public double ReadyAtMs { get; init; }
        public double PlayAtMs { get; init; }
        public double GapMs { get; init; }
    }

    public sealed class DungeonOpeningDecision
    {
        public DungeonOpeningDecisionKind Kind { get; init; }
        public DungeonOpeningSessionSpec? Session { get; init; }
        public string Reason { get; init; } = string.Empty;
        public bool ReplacedReady { get; init; }

        public static readonly DungeonOpeningDecision None = new() { Kind = DungeonOpeningDecisionKind.None };
    }

    /// <summary>
    /// 副本流程事件校验器（纯逻辑，可单测）：
    /// 0x17 全量提供场景代次；0x18 增量不带场景，可独立完成读秒/开场校验（场景记 0）；
    /// READY（phase=2）必须有合法 ready_s，PLAY（phase=3）必须与 READY 在 3.5–6.5 秒内且 play_s-ready_s 为 4–6 秒；
    /// 按 (scene, play_s) 去重（保留最近 32 条）；phase=1/非法 phase/场景切换会取消当前读秒。
    /// </summary>
    public sealed class DungeonOpeningTracker
    {
        public const double MinReadyGapMs = 3500;
        public const double MaxReadyGapMs = 6500;
        public const int MinPlayMinusReadySeconds = 4;
        public const int MaxPlayMinusReadySeconds = 6;
        public const int RecentCapacity = 32;
        private const long MaxSecondsExclusive = 1L << 31;

        private readonly Queue<(long Scene, long Play)> _recent = new();
        private long? _sceneId;
        private long? _readySeconds;
        private double _readyAtMs;
        private double? _usedAtMs;
        private bool _waitingForPlay;

        /// <summary>当前已由 0x17 全量同步确认的场景 ID；还没收到全量同步时为 null。</summary>
        public long? SceneId => _sceneId;

        /// <summary>是否已收到读秒并等待开场。</summary>
        public bool HasPendingReady => _readySeconds.HasValue;

        /// <summary>本场已进入开场处理（含已失败），在调用 <see cref="MarkSessionEnded"/> 前忽略后续 READY。</summary>
        public bool HasUsedOpening => _usedAtMs.HasValue;

        /// <summary>场景重置（切场 / 抓包停清）：清空当前场次与读秒，保留最近开场去重记录。</summary>
        public DungeonOpeningDecision ResetAll()
        {
            bool hadState = _sceneId.HasValue || _readySeconds.HasValue || _usedAtMs.HasValue || _waitingForPlay;
            _sceneId = null;
            _readySeconds = null;
            _readyAtMs = 0;
            _usedAtMs = null;
            _waitingForPlay = false;
            return hadState
                ? new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = "切场或抓包状态重置" }
                : DungeonOpeningDecision.None;
        }

        /// <summary>一场开场处理结束（成功/失败/中止）后调用，允许同场景再次读秒。</summary>
        public void MarkSessionEnded()
        {
            _usedAtMs = null;
            _readySeconds = null;
            _readyAtMs = 0;
            _waitingForPlay = false;
        }

        /// <summary>消费一条副本流程事件，返回本次应执行的决策（在抓包线程调用，不得阻塞）。</summary>
        public DungeonOpeningDecision Accept(DungeonFlowEvent evt, double nowMs)
        {
            if (evt == null) throw new ArgumentNullException(nameof(evt));
            if (double.IsNaN(nowMs) || double.IsInfinity(nowMs)) throw new ArgumentOutOfRangeException(nameof(nowMs));

            switch (evt.Kind)
            {
                case DungeonFlowKind.SceneReset:
                case DungeonFlowKind.CaptureReset:
                    return ResetAll();
                case DungeonFlowKind.FullSync:
                    return AcceptFullSync(evt, nowMs);
                case DungeonFlowKind.Dirty:
                    return AcceptDirty(evt, nowMs);
                default:
                    return DungeonOpeningDecision.None;
            }
        }

        private DungeonOpeningDecision AcceptFullSync(DungeonFlowEvent evt, double nowMs)
        {
            if (evt.SceneId <= 0 || evt.SceneId >= MaxSecondsExclusive)
            {
                bool hadState = _sceneId.HasValue || _readySeconds.HasValue || _usedAtMs.HasValue || _waitingForPlay;
                _sceneId = null;
                _readySeconds = null;
                _readyAtMs = 0;
                _usedAtMs = null;
                _waitingForPlay = false;
                return hadState
                    ? new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = "副本全量同步场景无效" }
                    : DungeonOpeningDecision.None;
            }

            bool sceneChanged = _sceneId.HasValue && _sceneId.Value != evt.SceneId;
            bool hadPending = _readySeconds.HasValue || (_sceneId.HasValue && _waitingForPlay);
            if (_sceneId != evt.SceneId || !_sceneId.HasValue)
            {
                _sceneId = evt.SceneId;
                _readySeconds = null;
                _readyAtMs = 0;
                _usedAtMs = null;
                _waitingForPlay = false;
            }

            if (!evt.Phase.HasValue)
            {
                bool hadReady = _readySeconds.HasValue;
                _readySeconds = null;
                _readyAtMs = 0;
                _waitingForPlay = true;
                if (hadReady || hadPending)
                    return new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = sceneChanged ? "读秒时副本场景变化" : "读秒已取消" };
                return DungeonOpeningDecision.None;
            }

            if (evt.Phase.Value is not (PhasePrepare or PhaseReady or PhasePlay))
            {
                bool hadState = _readySeconds.HasValue;
                _readySeconds = null;
                _readyAtMs = 0;
                _waitingForPlay = false;
                if (hadState || hadPending)
                    return new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = "副本阶段无效，读秒已取消" };
                return DungeonOpeningDecision.None;
            }

            if (_usedAtMs.HasValue) return DungeonOpeningDecision.None;
            var decision = ApplyFlow(evt.Phase.Value, evt.ReadySeconds, evt.PlaySeconds, nowMs);
            if (sceneChanged && decision.Kind == DungeonOpeningDecisionKind.None && hadPending)
                return new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = "读秒时副本场景变化" };
            if (sceneChanged && decision.Kind == DungeonOpeningDecisionKind.ReadyLatched && hadPending)
                return new DungeonOpeningDecision
                {
                    Kind = decision.Kind,
                    Session = decision.Session,
                    Reason = "读秒时副本场景变化，已按新场景重新读秒",
                    ReplacedReady = true
                };
            return decision;
        }

        private DungeonOpeningDecision AcceptDirty(DungeonFlowEvent evt, double nowMs)
        {
            if (!evt.Phase.HasValue) return DungeonOpeningDecision.None;
            // 0x18 增量不带场景 ID：进本前才开启功能、或全量同步已在开启前到达时，
            // 仍允许直接用读秒/开场两次通知完成校验（场景记 0，后续 0x17 到达再校正/切场）。
            if (_usedAtMs.HasValue) return DungeonOpeningDecision.None;
            return ApplyFlow(evt.Phase.Value, evt.ReadySeconds, evt.PlaySeconds, nowMs);
        }

        private const int PhasePrepare = 1;
        private const int PhaseReady = 2;
        private const int PhasePlay = 3;

        private DungeonOpeningDecision ApplyFlow(int phase, long? readySeconds, long? playSeconds, double nowMs)
        {
            switch (phase)
            {
                case PhasePrepare:
                {
                    bool hadReady = _readySeconds.HasValue;
                    _readySeconds = null;
                    _readyAtMs = 0;
                    _waitingForPlay = true;
                    return hadReady
                        ? new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = "读秒已取消" }
                        : DungeonOpeningDecision.None;
                }
                case PhaseReady:
                {
                    if (readySeconds is not { } ready || ready <= 0 || ready >= MaxSecondsExclusive)
                    {
                        _readySeconds = null;
                        _readyAtMs = 0;
                        _waitingForPlay = true;
                        return new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = "读秒时间无效" };
                    }
                    if (_readySeconds == ready)
                        return DungeonOpeningDecision.None;
                    bool replaced = _readySeconds.HasValue;
                    _readySeconds = ready;
                    _readyAtMs = nowMs;
                    _waitingForPlay = true;
                    return new DungeonOpeningDecision
                    {
                        Kind = DungeonOpeningDecisionKind.ReadyLatched,
                        ReplacedReady = replaced,
                        Reason = replaced ? "读秒已更新" : string.Empty
                    };
                }
                case PhasePlay:
                {
                    long? readyForSpec = _readySeconds;
                    double readyAtForSpec = _readyAtMs;
                    _readySeconds = null;
                    _readyAtMs = 0;
                    _waitingForPlay = false;

                    if (playSeconds is not { } play || play <= 0 || play >= MaxSecondsExclusive)
                        return CancelPlay("开场时间无效");

                    long scene = _sceneId ?? 0;
                    if (IsRecent(scene, play))
                    {
                        return new DungeonOpeningDecision
                        {
                            Kind = DungeonOpeningDecisionKind.Cancelled,
                            Reason = readyForSpec.HasValue ? "重复开场通知，已忽略" : string.Empty
                        };
                    }
                    Remember(scene, play);

                    if (readyForSpec is not { } ready)
                        return CancelPlay("未收到读秒通知");

                    double gapMs = nowMs - readyAtForSpec;
                    long diff = play - ready;
                    if (gapMs < MinReadyGapMs || gapMs > MaxReadyGapMs
                        || diff < MinPlayMinusReadySeconds || diff > MaxPlayMinusReadySeconds)
                    {
                        return CancelPlay("读秒与开场间隔异常");
                    }

                    // 有效开场：保留「本场已消费」标记，直到服务调用 MarkSessionEnded
                    _usedAtMs = nowMs;
                    return new DungeonOpeningDecision
                    {
                        Kind = DungeonOpeningDecisionKind.StartOpening,
                        Session = new DungeonOpeningSessionSpec
                        {
                            SceneId = scene,
                            ReadySeconds = ready,
                            PlaySeconds = play,
                            ReadyAtMs = readyAtForSpec,
                            PlayAtMs = nowMs,
                            GapMs = gapMs
                        }
                    };
                }
                default:
                {
                    bool hadReady = _readySeconds.HasValue;
                    _readySeconds = null;
                    _readyAtMs = 0;
                    _waitingForPlay = true;
                    return hadReady
                        ? new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = "副本阶段无效，读秒已取消" }
                        : DungeonOpeningDecision.None;
                }
            }
        }

        private DungeonOpeningDecision CancelPlay(string reason)
        {
            _usedAtMs = null;
            return new DungeonOpeningDecision { Kind = DungeonOpeningDecisionKind.Cancelled, Reason = reason };
        }

        private bool IsRecent(long scene, long play)
        {
            foreach (var item in _recent)
            {
                if (item.Scene == scene && item.Play == play) return true;
            }
            return false;
        }

        private void Remember(long scene, long play)
        {
            _recent.Enqueue((scene, play));
            while (_recent.Count > RecentCapacity) _recent.Dequeue();
        }
    }
}
