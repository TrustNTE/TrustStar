using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// DPS/HPS 统计聚合（对照 StarResonanceDPS main.js 的 UserDataManager）。
    /// 打桩模式开启后：从出现第一条伤害开始计时，到达设定时长后冻结结果；默认关闭，不自动启动。
    /// </summary>
    public sealed class DpsStatistics
    {
        private const int DpsWindowMs = 1000;
        /// <summary>同一次阵亡可能连续下发多条 IsDead=true 的伤害事件；2 秒内只记一次阵亡。</summary>
        private const long DeathDedupWindowMs = 2000;
        private const int MaxDeathsPerUser = 50;

        /// <summary>
        /// 不改职业 ID、只通过 Buff 替换战斗技能表现的变身意志：
        /// 暴风龙维鲁德拉（3894）释放「龙威解放」后由 2110202「暴风龙-战斗技能替换」切换技能组，
        /// 场景实体不会上报独立变身职业，因此用该 Buff 的存续状态驱动流派列显示。
        /// </summary>
        private static readonly IReadOnlyDictionary<int, int> SkillReplaceTransformBuffWillIds =
            new Dictionary<int, int>
            {
                [2110202] = 3894,
            };

        private sealed class DeathAgg
        {
            public int Index;
            public int CombatSecond;
            public int CauseSkillId;
            public string CauseName = string.Empty;
            public long FatalDamage;
            public long FatalHpLoss;
            public long MaxHitBeforeDeath;
            public long MaxHpLossBeforeDeath;
            public bool IsCrit;
        }

        private sealed class SkillAgg
        {
            public long Damage;
            public long Healing;
            public long TeamHealing;
            public long SelfHealing;
            public int DamageHitCount;
            public int DamageCritCount;
            public long DamageMaxHit;
            public int HealingHitCount;
            public int HealingCritCount;
            public long HealingMaxHit;
        }

        private sealed class TakenSkillAgg
        {
            public long RawDamage;
            public long EffectiveDamage;
            public int HitCount;
            public long MaxRawHit;
            public long MaxEffectiveHit;
        }

        private sealed class UserAgg
        {
            public string? Name;
            public int ProfessionId;
            /// <summary>当前变身形态 ID（8 陶洛斯 / 14 露西 / 15 纳兹 / 16 利姆鲁），非 0 时流派列显示变身意志名，基础职业与流派状态保持不变。</summary>
            public int TemporaryProfessionId;
            /// <summary>通过战斗技能替换 Buff 进入的变身意志 ID（3894 暴风龙维鲁德拉），非 0 时流派列显示该意志名，基础职业与流派状态保持不变。</summary>
            public int TemporaryTransformWillId;
            /// <summary>职业来自场景实体实时属性（AttrProfessionId），队友的社交/队伍快照可能还是切职业前的旧值，不能反向覆盖。</summary>
            public bool ProfessionFromEntity;
            /// <summary>当前精确流派所属的职业 ID，用于职业变更后判断流派是否已经过期。</summary>
            public int ExactSchoolProfessionId;
            public int FightPoint;
            public int SeasonStrength;
            public int RoleLevel;
            public int SeasonLevel;
            public long DamageNormal, DamageCritical, DamageLucky, DamageCritLucky, DamageHpLessen, TotalDamage;
            public int CountNormal, CountCritical, CountLucky, TotalHitCount;
            public long HealingNormal, HealingCritical, HealingLucky, HealingCritLucky, TotalHealing;
            public long TeamHealing, SelfHealing;
            public long TotalTakenDamage, EffectiveTakenDamage, SelfDamage;
            public long MaxHitBeforeDeath, MaxHpLossBeforeDeath;
            public long CurrentLifeMaxRawHitTaken, CurrentLifeMaxEffectiveHitTaken;
            public int DeathCount;
            public long LastDeathMs = -1;
            public readonly List<DeathAgg> Deaths = new();
            public readonly Dictionary<int, TakenSkillAgg> TakenSkills = new();
            public long FirstDamageMs = -1, LastDamageMs = -1;
            public long FirstHealingMs = -1, LastHealingMs = -1;
            public long FirstTeamHealingMs = -1, LastTeamHealingMs = -1;
            public double RealTimeDps, MaxRealTimeDps, RealTimeHps, MaxRealTimeHps, RealTimeTeamHps;
            public double RealTimeTakenDps, MaxRealTimeTakenDps;
            public readonly List<(long TimeMs, long Value)> DpsWindow = new();
            public readonly List<(long TimeMs, long Value)> HpsWindow = new();
            public readonly List<(long TimeMs, long Value)> TeamHpsWindow = new();
            public readonly List<(long TimeMs, long Value)> TakenWindow = new();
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
            /// <summary>自己 0x15 槽位 7/8 的精确装备意志（奥义在前）；优先于 ObservedWillIds。</summary>
            public readonly List<int> EquippedWillIds = new();
            /// <summary>队友没有直接意志字段，按本局观测到的意志技能释放记录（最近使用在前，最多 2 个）。</summary>
            public readonly List<int> ObservedWillIds = new();
            public long LastTouchedMs;

            /// <summary>清空战斗统计，但保留玩家名字/职业/流派/属性/天赋等身份资料。</summary>
            public void ResetCombat()
            {
                DamageNormal = DamageCritical = DamageLucky = DamageCritLucky = DamageHpLessen = TotalDamage = 0;
                CountNormal = CountCritical = CountLucky = TotalHitCount = 0;
                HealingNormal = HealingCritical = HealingLucky = HealingCritLucky = TotalHealing = 0;
                TeamHealing = SelfHealing = 0;
                TotalTakenDamage = EffectiveTakenDamage = SelfDamage = 0;
                MaxHitBeforeDeath = MaxHpLossBeforeDeath = CurrentLifeMaxRawHitTaken = CurrentLifeMaxEffectiveHitTaken = 0;
                DeathCount = 0;
                LastDeathMs = -1;
                Deaths.Clear();
                TakenSkills.Clear();
                FirstDamageMs = LastDamageMs = FirstHealingMs = LastHealingMs = -1;
                FirstTeamHealingMs = LastTeamHealingMs = -1;
                RealTimeDps = MaxRealTimeDps = RealTimeHps = MaxRealTimeHps = RealTimeTeamHps = 0;
                RealTimeTakenDps = MaxRealTimeTakenDps = 0;
                DpsWindow.Clear();
                HpsWindow.Clear();
                TeamHpsWindow.Clear();
                TakenWindow.Clear();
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
        /// <summary>玩家聚合表上限：挂机跨地图/跨副本遇到大量路人时按“无战斗数据优先、最久未访问优先”淘汰，避免内存只增不减。</summary>
        private const int MaxTrackedUsers = 512;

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
        private long _lastCombatActivityMs;
        private bool _dummyEnabled;
        private bool _dummyCompleted;
        private DpsSnapshot? _frozenSnapshot;

        /// <summary>最近一次收到伤害/治疗来源的本机时间戳（Environment.TickCount64），0 表示本轮还没有来源。</summary>
        public long LastCombatActivityMs
        {
            get { lock (_lock) return _lastCombatActivityMs; }
        }

        /// <summary>当前是否存在任何伤害、承伤或治疗统计（用于空闲自动清空前判断，避免空表反复刷新）。</summary>
        public bool HasCombatData()
        {
            lock (_lock)
            {
                foreach (var u in _users.Values)
                    if (u.TotalDamage > 0 || u.TotalHealing > 0 || u.TotalTakenDamage > 0) return true;
                return false;
            }
        }

        public int DummyTimerSeconds { get; set; } = 180;

        /// <summary>打桩模式开关：关闭时不启动打桩倒计时、不冻结结果；开启时若当前已有战斗数据则从开启时刻开始倒计时。</summary>
        public bool DummyTimerEnabled
        {
            get { lock (_lock) return _dummyEnabled; }
            set
            {
                lock (_lock)
                {
                    if (_dummyEnabled == value) return;
                    _dummyEnabled = value;
                    if (!value)
                    {
                        _dummyStartMs = -1;
                        _dummyCompleted = false;
                        _frozenSnapshot = null;
                        return;
                    }

                    bool hasDamage = false;
                    foreach (var u in _users.Values)
                    {
                        if (u.TotalDamage > 0)
                        {
                            hasDamage = true;
                            break;
                        }
                    }
                    if (!hasDamage) return;

                    _dummyStartMs = Environment.TickCount64;
                    _dummyCompleted = false;
                    _frozenSnapshot = null;
                    foreach (var u in _users.Values)
                    {
                        u.Timeline.Clear();
                        u.LastTimelineSecond = -1;
                    }
                }
            }
        }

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
                EvictUsersIfNeededLocked(uid);
                u = new UserAgg();
                if (_playerCache != null && _playerCache.TryGet(uid.ToString(), out var cached))
                    ApplyCacheToUser(u, cached);
                _users[uid] = u;
            }
            u.LastTouchedMs = Environment.TickCount64;
            return u;
        }

        private void EvictUsersIfNeededLocked(long incomingUid)
        {
            if (_users.Count < MaxTrackedUsers) return;

            long currentUid = long.TryParse(CurrentPlayerUid, out var parsedCurrent) ? parsedCurrent : 0;
            long oldestUid = 0;
            long oldestTouched = long.MaxValue;
            foreach (var kv in _users)
            {
                if (kv.Key == incomingUid || kv.Key == currentUid) continue;
                var candidate = kv.Value;
                // 优先淘汰没有任何伤害/承伤/治疗贡献的缓存玩家（例如启动时灌入的、当前场景未出现的历史玩家）。
                if (candidate.TotalDamage == 0 && candidate.TotalHealing == 0 && candidate.TotalTakenDamage == 0)
                {
                    EvictUserLocked(kv.Key);
                    return;
                }
                if (candidate.LastTouchedMs < oldestTouched)
                {
                    oldestTouched = candidate.LastTouchedMs;
                    oldestUid = kv.Key;
                }
            }

            if (oldestUid != 0)
                EvictUserLocked(oldestUid);
        }

        private void EvictUserLocked(long uid)
        {
            _users.Remove(uid);
            if (_activeBuffs.Count == 0 && _buffConfigCache.Count == 0) return;
            List<(long Uid, int BuffUuid)>? buffKeys = null;
            foreach (var key in _activeBuffs.Keys)
            {
                if (key.Uid != uid) continue;
                (buffKeys ??= new List<(long, int)>()).Add(key);
            }
            if (buffKeys != null)
            {
                foreach (var key in buffKeys) _activeBuffs.Remove(key);
            }
            List<(long Uid, int BuffUuid)>? cacheKeys = null;
            foreach (var key in _buffConfigCache.Keys)
            {
                if (key.Uid != uid) continue;
                (cacheKeys ??= new List<(long, int)>()).Add(key);
            }
            if (cacheKeys != null)
            {
                foreach (var key in cacheKeys) _buffConfigCache.Remove(key);
            }
        }

        private void ApplyCacheEntryToNewUser(PlayerInfoCacheEntry entry)
        {
            if (!long.TryParse(entry.Uid, out long uid) || uid == 0) return;
            if (_users.ContainsKey(uid) || _users.Count >= MaxTrackedUsers) return;
            var u = new UserAgg();
            ApplyCacheToUser(u, entry);
            _users[uid] = u;
        }

        private static void ApplyCacheToUser(UserAgg u, PlayerInfoCacheEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.Name)) u.Name = entry.Name;
            bool temporaryProfession = IsTemporaryProfession(entry.ProfessionId);
            if (entry.ProfessionId > 0 && !temporaryProfession)
            {
                u.ProfessionId = entry.ProfessionId;
                u.ProfessionFromEntity = entry.ProfessionFromEntity;
            }
            if (!temporaryProfession && !string.IsNullOrWhiteSpace(entry.SchoolName))
            {
                u.SchoolName = entry.SchoolName;
                u.SchoolId = entry.SchoolId;
                u.SchoolInferred = entry.SchoolInferred;
                // 缓存里的精确流派属于缓存记录的职业；若本局实时职业不同，需要丢弃旧职业的流派
                u.ExactSchoolProfessionId = entry.SchoolInferred ? 0 : entry.ProfessionId;
            }
            if (entry.SeasonStrength > 0) u.SeasonStrength = entry.SeasonStrength;
            if (entry.FightPoint > 0) u.FightPoint = entry.FightPoint;
            if (entry.RoleLevel > 0) u.RoleLevel = entry.RoleLevel;
            if (entry.SeasonLevel > 0) u.SeasonLevel = entry.SeasonLevel;
        }

        /// <summary>把当前玩家的资料写回持久化缓存（对照参考项目 SavePlayerInfoToFile，改为变化后防抖写盘）。</summary>
        private void SyncCacheLocked(long uid, UserAgg u)
        {
            if (_playerCache == null) return;
            string uidText = uid.ToString();
            bool isCurrent = string.Equals(CurrentPlayerUid, uidText, StringComparison.Ordinal);
            if (!isCurrent && string.IsNullOrWhiteSpace(CurrentPlayerUid) &&
                _playerCache.TryGet(uidText, out var previous))
            {
                isCurrent = previous.IsCurrentPlayer;
            }
            _playerCache.Remember(new PlayerInfoCacheEntry
            {
                Uid = uidText,
                Name = u.Name,
                ProfessionId = u.ProfessionId,
                ProfessionFromEntity = u.ProfessionFromEntity,
                SchoolName = u.SchoolName,
                SchoolId = u.SchoolId,
                SchoolInferred = u.SchoolInferred,
                IsCurrentPlayer = isCurrent,
                SeasonStrength = u.SeasonStrength,
                FightPoint = u.FightPoint,
                RoleLevel = u.RoleLevel,
                SeasonLevel = u.SeasonLevel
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
                _log.LogPacket($"[DPS] 识别玩家名：{name}（UID {uid}）");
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

        /// <summary>角色等级与赛季等级来自社交基础资料（basic_data 字段 6/19），队友同样随 SocialData.team_data 下发。</summary>
        public void SetLevels(long uid, int roleLevel, int seasonLevel)
        {
            if (roleLevel <= 0 && seasonLevel <= 0) return;
            lock (_lock)
            {
                var u = GetOrAdd(uid);
                bool changed = false;
                if (roleLevel > 0 && u.RoleLevel != roleLevel) { u.RoleLevel = roleLevel; changed = true; }
                if (seasonLevel > 0 && u.SeasonLevel != seasonLevel) { u.SeasonLevel = seasonLevel; changed = true; }
                if (!changed) return;
                PatchFrozenPlayerLocked(uid, row =>
                {
                    if (roleLevel > 0) row.RoleLevel = roleLevel;
                    if (seasonLevel > 0) row.SeasonLevel = seasonLevel;
                });
                SyncCacheLocked(uid, u);
            }
        }

        /// <summary>
        /// 8 为陶洛斯变身形态（ProfessionTable 的 AnimTemplate 为 taurus，技能 1801~1812 均为陶洛斯技能），不是可玩基础职业；
        /// 14 起为联动变身形态（14 露西、15 纳兹、16 利姆鲁及后续形态）。这些 ID 都不是玩家基础职业，
        /// 变身时场景属性会临时上报，若当成职业会顶掉神盾骑士等真实职业并显示成未知职业。
        /// </summary>
        internal static bool IsTemporaryProfession(int professionId) => professionId == 8 || professionId >= 14;

        /// <summary>当前是否处于任意变身形态：变身期间流派列显示变身意志名，基础职业与基础流派状态保持不变。</summary>
        private static bool IsTransforming(UserAgg u)
            => u.TemporaryProfessionId != 0 || u.TemporaryTransformWillId != 0;

        /// <summary>流派列显示值：变身期间显示变身意志名（陶洛斯 / 露西 / 纳兹 / 利姆鲁 / 暴风龙维鲁德拉），其余显示基础流派。</summary>
        private string? GetDisplaySchoolName(UserAgg u)
        {
            if (u.TemporaryProfessionId != 0)
                return _catalog.GetProfessionName(u.TemporaryProfessionId) ?? u.SchoolName;
            if (u.TemporaryTransformWillId != 0)
                return _catalog.GetWillSkill(u.TemporaryTransformWillId)?.Name ?? u.SchoolName;
            return u.SchoolName;
        }

        /// <summary>把玩家当前的职业、变身流派显示同步到冻结快照中的对应行。</summary>
        private void ApplyIdentityToFrozenRowLocked(long uid, UserAgg u)
        {
            string? professionName = _catalog.GetProfessionName(u.ProfessionId);
            string? schoolName = GetDisplaySchoolName(u);
            bool transforming = IsTransforming(u);
            int schoolId = transforming ? 0 : u.SchoolId;
            bool schoolInferred = !transforming && u.SchoolInferred;
            PatchFrozenPlayerLocked(uid, row =>
            {
                row.ProfessionId = u.ProfessionId;
                row.ProfessionName = professionName;
                row.SchoolName = schoolName;
                row.SchoolId = schoolId;
                row.SchoolInferred = schoolInferred;
            });
        }

        /// <summary>
        /// 写入职业。fromEntity=true 表示来自场景实体实时属性（AttrProfessionId），优先级高于队伍社交资料：
        /// 玩家切换职业后，队伍快照里的 profession_data 可能还是旧职业，不能反向覆盖实时职业。
        /// 8/14/15/16 分别是陶洛斯 / 露西 / 纳兹 / 利姆鲁变身形态，不覆盖基础职业，仅在流派列显示变身意志名。
        /// </summary>
        public void SetProfession(long uid, int professionId, bool fromEntity = false)
        {
            if (professionId <= 0) return;
            if (IsTemporaryProfession(professionId))
            {
                // 变身形态以场景实体实时属性为准；社交快照可能滞后，不接收其中的变身职业
                if (!fromEntity) return;
                lock (_lock)
                {
                    var current = GetOrAdd(uid);
                    string? tempName = _catalog.GetProfessionName(professionId);
                    if (string.IsNullOrWhiteSpace(tempName))
                    {
                        _log.LogPacket($"[DPS] 忽略未知的临时变身职业：{professionId}（UID {uid}，来源={(fromEntity ? "场景实体" : "社交资料")}）");
                        return;
                    }
                    if (current.TemporaryProfessionId == professionId) return;
                    current.TemporaryProfessionId = professionId;
                    ApplyIdentityToFrozenRowLocked(uid, current);
                    string baseProfession = current.ProfessionId > 0
                        ? (_catalog.GetProfessionName(current.ProfessionId) ?? current.ProfessionId.ToString())
                        : "尚未识别";
                    _log.LogPacket($"[DPS] 识别变身：{tempName}（ID {professionId}，UID {uid}，来源={(fromEntity ? "场景实体" : "社交资料")}，保留基础职业 {baseProfession}）");
                }
                return;
            }
            lock (_lock)
            {
                var u = GetOrAdd(uid);
                if (u.TemporaryProfessionId != 0)
                {
                    if (professionId == u.ProfessionId)
                    {
                        // 社交快照推基础职业不能退出变身；只有场景实体重新上报基础职业才表示变身结束
                        if (!fromEntity) return;
                        u.TemporaryProfessionId = 0;
                        ApplyIdentityToFrozenRowLocked(uid, u);
                        string? restoredProfession = _catalog.GetProfessionName(u.ProfessionId);
                        if (u.TemporaryTransformWillId != 0)
                        {
                            string buffTransform = _catalog.GetWillSkill(u.TemporaryTransformWillId)?.Name ?? $"意志 {u.TemporaryTransformWillId}";
                            _log.LogPacket($"[DPS] 退出变身形态：恢复基础职业 {restoredProfession ?? "未知"}（UID {uid}，仍由技能替换 Buff 显示 {buffTransform}）");
                        }
                        else
                        {
                            _log.LogPacket($"[DPS] 退出变身：恢复基础职业 {restoredProfession ?? "未知"}（UID {uid}，基础流派 {u.SchoolName ?? "未识别"}）");
                        }
                        return;
                    }
                    if (!fromEntity)
                    {
                        // 已知基础职业时忽略滞后的社交快照；基础职业未知时只补录基础职业，不覆盖变身显示
                        if (u.ProfessionId != 0) return;
                    }
                    else
                    {
                        // 场景实体上报了不同的基础职业：变身结束并进入正常职业切换流程
                        u.TemporaryProfessionId = 0;
                    }
                }
                if (!fromEntity && u.ProfessionFromEntity && u.ProfessionId != 0 && u.ProfessionId != professionId)
                {
                    _log.LogPacket($"[DPS] 忽略过期的社交职业：{professionId}（UID {uid}，当前实时职业 {u.ProfessionId}）");
                    return;
                }
                if (fromEntity) u.ProfessionFromEntity = true;

                if (u.ProfessionId == professionId)
                {
                    if (fromEntity) SyncCacheLocked(uid, u);
                    ApplyIdentityToFrozenRowLocked(uid, u);
                    return;
                }

                // 职业变化后，旧职业的流派（无论精确还是推断）、阶段和 Buff 命中全部作废。
                // 即使旧职业当时没有识别出流派（SchoolId=0），也必须清空命中记录，
                // 否则切回原职业时会把上一职业期间累计的 Buff 命中误算进来，导致流派来回跳变。
                u.SchoolName = null;
                u.SchoolId = 0;
                u.SchoolInferred = false;
                u.ExactSchoolProfessionId = 0;
                u.StageCfgId = 0;
                u.StageIsFirst = false;
                u.SchoolHits.Clear();

                u.ProfessionId = professionId;
                // 用该玩家身上仍在生效的 Buff 立即重建新职业的流派候选（只统计属于当前职业的流派）
                foreach (var kv in _activeBuffs)
                {
                    if (kv.Key.Uid != uid || kv.Value.BuffId <= 0) continue;
                    AddSchoolHitsLocked(u, kv.Value.BuffId);
                }
                RecomputeInferredLocked(u, uid);

                ApplyIdentityToFrozenRowLocked(uid, u);
                SyncCacheLocked(uid, u);
                string? professionName = _catalog.GetProfessionName(professionId);
                _log.LogPacket($"[DPS] 识别职业：{professionName ?? "未知"}（UID {uid}，来源={(fromEntity ? "场景实体" : "社交资料")}）");
            }
        }

        /// <summary>记录自己从 0x15 槽位 7/8 解析出的装备意志（按槽位顺序、去重，最多 2 个）。</summary>
        public void SetEquippedWills(long uid, IReadOnlyList<int> willSkillIds)
        {
            ArgumentNullException.ThrowIfNull(willSkillIds);
            if (uid <= 0) return;

            var normalized = new List<int>(2);
            foreach (int skillId in willSkillIds)
            {
                if (normalized.Count >= 2) break;
                if (skillId <= 0 || normalized.Contains(skillId) || _catalog.GetWillSkill(skillId) == null) continue;
                normalized.Add(skillId);
            }

            lock (_lock)
            {
                var u = GetOrAdd(uid);
                if (u.EquippedWillIds.SequenceEqual(normalized)) return;
                u.EquippedWillIds.Clear();
                u.EquippedWillIds.AddRange(normalized);
                var ids = u.EquippedWillIds.ToArray();
                PatchFrozenPlayerLocked(uid, row => row.WillSkillIds = ids);
                string names = string.Join(" + ", normalized.Select(id => _catalog.GetWillSkill(id)?.Name ?? $"技能 {id}"));
                _log.LogPacket($"[DPS] 当前装备意志：{names}（UID {uid}）");
            }
        }

        /// <summary>
        /// 记录玩家释放了某个意志技能。自己已有精确装备槽位时忽略；队友没有直接意志字段，
        /// 用本局观测到的意志技能推断携带意志（最近使用的 2 个）。
        /// </summary>
        public void RecordWillSkillUse(long uid, int skillId)
        {
            if (uid <= 0 || skillId <= 0) return;
            var will = _catalog.GetWillSkill(skillId);
            if (will == null) return;

            lock (_lock)
            {
                var u = GetOrAdd(uid);
                if (u.EquippedWillIds.Count > 0) return;
                int existing = u.ObservedWillIds.IndexOf(skillId);
                if (existing == 0) return;
                if (existing > 0) u.ObservedWillIds.RemoveAt(existing);
                u.ObservedWillIds.Insert(0, skillId);
                if (u.ObservedWillIds.Count > 2)
                    u.ObservedWillIds.RemoveRange(2, u.ObservedWillIds.Count - 2);

                var ids = u.ObservedWillIds.ToArray();
                PatchFrozenPlayerLocked(uid, row => row.WillSkillIds = ids);
                _log.LogPacket($"[DPS] 观测到意志技能：{will.Name}（技能 {skillId}，UID {uid}）");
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

        /// <summary>天赋阶段配置 ID（自己的 SyncContainerData，或队友社交资料）。sourceProfessionId 用于拦截旧职业的过期流派。</summary>
        public void SetStageCfgId(long uid, int stageCfgId, int sourceProfessionId = 0)
        {
            var info = _catalog.ResolveStage(stageCfgId);
            lock (_lock)
            {
                var u = GetOrAdd(uid);
                if (sourceProfessionId != 0 && u.ProfessionId != 0 && sourceProfessionId != u.ProfessionId)
                {
                    _log.LogPacket($"[DPS] 忽略过期的流派阶段：{stageCfgId}（来源职业 {sourceProfessionId}，当前职业 {u.ProfessionId}，UID {uid}）");
                    return;
                }
                int ownerProfession = sourceProfessionId != 0 ? sourceProfessionId : u.ProfessionId;
                if (u.StageCfgId == stageCfgId && u.SchoolId != 0 && u.ExactSchoolProfessionId == ownerProfession) return;
                u.StageCfgId = stageCfgId;
                u.StageIsFirst = info?.IsFirstStage ?? false;
                // 精确阶段到达后不再使用旧的 Buff 推断命中，避免后续命中打平时把精确流派冲掉
                u.SchoolHits.Clear();
                if (info != null && !info.IsFirstStage)
                {
                    u.SchoolName = info.Name;
                    u.SchoolId = info.SchoolId;
                    u.SchoolInferred = false;
                    u.ExactSchoolProfessionId = sourceProfessionId != 0 ? sourceProfessionId : u.ProfessionId;
                    _log.LogPacket($"[DPS] 识别当前流派：{info.Name}（阶段 {stageCfgId}，UID {uid}）");
                }
                else
                {
                    u.SchoolName = null;
                    u.SchoolInferred = false;
                    u.ExactSchoolProfessionId = 0;
                    _log.LogPacket($"[DPS] 天赋阶段 {stageCfgId}（职业一阶，未选择流派，UID {uid}）");
                }
                ApplyIdentityToFrozenRowLocked(uid, u);
                SyncCacheLocked(uid, u);
            }
        }

        /// <summary>
        /// 角色身上出现一批 Buff → 按「流派推荐天赋触发的 Buff」反推流派（队友流派的主要来源）。
        /// 同一批增量里的多个 Buff 合并记录后只重算一次，避免逐个累加时界面上的流派在中间状态来回跳变。
        /// </summary>
        public void AddBuffHints(long uid, IReadOnlyList<int> buffIds)
        {
            ArgumentNullException.ThrowIfNull(buffIds);
            if (uid <= 0 || buffIds.Count == 0) return;

            lock (_lock)
            {
                var u = GetOrAdd(uid);
                if (IsTransforming(u)) return; // 变身期间保留基础职业流派，不参与推断
                if (u.SchoolName != null && !u.SchoolInferred) return; // 已有精确流派（自己）
                bool added = false;
                foreach (int buffId in buffIds)
                {
                    if (buffId <= 0) continue;
                    if (_catalog.GetSchoolsByBuff(buffId).Count == 0) continue;
                    AddSchoolHitsLocked(u, buffId);
                    added = true;
                }
                if (added) RecomputeInferredLocked(u, uid);
            }
        }

        /// <summary>按当前职业过滤 Buff 对应的流派，避免把其他职业的流派命中记进候选。</summary>
        private void AddSchoolHitsLocked(UserAgg u, int buffId)
        {
            foreach (int sid in _catalog.GetSchoolsByBuff(buffId))
            {
                int ownerProfession = _catalog.GetSchoolProfessionId(sid);
                if (u.ProfessionId > 0 && ownerProfession != 0 && ownerProfession != u.ProfessionId) continue;
                u.SchoolHits.TryGetValue(sid, out int hits);
                u.SchoolHits[sid] = hits + 1;
            }
        }

        /// <summary>
        /// 处理场景流 BuffEffectSync：1=AddTo、2=Remove、3=Replace、5=StackLayer、6=Update（层数/持续刷新，不是移除）。
        /// AddTo 的 RawData 才带 BuffID；同一事件里常有一条带 RawData + 一条空数据，因此按 (Uid, BuffUuid) 合并。
        /// Type=6 的 EffectType=19，RawData field1 是最新绝对层数，field2 是持续时间(ms，可缺省)，因此更新 Stacks 而不是掉层。
        /// 返回值为实际解析出的 BuffID（Remove 返回被移除 BuffID；StackLayer / Update 返回对应 BuffID 供层数类监控识别；New AddTo / Replace 返回 0）。
        /// removed 仅在 Type=2 Remove 真正移除实例时为 true，用于冷却监控区分掉层与结束。
        /// </summary>
        public int ApplyBuffEffect(long uid, int type, int buffUuid, int buffId)
            => ApplyBuffEffect(uid, type, buffUuid, buffId, out _);

        public int ApplyBuffEffect(long uid, int type, int buffUuid, int buffId, out bool removed)
            => ApplyBuffEffect(uid, type, buffUuid, buffId, out removed, false, 0, 0);

        public int ApplyBuffEffect(
            long uid, int type, int buffUuid, int buffId, out bool removed,
            bool hasStackCount, int stackCount, int durationMs)
        {
            removed = false;
            if (uid == 0 || buffUuid == 0) return 0;
            long now = Environment.TickCount64;
            int resolvedBuffId = 0;

            lock (_lock)
            {
                var key = (uid, buffUuid);
                bool affectsSkillReplaceTransform = false;

                switch (type)
                {
                    case 1: // AddTo
                    case 3: // Replace
                    {
                        if (buffId <= 0 && _activeBuffs.TryGetValue(key, out var existing))
                            buffId = existing.BuffId;
                        if (buffId <= 0) _buffConfigCache.TryGetValue(key, out buffId);
                        if (buffId <= 0) return 0;

                        _buffConfigCache[key] = buffId;
                        if (_activeBuffs.TryGetValue(key, out var state))
                        {
                            // 同一 Uuid 的重复 AddTo（带 RawData 与空数据成对出现）：只补全 ID，不重复记事件
                            affectsSkillReplaceTransform = SkillReplaceTransformBuffWillIds.ContainsKey(buffId)
                                || SkillReplaceTransformBuffWillIds.ContainsKey(state.BuffId);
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
                        affectsSkillReplaceTransform = SkillReplaceTransformBuffWillIds.ContainsKey(buffId);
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
                        resolvedBuffId = state.BuffId;
                        removed = true;
                        affectsSkillReplaceTransform = SkillReplaceTransformBuffWillIds.ContainsKey(state.BuffId);
                        break;
                    }
                    case 5: // StackLayer
                    {
                        if (!_activeBuffs.TryGetValue(key, out var state)) break;
                        state.Stacks++;
                        resolvedBuffId = state.BuffId;
                        RecordBuffEventLocked(uid, state.BuffId, "层数 +1", state.Stacks, 0, now);
                        break;
                    }
                    case 6: // Update（EffectType=19）：RawData field1=最新绝对层数、field2=持续时间；不改变 Buff 的存续
                    {
                        if (!_activeBuffs.TryGetValue(key, out var state))
                        {
                            // 抓包开始前已存在、漏掉 AddTo 的 Buff：只要能由调用方解析出 BuffID，就用 Update 建回状态
                            if (buffId <= 0) break;
                            state = new BuffState { BuffId = buffId, StartMs = now, Stacks = hasStackCount ? Math.Max(0, stackCount) : 1 };
                            _activeBuffs[key] = state;
                            resolvedBuffId = buffId;
                            RecordBuffEventLocked(uid, buffId, "刷新", state.Stacks, 0, now);
                            break;
                        }
                        resolvedBuffId = state.BuffId;
                        if (hasStackCount)
                        {
                            int next = Math.Max(0, stackCount);
                            if (next != state.Stacks)
                            {
                                int old = state.Stacks;
                                state.Stacks = next;
                                string action = next > old ? $"层数 +{next - old}" : $"层数 -{old - next}";
                                RecordBuffEventLocked(uid, state.BuffId, action, next, 0, now);
                            }
                        }
                        if (durationMs > 0) state.StartMs = now;
                        break;
                    }
                }

                if (affectsSkillReplaceTransform)
                    SyncSkillReplaceTransformLocked(uid);
            }
            return resolvedBuffId;
        }

        /// <summary>
        /// 根据当前仍生效的「战斗技能替换」Buff 刷新变身意志显示。
        /// 目前对应暴风龙维鲁德拉：该意志不改变 AttrProfessionId，只替换技能组，结束（Buff 移除）后恢复基础流派。
        /// </summary>
        private void SyncSkillReplaceTransformLocked(long uid)
        {
            int transformWillId = 0;
            foreach (var kv in _activeBuffs)
            {
                if (kv.Key.Uid != uid) continue;
                if (SkillReplaceTransformBuffWillIds.TryGetValue(kv.Value.BuffId, out int willId))
                {
                    transformWillId = willId;
                    break;
                }
            }

            var u = GetOrAdd(uid);
            if (u.TemporaryTransformWillId == transformWillId) return;
            u.TemporaryTransformWillId = transformWillId;
            ApplyIdentityToFrozenRowLocked(uid, u);
            if (transformWillId != 0)
            {
                string transformName = _catalog.GetWillSkill(transformWillId)?.Name ?? $"意志 {transformWillId}";
                _log.LogPacket($"[DPS] 识别技能替换变身：{transformName}（UID {uid}，保留基础职业 {_catalog.GetProfessionName(u.ProfessionId) ?? "尚未识别"}）");
            }
            else
            {
                _log.LogPacket($"[DPS] 结束技能替换变身：恢复基础流派 {u.SchoolName ?? "未识别"}（UID {uid}）");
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
            if (IsTransforming(u)) return; // 变身期间流派列显示变身意志名，不改基础流派状态
            int bestSchool = 0, bestHits = 0, secondHits = 0;
            foreach (var kv in u.SchoolHits)
            {
                // 已知实时职业时，只允许推断该职业下的流派，避免把旧职业候选算进命中
                int ownerProfession = _catalog.GetSchoolProfessionId(kv.Key);
                if (u.ProfessionId > 0 && ownerProfession != 0 && ownerProfession != u.ProfessionId) continue;
                if (kv.Value > bestHits) { secondHits = bestHits; bestHits = kv.Value; bestSchool = kv.Key; }
                else if (kv.Value > secondHits) secondHits = kv.Value;
            }
            // 要求命中数严格领先，避免两个流派同时命中时误判；若已经显示过推断流派又被打平，
            // 撤销旧的推断结果而不是继续保留上一次的流派。
            if (bestSchool == 0 || bestHits <= secondHits)
            {
                if (u.SchoolInferred)
                {
                    u.SchoolInferred = false;
                    u.SchoolName = null;
                    u.SchoolId = 0;
                    ApplyIdentityToFrozenRowLocked(uid, u);
                    SyncCacheLocked(uid, u);
                }
                return;
            }
            string? name = _catalog.GetSchoolName(bestSchool);
            if (string.IsNullOrEmpty(name)) return;
            if (u.SchoolName == name && u.SchoolInferred) return;
            u.SchoolName = name;
            u.SchoolId = bestSchool;
            u.SchoolInferred = true;
            ApplyIdentityToFrozenRowLocked(uid, u);
            SyncCacheLocked(uid, u);
            _log.LogPacket($"[DPS] 推断流派：{name}（UID {uid}，流派天赋 Buff 命中 {bestHits} 次）");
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

                _lastCombatActivityMs = now;
                if (_dummyEnabled && _dummyStartMs < 0)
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
                s.DamageHitCount++;
                if (isCrit) s.DamageCritCount++;
                if (damage > s.DamageMaxHit) s.DamageMaxHit = damage;
            }

            if (timerStarted)
                _log.LogInfo($"[DPS] 打桩计时开始（首次出现伤害），计时 {DummyTimerSeconds} 秒");
        }

        public void AddHealing(long uid, long targetUid, int skillId, long healing, bool isCrit, bool isLucky)
        {
            long now = Environment.TickCount64;
            lock (_lock)
            {
                if (_dummyCompleted) return;
                _lastCombatActivityMs = now;
                var u = GetOrAdd(uid);
                if (u.FirstHealingMs < 0) u.FirstHealingMs = now;
                u.LastHealingMs = now;
                u.TotalHealing += healing;
                bool isTeamHealing = uid != targetUid;
                if (isTeamHealing)
                {
                    u.TeamHealing += healing;
                    if (u.FirstTeamHealingMs < 0) u.FirstTeamHealingMs = now;
                    u.LastTeamHealingMs = now;
                    u.TeamHpsWindow.Add((now, healing));
                }
                else
                {
                    u.SelfHealing += healing;
                }
                if (isCrit && isLucky) { u.HealingCritLucky += healing; }
                else if (isCrit) { u.HealingCritical += healing; }
                else if (isLucky) { u.HealingLucky += healing; }
                else { u.HealingNormal += healing; }
                u.HpsWindow.Add((now, healing));

                var s = GetOrAddSkill(u, skillId);
                s.Healing += healing;
                if (isTeamHealing) s.TeamHealing += healing;
                else s.SelfHealing += healing;
                s.HealingHitCount++;
                if (isCrit) s.HealingCritCount++;
                if (healing > s.HealingMaxHit) s.HealingMaxHit = healing;
            }
        }

        public void AddTakenDamage(long uid, long attackerUid, int skillId, long damage, long hpLessen, bool isCrit, bool isDead)
        {
            if (damage <= 0) return;
            long now = Environment.TickCount64;
            long effectiveDamage = Math.Max(0, hpLessen);
            bool isSelfDamage = attackerUid != 0 && attackerUid == uid;
            lock (_lock)
            {
                if (_dummyCompleted) return;
                _lastCombatActivityMs = now;
                var u = GetOrAdd(uid);
                bool withinDeathWindow = u.LastDeathMs >= 0 && now - u.LastDeathMs < DeathDedupWindowMs;
                if (isSelfDamage)
                {
                    // 生命燃烧等自身技能掉血单独记录，不计入承伤排行与阵亡前最大受击；
                    // 若自伤致死仍进入下方阵亡记录，保证死亡次数与原因不丢。
                    u.SelfDamage += damage;
                }
                else
                {
                    u.TotalTakenDamage += damage;
                    u.EffectiveTakenDamage += effectiveDamage;
                    if (!withinDeathWindow)
                    {
                        if (damage > u.CurrentLifeMaxRawHitTaken)
                            u.CurrentLifeMaxRawHitTaken = damage;
                        if (effectiveDamage > u.CurrentLifeMaxEffectiveHitTaken)
                            u.CurrentLifeMaxEffectiveHitTaken = effectiveDamage;
                    }
                    u.TakenWindow.Add((now, damage));

                    if (!u.TakenSkills.TryGetValue(skillId, out var ts))
                    {
                        ts = new TakenSkillAgg();
                        u.TakenSkills[skillId] = ts;
                    }
                    ts.RawDamage += damage;
                    ts.EffectiveDamage += effectiveDamage;
                    ts.HitCount++;
                    if (damage > ts.MaxRawHit) ts.MaxRawHit = damage;
                    if (effectiveDamage > ts.MaxEffectiveHit) ts.MaxEffectiveHit = effectiveDamage;
                }

                if (!isDead || withinDeathWindow) return;

                u.LastDeathMs = now;
                u.DeathCount++;
                long lifeMaxRaw = Math.Max(u.CurrentLifeMaxRawHitTaken, damage);
                long lifeMaxEffective = Math.Max(u.CurrentLifeMaxEffectiveHitTaken, effectiveDamage);
                long combatStartMs = _dummyStartMs;
                if (combatStartMs < 0)
                {
                    combatStartMs = long.MaxValue;
                    foreach (var user in _users.Values)
                    {
                        if (user.FirstDamageMs >= 0 && user.FirstDamageMs < combatStartMs)
                            combatStartMs = user.FirstDamageMs;
                    }
                    if (combatStartMs == long.MaxValue) combatStartMs = -1;
                }
                int combatSecond = combatStartMs >= 0 ? (int)Math.Max(0, (now - combatStartMs) / 1000) : 0;
                u.Deaths.Add(new DeathAgg
                {
                    Index = u.DeathCount,
                    CombatSecond = combatSecond,
                    CauseSkillId = skillId,
                    CauseName = skillId > 0 ? _catalog.GetSkillName(skillId) : "未知原因",
                    FatalDamage = damage,
                    FatalHpLoss = effectiveDamage,
                    MaxHitBeforeDeath = lifeMaxRaw,
                    MaxHpLossBeforeDeath = lifeMaxEffective,
                    IsCrit = isCrit
                });
                if (lifeMaxRaw > u.MaxHitBeforeDeath) u.MaxHitBeforeDeath = lifeMaxRaw;
                if (lifeMaxEffective > u.MaxHpLossBeforeDeath) u.MaxHpLossBeforeDeath = lifeMaxEffective;
                if (u.Deaths.Count > MaxDeathsPerUser)
                    u.Deaths.RemoveRange(0, u.Deaths.Count - MaxDeathsPerUser);
                u.CurrentLifeMaxRawHitTaken = 0;
                u.CurrentLifeMaxEffectiveHitTaken = 0;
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
                _lastCombatActivityMs = 0;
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
                _lastCombatActivityMs = Environment.TickCount64;
                _combatEpoch++;
            }
            _log.LogInfo("[DPS] 数据已刷新：清空统计并重新开始计算（保留玩家资料与抓包连接）");
        }

        /// <summary>
        /// 读取当前玩家身份（职业 / 流派 / 天赋阶段）：优先取 DPS 统计中已识别的资料，
        /// 不要求玩家参与过战斗；当前 UID 来自抓包，身份可在抓包结束后继续沿用缓存。
        /// </summary>
        public PlayerIdentitySnapshot? GetCurrentIdentity()
        {
            string? uidText = CurrentPlayerUid;
            if (string.IsNullOrWhiteSpace(uidText) || !long.TryParse(uidText, out long uid) || uid == 0)
            {
                // 未抓包/刚启动时拿不到本次 UID：复用上次 DPS 抓包识别并缓存下来的本人资料。
                uidText = null;
                uid = 0;
                if (_playerCache != null)
                {
                    var cachedSelf = _playerCache.GetAll()
                        .Where(entry => entry.IsCurrentPlayer &&
                                        (entry.ProfessionId > 0 || entry.SchoolId > 0 || !string.IsNullOrWhiteSpace(entry.SchoolName)))
                        .OrderByDescending(entry => entry.UpdatedAtUtcTicks)
                        .FirstOrDefault();
                    if (cachedSelf != null && long.TryParse(cachedSelf.Uid, out long cachedUid) && cachedUid != 0)
                    {
                        uidText = cachedSelf.Uid;
                        uid = cachedUid;
                    }
                }
                if (uid == 0 || string.IsNullOrWhiteSpace(uidText)) return null;
            }

            string? name = null;
            int professionId = 0;
            int stageCfgId = 0;
            int schoolId = 0;
            string? schoolName = null;
            bool schoolInferred = false;
            bool found = false;

            lock (_lock)
            {
                if (_users.TryGetValue(uid, out var u))
                {
                    found = true;
                    name = u.Name;
                    professionId = u.ProfessionId;
                    stageCfgId = u.StageCfgId;
                    schoolId = u.SchoolId;
                    schoolName = u.SchoolName;
                    schoolInferred = u.SchoolInferred;
                }
            }

            if (!found && _playerCache != null && _playerCache.TryGet(uidText, out var cached))
            {
                found = true;
                name = cached.Name;
                professionId = cached.ProfessionId;
                schoolId = cached.SchoolId;
                schoolName = cached.SchoolName;
                schoolInferred = cached.SchoolInferred;
            }

            if (!found) return null;

            // 天赋阶段最精确（也覆盖职业一阶：一阶在 DPS 统计里不显示流派名，但模组推荐表仍有对应预设）。
            if (stageCfgId > 0)
            {
                var stage = _catalog.ResolveStage(stageCfgId);
                if (stage != null && stage.SchoolId > 0)
                {
                    schoolId = stage.SchoolId;
                    schoolName = stage.Name;
                    schoolInferred = false;
                }
            }

            if (professionId <= 0 && schoolId > 0)
                professionId = _catalog.GetSchoolProfessionId(schoolId);
            if (schoolId > 0 && string.IsNullOrWhiteSpace(schoolName))
                schoolName = _catalog.GetSchoolName(schoolId);

            string? professionName = professionId > 0 ? _catalog.GetProfessionName(professionId) : null;
            if (professionId <= 0 && stageCfgId <= 0 && schoolId <= 0 &&
                string.IsNullOrWhiteSpace(schoolName) && string.IsNullOrWhiteSpace(professionName))
                return null;

            return new PlayerIdentitySnapshot(
                uid, name, professionId, professionName, stageCfgId, schoolId, schoolName, schoolInferred);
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
                long teamDamage = 0, teamHealing = 0, teamTakenDamage = 0;
                int teamDeaths = 0;
                long teamMaxHitBeforeDeath = 0;
                double teamRtDps = 0, teamRtHps = 0, teamRtTakenDps = 0, teamMaxRtDps = 0;
                long teamFirstMs = -1, teamLastMs = -1;

                foreach (var kv in _users)
                {
                    var u = kv.Value;
                    Purge(u.DpsWindow, now);
                    Purge(u.HpsWindow, now);
                    Purge(u.TeamHpsWindow, now);
                    Purge(u.TakenWindow, now);

                    long rtDps = 0;
                    foreach (var e in u.DpsWindow) rtDps += e.Value;
                    long rtHps = 0;
                    foreach (var e in u.HpsWindow) rtHps += e.Value;
                    long rtTeamHps = 0;
                    foreach (var e in u.TeamHpsWindow) rtTeamHps += e.Value;
                    long rtTakenDps = 0;
                    foreach (var e in u.TakenWindow) rtTakenDps += e.Value;
                    u.RealTimeDps = rtDps;
                    u.RealTimeHps = rtHps;
                    u.RealTimeTeamHps = rtTeamHps;
                    u.RealTimeTakenDps = rtTakenDps;
                    if (rtDps > u.MaxRealTimeDps) u.MaxRealTimeDps = rtDps;
                    if (rtHps > u.MaxRealTimeHps) u.MaxRealTimeHps = rtHps;
                    if (rtTakenDps > u.MaxRealTimeTakenDps) u.MaxRealTimeTakenDps = rtTakenDps;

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
                    double totalTeamHps = u.FirstTeamHealingMs >= 0 && u.LastTeamHealingMs - u.FirstTeamHealingMs >= 1000
                        ? u.TeamHealing * 1000.0 / (u.LastTeamHealingMs - u.FirstTeamHealingMs)
                        : 0;

                    if (u.TotalDamage == 0 && u.TotalHealing == 0 && u.TotalTakenDamage == 0) continue;

                    teamDamage += u.TotalDamage;
                    teamHealing += u.TeamHealing;
                    teamTakenDamage += u.TotalTakenDamage;
                    teamDeaths += u.DeathCount;
                    if (u.MaxHitBeforeDeath > teamMaxHitBeforeDeath) teamMaxHitBeforeDeath = u.MaxHitBeforeDeath;
                    teamRtDps += rtDps;
                    teamRtHps += rtTeamHps;
                    teamRtTakenDps += rtTakenDps;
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
                        SchoolName = GetDisplaySchoolName(u),
                        SchoolId = IsTransforming(u) ? 0 : u.SchoolId,
                        SchoolInferred = !IsTransforming(u) && u.SchoolInferred,
                        SeasonStrength = u.SeasonStrength,
                        FightPoint = u.FightPoint,
                        RoleLevel = u.RoleLevel,
                        SeasonLevel = u.SeasonLevel,
                        IsCurrentPlayer = CurrentPlayerUid == kv.Key.ToString(),
                        AvatarPath = _catalog.GetAvatarPath(kv.Key.ToString()),
                        WillSkillIds = u.EquippedWillIds.Count > 0
                            ? u.EquippedWillIds.ToArray()
                            : u.ObservedWillIds.ToArray(),
                        RealTimeDps = rtDps,
                        MaxRealTimeDps = u.MaxRealTimeDps,
                        TotalDps = totalDps,
                        RealTimeHps = rtHps,
                        MaxRealTimeHps = u.MaxRealTimeHps,
                        TotalHps = totalHps,
                        RealTimeTeamHps = rtTeamHps,
                        TotalTeamHps = totalTeamHps,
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
                        TeamHealing = u.TeamHealing,
                        SelfHealing = u.SelfHealing,
                        TotalTakenDamage = u.TotalTakenDamage,
                        EffectiveTakenDamage = u.EffectiveTakenDamage,
                        SelfDamage = u.SelfDamage,
                        RealTimeTakenDps = rtTakenDps,
                        MaxRealTimeTakenDps = u.MaxRealTimeTakenDps,
                        DeathCount = u.DeathCount,
                        MaxHitBeforeDeath = u.MaxHitBeforeDeath,
                        MaxHpLossBeforeDeath = u.MaxHpLossBeforeDeath,
                        Deaths = u.Deaths
                            .Select(d => new DeathRecordData
                            {
                                Index = d.Index,
                                CombatSecond = d.CombatSecond,
                                CauseSkillId = d.CauseSkillId,
                                CauseName = d.CauseName,
                                FatalDamage = d.FatalDamage,
                                FatalHpLoss = d.FatalHpLoss,
                                MaxHitBeforeDeath = d.MaxHitBeforeDeath,
                                MaxHpLossBeforeDeath = d.MaxHpLossBeforeDeath,
                                IsCrit = d.IsCrit
                            })
                            .ToList(),
                        TakenSkills = u.TakenSkills
                            .Select(ts => new TakenSkillStatData
                            {
                                SkillId = ts.Key,
                                Name = _catalog.GetSkillName(ts.Key),
                                Description = _catalog.GetSkillDescription(ts.Key),
                                RawDamage = ts.Value.RawDamage,
                                EffectiveDamage = ts.Value.EffectiveDamage,
                                HitCount = ts.Value.HitCount,
                                MaxRawHit = ts.Value.MaxRawHit,
                                MaxEffectiveHit = ts.Value.MaxEffectiveHit
                            })
                            .OrderByDescending(ts => ts.RawDamage)
                            .ToList(),
                        DamageSharePercent = 0,
                        Skills = u.Skills
                            .Select(sk => new SkillStatData
                            {
                                SkillId = sk.Key,
                                Name = _catalog.GetSkillName(sk.Key),
                                Description = _catalog.GetSkillDescription(sk.Key),
                                Damage = sk.Value.Damage,
                                Healing = sk.Value.Healing,
                                TeamHealing = sk.Value.TeamHealing,
                                SelfHealing = sk.Value.SelfHealing,
                                DamageHitCount = sk.Value.DamageHitCount,
                                DamageCritCount = sk.Value.DamageCritCount,
                                DamageMaxHit = sk.Value.DamageMaxHit,
                                HealingHitCount = sk.Value.HealingHitCount,
                                HealingCritCount = sk.Value.HealingCritCount,
                                HealingMaxHit = sk.Value.HealingMaxHit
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
                    if (teamHealing > 0) players[i].HealingSharePercent = players[i].TeamHealing * 100.0 / teamHealing;
                    if (teamTakenDamage > 0) players[i].TakenSharePercent = players[i].TotalTakenDamage * 100.0 / teamTakenDamage;
                }

                int combatSeconds = teamFirstMs >= 0 && teamLastMs >= teamFirstMs
                    ? (int)((teamLastMs - teamFirstMs) / 1000) : 0;

                bool dummyRunning = _dummyEnabled && _dummyStartMs >= 0;
                bool dummyCompleted = _dummyEnabled && _dummyCompleted;
                var timer = new DummyTimerSnapshot
                {
                    DurationSeconds = DummyTimerSeconds,
                    IsRunning = dummyRunning && !_dummyCompleted,
                    IsCompleted = dummyCompleted,
                    ElapsedSeconds = dummyRunning ? Math.Min(dummyElapsed, DummyTimerSeconds) : 0,
                    RemainingSeconds = dummyRunning ? Math.Max(0, DummyTimerSeconds - dummyElapsed) : DummyTimerSeconds,
                    FrozenTotalDamage = dummyCompleted ? teamDamage : 0,
                    FrozenTotalDps = dummyCompleted && _dummyStartMs >= 0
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
                    TeamTotalTakenDamage = teamTakenDamage,
                    TeamRealtimeDps = teamRtDps,
                    TeamRealtimeHps = teamRtHps,
                    TeamRealtimeTakenDps = teamRtTakenDps,
                    TeamMaxRealtimeDps = teamMaxRtDps,
                    TeamTotalDeaths = teamDeaths,
                    TeamMaxHitBeforeDeath = teamMaxHitBeforeDeath,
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