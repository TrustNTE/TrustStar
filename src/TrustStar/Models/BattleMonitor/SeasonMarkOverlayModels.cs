using System.Collections.Generic;
using System.Linq;
using TrustStar.Models;
using TrustStar.Models.PlayerState;

namespace TrustStar.Models.BattleMonitor
{
    /// <summary>抓包线程 / UI 线程之间传递的某个追踪 Buff 聚合状态（不可变快照）。</summary>
    public sealed class SeasonMarkTrackSnapshot
    {
        public int BuffId { get; init; }
        public int Stacks { get; init; }
        public bool HasActive { get; init; }
        public long LatestStartTick { get; init; }
        public long LatestChangeTick { get; init; }
        public long LastTriggerTick { get; init; }
        public long LastDropTick { get; init; }
        public int LastDropAmount { get; init; }
        public double? ObservedDurationSeconds { get; init; }
        public bool EverTriggered { get; init; }
    }

    /// <summary>赛季刻痕遮罩的一个刻痕块（纯数据，由实时抓包轨迹计算）。</summary>
    public sealed class SeasonMarkOverlayRowData
    {
        public string Key { get; init; } = string.Empty;
        public int CoreId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string IconPath { get; init; } = string.Empty;
        public string DetailText { get; init; } = string.Empty;
        public string AlertText { get; init; } = string.Empty;
        public bool IsAlert { get; init; }
        public bool IsFlashing { get; init; }
        public bool IsActive { get; init; }
    }

    /// <summary>
    /// 赛季刻痕抓包轨迹追踪器：
    /// - 抓包线程调用 <see cref="Record"/>，只更新线程安全字典，不碰 UI；
    /// - UI 线程调用 <see cref="CaptureSnapshot"/> 取聚合快照，再由 <see cref="BuildRows"/> 生成遮罩行；
    /// - 不写死任何运行状态，层数 / 触发 / 掉层 / 冷却全部来自 BuffEffectSync 实测事件；
    ///   静态映射表只提供分支名称、类型、上限和表内时长。
    /// </summary>
    public sealed class SeasonMarkTracker
    {
        public const long FlashWindowMs = 1500;
        private const long PresenceStaleMs = 10_000;

        private sealed class InstanceState
        {
            public int BuffId { get; init; }
            public int Stacks { get; set; }
            public long StartTick { get; init; }
            public long LastChangeTick { get; set; }
        }

        private sealed class BuffSignalState
        {
            public long LastTriggerTick { get; set; } = long.MinValue / 2;
            public long LastDropTick { get; set; } = long.MinValue / 2;
            public int LastDropAmount { get; set; }
            public double? ObservedDurationSeconds { get; set; }
            public bool EverTriggered { get; set; }
        }

        private readonly Dictionary<int, SeasonMarkTrackInfo> _defs = new();
        private readonly Dictionary<(long HostUid, int BuffUuid), InstanceState> _instances = new();
        private readonly Dictionary<int, BuffSignalState> _signals = new();
        private readonly object _gate = new();

        public SeasonMarkTracker(IEnumerable<SeasonMarkMonitorInfo>? monitors)
        {
            if (monitors == null) return;
            foreach (var monitor in monitors)
            {
                if (monitor == null) continue;
                foreach (var track in monitor.Tracks)
                {
                    if (track == null || track.BuffId <= 0) continue;
                    _defs[track.BuffId] = track;
                }
            }
        }

