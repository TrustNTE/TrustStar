using System.Collections.Generic;
using System.Linq;
using TrustStar.Models;

namespace TrustStar.Models.BattleMonitor
{
    /// <summary>关键触发监控的一条静态映射（Assets\Data\BattleMonitor\key_triggers.csv）：BuffID → 名称 / 分类 / 表内时长。</summary>
    public sealed class KeyTriggerInfo
    {
        public int BuffId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public double DurationSeconds { get; init; }
        public string Note { get; init; } = string.Empty;
        public int SortOrder { get; init; }

        public string DetailText
        {
            get
            {
                string head = string.IsNullOrWhiteSpace(Category) ? string.Empty : Category;
                string note = string.IsNullOrWhiteSpace(Note) ? string.Empty : Note;
                string duration = DurationSeconds > 0 ? $"表内 {DurationSeconds:0.#}s" : "时长按抓包实测";
                return string.Join(" · ", new[] { head, note, duration }.Where(s => !string.IsNullOrWhiteSpace(s)));
            }
        }
    }

    /// <summary>抓包线程 / UI 线程之间传递的某个关键触发 Buff 聚合状态（不可变快照）。</summary>
    public sealed class KeyTriggerTrackSnapshot
    {
        public int BuffId { get; init; }
        public bool HasActive { get; init; }
        public int ActiveInstanceCount { get; init; }
        public long LatestStartTick { get; init; }
        public long LastTriggerTick { get; init; }
        public double? ObservedDurationSeconds { get; init; }
        public bool EverTriggered { get; init; }
    }

    /// <summary>关键触发监控遮罩的一行（是否已触发 / 倒计时 / 触发高亮，全部由实时抓包驱动）。</summary>
    public sealed class KeyTriggerOverlayRowData
    {
        public string Key { get; init; } = string.Empty;
        public int BuffId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Category { get; init; } = string.Empty;
        public string StateText { get; init; } = "未触发";
        public bool IsActive { get; init; }
        public bool IsFlashing { get; init; }
    }

    /// <summary>
    /// 关键触发监控追踪器：
    /// - 抓包线程调用 <see cref="Record"/>，按 (HostUid, BuffUuid) 维护 Buff 实例与层数；
    /// - UI 线程调用 <see cref="CaptureSnapshot"/> 取聚合快照，再由 <see cref="BuildRows"/> 生成遮罩行；
    /// - 静态映射只提供 BuffID、名称、分类和表内时长；是否触发只来自实时 BuffEffectSync，
    ///   没有表内时长的条目（恶性递质 / 全队幸暴）倒计时优先采用抓包实测 AddTo→Remove 时长。
    /// </summary>
    public sealed class KeyTriggerTracker
    {
        public const long FlashWindowMs = 1500;
        private const double MinObservedDurationSeconds = 0.05;
        private const double MaxObservedDurationSeconds = 300.0;

        private sealed class InstanceState
        {
            public int BuffId { get; init; }
            public int Stacks { get; set; }
            public long StartTick { get; init; }
        }

        private sealed class SignalState
        {
            public long LastTriggerTick { get; set; } = long.MinValue / 2;
            public double? ObservedDurationSeconds { get; set; }
            public bool EverTriggered { get; set; }
        }

        private readonly Dictionary<int, KeyTriggerInfo> _defs = new();
        private readonly List<KeyTriggerInfo> _orderedDefs = new();
        private readonly Dictionary<(long HostUid, int BuffUuid), InstanceState> _instances = new();
        private readonly Dictionary<int, SignalState> _signals = new();
        private readonly object _gate = new();

        public KeyTriggerTracker(IEnumerable<KeyTriggerInfo>? defs)
        {
            if (defs == null) return;
            foreach (var def in defs)
            {
                if (def == null || def.BuffId <= 0 || _defs.ContainsKey(def.BuffId)) continue;
                _defs[def.BuffId] = def;
                _orderedDefs.Add(def);
            }
        }

