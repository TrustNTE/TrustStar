using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// DPS/HPS 统计聚合（对照 StarResonanceDPS main.js 的 UserDataManager）。
    /// 内置打桩计时：从出现第一条伤害开始计时，到达设定时长后冻结结果。
    /// </summary>
    public sealed class DpsStatistics
    {
        private const int DpsWindowMs = 1000;

        private sealed class SkillAgg
        {
            public long Damage;
            public long Healing;
            public int HitCount;
            public int CritCount;
            public long MaxHit;
        }

        private sealed class UserAgg
        {
            public string? Name;
            public int ProfessionId;
            public int FightPoint;
            public int SeasonStrength;
            public long DamageNormal, DamageCritical, DamageLucky, DamageCritLucky, DamageHpLessen, TotalDamage;
            public int CountNormal, CountCritical, CountLucky, TotalHitCount;
            public long HealingNormal, HealingCritical, HealingLucky, HealingCritLucky, TotalHealing;
            public long FirstDamageMs = -1, LastDamageMs = -1;
            public long FirstHealingMs = -1, LastHealingMs = -1;
            public double RealTimeDps, MaxRealTimeDps, RealTimeHps, MaxRealTimeHps;
            public readonly List<(long TimeMs, long Value)> DpsWindow = new();
            public readonly List<(long TimeMs, long Value)> HpsWindow = new();
            // 时间曲线：按战斗开始（队内首次伤害）计时，每秒一条实时秒伤采样
            public readonly List<DpsTimelinePoint> Timeline = new();
            public int LastTimelineSecond = -1;
            public readonly Dictionary<int, SkillAgg> Skills = new();
            // 流派：自己走 talentStageCfgId 精确映射；队友靠 Buff→流派 命中推断
            public int StageCfgId;
            public bool StageIsFirst;
            public string? SchoolName;
            public int SchoolId;
            public bool SchoolInferred;
            public readonly Dictionary<int, int> SchoolHits = new();

            /// <summary>清空战斗统计，但保留玩家名字/职业/流派/属性/天赋等身份资料。</summary>
            public void ResetCombat()
            {
                DamageNormal = DamageCritical = DamageLucky = DamageCritLucky = DamageHpLessen = TotalDamage = 0;
                CountNormal = CountCritical = CountLucky = TotalHitCount = 0;
                HealingNormal = HealingCritical = HealingLucky = HealingCritLucky = TotalHealing = 0;
                FirstDamageMs = LastDamageMs = FirstHealingMs = LastHealingMs = -1;
                RealTimeDps = MaxRealTimeDps = RealTimeHps = MaxRealTimeHps = 0;
                DpsWindow.Clear();
                HpsWindow.Clear();
                Timeline.Clear();
                LastTimelineSecond = -1;
                Skills.Clear();
                SchoolHits.Clear();
            }
        }

        private sealed class BuffState
        {
            public int BuffId;
            public long StartMs;
            public int Stacks = 1;
        }

        private sealed class BuffEventRecord
        {
            public DateTime Time;
            public long Uid;
            public int BuffId;
            public string Action = string.Empty;
            public int Stacks;
            public double DurationSeconds;
        }

        private const int MaxBuffEvents = 80;

        private readonly object _lock = new();
        private readonly Dictionary<long, UserAgg> _users = new();
        // key = (玩家 UID, 运行时 BuffUuid)；AddTo 的 RawData 给出 BuffID，Remove 靠这张表反查
        private readonly Dictionary<(long Uid, int BuffUuid), BuffState> _activeBuffs = new();
        private readonly Dictionary<(long Uid, int BuffUuid), int> _buffConfigCache = new();
        private readonly List<BuffEventRecord> _buffEvents = new();

        private readonly ICatalogService _catalog;
        private readonly ILogService _log;
        private readonly IPlayerInfoCacheService? _playerCache;

        private long _dummyStartMs = -1;
        private long _combatEpoch;
        private bool _dummyCompleted;
        private DpsSnapshot? _frozenSnapshot;

        public int DummyTimerSeconds { get; set; } = 180;
        public string? CurrentPlayerUid { get; set; }

        public DpsStatistics(ICatalogService catalog, ILogService log, IPlayerInfoCacheService? playerCache = null)
        {
            _catalog = catalog;
            _log = log;
            _playerCache = playerCache;

            // 对照参考项目 DataStorage.LoadPlayerInfoFromFile：启动即把历史缓存灌入玩家表，
            // 抓包中途启动拿不到 SyncNearEntities 也能立刻显示已知玩家名/职业/流派
            if (_playerCache != null)
            {
                foreach (var entry in _playerCache.GetAll())
                    ApplyCacheEntryToNewUser(entry);
            }
        }

        private UserAgg GetOrAdd(long uid)
        {
            if (!_users.TryGetValue(uid, out var u))
            {
                u = new UserAgg();
                if (_playerCache != null && _playerCache.TryGet(uid.ToString(), out var cached))
                    ApplyCacheToUser(u, cached);
                _users[uid] = u;
            }
            return u;
        }

        private void ApplyCacheEntryToNewUser(PlayerInfoCacheEntry entry)
        {
            if (!long.TryParse(entry.Uid, out long uid) || uid == 0) return;
            if (_users.ContainsKey(uid)) return;
            var u = new UserAgg();
            ApplyCacheToUser(u, entry);
            _users[uid] = u;
        }

        private static void ApplyCacheToUser(UserAgg u, PlayerInfoCacheEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.Name)) u.Name = entry.Name;
            if (entry.ProfessionId > 0) u.ProfessionId = entry.ProfessionId;
            if (!string.IsNullOrWhiteSpace(entry.SchoolName))
            {
                u.SchoolName = entry.SchoolName;
                u.SchoolId = entry.SchoolId;
                u.SchoolInferred = entry.SchoolInferred;
            }
            if (entry.SeasonStrength > 0) u.SeasonStrength = entry.SeasonStrength;
            if (entry.FightPoint > 0) u.FightPoint = entry.FightPoint;
        }

        /// <summary>把当前玩家的资料写回持久化缓存（对照参考项目 SavePlayerInfoToFile，改为变化后防抖写盘）。</summary>
        private void SyncCacheLocked(long uid, UserAgg u)
        {
            if (_playerCache == null) return;
            _playerCache.Remember(new PlayerInfoCacheEntry
            {
                Uid = uid.ToString(),
                Name = u.Name,
                ProfessionId = u.ProfessionId,
                SchoolName = u.SchoolName,
                SchoolId = u.SchoolId,
                SchoolInferred = u.SchoolInferred,
                SeasonStrength = u.SeasonStrength,
                FightPoint = u.FightPoint
            });
        }

        public void SetName(long uid, string name, bool createIfMissing = true)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            lock (_lock)
            {
                if (!createIfMissing && !_users.ContainsKey(uid)) return;
                var u = createIfMissing ? GetOrAdd(uid) : _users[uid];
                if (u.Name == name) return;
                u.Name = name;
                // 倒计时冻结后仍可能通过 AOI/社交/聊天补到名字，同步修补已冻结快照，避免界面一直显示「玩家 UID」
                PatchFrozenPlayerLocked(uid, row => row.Name = name);
                SyncCacheLocked(uid, u);
                _log.LogInfo($"[DPS] 识别玩家名：{name}（UID {uid}）");
            }
        }

        public void SetFightPoint(long uid, int fightPoint)
        {
            lock (_lock)
            {
                var u = GetOrAdd(uid);
                u.FightPoint = fightPoint;
                PatchFrozenPlayerLocked(uid, row => row.FightPoint = fightPoint);
                SyncCacheLocked(uid, u);
            }
        }

        /// <summary>巡游强度来自社交资料同步（SocialData.user_attr_data.seasonStrength），不是能力评分。</summary>
        public void SetSeasonStrength(long uid, int seasonStrength)
        {
            lock (_lock)
            {
                var u = GetOrAdd(uid);
                u.SeasonStrength = seasonStrength;
                PatchFrozenPlayerLocked(uid, row => row.SeasonStrength = seasonStrength);
                SyncCacheLocked(uid, u);
            }
        }

        public void SetProfession(long uid, int professionId)
        {
            lock (_lock)
            {
                var u = GetOrAdd(uid);
                u.ProfessionId = professionId;
                string? professionName = _catalog.GetProfessionName(professionId);
                PatchFrozenPlayerLocked(uid, row =>
                {
                    row.ProfessionId = professionId;
                    row.ProfessionName = professionName;
                });
                SyncCacheLocked(uid, u);
                _log.LogDebug($"[DPS] 识别职业：{professionName ?? "未知"}（UID {uid}）");
            }
        }

        /// <summary>把冻结快照（倒计时结束后的只读结果）里对应玩家的资料字段同步成最新值，不修改伤害数值。</summary>
        private void PatchFrozenPlayerLocked(long uid, Action<PlayerStatData> patch)
        {
            if (_frozenSnapshot == null) return;
            string key = uid.ToString();
            foreach (var row in _frozenSnapshot.Players)
            {
                if (row.Uid == key) patch(row);
            }
        }

        /// <summary>自己的天赋阶段配置 ID（SyncContainerData → profession_list.talent_list[].talent_stage_cfg_id）。</summary>
        public void SetStageCfgId(long uid, int stageCfgId)
        {
            var info = _catalog.ResolveStage(stageCfgId);
            lock (_lock)
            {
                var u = GetOrAdd(uid);
                if (u.StageCfgId == stageCfgId) return;
                u.StageCfgId = stageCfgId;
                u.StageIsFirst = info?.IsFirstStage ?? false;
                if (info != null && !info.IsFirstStage)
                {
                    u.SchoolName = info.Name;
                    u.SchoolId = info.SchoolId;
                    u.SchoolInferred = false;
                    _log.LogInfo($"[DPS] 识别当前流派：{info.Name}（阶段 {stageCfgId}，UID {uid}）");
                }
                else
                {
                    u.SchoolName = null;
                    u.SchoolInferred = false;
                    _log.LogInfo($"[DPS] 天赋阶段 {stageCfgId}（职业一阶，未选择流派，UID {uid}）");
                }
                string? schoolName = u.SchoolName;
                int schoolId = u.SchoolId;
                bool schoolInferred = u.SchoolInferred;
                PatchFrozenPlayerLocked(uid, row =>
                {
                    row.SchoolName = schoolName;
                    row.SchoolId = schoolId;
                    row.SchoolInferred = schoolInferred;
                });
                SyncCacheLocked(uid, u);
            }
        }

        /// <summary>角色身上出现某个 Buff → 按「流派推荐天赋触发的 Buff」反推流派（队友流派的主要来源）。</summary>
        public void AddBuffHint(long uid, int buffId)
        {
            var hitSchools = _catalog.GetSchoolsByBuff(buffId);
            if (hitSchools.Count == 0) return;

            lock (_lock)
            {
                var u = GetOrAdd(uid);
                if (u.SchoolName != null && !u.SchoolInferred) return; // 已有精确流派（自己）
                foreach (int sid in hitSchools)
                {
                    u.SchoolHits.TryGetValue(sid, out int c);
                    u.SchoolHits[sid] = c + 1;
                }
                RecomputeInferredLocked(u, uid);
            }
        }

        /// <summary>
        /// 处理场景流 BuffEffectSync：1=AddTo、2=Remove、3=Replace、5=StackLayer、6=RemoveLayer。
        /// AddTo 的 RawData 才带 BuffID；同一事件里常有一条带 RawData + 一条空数据，因此按 (Uid, BuffUuid) 合并。
        /// </summary>
        public void ApplyBuffEffect(long uid, int type, int buffUuid, int buffId)
        {
            if (uid == 0 || buffUuid == 0) return;
            long now = Environment.TickCount64;

            lock (_lock)
            {
                var key = (uid, buffUuid);

                switch (type)
                {
                    case 1: // AddTo
                    case 3: // Replace
                    {
                        if (buffId <= 0 && _activeBuffs.TryGetValue(key, out var existing))
                            buffId = existing.BuffId;
                        if (buffId <= 0) _buffConfigCache.TryGetValue(key, out buffId);
                        if (buffId <= 0) return;

                        _buffConfigCache[key] = buffId;
                        if (_activeBuffs.TryGetValue(key, out var state))
                        {
                            // 同一 Uuid 的重复 AddTo（带 RawData 与空数据成对出现）：只补全 ID，不重复记事件
                            state.BuffId = buffId;
                            if (type == 3)
                            {
                                state.StartMs = now;
                                state.Stacks = 1;
                                RecordBuffEventLocked(uid, buffId, "替换", 1, 0, now);
                            }
                            break;
                        }

                        _activeBuffs[key] = new BuffState { BuffId = buffId, StartMs = now };
                        RecordBuffEventLocked(uid, buffId, type == 3 ? "替换" : "获得", 1, 0, now);
                        break;
                    }
                    case 2: // Remove
                    {
                        if (!_activeBuffs.TryGetValue(key, out var state))
                        {
                            // 抓包开始前就已存在的 Buff 被移除：没有 BuffID 映射，直接忽略
                            break;
                        }
                        double duration = Math.Max(0, (now - state.StartMs) / 1000.0);
                        RecordBuffEventLocked(uid, state.BuffId, "移除", state.Stacks, duration, now);
                        _activeBuffs.Remove(key);
                        break;
                    }
                    case 5: // StackLayer
                    {
                        if (!_activeBuffs.TryGetValue(key, out var state)) break;
                        state.Stacks++;
                        RecordBuffEventLocked(uid, state.BuffId, "层数 +1", state.Stacks, 0, now);
                        break;
                    }
                    case 6: // RemoveLayer
                    {
                        if (!_activeBuffs.TryGetValue(key, out var state)) break;
                        if (state.Stacks > 1)
                        {
                            state.Stacks--;
                            RecordBuffEventLocked(uid, state.BuffId, "层数 -1", state.Stacks, 0, now);
                        }
                        else
                        {
                            double duration = Math.Max(0, (now - state.StartMs) / 1000.0);
                            RecordBuffEventLocked(uid, state.BuffId, "移除", state.Stacks, duration, now);
                            _activeBuffs.Remove(key);
                        }
                        break;
                    }
                }
            }
        }

        private void RecordBuffEventLocked(long uid, int buffId, string action, int stacks, double durationSeconds, long now)
        {
            _buffEvents.Add(new BuffEventRecord
            {
                Time = DateTime.Now,
                Uid = uid,
                BuffId = buffId,
                Action = action,
                Stacks = stacks,
                DurationSeconds = durationSeconds,
            });
            if (_buffEvents.Count > MaxBuffEvents) _buffEvents.RemoveRange(0, _buffEvents.Count - MaxBuffEvents);
        }

        private void RecomputeInferredLocked(UserAgg u, long uid)
        {
            int bestSchool = 0, bestHits = 0, secondHits = 0;
            foreach (var kv in u.SchoolHits)
            {
                if (kv.Value > bestHits) { secondHits = bestHits; bestHits = kv.Value; bestSchool = kv.Key; }
                else if (kv.Value > secondHits) secondHits = kv.Value;
            }
            // 要求命中数严格领先，避免两个流派同时命中时误判
            if (bestSchool == 0 || bestHits <= secondHits) return;
            string? name = _catalog.GetSchoolName(bestSchool);
            if (string.IsNullOrEmpty(name)) return;
            if (u.SchoolName == name && u.SchoolInferred) return;
            u.SchoolName = name;
            u.SchoolId = bestSchool;
            u.SchoolInferred = true;
            PatchFrozenPlayerLocked(uid, row =>
            {
                row.SchoolName = name;
                row.SchoolId = bestSchool;
                row.SchoolInferred = true;
            });
            SyncCacheLocked(uid, u);
            _log.LogInfo($"[DPS] 推断流派：{name}（UID {uid}，流派天赋 Buff 命中 {bestHits} 次）");
        }

        public string GetDisplayName(long uid)
        {
            lock (_lock)
                return _users.TryGetValue(uid, out var u) && !string.IsNullOrWhiteSpace(u.Name) ? u.Name! : $"UID: {uid}";
        }

        public void AddDamage(long uid, int skillId, long damage, bool isCrit, bool isLucky, long hpLessenValue)
        {
            long now = Environment.TickCount64;
            bool timerStarted = false;
            lock (_lock)
            {
                if (_dummyCompleted) return;

                if (_dummyStartMs < 0)
                {
                    _dummyStartMs = now;
                    timerStarted = true;
                }

                var u = GetOrAdd(uid);
                if (u.FirstDamageMs < 0) u.FirstDamageMs = now;
                u.LastDamageMs = now;
                u.TotalDamage += damage;
                u.TotalHitCount++;
                if (isCrit && isLucky) { u.DamageCritLucky += damage; u.CountCritical++; u.CountLucky++; }
                else if (isCrit) { u.DamageCritical += damage; u.CountCritical++; }
                else if (isLucky) { u.DamageLucky += damage; u.CountLucky++; }
                else { u.DamageNormal += damage; u.CountNormal++; }
                u.DamageHpLessen += hpLessenValue;
                u.DpsWindow.Add((now, damage));

                var s = GetOrAddSkill(u, skillId);
                s.Damage += damage;
                s.HitCount++;
                if (isCrit) s.CritCount++;
                if (damage > s.MaxHit) s.MaxHit = damage;
            }

            if (timerStarted)
                _log.LogInfo($"[DPS] 打桩计时开始（首次出现伤害），计时 {DummyTimerSeconds} 秒");
        }

        public void AddHealing(long uid, int skillId, long healing, bool isCrit, bool isLucky)
        {
            long now = Environment.TickCount64;
            lock (_lock)
            {
                if (_dummyCompleted) return;
                var u = GetOrAdd(uid);
                if (u.FirstHealingMs < 0) u.FirstHealingMs = now;
                u.LastHealingMs = now;
                u.TotalHealing += healing;
                if (isCrit && isLucky) { u.HealingCritLucky += healing; u.CountCritical++; u.CountLucky++; }
                else if (isCrit) { u.HealingCritical += healing; u.CountCritical++; }
                else if (isLucky) { u.HealingLucky += healing; u.CountLucky++; }
                else { u.HealingNormal += healing; }
                u.HpsWindow.Add((now, healing));

                var s = GetOrAddSkill(u, skillId);
                s.Healing += healing;
                s.HitCount++;
                if (isCrit) s.CritCount++;
                if (healing > s.MaxHit) s.MaxHit = healing;
            }
        }

        public void AddTakenDamage(long uid, long damage)
        {
            lock (_lock)
            {
                if (_dummyCompleted) return;
                var u = GetOrAdd(uid);
                u.DamageHpLessen += 0; // 承伤目前只保留占位，与 JS 版统计口径一致（不计入 DPS）
            }
        }

        private static SkillAgg GetOrAddSkill(UserAgg u, int skillId)
        {
            if (!u.Skills.TryGetValue(skillId, out var s))
            {
                s = new SkillAgg();
                u.Skills[skillId] = s;
            }
            return s;
        }

        public void Clear()
        {
            lock (_lock)
            {
                _users.Clear();
                _activeBuffs.Clear();
                _buffConfigCache.Clear();
                _buffEvents.Clear();
                _dummyStartMs = -1;
                _dummyCompleted = false;
                _frozenSnapshot = null;
                _combatEpoch++;
            }
            _log.LogInfo("[DPS] 统计数据已清空（伤害/治疗/打桩计时）");
        }

        /// <summary>
        /// 刷新数据：只重置战斗统计（伤害/治疗/时间轴/技能/Buff/打桩计时），
        /// 保留玩家身份资料与当前玩家 UID，后续伤害事件会从零重新累计。
        /// </summary>
        public void ResetCombatData()
        {
            lock (_lock)
            {
                foreach (var user in _users.Values) user.ResetCombat();
                _activeBuffs.Clear();
                _buffConfigCache.Clear();
                _buffEvents.Clear();
                _dummyStartMs = -1;
                _dummyCompleted = false;
                _frozenSnapshot = null;
                _combatEpoch++;
            }
            _log.LogInfo("[DPS] 数据已刷新：清空统计并重新开始计算（保留玩家资料与抓包连接）");
        }

        public DpsSnapshot BuildSnapshot(bool isCapturing)
        {
            lock (_lock)
            {
                if (_frozenSnapshot != null) return _frozenSnapshot;

                long now = Environment.TickCount64;
                bool dummyCompletedNow = false;
                double dummyElapsed = 0;
                if (_dummyStartMs >= 0)
                {
                    dummyElapsed = Math.Max(0, (now - _dummyStartMs) / 1000.0);
                    if (dummyElapsed >= DummyTimerSeconds && !_dummyCompleted)
                    {
                        _dummyCompleted = true;
                        dummyCompletedNow = true;
                    }
                }

                var players = new List<PlayerStatData>(_users.Count);
                long teamDamage = 0, teamHealing = 0;
                double teamRtDps = 0, teamRtHps = 0, teamMaxRtDps = 0;
                long teamFirstMs = -1, teamLastMs = -1;

                foreach (var kv in _users)
                {
                    var u = kv.Value;
                    Purge(u.DpsWindow, now);
                    Purge(u.HpsWindow, now);

                    long rtDps = 0;
                    foreach (var e in u.DpsWindow) rtDps += e.Value;
                    long rtHps = 0;
                    foreach (var e in u.HpsWindow) rtHps += e.Value;
                    u.RealTimeDps = rtDps;
                    u.RealTimeHps = rtHps;
                    if (rtDps > u.MaxRealTimeDps) u.MaxRealTimeDps = rtDps;
                    if (rtHps > u.MaxRealTimeHps) u.MaxRealTimeHps = rtHps;

                    // 每 250ms 快照一次，但曲线按整秒只保留一个点（同一秒内持续覆盖为最新滚动秒伤）
                    if (_dummyStartMs >= 0)
                    {
                        int sec = (int)Math.Max(0, (now - _dummyStartMs) / 1000);
                        if (sec == u.LastTimelineSecond && u.Timeline.Count > 0)
                        {
                            u.Timeline[^1] = new DpsTimelinePoint(u.Timeline[^1].Second, rtDps, u.TotalDamage);
                        }
                        else if (sec > u.LastTimelineSecond)
                        {
                            int from = u.LastTimelineSecond + 1;
                            for (int s = from; s <= sec; s++)
                                u.Timeline.Add(new DpsTimelinePoint(s, s == sec ? rtDps : 0, u.TotalDamage));
                            u.LastTimelineSecond = sec;
                        }
                    }

                    double totalDps = u.FirstDamageMs >= 0 && u.LastDamageMs - u.FirstDamageMs >= 1000
                        ? u.TotalDamage * 1000.0 / (u.LastDamageMs - u.FirstDamageMs)
                        : 0;
                    double totalHps = u.FirstHealingMs >= 0 && u.LastHealingMs - u.FirstHealingMs >= 1000
                        ? u.TotalHealing * 1000.0 / (u.LastHealingMs - u.FirstHealingMs)
                        : 0;

                    if (u.TotalDamage == 0 && u.TotalHealing == 0) continue;

                    teamDamage += u.TotalDamage;
                    teamHealing += u.TotalHealing;
                    teamRtDps += rtDps;
                    teamRtHps += rtHps;
                    if (u.MaxRealTimeDps > teamMaxRtDps) teamMaxRtDps = u.MaxRealTimeDps;
                    if (u.FirstDamageMs >= 0)
                    {
                        if (teamFirstMs < 0 || u.FirstDamageMs < teamFirstMs) teamFirstMs = u.FirstDamageMs;
                        if (u.LastDamageMs > teamLastMs) teamLastMs = u.LastDamageMs;
                    }

                    var row = new PlayerStatData
                    {
                        Uid = kv.Key.ToString(),
                        Name = string.IsNullOrWhiteSpace(u.Name) ? $"UID: {kv.Key}" : u.Name!,
                        ProfessionName = _catalog.GetProfessionName(u.ProfessionId),
                        ProfessionId = u.ProfessionId,
                        SchoolName = u.SchoolName,
                        SchoolId = u.SchoolId,
                        SchoolInferred = u.SchoolInferred,
                        SeasonStrength = u.SeasonStrength,
                        FightPoint = u.FightPoint,
                        IsCurrentPlayer = CurrentPlayerUid == kv.Key.ToString(),
                        AvatarPath = _catalog.GetAvatarPath(kv.Key.ToString()),
                        RealTimeDps = rtDps,
                        MaxRealTimeDps = u.MaxRealTimeDps,
                        TotalDps = totalDps,
                        RealTimeHps = rtHps,
                        MaxRealTimeHps = u.MaxRealTimeHps,
                        TotalHps = totalHps,
                        DamageNormal = u.DamageNormal,
                        DamageCritical = u.DamageCritical,
                        DamageLucky = u.DamageLucky,
                        DamageCritLucky = u.DamageCritLucky,
                        DamageHpLessen = u.DamageHpLessen,
                        TotalDamage = u.TotalDamage,
                        CountNormal = u.CountNormal,
                        CountCritical = u.CountCritical,
                        CountLucky = u.CountLucky,
                        TotalHitCount = u.TotalHitCount,
                        HealingNormal = u.HealingNormal,
                        HealingCritical = u.HealingCritical,
                        HealingLucky = u.HealingLucky,
                        HealingCritLucky = u.HealingCritLucky,
                        TotalHealing = u.TotalHealing,
                        DamageSharePercent = 0,
                        Skills = u.Skills
                            .Select(sk => new SkillStatData
                            {
                                SkillId = sk.Key,
                                Name = _catalog.GetSkillName(sk.Key),
                                Description = _catalog.GetSkillDescription(sk.Key),
                                Damage = sk.Value.Damage,
                                Healing = sk.Value.Healing,
                                HitCount = sk.Value.HitCount,
                                CritCount = sk.Value.CritCount,
                                MaxHit = sk.Value.MaxHit
                            })
                            .OrderByDescending(sk => sk.Damage)
                            .ThenByDescending(sk => sk.Healing)
                            .ToList(),
                        Timeline = u.Timeline.ToArray()
                    };
                    players.Add(row);
                }

                players.Sort((a, b) => b.TotalDamage.CompareTo(a.TotalDamage));
                for (int i = 0; i < players.Count; i++)
                {
                    players[i].Rank = i + 1;
                    if (teamDamage > 0) players[i].DamageSharePercent = players[i].TotalDamage * 100.0 / teamDamage;
                }

                int combatSeconds = teamFirstMs >= 0 && teamLastMs >= teamFirstMs
                    ? (int)((teamLastMs - teamFirstMs) / 1000) : 0;

                var timer = new DummyTimerSnapshot
                {
                    DurationSeconds = DummyTimerSeconds,
                    IsRunning = _dummyStartMs >= 0 && !_dummyCompleted,
                    IsCompleted = _dummyCompleted,
                    ElapsedSeconds = _dummyStartMs >= 0 ? Math.Min(dummyElapsed, DummyTimerSeconds) : 0,
                    RemainingSeconds = _dummyStartMs >= 0 ? Math.Max(0, DummyTimerSeconds - dummyElapsed) : DummyTimerSeconds,
                    FrozenTotalDamage = _dummyCompleted ? teamDamage : 0,
                    FrozenTotalDps = _dummyCompleted && _dummyStartMs >= 0
                        ? teamDamage * 1000.0 / Math.Max(1, now - _dummyStartMs) : 0
                };

                // 同一玩家同一 BuffID 可能对应多个运行时实例，界面按 (玩家, BuffID) 聚合，避免同一 Buff 重复占行
                var groupedBuffs = _activeBuffs
                    .GroupBy(kv => (kv.Key.Uid, kv.Value.BuffId))
                    .Select(g => new
                    {
                        Uid = g.Key.Uid,
                        BuffId = g.Key.BuffId,
                        StartMs = g.Min(x => x.Value.StartMs),
                        Stacks = g.Sum(x => x.Value.Stacks),
                    });

                var activeBuffs = new List<ActiveBuffData>(_activeBuffs.Count);
                foreach (var item in groupedBuffs)
                {
                    var info = _catalog.GetBuffInfo(item.BuffId);
                    long uid = item.Uid;
                    _users.TryGetValue(uid, out var owner);
                    activeBuffs.Add(new ActiveBuffData
                    {
                        Uid = uid.ToString(),
                        PlayerName = owner?.Name is { Length: > 0 } n ? n : $"UID: {uid}",
                        ProfessionId = owner?.ProfessionId ?? 0,
                        ProfessionName = _catalog.GetProfessionName(owner?.ProfessionId ?? 0),
                        SchoolName = owner?.SchoolName,
                        BuffId = item.BuffId,
                        Name = info?.Name ?? $"Buff {item.BuffId}",
                        Description = info?.Description ?? string.Empty,
                        Tags = info?.Tags ?? string.Empty,
                        IsWatch = info?.IsWatch ?? false,
                        WatchCategory = info?.WatchCategory ?? string.Empty,
                        WatchOwner = info?.WatchOwner ?? string.Empty,
                        Stacks = item.Stacks,
                        ElapsedSeconds = Math.Max(0, (now - item.StartMs) / 1000.0),
                    });
                }
                activeBuffs.Sort((a, b) =>
                {
                    if (a.IsWatch != b.IsWatch) return a.IsWatch ? -1 : 1;
                    return b.ElapsedSeconds.CompareTo(a.ElapsedSeconds);
                });

                var buffEvents = new List<BuffEventData>(_buffEvents.Count);
                for (int i = _buffEvents.Count - 1; i >= 0; i--)
                {
                    var e = _buffEvents[i];
                    var info = _catalog.GetBuffInfo(e.BuffId);
                    _users.TryGetValue(e.Uid, out var evUser);
                    buffEvents.Add(new BuffEventData
                    {
                        Time = e.Time,
                        Uid = e.Uid.ToString(),
                        PlayerName = evUser?.Name is { Length: > 0 } evName ? evName : $"UID: {e.Uid}",
                        BuffId = e.BuffId,
                        Name = info?.Name ?? $"Buff {e.BuffId}",
                        Action = e.Action,
                        Description = info?.Description ?? string.Empty,
                        IsWatch = info?.IsWatch ?? false,
                        WatchCategory = info?.WatchCategory ?? string.Empty,
                        Stacks = e.Stacks,
                        DurationSeconds = e.DurationSeconds,
                    });
                }

                var snapshot = new DpsSnapshot
                {
                    Timestamp = DateTime.Now,
                    CombatEpoch = _combatEpoch,
                    IsCapturing = isCapturing,
                    TeamTotalDamage = teamDamage,
                    TeamTotalHealing = teamHealing,
                    TeamRealtimeDps = teamRtDps,
                    TeamRealtimeHps = teamRtHps,
                    TeamMaxRealtimeDps = teamMaxRtDps,
                    CurrentPlayerUid = CurrentPlayerUid,
                    CombatDurationSeconds = combatSeconds,
                    Players = players,
                    ActiveBuffs = activeBuffs,
                    BuffEvents = buffEvents,
                    DummyTimer = timer
                };

                if (dummyCompletedNow)
                {
                    _frozenSnapshot = snapshot;
                    _log.LogInfo($"[DPS] 打桩计时结束（{DummyTimerSeconds} 秒），总伤害 {teamDamage:N0}，结果已冻结");
                }
                return snapshot;
            }
        }

        private static void Purge(List<(long TimeMs, long Value)> window, long now)
        {
            int remove = 0;
            while (remove < window.Count && now - window[remove].TimeMs > DpsWindowMs) remove++;
            if (remove > 0) window.RemoveRange(0, remove);
        }
    }
}