        /// <summary>抓包线程回调：按 (HostUid, BuffUuid) 维护实例，聚合层数与最近一次触发/掉层时刻。</summary>
        public void Record(PlayerBuffEffectEvent? evt)
        {
            if (evt == null || evt.BuffId <= 0 || evt.HostUid == 0 || evt.BuffUuid == 0) return;
            if (!_defs.TryGetValue(evt.BuffId, out var def)) return;

            long now = Environment.TickCount64;
            var key = (evt.HostUid, evt.BuffUuid);
            lock (_gate)
            {
                BuffSignalState signal = GetSignal(evt.BuffId);
                switch (evt.Type)
                {
                    case 1: // AddTo
                    {
                        if (_instances.TryGetValue(key, out var existing))
                        {
                            // 同一 Uuid 的重复 AddTo（带 RawData 与空数据成对出现）：不重置层数
                            if (existing.BuffId != evt.BuffId)
                            {
                                existing = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now, LastChangeTick = now };
                                _instances[key] = existing;
                            }
                            break;
                        }
                        _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now, LastChangeTick = now };
                        MarkTriggered(def, signal, now);
                        break;
                    }
                    case 3: // Replace
                    {
                        _instances[key] = new InstanceState { BuffId = evt.BuffId, Stacks = 1, StartTick = now, LastChangeTick = now };
                        MarkTriggered(def, signal, now);
                        break;
                    }
                    case 5: // StackLayer：层数 +1
                    {
                        if (!_instances.TryGetValue(key, out var state)) break;
                        state.Stacks++;
                        state.LastChangeTick = now;
                        break;
                    }
                    case 6: // RemoveLayer：层数 -1；末层移除时按 Remove 处理
                    {
                        if (!_instances.TryGetValue(key, out var state)) break;
                        if (state.Stacks > 1)
                        {
                            state.Stacks--;
                            state.LastChangeTick = now;
                            if (def.Kind == SeasonMarkTrackKind.Stack) MarkDropped(signal, 1, now);
                        }
                        else
                        {
                            _instances.Remove(key);
                            if (def.Kind == SeasonMarkTrackKind.Stack) MarkDropped(signal, 1, now);
                            LearnCooldownDuration(def, signal, now - state.StartTick);
                        }
                        break;
                    }
                    case 2: // Remove
                    {
                        if (!_instances.TryGetValue(key, out var state)) break;
                        _instances.Remove(key);
                        if (def.Kind == SeasonMarkTrackKind.Stack) MarkDropped(signal, Math.Max(1, state.Stacks), now);
                        LearnCooldownDuration(def, signal, now - state.StartTick);
                        break;
                    }
                }
            }
        }

        /// <summary>UI 线程取聚合快照：顺带清理超过表内时长的实例（超时掉层同样记一次掉层信号）。</summary>
        public IReadOnlyDictionary<int, SeasonMarkTrackSnapshot> CaptureSnapshot(long nowTick)
        {
            var result = new Dictionary<int, SeasonMarkTrackSnapshot>();
            lock (_gate)
            {
                PruneExpiredLocked(nowTick);

                foreach (int buffId in _defs.Keys)
                {
                    _signals.TryGetValue(buffId, out var signal);
                    int stacks = 0;
                    long latestStart = 0;
                    long latestChange = 0;
                    int activeCount = 0;
                    foreach (var instance in _instances.Values)
                    {
                        if (instance.BuffId != buffId) continue;
                        activeCount++;
                        stacks += instance.Stacks;
                        if (instance.StartTick > latestStart) latestStart = instance.StartTick;
                        if (instance.LastChangeTick > latestChange) latestChange = instance.LastChangeTick;
                    }

                    result[buffId] = new SeasonMarkTrackSnapshot
                    {
                        BuffId = buffId,
                        Stacks = stacks,
                        HasActive = activeCount > 0,
                        LatestStartTick = activeCount > 0 ? latestStart : 0,
                        LatestChangeTick = activeCount > 0 ? latestChange : 0,
                        LastTriggerTick = signal?.LastTriggerTick ?? long.MinValue / 2,
                        LastDropTick = signal?.LastDropTick ?? long.MinValue / 2,
                        LastDropAmount = signal?.LastDropAmount ?? 0,
                        ObservedDurationSeconds = signal?.ObservedDurationSeconds,
                        EverTriggered = signal?.EverTriggered ?? false,
                    };
                }
            }
            return result;
        }

        /// <summary>
        /// 从 0x15 角色配置快照解析当前携带的赛季刻痕核心节点 ID（心相仪每个赛季只能携带一个刻痕）。
        /// 只看快照里最高赛季的 IsActive 投影模板并映射核心 ID；心相仪模板表缺失时退回激活节点匹配。
        /// 未抓到、未激活或未命中监控表时返回 null，不默认展开全部刻痕。
        /// </summary>
        public static int? ResolveEquippedCoreId(
            CharacterLoadoutSnapshot? loadout,
            IEnumerable<SeasonMarkMonitorInfo>? monitors,
            System.Func<int, int>? templateCoreIdResolver = null)
        {
            if (loadout == null || loadout.Seasons.Count == 0 || monitors == null) return null;
            var monitoredCoreIds = new HashSet<int>();
            foreach (var monitor in monitors)
            {
                if (monitor != null && monitor.CoreId > 0) monitoredCoreIds.Add(monitor.CoreId);
            }
            if (monitoredCoreIds.Count == 0) return null;

            var currentSeason = loadout.Seasons
                .Where(s => s?.Lines != null && s.Lines.Any(l => l?.Templates != null && l.Templates.Count > 0))
                .OrderByDescending(s => s.SeasonId)
                .FirstOrDefault();
            if (currentSeason == null) return null;

            foreach (var line in currentSeason.Lines)
            {
                foreach (var template in line.Templates)
                {
                    if (template == null || !template.IsActive) continue;
                    int coreId = templateCoreIdResolver?.Invoke(template.TemplateId) ?? 0;
                    if (coreId <= 0)
                    {
                        foreach (var node in template.NormalNodes)
                        {
                            if (!monitoredCoreIds.Contains(node.NodeId)) continue;
                            coreId = node.NodeId;
                            break;
                        }
                    }
                    if (monitoredCoreIds.Contains(coreId)) return coreId;
                }
            }
            return null;
        }

        /// <summary>由目录映射 + 追踪快照生成刻痕块；隐藏（未勾选）的刻痕不输出。</summary>
        public static IReadOnlyList<SeasonMarkOverlayRowData> BuildRows(
            IReadOnlyList<SeasonMarkMonitorInfo>? monitors,
            IReadOnlyDictionary<int, SeasonMarkTrackSnapshot>? snapshot,
            IReadOnlySet<int>? hiddenCoreIds,
            long nowTick)
        {
            var rows = new List<SeasonMarkOverlayRowData>();
            if (monitors == null || monitors.Count == 0) return rows;

            foreach (var monitor in monitors)
            {
                if (monitor == null) continue;
                if (hiddenCoreIds != null && hiddenCoreIds.Contains(monitor.CoreId)) continue;

                var parts = new List<string>();
                bool rowActive = false;
                bool flashing = false;
                bool hasDrop = false;
                long latestDropTick = long.MinValue / 2;
                int dropAmount = 0;

                foreach (var track in monitor.Tracks.OrderBy(t => t.SortOrder))
                {
                    SeasonMarkTrackSnapshot? state = null;
                    if (snapshot != null) snapshot.TryGetValue(track.BuffId, out state);

                    bool triggeredRecently = state != null && state.EverTriggered
                        && nowTick - state.LastTriggerTick >= 0
                        && nowTick - state.LastTriggerTick <= FlashWindowMs;
                    if (triggeredRecently) flashing = true;

                    if (state != null && state.LastDropTick > latestDropTick
                        && nowTick - state.LastDropTick >= 0
                        && nowTick - state.LastDropTick <= FlashWindowMs)
                    {
                        latestDropTick = state.LastDropTick;
                        dropAmount = state.LastDropAmount;
                        hasDrop = true;
                    }

                    // 冷却 / 触发节点优先采用抓包实测 AddTo→Remove 时长，未观测到完整周期时用表内时长兜底
                    double? duration = track.Kind == SeasonMarkTrackKind.Cooldown || track.Kind == SeasonMarkTrackKind.Trigger
                        ? (state?.ObservedDurationSeconds ?? (track.DurationSeconds > 0 ? track.DurationSeconds : (double?)null))
                        : (track.DurationSeconds > 0 ? track.DurationSeconds : null);

                    switch (track.Kind)
                    {
                        case SeasonMarkTrackKind.Stack:
                        {
                            int stacks = state?.Stacks ?? 0;
                            string text = track.MaxStacks > 0
                                ? $"{track.Label} {stacks}/{track.MaxStacks}"
                                : $"{track.Label} {stacks}层";
                            bool active = stacks > 0;
                            if (active && duration.HasValue && state != null)
                            {
                                double elapsed = Math.Max(0, (nowTick - state.LatestChangeTick) / 1000.0);
                                double remain = Math.Max(0, duration.Value - elapsed);
                                if (remain > 0.05) text += $" · {remain:0.0}s";
                                active = remain > 0.05;
                            }
                            parts.Add(text);
                            rowActive |= active;
                            break;
                        }
                        case SeasonMarkTrackKind.Cooldown:
                        {
                            bool active = false;
                            if (state != null && state.HasActive && duration.HasValue)
                            {
                                double elapsed = Math.Max(0, (nowTick - state.LatestStartTick) / 1000.0);
                                double remain = Math.Max(0, duration.Value - elapsed);
                                if (remain > 0.05)
                                {
                                    parts.Add($"{track.Label} {remain:0.0}s");
                                    active = true;
                                }
                                else
                                {
                                    parts.Add($"{track.Label} 就绪");
                                }
                            }
                            else if (state != null && state.EverTriggered)
                            {
                                parts.Add($"{track.Label} 就绪");
                            }
                            else
                            {
                                parts.Add($"{track.Label} 未观测");
                            }
                            rowActive |= active;
                            break;
                        }
                        case SeasonMarkTrackKind.Trigger:
                        {
                            bool active = false;
                            bool timedActive = false;
                            if (state != null && state.HasActive && duration.HasValue)
                            {
                                double elapsed = Math.Max(0, (nowTick - state.LatestStartTick) / 1000.0);
                                double remain = Math.Max(0, duration.Value - elapsed);
                                if (remain > 0.05)
                                {
                                    parts.Add($"{track.Label} {remain:0.0}s");
                                    active = true;
                                    timedActive = true;
                                }
                            }
                            if (!timedActive)
                            {
                                parts.Add(state != null && state.EverTriggered ? $"{track.Label} 已触发" : $"{track.Label} 未触发");
                                active = triggeredRecently;
                            }
                            rowActive |= active;
                            break;
                        }
                        case SeasonMarkTrackKind.Presence:
                        {
                            bool active = state != null && state.HasActive;
                            parts.Add(active ? $"{track.Label} 生效中" : $"{track.Label} 未激活");
                            rowActive |= active;
                            break;
                        }
                    }
                }

                rows.Add(new SeasonMarkOverlayRowData
                {
                    Key = $"season_mark:{monitor.CoreId}",
                    CoreId = monitor.CoreId,
                    Name = monitor.Name,
                    IconPath = monitor.IconPath ?? string.Empty,
                    DetailText = string.Join(" · ", parts),
                    AlertText = hasDrop ? $"掉层 -{Math.Max(1, dropAmount)}" : string.Empty,
                    IsAlert = hasDrop,
                    IsFlashing = flashing,
                    IsActive = rowActive,
                });
            }
            return rows;
        }

        private BuffSignalState GetSignal(int buffId)
        {
            if (!_signals.TryGetValue(buffId, out var signal))
            {
                signal = new BuffSignalState();
                _signals[buffId] = signal;
            }
            return signal;
        }

        private static void MarkTriggered(SeasonMarkTrackInfo def, BuffSignalState signal, long now)
        {
            if (def.Kind != SeasonMarkTrackKind.Cooldown && def.Kind != SeasonMarkTrackKind.Trigger) return;
            signal.LastTriggerTick = now;
            signal.EverTriggered = true;
        }

        private static void MarkDropped(BuffSignalState signal, int amount, long now)
        {
            signal.LastDropTick = now;
            signal.LastDropAmount = Math.Max(1, amount);
        }

        private static void LearnCooldownDuration(SeasonMarkTrackInfo def, BuffSignalState signal, long elapsedMs)
        {
            if (def.Kind != SeasonMarkTrackKind.Cooldown && def.Kind != SeasonMarkTrackKind.Trigger) return;
            double seconds = elapsedMs / 1000.0;
            if (seconds >= 0.05 && seconds <= 300.0) signal.ObservedDurationSeconds = seconds;
        }

        private void PruneExpiredLocked(long nowTick)
        {
            if (_instances.Count == 0) return;
            List<KeyValuePair<(long HostUid, int BuffUuid), InstanceState>>? expired = null;
            foreach (var pair in _instances)
            {
                InstanceState instance = pair.Value;
                if (!_defs.TryGetValue(instance.BuffId, out var def)) continue;
                _signals.TryGetValue(instance.BuffId, out var signal);
                if (def.Kind == SeasonMarkTrackKind.Presence)
                {
                    // 激励类光环约 1 秒刷新一次；抓包丢失 Remove 时，10 秒无刷新自动判失效
                    if (nowTick - instance.StartTick >= PresenceStaleMs) (expired ??= new()).Add(pair);
                    continue;
                }
                double effectiveDuration = def.DurationSeconds;
                if (def.Kind == SeasonMarkTrackKind.Cooldown && signal?.ObservedDurationSeconds is double observed)
                    effectiveDuration = observed;
                else if (def.Kind == SeasonMarkTrackKind.Trigger && signal?.ObservedDurationSeconds is double triggerObserved)
                    effectiveDuration = triggerObserved;
                if (effectiveDuration <= 0) continue;

                long anchorTick = def.Kind == SeasonMarkTrackKind.Stack ? instance.LastChangeTick : instance.StartTick;
                if (nowTick - anchorTick < effectiveDuration * 1000.0) continue;
                (expired ??= new()).Add(pair);
            }
            if (expired == null) return;
            foreach (var pair in expired)
            {
                _instances.Remove(pair.Key);
                InstanceState instance = pair.Value;
                if (_defs.TryGetValue(instance.BuffId, out var def) && def.Kind == SeasonMarkTrackKind.Stack)
                {
                    var signal = GetSignal(instance.BuffId);
                    signal.LastDropTick = nowTick;
                    signal.LastDropAmount = Math.Max(1, instance.Stacks);
                }
            }
        }
    }
}
