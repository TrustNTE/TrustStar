using TrustStar.Models;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 战斗历史归档判定：跟踪单个统计纪元内的最新有数据快照，
    /// 在纪元切换（手动刷新/空闲清空/换场景）前或打桩倒计时完成时产出待归档快照，并按纪元/打桩完成标记防重复。
    /// 纯逻辑无副作用，便于单元测试。
    /// </summary>
    public sealed class BattleHistoryTracker
    {
        private long _currentEpoch = long.MinValue;
        private DpsSnapshot? _currentSnapshot;
        private bool _currentHasData;
        private bool _currentArchived;
        private bool _dummyCompleted;

        /// <summary>喂入一条统计快照，返回本轮需要归档的快照（通常 0 或 1 条）。</summary>
        public IReadOnlyList<DpsSnapshot> Push(DpsSnapshot snapshot)
        {
            List<DpsSnapshot>? pending = null;

            if (snapshot.CombatEpoch != _currentEpoch)
            {
                if (_currentSnapshot != null && _currentHasData && !_currentArchived)
                    (pending ??= new List<DpsSnapshot>(1)).Add(_currentSnapshot);

                _currentEpoch = snapshot.CombatEpoch;
                _currentSnapshot = null;
                _currentHasData = false;
                _currentArchived = false;
                _dummyCompleted = false;
            }

            if (HasCombatData(snapshot))
            {
                _currentSnapshot = snapshot;
                _currentHasData = true;
            }

            if (_currentHasData && snapshot.DummyTimer.IsCompleted && !_dummyCompleted)
            {
                _dummyCompleted = true;
                if (!_currentArchived)
                {
                    _currentArchived = true;
                    (pending ??= new List<DpsSnapshot>(1)).Add(snapshot);
                }
            }

            return pending ?? (IReadOnlyList<DpsSnapshot>)Array.Empty<DpsSnapshot>();
        }

        public static bool HasCombatData(DpsSnapshot snapshot)
        {
            if (snapshot.Players.Count == 0) return false;
            foreach (var player in snapshot.Players)
            {
                if (player.TotalDamage > 0 || player.TotalHealing > 0 || player.TotalTakenDamage > 0 || player.DeathCount > 0)
                    return true;
            }
            return false;
        }
    }
}