        /// <summary>抓包线程回调：按 (HostUid, BuffUuid) 维护实例，记录最近触发时刻与 AddTo→Remove 实测时长。</summary>
        public void Record(PlayerBuffEffectEvent? evt)
        {
            if (evt == null || evt.BuffId <= 0 || evt.HostUid == 0 || evt.BuffUuid == 0) return;
            if (!_defs.ContainsKey(evt.BuffId)) return;

            long now = Environment.TickCount64;
            var key = (evt.HostUid, evt.BuffUuid);
            lock (_gate)
            {
                SignalState signal = GetSignal(evt.BuffId);
                switch (evt.Type)
                {
                    case 1: // AddTo
                    {
                        if (_instances.TryGetValue(key, out var existing))
                        {
                            // 同一 Uuid 的重复 AddTo 不重置已记录的触发时刻与持续时间
                            if (existing.BuffId != evt.BuffId)
                            {
                                _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now };
                                MarkTriggered(signal, now);
                            }
                            break;
                        }
                        _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now };
                        MarkTriggered(signal, now);
                        break;
                    }
                    case 3: // Replace：重开一轮持续时间
                    {
                        _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now };
                        MarkTriggered(signal, now);
                        break;
                    }
                    case 5: // StackLayer
                    {
                        if (_instances.TryGetValue(key, out var state) && state.BuffId == evt.BuffId)
                            state.Stacks++;
                        break;
                    }
                    case 6: // RemoveLayer：末层移除时按 Remove 处理
                    {
                        if (!_instances.TryGetValue(key, out var state) || state.BuffId != evt.BuffId) break;
                        if (state.Stacks > 1)
                        {
                            state.Stacks--;
                        }
                        else
                        {
                            _instances.Remove(key);
                            LearnObservedDuration(signal, now - state.StartTick);
                        }
                        break;
                    }
                    case 2: // Remove
                    {
                        if (!_instances.TryGetValue(key, out var state) || state.BuffId != evt.BuffId) break;
                        _instances.Remove(key);
                        LearnObservedDuration(signal, now - state.StartTick);
                        break;
                    }
                }
            }
        }

        /// <summary>UI 线程取聚合快照：仅对有表内时长的条目做超时兜底清理，未观测 Remove 时不误判仍生效的 Buff 为未触发。</summary>
        public IReadOnlyDictionary<int, KeyTriggerTrackSnapshot> CaptureSnapshot(long nowTick)
        {
            var result = new Dictionary<int, KeyTriggerTrackSnapshot>();
            lock (_gate)
            {
                PruneExpiredLocked(nowTick);

                foreach (int buffId in _defs.Keys)
                {
                    _signals.TryGetValue(buffId, out var signal);
                    int activeCount = 0;
                    long latestStart = 0;
                    foreach (var instance in _instances.Values)
                    {
                        if (instance.BuffId != buffId) continue;
                        activeCount++;
                        if (instance.StartTick > latestStart) latestStart = instance.StartTick;
                    }

                    result[buffId] = new KeyTriggerTrackSnapshot
                    {
                        BuffId = buffId,
                        HasActive = activeCount > 0,
                        ActiveInstanceCount = activeCount,
                        LatestStartTick = activeCount > 0 ? latestStart : 0,
                        LastTriggerTick = signal?.LastTriggerTick ?? long.MinValue / 2,
                        ObservedDurationSeconds = signal?.ObservedDurationSeconds,
                        EverTriggered = signal?.EverTriggered ?? false,
                    };
                }
            }
            return result;
        }

        /// <summary>由目录映射 + 追踪快照生成关键触发行；未勾选（隐藏）的 BuffID 不输出。</summary>
        public static IReadOnlyList<KeyTriggerOverlayRowData> BuildRows(
            IReadOnlyList<KeyTriggerInfo>? defs,
            IReadOnlyDictionary<int, KeyTriggerTrackSnapshot>? snapshot,
            IReadOnlySet<int>? hiddenBuffIds,
            long nowTick)
        {
            var rows = new List<KeyTriggerOverlayRowData>();
            if (defs == null || defs.Count == 0) return rows;

            foreach (var def in defs)
            {
                if (def == null || def.BuffId <= 0) continue;
                if (hiddenBuffIds != null && hiddenBuffIds.Contains(def.BuffId)) continue;

                KeyTriggerTrackSnapshot? state = null;
                if (snapshot != null) snapshot.TryGetValue(def.BuffId, out state);

                bool active = state != null && state.HasActive;
                double? duration = def.DurationSeconds > 0
                    ? def.DurationSeconds
                    : state?.ObservedDurationSeconds;

                string stateText;
                if (!active)
                {
                    stateText = "未触发";
                }
                else if (duration.HasValue && duration.Value > 0)
                {
                    double elapsed = Math.Max(0, (nowTick - state!.LatestStartTick) / 1000.0);
                    double remaining = duration.Value - elapsed;
                    stateText = remaining > 0.05 ? $"已触发 {remaining:0.0}s" : "已触发";
                }
                else
                {
                    stateText = "已触发";
                }

                bool flashing = state != null && state.EverTriggered
                    && nowTick - state.LastTriggerTick >= 0
                    && nowTick - state.LastTriggerTick <= FlashWindowMs;

                rows.Add(new KeyTriggerOverlayRowData
                {
                    Key = $"key_trigger:{def.BuffId}",
                    BuffId = def.BuffId,
                    Name = def.Name,
                    Category = def.Category,
                    StateText = stateText,
                    IsActive = active,
                    IsFlashing = flashing,
                });
            }
            return rows;
        }

        private SignalState GetSignal(int buffId)
        {
            if (!_signals.TryGetValue(buffId, out var signal))
            {
                signal = new SignalState();
                _signals[buffId] = signal;
            }
            return signal;
        }

        private static void MarkTriggered(SignalState signal, long now)
        {
            signal.LastTriggerTick = now;
            signal.EverTriggered = true;
        }

        private static void LearnObservedDuration(SignalState signal, long elapsedMs)
        {
            double seconds = elapsedMs / 1000.0;
            if (seconds >= MinObservedDurationSeconds && seconds <= MaxObservedDurationSeconds)
                signal.ObservedDurationSeconds = seconds;
        }

        private void PruneExpiredLocked(long nowTick)
        {
            if (_instances.Count == 0) return;
            List<KeyValuePair<(long HostUid, int BuffUuid), InstanceState>>? expired = null;
            foreach (var pair in _instances)
            {
                InstanceState instance = pair.Value;
                if (!_defs.TryGetValue(instance.BuffId, out var def)) continue;
                if (def.DurationSeconds <= 0) continue; // 无表内时长：只信抓包 Remove，不按时长误清理
                if (nowTick - instance.StartTick < def.DurationSeconds * 1000.0) continue;
                (expired ??= new()).Add(pair);
            }
            if (expired == null) return;
            foreach (var pair in expired) _instances.Remove(pair.Key);
        }
    }

    /// <summary>动态负面 Debuff 聚合快照（不写死 BuffID，由实时抓包决定当前显示谁）。</summary>
    public sealed class NegativeDebuffTrackSnapshot
    {
        public int BuffId { get; init; }
        public string Name { get; init; } = string.Empty;
        public bool HasActive { get; init; }
        public long LatestStartTick { get; init; }
        public long LatestStartSeq { get; init; }
        public long LastTriggerTick { get; init; }
        public long LastTriggerSeq { get; init; }
        public double? ObservedDurationSeconds { get; init; }
        public bool EverTriggered { get; init; }
    }

    /// <summary>
    /// 动态负面 Debuff 追踪器：
    /// - 不写死任何负面 BuffID；调用方按解包 Buff 表（图标路径含 debuff）判断后，把自身宿主事件交给 Record；
    /// - 多个负面 Debuff 同时存在时全部保留；没有生效的负面 Debuff 时保留最近触发的一个显示「未触发」；
    /// - 新的负面 Debuff 出现后自动替换最近项，全部来自 BuffEffectSync 实时事件。
    /// </summary>
    public sealed class NegativeDebuffTracker
    {
        public const long FlashWindowMs = KeyTriggerTracker.FlashWindowMs;
        private const double MinObservedDurationSeconds = 0.05;
        private const double MaxObservedDurationSeconds = 300.0;

        private sealed class InstanceState
        {
            public int BuffId { get; init; }
            public int Stacks { get; set; }
            public long StartTick { get; init; }
            public long StartSeq { get; init; }
        }

        private sealed class SignalState
        {
            public string Name { get; set; } = string.Empty;
            public long LastTriggerTick { get; set; } = long.MinValue / 2;
            public long LastTriggerSeq { get; set; }
            public double? ObservedDurationSeconds { get; set; }
            public bool EverTriggered { get; set; }
        }

        private readonly Dictionary<(long HostUid, int BuffUuid), InstanceState> _instances = new();
        private readonly Dictionary<int, SignalState> _signals = new();
        private readonly object _gate = new();
        private long _nextSeq;

        /// <summary>解包 Buff 表图标位于 debuff 目录的条目视为负面 Debuff。</summary>
        public static bool IsNegativeDebuff(BuffInfoData? info)
            => info != null
               && !string.IsNullOrWhiteSpace(info.Icon)
               && info.Icon.IndexOf("debuff", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>抓包线程回调：只处理调用方已判定为负面 Debuff 的自身宿主事件。</summary>
        public void Record(PlayerBuffEffectEvent? evt, string? name)
        {
            if (evt == null || evt.BuffId <= 0 || evt.HostUid == 0 || evt.BuffUuid == 0) return;

            long now = Environment.TickCount64;
            var key = (evt.HostUid, evt.BuffUuid);
            lock (_gate)
            {
                SignalState signal = GetSignal(evt.BuffId);
                if (!string.IsNullOrWhiteSpace(name)) signal.Name = name;
                if (string.IsNullOrWhiteSpace(signal.Name)) signal.Name = $"Buff {evt.BuffId}";

                switch (evt.Type)
                {
                    case 1: // AddTo
                    {
                        if (_instances.TryGetValue(key, out var existing))
                        {
                            if (existing.BuffId != evt.BuffId)
                            {
                                long seq = ++_nextSeq;
                                _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now, StartSeq = seq };
                                MarkTriggered(signal, now, seq);
                            }
                            break;
                        }
                        long newSeq = ++_nextSeq;
                        _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now, StartSeq = newSeq };
                        MarkTriggered(signal, now, newSeq);
                        break;
                    }
                    case 3: // Replace：重开一轮持续时间
                    {
                        long seq = ++_nextSeq;
                        _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now, StartSeq = seq };
                        MarkTriggered(signal, now, seq);
                        break;
                    }
                    case 5: // StackLayer
                    {
                        if (_instances.TryGetValue(key, out var state) && state.BuffId == evt.BuffId)
                            state.Stacks++;
                        break;
                    }
                    case 6: // RemoveLayer：末层移除时按 Remove 处理
                    {
                        if (!_instances.TryGetValue(key, out var state) || state.BuffId != evt.BuffId) break;
                        if (state.Stacks > 1) state.Stacks--;
                        else
                        {
                            _instances.Remove(key);
                            LearnObservedDuration(signal, now - state.StartTick);
                        }
                        break;
                    }
                    case 2: // Remove
                    {
                        if (!_instances.TryGetValue(key, out var state) || state.BuffId != evt.BuffId) break;
                        _instances.Remove(key);
                        LearnObservedDuration(signal, now - state.StartTick);
                        break;
                    }
                }
            }
        }

        /// <summary>UI 线程取快照：有生效的返回全部生效项（按触发先后倒序）；都没有时返回最近触发的一个为未触发。</summary>
        public IReadOnlyList<NegativeDebuffTrackSnapshot> CaptureSnapshot()
        {
            var result = new List<NegativeDebuffTrackSnapshot>();
            lock (_gate)
            {
                var activeByBuff = new Dictionary<int, (int Count, long LatestStart, long LatestSeq)>();
                foreach (var instance in _instances.Values)
                {
                    if (!activeByBuff.TryGetValue(instance.BuffId, out var agg))
                    {
                        activeByBuff[instance.BuffId] = (1, instance.StartTick, instance.StartSeq);
                    }
                    else
                    {
                        long latestStart = instance.StartTick > agg.LatestStart ? instance.StartTick : agg.LatestStart;
                        long latestSeq = instance.StartSeq > agg.LatestSeq ? instance.StartSeq : agg.LatestSeq;
                        activeByBuff[instance.BuffId] = (agg.Count + 1, latestStart, latestSeq);
                    }
                }

                foreach (var pair in activeByBuff)
                {
                    _signals.TryGetValue(pair.Key, out var signal);
                    result.Add(new NegativeDebuffTrackSnapshot
                    {
                        BuffId = pair.Key,
                        Name = string.IsNullOrWhiteSpace(signal?.Name) ? $"Buff {pair.Key}" : signal!.Name,
                        HasActive = true,
                        LatestStartTick = pair.Value.LatestStart,
                        LatestStartSeq = pair.Value.LatestSeq,
                        LastTriggerTick = signal?.LastTriggerTick ?? long.MinValue / 2,
                        LastTriggerSeq = signal?.LastTriggerSeq ?? 0,
                        ObservedDurationSeconds = signal?.ObservedDurationSeconds,
                        EverTriggered = signal?.EverTriggered ?? false,
                    });
                }

                if (result.Count > 0)
                {
                    result.Sort((a, b) => b.LatestStartSeq.CompareTo(a.LatestStartSeq));
                    return result;
                }

                int recentId = 0;
                SignalState? recent = null;
                foreach (var pair in _signals)
                {
                    if (recent == null || pair.Value.LastTriggerSeq > recent.LastTriggerSeq)
                    {
                        recentId = pair.Key;
                        recent = pair.Value;
                    }
                }
                if (recent != null)
                {
                    result.Add(new NegativeDebuffTrackSnapshot
                    {
                        BuffId = recentId,
                        Name = string.IsNullOrWhiteSpace(recent.Name) ? $"Buff {recentId}" : recent.Name,
                        HasActive = false,
                        LastTriggerTick = recent.LastTriggerTick,
                        LastTriggerSeq = recent.LastTriggerSeq,
                        ObservedDurationSeconds = recent.ObservedDurationSeconds,
                        EverTriggered = recent.EverTriggered,
                    });
                }
            }
            return result;
        }

        /// <summary>生成遮罩行：快照为空时给出「负面Debuff · 未触发」占位行；新负面 Debuff 出现后键与名称自动替换。</summary>
        public static IReadOnlyList<KeyTriggerOverlayRowData> BuildRows(
            IReadOnlyList<NegativeDebuffTrackSnapshot>? snapshots,
            long nowTick)
        {
            var rows = new List<KeyTriggerOverlayRowData>();
            if (snapshots == null || snapshots.Count == 0)
            {
                rows.Add(new KeyTriggerOverlayRowData
                {
                    Key = "key_trigger:negative",
                    BuffId = 0,
                    Name = "负面Debuff",
                    Category = "负面",
                    StateText = "未触发",
                    IsActive = false,
                    IsFlashing = false,
                });
                return rows;
            }

            foreach (var snapshot in snapshots)
            {
                if (snapshot == null) continue;
                bool active = snapshot.HasActive;
                string stateText;
                if (!active)
                {
                    stateText = "未触发";
                }
                else if (snapshot.ObservedDurationSeconds is double duration && duration > 0)
                {
                    double elapsed = Math.Max(0, (nowTick - snapshot.LatestStartTick) / 1000.0);
                    double remaining = duration - elapsed;
                    stateText = remaining > 0.05 ? $"已触发 {remaining:0.0}s" : "已触发";
                }
                else
                {
                    stateText = "已触发";
                }

                bool flashing = snapshot.EverTriggered
                    && nowTick - snapshot.LastTriggerTick >= 0
                    && nowTick - snapshot.LastTriggerTick <= FlashWindowMs;

                rows.Add(new KeyTriggerOverlayRowData
                {
                    Key = $"key_trigger:negative:{snapshot.BuffId}",
                    BuffId = snapshot.BuffId,
                    Name = snapshot.Name,
                    Category = "负面",
                    StateText = stateText,
                    IsActive = active,
                    IsFlashing = flashing,
                });
            }
            return rows;
        }

        private SignalState GetSignal(int buffId)
        {
            if (!_signals.TryGetValue(buffId, out var signal))
            {
                signal = new SignalState();
                _signals[buffId] = signal;
            }
            return signal;
        }

        private static void MarkTriggered(SignalState signal, long now, long seq)
        {
            signal.LastTriggerTick = now;
            signal.LastTriggerSeq = seq;
            signal.EverTriggered = true;
        }

        private static void LearnObservedDuration(SignalState signal, long elapsedMs)
        {
            double seconds = elapsedMs / 1000.0;
            if (seconds >= MinObservedDurationSeconds && seconds <= MaxObservedDurationSeconds)
                signal.ObservedDurationSeconds = seconds;
        }
    }
}
