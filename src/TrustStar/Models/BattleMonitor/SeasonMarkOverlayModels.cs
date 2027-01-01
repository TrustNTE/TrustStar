using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
        /// <summary>本次运行中该 Buff 出现过的最高层数（用于在路线尚未同步时确定实际可达上限，例如战意 10/12 层）。</summary>
        public int ObservedMaxStacks { get; init; }
    }

    /// <summary>赛季刻痕遮罩的一个刻痕块（纯数据，由实时抓包轨迹计算）。</summary>
    public sealed class SeasonMarkOverlayRowData
    {
        public string Key { get; init; } = string.Empty;
        public int CoreId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string IconPath { get; init; } = string.Empty;
        public string DetailText { get; init; } = string.Empty;
        /// <summary>层数徽标文本（当前层数/上限，如 0/12）；非层数类刻痕为空。</summary>
        public string StackText { get; init; } = string.Empty;
        public bool HasStack => !string.IsNullOrEmpty(StackText);
        public bool HasDetail => !string.IsNullOrWhiteSpace(DetailText);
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
            public int ObservedMaxStacks { get; set; }
        }

        private readonly Dictionary<int, SeasonMarkTrackInfo> _defs = new();
        private readonly Dictionary<int, int> _coreIdByBuffId = new();
        private readonly Dictionary<(long HostUid, int BuffUuid), InstanceState> _instances = new();
        private readonly Dictionary<(long HostUid, int BuffUuid), int> _uuidBindings = new();
        private readonly Dictionary<int, long> _coreRecentTicks = new();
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
                    _coreIdByBuffId[track.BuffId] = monitor.CoreId;
                }
            }
        }

        /// <summary>
        /// 抓包线程回调：按 (HostUid, BuffUuid) 维护实例，聚合层数与最近一次触发/掉层时刻。
        /// Type=6/EffectType=19 是层数/持续时间更新（RawData field1=最新绝对层数），不是移除。
        /// 若工具启动晚于游戏登录、漏掉 3005501 这类持久层数 Buff 的 AddTo，会依据「刚触发完同核心的触发/CD buff 后
        /// 紧接着到来的无持续时间层数更新」动态把该 BuffUuid 绑定到该核心的 Stack 轨迹，不写死任何运行时 UUID。
        /// </summary>
        public void Record(PlayerBuffEffectEvent? evt)
        {
            if (evt == null || evt.HostUid == 0 || evt.BuffUuid == 0) return;
            long now = Environment.TickCount64;
            var key = (evt.HostUid, evt.BuffUuid);
            lock (_gate)
            {
                int buffId = evt.BuffId;
                if (buffId > 0)
                {
                    if (!_defs.ContainsKey(buffId)) return;
                    _uuidBindings[key] = buffId;
                }
                else if (!_uuidBindings.TryGetValue(key, out buffId))
                {
                    buffId = TryBindUnknownStackUpdateLocked(evt, key, now);
                    if (buffId <= 0) return;
                }
                if (!_defs.TryGetValue(buffId, out var def)) return;
                if (evt.Type == 1 || evt.Type == 3 || evt.Type == 5) RecordCoreActivityLocked(buffId, now);

                BuffSignalState signal = GetSignal(buffId);
                switch (evt.Type)
                {
                    case 1: // AddTo
                    {
                        if (_instances.TryGetValue(key, out var existing))
                        {
                            // 同一 Uuid 的重复 AddTo（带 RawData 与空数据成对出现）：不重置层数
                            if (existing.BuffId != buffId)
                            {
                                _instances[key] = new InstanceState { BuffId = buffId, Stacks = 1, StartTick = now, LastChangeTick = now };
                                UpdateObservedMax(signal, def, 1);
                            }
                            break;
                        }
                        _instances[key] = new InstanceState { BuffId = buffId, Stacks = 1, StartTick = now, LastChangeTick = now };
                        UpdateObservedMax(signal, def, 1);
                        MarkTriggered(def, signal, now);
                        break;
                    }
                    case 3: // Replace
                    {
                        _instances[key] = new InstanceState { BuffId = buffId, Stacks = 1, StartTick = now, LastChangeTick = now };
                        UpdateObservedMax(signal, def, 1);
                        MarkTriggered(def, signal, now);
                        break;
                    }
                    case 5: // StackLayer（旧版层数 +1 事件，保留兼容）
                    {
                        if (!_instances.TryGetValue(key, out var state)) break;
                        state.Stacks++;
                        state.LastChangeTick = now;
                        UpdateObservedMax(signal, def, state.Stacks);
                        break;
                    }
                    case 6: // Update：层数/持续刷新，RawData field1 是最新绝对层数，不删除实例
                    {
                        if (!_instances.TryGetValue(key, out var state))
                        {
                            if (!evt.HasStackCount) break;
                            int initial = Math.Max(0, evt.StackCount);
                            _instances[key] = new InstanceState { BuffId = buffId, Stacks = initial, StartTick = now, LastChangeTick = now };
                            UpdateObservedMax(signal, def, initial);
                            break;
                        }
                        if (state.BuffId != buffId) break;
                        state.LastChangeTick = now;
                        if (evt.HasStackCount)
                        {
                            int old = state.Stacks;
                            int next = Math.Max(0, evt.StackCount);
                            state.Stacks = next;
                            if (def.Kind == SeasonMarkTrackKind.Stack)
                            {
                                UpdateObservedMax(signal, def, next);
                                if (next < old) MarkDropped(signal, old - next, now);
                            }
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

        private void RecordCoreActivityLocked(int buffId, long now)
        {
            if (_coreIdByBuffId.TryGetValue(buffId, out int coreId)) _coreRecentTicks[coreId] = now;
        }

        private static void UpdateObservedMax(BuffSignalState signal, SeasonMarkTrackInfo def, int stacks)
        {
            if (def.Kind != SeasonMarkTrackKind.Stack || stacks <= signal.ObservedMaxStacks) return;
            signal.ObservedMaxStacks = stacks;
        }

        /// <summary>
        /// 漏掉 AddTo 时，用触发与层数更新的时序关系动态绑定 BuffUuid：
        /// 同核心的触发/CD Buff 刚在 1.5 秒内出现过事件，且紧接着来了一条「无持续时间字段的绝对层数更新」(Type=6/EffectType=19)，
        /// 该核心只有一个 Stack 轨迹时就把这条更新归到该 Stack Buff；条件不唯一时宁可放弃，避免串到别的 Buff。
        /// </summary>
        private int TryBindUnknownStackUpdateLocked(PlayerBuffEffectEvent evt, (long HostUid, int BuffUuid) key, long now)
        {
            if (evt.Type != 6 || !evt.HasStackCount || evt.DurationMs > 0) return 0;
            int bestCoreId = 0;
            long bestTick = 0;
            bool ambiguous = false;
            foreach (var pair in _coreRecentTicks)
            {
                long age = now - pair.Value;
                if (age < 0 || age > 1500) continue;
                if (pair.Value > bestTick)
                {
                    bestTick = pair.Value;
                    bestCoreId = pair.Key;
                    ambiguous = false;
                }
                else if (pair.Value == bestTick && pair.Key != bestCoreId) ambiguous = true;
            }
            if (bestCoreId == 0 || ambiguous) return 0;

            int stackBuffId = 0;
            foreach (var pair in _defs)
            {
                if (pair.Value.Kind != SeasonMarkTrackKind.Stack) continue;
                if (!_coreIdByBuffId.TryGetValue(pair.Key, out int coreId) || coreId != bestCoreId) continue;
                if (stackBuffId != 0) return 0; // 同核心有多个 Stack 轨迹时不猜
                stackBuffId = pair.Key;
            }
            if (stackBuffId <= 0) return 0;
            _uuidBindings[key] = stackBuffId;
            return stackBuffId;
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
                        ObservedMaxStacks = signal?.ObservedMaxStacks ?? 0,
                    };
                }
            }
            return result;
        }

        private static LoadoutSeason? FindCurrentSeason(CharacterLoadoutSnapshot? loadout)
        {
            if (loadout == null || loadout.Seasons.Count == 0) return null;
            return loadout.Seasons
                .Where(s => s?.Lines != null && s.Lines.Any(l => l?.Templates != null && l.Templates.Count > 0))
                .OrderByDescending(s => s.SeasonId)
                .FirstOrDefault();
        }

        /// <summary>模板里是否已有抓包进度（节点/槽位/评分任意一项非空）。</summary>
        private static bool HasTemplateProgress(LoadoutHeartTemplate template)
            => (template.NormalNodes != null && template.NormalNodes.Count > 0)
               || (template.MiddleNodes != null && template.MiddleNodes.Count > 0)
               || (template.BigNodes != null && template.BigNodes.Count > 0)
               || (template.AreaList != null && template.AreaList.Count > 0)
               || template.ActivateEffectScore > 0;

        /// <summary>
        /// 取当前赛季正在使用的心相仪模板：优先取 isActive 模板；若字段缺失/全为 false，
        /// 退回当前赛季里确实带节点进度的模板，不再要求只有 isActive 才能识别。
        /// </summary>
        private static List<LoadoutHeartTemplate> GetActiveTemplates(CharacterLoadoutSnapshot? loadout)
        {
            var currentSeason = FindCurrentSeason(loadout);
            var candidates = new List<LoadoutHeartTemplate>();
            if (currentSeason != null)
            {
                foreach (var line in currentSeason.Lines)
                {
                    if (line?.Templates == null) continue;
                    foreach (var template in line.Templates)
                    {
                        if (template != null) candidates.Add(template);
                    }
                }
            }
            if (candidates.Count == 0) return candidates;

            var active = candidates.Where(t => t.IsActive).ToList();
            if (active.Count > 0) return active;
            return candidates.Where(HasTemplateProgress).ToList();
        }

        /// <summary>
        /// 从 0x15 角色配置快照解析当前携带的赛季刻痕核心节点 ID（心相仪每个赛季只能携带一个刻痕）。
        /// 先按 isActive 模板，缺失时退回带节点进度的模板，再映射核心 ID；模板表缺失时退回节点 ID 匹配。
        /// 未抓到、未激活或未命中监控表时返回 null，不默认展开全部刻痕。
        /// </summary>
        public static int? ResolveEquippedCoreId(
            CharacterLoadoutSnapshot? loadout,
            IEnumerable<SeasonMarkMonitorInfo>? monitors,
            Func<int, int>? templateCoreIdResolver = null)
        {
            if (loadout == null || monitors == null) return null;
            var monitoredCoreIds = new HashSet<int>();
            foreach (var monitor in monitors)
            {
                if (monitor != null && monitor.CoreId > 0) monitoredCoreIds.Add(monitor.CoreId);
            }
            if (monitoredCoreIds.Count == 0) return null;

            foreach (var template in GetActiveTemplates(loadout))
            {
                int coreId = templateCoreIdResolver?.Invoke(template.TemplateId) ?? 0;
                if (coreId <= 0)
                {
                    foreach (var node in template.NormalNodes)
                    {
                        if (node == null || !monitoredCoreIds.Contains(node.NodeId)) continue;
                        coreId = node.NodeId;
                        break;
                    }
                }
                if (monitoredCoreIds.Contains(coreId)) return coreId;
            }
            return null;
        }

        /// <summary>
        /// 从 0x15 角色配置快照取当前赛季激活心相仪投影里已点亮的普通刻痕词条节点 ID。
        /// 节点值里带了 ActiveLevel 时只取 ActiveLevel&gt;0 的节点；整张模板都没有等级字段时，
        /// 视为映射里出现的节点均为已点亮，避免字段缺失导致上限退回基础值。
        /// </summary>
        public static IReadOnlySet<int> ResolveSelectedEntryIds(CharacterLoadoutSnapshot? loadout)
        {
            var selected = new HashSet<int>();
            foreach (var template in GetActiveTemplates(loadout))
            {
                var nodes = template.NormalNodes;
                if (nodes == null || nodes.Count == 0) continue;
                bool hasActiveLevels = nodes.Any(n => n != null && n.ActiveLevel > 0);
                foreach (var node in nodes)
                {
                    if (node == null || node.NodeId <= 0) continue;
                    if (hasActiveLevels && node.ActiveLevel <= 0) continue;
                    selected.Add(node.NodeId);
                }
            }
            return selected;
        }

        private static bool HasSelfIdentity(string? selfUid, long selfCharId)
            => !string.IsNullOrEmpty(selfUid) || selfCharId > 0;

        private static bool IsSelfActiveBuff(ActiveBuffData? buff, string? selfUid, long selfCharId)
        {
            if (buff == null || string.IsNullOrEmpty(buff.Uid)) return false;
            if (!string.IsNullOrEmpty(selfUid) && string.Equals(buff.Uid, selfUid, StringComparison.Ordinal)) return true;
            return selfCharId > 0 && string.Equals(buff.Uid, selfCharId.ToString(), StringComparison.Ordinal);
        }

        /// <summary>
        /// 没有 0x15 快照时（例如先开游戏再启动工具，登录时下发的 0x15 已错过），
        /// 用自身当前激活的刻痕 Buff 反推当前携带的刻痕：只匹配监控表里已知的追踪 Buff。
        /// </summary>
        public static int? ResolveEquippedCoreIdFromActiveBuffs(
            IEnumerable<SeasonMarkMonitorInfo>? monitors,
            IReadOnlyList<ActiveBuffData>? activeBuffs,
            string? selfUid,
            long selfCharId)
        {
            if (monitors == null || activeBuffs == null || activeBuffs.Count == 0
                || !HasSelfIdentity(selfUid, selfCharId)) return null;

            var activeBuffIds = new HashSet<int>();
            foreach (var buff in activeBuffs)
            {
                if (buff == null || buff.BuffId <= 0 || !IsSelfActiveBuff(buff, selfUid, selfCharId)) continue;
                activeBuffIds.Add(buff.BuffId);
            }
            if (activeBuffIds.Count == 0) return null;

            // 层数类 Buff 是刻痕核心最直接的信号，优先用它判断；没有命中再看其它追踪分支
            foreach (var monitor in monitors)
            {
                if (monitor?.Tracks == null) continue;
                if (monitor.Tracks.Any(t => t != null && t.Kind == SeasonMarkTrackKind.Stack
                    && t.BuffId > 0 && activeBuffIds.Contains(t.BuffId)))
                    return monitor.CoreId;
            }
            foreach (var monitor in monitors)
            {
                if (monitor?.Tracks == null) continue;
                if (monitor.Tracks.Any(t => t != null && t.BuffId > 0 && activeBuffIds.Contains(t.BuffId)))
                    return monitor.CoreId;
            }
            return null;
        }

        /// <summary>
        /// 用自身当前激活的 Buff 补认已点亮词条：刻痕普通词条激活后会把对应 BuffId 挂在自身，
        /// 命中后即可把该词条算进层数上限加成，不依赖 0x15 是否刚下发。
        /// </summary>
        public static IReadOnlySet<int> ResolveSelectedEntryIdsFromActiveBuffs(
            IEnumerable<SeasonTalentEntryInfo>? entries,
            IReadOnlyList<ActiveBuffData>? activeBuffs,
            string? selfUid,
            long selfCharId)
        {
            var selected = new HashSet<int>();
            if (entries == null || activeBuffs == null || activeBuffs.Count == 0
                || !HasSelfIdentity(selfUid, selfCharId)) return selected;

            var activeBuffIds = new HashSet<int>();
            foreach (var buff in activeBuffs)
            {
                if (buff == null || buff.BuffId <= 0 || !IsSelfActiveBuff(buff, selfUid, selfCharId)) continue;
                activeBuffIds.Add(buff.BuffId);
            }
            if (activeBuffIds.Count == 0) return selected;

            foreach (var entry in entries)
            {
                if (entry == null || entry.EntryId <= 0 || entry.BuffId <= 0) continue;
                if (activeBuffIds.Contains(entry.BuffId)) selected.Add(entry.EntryId);
            }
            return selected;
        }

        /// <summary>
        /// 用实时抓包的 ActiveBuff 校准层数：ActiveBuff 是当前仍在生效的 Buff 聚合结果，
        /// 用来覆盖仅靠事件回放得到的层数，避免 Replace/初始层数事件造成层数显示不准。
        /// 只覆盖 Stack 分支；触发/冷却/掉层提示仍保留事件追踪结果。
        /// </summary>
        public static IReadOnlyDictionary<int, SeasonMarkTrackSnapshot> MergeActiveBuffStacks(
            IEnumerable<SeasonMarkMonitorInfo>? monitors,
            IReadOnlyDictionary<int, SeasonMarkTrackSnapshot>? tracked,
            IReadOnlyList<ActiveBuffData>? activeBuffs,
            string? selfUid,
            long selfCharId)
        {
            var result = new Dictionary<int, SeasonMarkTrackSnapshot>();
            if (tracked != null)
            {
                foreach (var pair in tracked) result[pair.Key] = pair.Value;
            }
            if (monitors == null || activeBuffs == null || !HasSelfIdentity(selfUid, selfCharId)) return result;

            var stackBuffIds = new HashSet<int>();
            foreach (var monitor in monitors)
            {
                if (monitor?.Tracks == null) continue;
                foreach (var track in monitor.Tracks)
                {
                    if (track != null && track.Kind == SeasonMarkTrackKind.Stack && track.BuffId > 0)
                        stackBuffIds.Add(track.BuffId);
                }
            }
            if (stackBuffIds.Count == 0) return result;

            var activeStacks = new Dictionary<int, int>();
            foreach (var buff in activeBuffs)
            {
                if (buff == null || buff.BuffId <= 0 || !IsSelfActiveBuff(buff, selfUid, selfCharId)) continue;
                if (!stackBuffIds.Contains(buff.BuffId)) continue;
                activeStacks[buff.BuffId] = activeStacks.GetValueOrDefault(buff.BuffId) + Math.Max(0, buff.Stacks);
            }

            foreach (int buffId in stackBuffIds)
            {
                SeasonMarkTrackSnapshot? state = null;
                if (tracked != null) tracked.TryGetValue(buffId, out state);

                if (activeStacks.TryGetValue(buffId, out int stacks))
                {
                    result[buffId] = new SeasonMarkTrackSnapshot
                    {
                        BuffId = buffId,
                        Stacks = stacks,
                        HasActive = stacks > 0,
                        LatestStartTick = state?.LatestStartTick ?? 0,
                        LatestChangeTick = state?.LatestChangeTick ?? 0,
                        LastTriggerTick = state?.LastTriggerTick ?? long.MinValue / 2,
                        LastDropTick = state?.LastDropTick ?? long.MinValue / 2,
                        LastDropAmount = state?.LastDropAmount ?? 0,
                        ObservedDurationSeconds = state?.ObservedDurationSeconds,
                        EverTriggered = state?.EverTriggered ?? false,
                        ObservedMaxStacks = Math.Max(state?.ObservedMaxStacks ?? 0, stacks),
                    };
                    continue;
                }

                // ActiveBuffs 里没有该 Buff 时不覆盖事件追踪结果：工具后启动可能漏掉持久层数 Buff 的 AddTo，
                // 此时层数只来自 Type=6 更新与动态绑定，不能被 ActiveBuffs 的空集合清成 0。
                if (state == null)
                {
                    result[buffId] = new SeasonMarkTrackSnapshot
                    {
                        BuffId = buffId,
                        Stacks = 0,
                        HasActive = false,
                        LastTriggerTick = long.MinValue / 2,
                        LastDropTick = long.MinValue / 2,
                    };
                }
            }
            return result;
        }

        private static readonly ConcurrentDictionary<string, Regex> StackCapRegexes = new(StringComparer.Ordinal);

        /// <summary>
        /// 从已点亮词条的描述里解析层数上限加成，例如「战意层数上限+2」「蓄势层数上限+2（…）」。
        /// 加成完全由实际点亮的节点决定，不在监控表里写死节点 ID 或固定加几层。
        /// </summary>
        public static int ParseStackCapBonus(string? description, string? trackLabel)
        {
            if (string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(trackLabel)) return 0;
            Regex regex = StackCapRegexes.GetOrAdd(trackLabel.Trim(), static label =>
                new Regex(Regex.Escape(label.Trim()) + @"层数上限\s*[+＋]\s*(\d+)",
                    RegexOptions.CultureInvariant));
            int total = 0;
            foreach (Match match in regex.Matches(description))
            {
                if (int.TryParse(match.Groups[1].Value, out int bonus) && bonus > 0) total += bonus;
            }
            return total;
        }

        /// <summary>由目录映射 + 追踪快照生成刻痕块；隐藏（未勾选）的刻痕不输出。</summary>
        /// <param name="stackCapFloor">路线尚未同步时的实测上限兜底（例如本次运行中实际叠到 12 层后记为 12），路线明确时传 0。</param>
        public static IReadOnlyList<SeasonMarkOverlayRowData> BuildRows(
            IReadOnlyList<SeasonMarkMonitorInfo>? monitors,
            IReadOnlyDictionary<int, SeasonMarkTrackSnapshot>? snapshot,
            IReadOnlySet<int>? hiddenCoreIds,
            long nowTick,
            IReadOnlySet<int>? selectedEntryIds = null,
            Func<int, SeasonTalentEntryInfo?>? seasonEntryResolver = null,
            int stackCapFloor = 0)
        {
            var rows = new List<SeasonMarkOverlayRowData>();
            if (monitors == null || monitors.Count == 0) return rows;

            foreach (var monitor in monitors)
            {
                if (monitor == null) continue;
                if (hiddenCoreIds != null && hiddenCoreIds.Contains(monitor.CoreId)) continue;

                var parts = new List<string>();
                string stackText = string.Empty;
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
                            int maxStacks = track.MaxStacks;
                            if (maxStacks > 0 && selectedEntryIds != null && seasonEntryResolver != null)
                            {
                                foreach (int entryId in selectedEntryIds)
                                {
                                    var entry = seasonEntryResolver(entryId);
                                    if (entry == null) continue;
                                    maxStacks += ParseStackCapBonus(entry.Description, track.Label);
                                }
                            }
                            if (maxStacks > 0)
                            {
                                // 层数不可能超过上限：路线尚未同步时用实测最高层兜底，避免出现 12/10 这种矛盾显示
                                maxStacks = Math.Max(maxStacks, stackCapFloor);
                                maxStacks = Math.Max(maxStacks, stacks);
                            }
                            stackText = maxStacks > 0 ? $"{stacks}/{maxStacks}" : $"{stacks}层";
                            bool active = stacks > 0;
                            if (active && duration.HasValue && state != null)
                            {
                                double elapsed = Math.Max(0, (nowTick - state.LatestChangeTick) / 1000.0);
                                double remain = Math.Max(0, duration.Value - elapsed);
                                if (remain > 0.05) parts.Add($"{track.Label} {remain:0.0}s");
                                active = remain > 0.05;
                            }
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
                    StackText = stackText,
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
