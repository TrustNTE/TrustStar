using TrustStar.Models;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 副本监控状态机：把抓包线程发来的事件（0x08 DBM 预告、Boss 实体属性、玩家 BuffEffectSync、敌方 Debuff 命中事件）以及
    /// 社交推送的实时队伍名单（TeamRosterUpdated）汇总成「敌人技能倒计时 + 当前读条 + 队友告警」快照，并在需要时发出语音播报请求。
    /// 队友告警的两个来源：1) BuffEffectSync（AddTo/Remove，带 BuffID）；2) 敌方实体打向玩家的伤害事件 owner_id = BuffID（如 885031 蛮血威压，
    /// 周期跳伤按心跳 TTL 续期，停跳几秒后自动消退）。队友名单只认抓包里的社交推送整队名单，随推送整包覆盖（入队/退队/换人自动增减），不按伤害统计去猜。
    /// 所有可变状态都在 _gate 锁内读写；对外事件一律在锁外触发，避免死锁。
    /// </summary>
    public sealed class DungeonMonitorService : IDungeonMonitorService, IDisposable
    {
        /// <summary>DBM 预告的倒计时条目。</summary>
        private sealed class TimerState
        {
            public int SkillLevelId;
            public int SkillId;
            public string Name = string.Empty;
            public EnemySkillSeverity Severity;
            public string TargetKind = string.Empty;
            public string TargetHint = string.Empty;
            public string Advice = string.Empty;
            public double TotalSeconds;
            public DateTime DeadlineUtc;
            public DateTime CreatedUtc;
        }

        /// <summary>Boss 等非玩家实体的读条属性（由 PacketProcessor 累积后推送）。</summary>
        private sealed class EnemyRuntime
        {
            public int State;
            public int SkillId;
            public long SkillBeginTimeMs;
            public int Combo;
            public int CastCount;
            public long TargetUuid;
            public long Hp;
            public long MaxHp;
            public DateTime LastUpdateUtc;
            public DateTime CastStartedUtc;
        }

        private sealed class ActiveAlert
        {
            public int BuffId;
            public string Name = string.Empty;
            public EnemySkillSeverity Severity;
            public DateTime AddedUtc;
            /// <summary>最近一次确认该告警还在生效的时刻（BuffEffectSync 为 AddTo 时刻；敌方 Debuff 命中为最近一次跳伤时刻）。</summary>
            public DateTime LastSeenUtc;
            /// <summary>LastSeenUtc 之后多少秒没再续期就当作告警结束。</summary>
            public double ExpireSeconds = AlertDisplaySeconds;
        }

        private const double AlertDisplaySeconds = 60;      // BuffEffectSync 告警的展示 TTL：漏掉 Remove 事件时兜底，避免名字一直红着
        private const double EnemyDebuffHeartbeatSeconds = 3.0;  // 敌方 Debuff 命中告警的心跳 TTL：每秒跳伤的持续伤害持续续期，停跳 3 秒即消退
        private const double CastStaleSeconds = 30;         // 读条状态超过该时间没更新就当作已结束（Boss 读条最长约 12 秒）
        private const double SameSkillAnnounceGapSeconds = 25;  // 同一技能 DBM 已播报后，读条开始不再重复播报
        private const double TeamAlertVoiceGapSeconds = 2.0;    // 全团同秒中同一个 Buff 时只播报一次
        private const int MaxEnemyRuntimeEntries = 512;
        private const double EnemyRuntimeTtlSeconds = 60;
        private const int MaxPlayerNameEntries = 512;
        private const int MaxBuffUuidEntries = 4096;

        private readonly IDpsEngine _engine;
        private readonly ICatalogService _catalog;
        private readonly ILogService _log;
        private readonly object _gate = new();

        private DungeonProfile _profile;
        private readonly IReadOnlyList<DungeonProfile> _availableProfiles;

        private readonly List<TimerState> _timers = new();
        private readonly Dictionary<long, EnemyRuntime> _enemies = new();
        private readonly Dictionary<long, string> _playerNames = new();
        private readonly List<(long Uid, string Name)> _roster = new();
        private readonly List<(long Uid, string Name)> _rosterScratch = new();
        private readonly Dictionary<long, List<ActiveAlert>> _activeAlerts = new();
        private readonly Dictionary<int, int> _buffUuidToBuffId = new();
        private readonly Dictionary<int, long> _buffUuidOwner = new();
        private readonly HashSet<(long Uid, int BuffId)> _alertAnnounced = new();
        private readonly Dictionary<int, DateTime> _lastAnnouncedBySkill = new();

        private long _bossTargetUuid;
        private DateTime _bossTargetSeenUtc = DateTime.MinValue;
        private DateTime _lastTeamAlertVoiceUtc = DateTime.MinValue;
        private DateTime _lastEnemyPruneUtc = DateTime.MinValue;
        /// <summary>当前阶段 BOSS 名（由最近的 DBM 预告 / 读条技能所属阶段决定，多阶段副本切阶段时随之变化）。</summary>
        private string _activePhaseBossName = string.Empty;

        public event Action? StateChanged;
        public event Action<DungeonMonitorVoiceCue>? VoiceRequested;

        public DungeonProfile Profile
        {
            get { lock (_gate) return _profile; }
        }

        public IReadOnlyList<DungeonProfile> AvailableProfiles => _availableProfiles;

        public DungeonMonitorService(IDpsEngine engine, ICatalogService catalog, ILogService log)
        {
            _engine = engine;
            _catalog = catalog;
            _log = log;

            _availableProfiles = DungeonProfileStore.LoadAll(log);
            _profile = _availableProfiles.Count > 0 ? _availableProfiles[0] : DungeonProfileStore.SelectOrDefault(Array.Empty<DungeonProfile>(), null);

            _engine.BossDeadlySkillCdReceived += OnBossDeadlySkillCd;
            _engine.EnemyEntityAttrsReceived += OnEnemyEntityAttrs;
            _engine.PlayerBuffEffectReceived += OnPlayerBuffEffect;
            _engine.EnemyDebuffApplied += OnEnemyDebuffApplied;
            _engine.TeamRosterUpdated += OnTeamRosterUpdated;
            _engine.StatsUpdated += OnStatsUpdated;
            _engine.StateChanged += OnEngineStateChanged;

            log.LogDebug($"[DUNGEON] 副本监控已载入方案「{_profile.Name}」：技能规则 {_profile.Skills.Count} 条，告警 Buff {_profile.AlertBuffs.Count} 条");
        }

        public void Dispose()
        {
            _engine.BossDeadlySkillCdReceived -= OnBossDeadlySkillCd;
            _engine.EnemyEntityAttrsReceived -= OnEnemyEntityAttrs;
            _engine.PlayerBuffEffectReceived -= OnPlayerBuffEffect;
            _engine.EnemyDebuffApplied -= OnEnemyDebuffApplied;
            _engine.TeamRosterUpdated -= OnTeamRosterUpdated;
            _engine.StatsUpdated -= OnStatsUpdated;
            _engine.StateChanged -= OnEngineStateChanged;
        }

        public void SetProfile(DungeonProfile profile)
        {
            lock (_gate)
            {
                _profile = profile;
                ClearStateLocked();
            }
            _log.LogInfo($"[DUNGEON] 切换副本监控方案：{profile.Name}");
            RaiseStateChanged();
        }

        public void Reset()
        {
            lock (_gate) ClearStateLocked();
            RaiseStateChanged();
        }

        private void ClearStateLocked()
        {
            _timers.Clear();
            _enemies.Clear();
            // 名字缓存随抓包状态一起清理：长时间挂机跨场景/跨副本遇到的路人不会让字典无限增长。
            _playerNames.Clear();
            _lastEnemyPruneUtc = DateTime.MinValue;
            _activeAlerts.Clear();
            _buffUuidToBuffId.Clear();
            _buffUuidOwner.Clear();
            _alertAnnounced.Clear();
            _lastAnnouncedBySkill.Clear();
            _bossTargetUuid = 0;
            _bossTargetSeenUtc = DateTime.MinValue;
            _activePhaseBossName = string.Empty;
        }

        /// <summary>记住技能所属阶段的 BOSS 名；技能不属于任何已配置阶段时不改动（避免被机关技能带偏）。</summary>
        private void RememberPhaseBossLocked(int skillId)
        {
            string phaseBoss = _profile.FindPhaseBossName(skillId);
            if (!string.IsNullOrEmpty(phaseBoss)) _activePhaseBossName = phaseBoss;
        }

        private void OnEngineStateChanged()
        {
            // 停抓包 / 切换场景：上一场战斗的倒计时和告警全部作废；停抓包后旧队伍名单也随之作废，下次抓包等社交推送重新下发
            if (_engine.IsCapturing) return;
            lock (_gate)
            {
                ClearStateLocked();
                _roster.Clear();
            }
            RaiseStateChanged();
        }

        // ───────────────────────────── 0x08 DBM 技能倒计时预告 ─────────────────────────────

        private void OnBossDeadlySkillCd(BossDeadlySkillCdEvent e)
        {
            DateTime nowUtc = DateTime.UtcNow;
            DungeonMonitorVoiceCue? cue = null;
            string? logLine = null;

            lock (_gate)
            {
                if (e.DurationSeconds <= 0) return;   // a=0：没有倒计时预告，等 Boss 读条时按读条状态播报

                int skillId = e.SkillId;
                var rule = _profile.FindSkill(skillId);
                string name = ResolveSkillName(skillId, rule);
                RememberPhaseBossLocked(skillId);

                _timers.RemoveAll(t => t.SkillLevelId == e.SkillLevelId);
                _timers.Add(new TimerState
                {
                    SkillLevelId = e.SkillLevelId,
                    SkillId = skillId,
                    Name = name,
                    Severity = rule?.Severity ?? EnemySkillSeverity.Normal,
                    TargetKind = rule?.TargetKind ?? string.Empty,
                    TargetHint = rule?.TargetHint ?? string.Empty,
                    Advice = rule?.Advice ?? string.Empty,
                    TotalSeconds = e.DurationSeconds,
                    DeadlineUtc = nowUtc.AddSeconds(e.DurationSeconds),
                    CreatedUtc = nowUtc
                });

                // 只保留还没到点的（过期 5 秒宽限后清掉）
                _timers.RemoveAll(t => (nowUtc - t.DeadlineUtc).TotalSeconds > 5);

                bool announce = rule?.Announce ?? true;
                // 未配置规则且连技能名都查不到的未知技能不播报，避免一直播「敌人准备释放技能」这类无信息量的提示
                if (rule == null && name.StartsWith("技能 ", StringComparison.Ordinal)) announce = false;
                if (announce)
                {
                    // 只有配置了专属语音素材才播豆包音色文件；没有素材时留空走系统 TTS，把技能名完整念出来
                    string clip = rule != null && !string.IsNullOrWhiteSpace(rule.VoiceClip) ? rule.VoiceClip : string.Empty;
                    string text = rule != null && !string.IsNullOrWhiteSpace(rule.Advice)
                        ? $"{name}，{rule.Advice}"
                        : $"敌人准备释放 {name}，注意应对";
                    cue = new DungeonMonitorVoiceCue
                    {
                        ProfileId = _profile.Id,
                        ItemKey = $"skill:{skillId}",
                        ClipKey = clip,
                        Text = text,
                        IsDangerous = rule?.IsDangerous ?? false,
                        RequestedAt = nowUtc
                    };
                    _lastAnnouncedBySkill[skillId] = nowUtc;
                    logLine = $"[DUNGEON] 技能预告：{name}（{e.SkillLevelId}）{e.DurationSeconds} 秒后释放，语音 {clip}";
                }
                else
                {
                    logLine = $"[DUNGEON] 技能预告：{name}（{e.SkillLevelId}）{e.DurationSeconds} 秒后释放（不播报）";
                }
            }

            if (logLine != null) _log.LogDungeon(logLine);
            RaiseStateChanged();
            if (cue != null) RaiseVoice(cue);
        }

        // ───────────────────────────── Boss 实体属性（读条 / 目标）─────────────────────────────

        private void OnEnemyEntityAttrs(EnemyEntityAttrEvent e)
        {
            DateTime nowUtc = DateTime.UtcNow;
            bool changed = false;
            DungeonMonitorVoiceCue? cue = null;
            string? logLine = null;

            lock (_gate)
            {
                PruneEnemiesLocked(nowUtc, force: _enemies.Count >= MaxEnemyRuntimeEntries);
                if (!_enemies.TryGetValue(e.Uuid, out var st))
                {
                    st = new EnemyRuntime { LastUpdateUtc = nowUtc };
                    _enemies[e.Uuid] = st;
                }

                bool wasCasting = st.State == 2 && st.SkillId != 0;
                int prevSkillId = st.SkillId;
                long prevTarget = st.TargetUuid;

                st.State = e.State;
                st.SkillId = e.SkillId;
                st.SkillBeginTimeMs = e.SkillBeginTimeMs;
                st.Combo = e.Combo;
                st.CastCount = e.CastCount;
                if (e.TargetUuid != 0) st.TargetUuid = e.TargetUuid;
                st.Hp = e.Hp;
                st.MaxHp = e.MaxHp;
                st.LastUpdateUtc = nowUtc;

                if (st.TargetUuid != 0 && st.TargetUuid != _bossTargetUuid)
                {
                    _bossTargetUuid = st.TargetUuid;
                    _bossTargetSeenUtc = nowUtc;
                    changed = true;
                }
                else if (st.TargetUuid == prevTarget && st.TargetUuid != 0)
                {
                    _bossTargetSeenUtc = nowUtc;
                }

                bool isCasting = st.State == 2 && st.SkillId != 0;
                if (isCasting && (!wasCasting || prevSkillId != st.SkillId))
                {
                    st.CastStartedUtc = nowUtc;
                    changed = true;

                    var rule = _profile.FindSkill(st.SkillId);
                    string name = ResolveSkillName(st.SkillId, rule);
                    RememberPhaseBossLocked(st.SkillId);
                    logLine = $"[DUNGEON] Boss 读条：{name}（{st.SkillId}）连段 {st.Combo} 次数 {st.CastCount}";

                    // 没有 DBM 预告（a=0）的技能在读条开始时补一次播报；普攻级（Announce=false）不播
                    bool announce = rule?.Announce ?? false;
                    bool alreadyAnnounced = _lastAnnouncedBySkill.TryGetValue(st.SkillId, out var last)
                                            && (nowUtc - last).TotalSeconds <= SameSkillAnnounceGapSeconds;
                    if (announce && !alreadyAnnounced)
                    {
                        // 有专属语音素材播豆包音色文件；没有素材时留空走系统 TTS，把技能名念清楚，不再用通用「敌人准备释放技能」素材
                        string clip = !string.IsNullOrWhiteSpace(rule!.VoiceClip) ? rule.VoiceClip : string.Empty;
                        string text = !string.IsNullOrWhiteSpace(rule.Advice)
                            ? $"{name}，{rule.Advice}"
                            : $"敌人正在释放 {name}，注意应对";
                        cue = new DungeonMonitorVoiceCue
                        {
                            ProfileId = _profile.Id,
                            ItemKey = $"skill:{st.SkillId}",
                            ClipKey = clip,
                            Text = text,
                            IsDangerous = rule.IsDangerous,
                            RequestedAt = nowUtc
                        };
                        _lastAnnouncedBySkill[st.SkillId] = nowUtc;
                    }
                }
                else if (!isCasting && wasCasting)
                {
                    changed = true;
                }
                else if (wasCasting && prevSkillId == st.SkillId && st.State == 2)
                {
                    // 读条期间同一技能继续刷属性（如 attr 108 次数 +1）也算变化，让「读条中」保持最新
                    changed = true;
                }
            }

            if (logLine != null) _log.LogDungeon(logLine);
            if (changed) RaiseStateChanged();
            if (cue != null) RaiseVoice(cue);
        }

        // ───────────────────────────── 玩家 BuffEffectSync（队友告警）─────────────────────────────

        private void OnPlayerBuffEffect(PlayerBuffEffectEvent e)
        {
            DateTime nowUtc = DateTime.UtcNow;
            bool changed = false;
            DungeonMonitorVoiceCue? cue = null;
            string? logLine = null;

            lock (_gate)
            {
                switch (e.Type)
                {
                    case 1: // AddTo
                    case 3: // Replace
                        if (e.BuffId > 0)
                        {
                            // 漏掉 Remove 事件时 UUID 映射会一直累积；达到上限就整体丢弃旧映射，后续只影响过期 Buff 的精确移除。
                            if (_buffUuidToBuffId.Count >= MaxBuffUuidEntries || _buffUuidOwner.Count >= MaxBuffUuidEntries)
                            {
                                _buffUuidToBuffId.Clear();
                                _buffUuidOwner.Clear();
                            }
                            _buffUuidToBuffId[e.BuffUuid] = e.BuffId;
                            _buffUuidOwner[e.BuffUuid] = e.HostUid;
                            var rule = _profile.FindAlertBuff(e.BuffId);
                            if (rule != null)
                            {
                                var list = GetAlertListLocked(e.HostUid);
                                var existing = list.Find(a => a.BuffId == e.BuffId);
                                if (existing != null)
                                {
                                    existing.LastSeenUtc = nowUtc;
                                    existing.ExpireSeconds = AlertDisplaySeconds;
                                }
                                else
                                {
                                    list.Add(new ActiveAlert
                                    {
                                        BuffId = e.BuffId,
                                        Name = string.IsNullOrWhiteSpace(rule.Name) ? $"Buff {e.BuffId}" : rule.Name,
                                        Severity = rule.Severity,
                                        AddedUtc = nowUtc,
                                        LastSeenUtc = nowUtc,
                                        ExpireSeconds = AlertDisplaySeconds
                                    });
                                    changed = true;
                                    logLine = $"[DUNGEON] 队友告警：{ResolvePlayerNameLocked(e.HostUid)} 中了 {rule.Name}（{e.BuffId}）";

                                    if (_alertAnnounced.Add((e.HostUid, e.BuffId))
                                        && (nowUtc - _lastTeamAlertVoiceUtc).TotalSeconds >= TeamAlertVoiceGapSeconds)
                                    {
                                        _lastTeamAlertVoiceUtc = nowUtc;
                                        string clip = !string.IsNullOrWhiteSpace(rule.VoiceClip) ? rule.VoiceClip : _profile.TeamAlertClip;
                                        cue = new DungeonMonitorVoiceCue
                                        {
                                            ProfileId = _profile.Id,
                                            ItemKey = $"buff:{e.BuffId}",
                                            ClipKey = clip,
                                            Text = $"{ResolvePlayerNameLocked(e.HostUid)} 中了 {rule.Name}",
                                            IsDangerous = rule.Severity == EnemySkillSeverity.Deadly,
                                            RequestedAt = nowUtc
                                        };
                                    }
                                }
                            }
                        }
                        break;

                    case 2: // Remove：Remove 条目不带 BuffId，要用 BuffUuid 回查
                        if (_buffUuidToBuffId.TryGetValue(e.BuffUuid, out int removedBuffId))
                        {
                            long owner = _buffUuidOwner.TryGetValue(e.BuffUuid, out var o) ? o : e.HostUid;
                            if (_activeAlerts.TryGetValue(owner, out var alerts) && alerts.RemoveAll(a => a.BuffId == removedBuffId) > 0)
                            {
                                changed = true;
                                _alertAnnounced.Remove((owner, removedBuffId));
                            }
                            _buffUuidToBuffId.Remove(e.BuffUuid);
                            _buffUuidOwner.Remove(e.BuffUuid);
                        }
                        break;

                    default:
                        // 层数/持续时间刷新（5=StackLayer、6=Update）：不改变告警状态
                        break;
                }
            }

            if (logLine != null) _log.LogDungeon(logLine);
            if (changed) RaiseStateChanged();
            if (cue != null) RaiseVoice(cue);
        }

        // ───────────────────────────── 敌方 Debuff 命中（队友列表标红 + 播报）─────────────────────────────

        /// <summary>
        /// 敌方实体打向玩家的伤害事件里 owner_id 是 BuffID 的命中信号：能对上副本 AlertBuffs 的按规则取名字/级别/语音；
        /// 对不上的去 BuffTable 查（查得到就是 Buff 级 Debuff，按「注意」级别标红）；查不到说明是普通技能伤害，忽略。
        /// 同一玩家同一 Debuff 的周期跳伤只续期（LastSeenUtc），不重复加行、不重复播报；停跳超过心跳 TTL 后自动消退。
        /// </summary>
        private void OnEnemyDebuffApplied(EnemyDebuffAppliedEvent e)
        {
            if (e.TargetUid == 0 || e.BuffId == 0) return;
            DateTime nowUtc = DateTime.UtcNow;
            bool changed = false;
            DungeonMonitorVoiceCue? cue = null;
            string? logLine = null;

            lock (_gate)
            {
                string name;
                EnemySkillSeverity severity;
                string voiceClip;
                var rule = _profile.FindAlertBuff(e.BuffId);
                if (rule != null)
                {
                    name = string.IsNullOrWhiteSpace(rule.Name) ? $"Buff {e.BuffId}" : rule.Name;
                    severity = rule.Severity;
                    voiceClip = !string.IsNullOrWhiteSpace(rule.VoiceClip) ? rule.VoiceClip : _profile.TeamAlertClip;
                }
                else
                {
                    var info = _catalog.GetBuffInfo(e.BuffId);
                    if (info == null || string.IsNullOrWhiteSpace(info.Name)) return;
                    name = info.Name;
                    severity = EnemySkillSeverity.Warning;
                    voiceClip = _profile.TeamAlertClip;
                }

                var list = GetAlertListLocked(e.TargetUid);
                var existing = list.Find(a => a.BuffId == e.BuffId);
                if (existing != null && (nowUtc - existing.LastSeenUtc).TotalSeconds <= existing.ExpireSeconds)
                {
                    existing.LastSeenUtc = nowUtc;   // 周期跳伤续期
                    return;
                }

                if (existing != null) list.Remove(existing);
                list.Add(new ActiveAlert
                {
                    BuffId = e.BuffId,
                    Name = name,
                    Severity = severity,
                    AddedUtc = nowUtc,
                    LastSeenUtc = nowUtc,
                    ExpireSeconds = EnemyDebuffHeartbeatSeconds
                });
                changed = true;

                string playerName = ResolvePlayerNameLocked(e.TargetUid);
                logLine = $"[DUNGEON] 敌方 Debuff：{playerName} 中了 {name}（{e.BuffId}）";
                if ((nowUtc - _lastTeamAlertVoiceUtc).TotalSeconds >= TeamAlertVoiceGapSeconds)
                {
                    _lastTeamAlertVoiceUtc = nowUtc;
                    cue = new DungeonMonitorVoiceCue
                    {
                        ProfileId = _profile.Id,
                        ItemKey = $"buff:{e.BuffId}",
                        ClipKey = voiceClip,
                        Text = $"{playerName} 中了 {name}",
                        IsDangerous = severity == EnemySkillSeverity.Deadly,
                        RequestedAt = nowUtc
                    };
                }
            }

            if (logLine != null) _log.LogDungeon(logLine);
            if (changed) RaiseStateChanged();
            if (cue != null) RaiseVoice(cue);
        }

        // ───────────────────────────── 社交推送：实时队伍名单 ─────────────────────────────

        /// <summary>
        /// 社交资料推送带的整队名单（抓包真实数据）：每包整包覆盖当前队友列表，队伍变动（入队/退队/换人）后的下一次推送即生效。
        /// 名单里出现的成员顺带更新名字缓存，供 Boss 锁定目标、告警文本解析名字用。
        /// </summary>
        private void OnTeamRosterUpdated(TeamRosterUpdatedEvent e)
        {
            bool changed = false;
            string? logLine = null;
            lock (_gate)
            {
                _rosterScratch.Clear();
                var seen = new HashSet<long>();
                foreach (var member in e.Members)
                {
                    if (member.Uid == 0 || !seen.Add(member.Uid)) continue;
                    string name = !string.IsNullOrWhiteSpace(member.Name)
                        ? member.Name
                        : _playerNames.TryGetValue(member.Uid, out var cached) ? cached : string.Empty;
                    if (!string.IsNullOrWhiteSpace(name)) RememberPlayerNameLocked(member.Uid, name);
                    _rosterScratch.Add((member.Uid, name));
                }

                bool same = _rosterScratch.Count == _roster.Count;
                if (same)
                {
                    for (int i = 0; i < _rosterScratch.Count; i++)
                    {
                        if (_rosterScratch[i].Uid != _roster[i].Uid || _rosterScratch[i].Name != _roster[i].Name)
                        {
                            same = false;
                            break;
                        }
                    }
                }
                if (!same)
                {
                    _roster.Clear();
                    _roster.AddRange(_rosterScratch);
                    PruneDepartedMembersLocked();
                    changed = true;
                    logLine = $"[DUNGEON] 队伍名单更新（{_roster.Count} 人）：{string.Join("、", _roster.ConvertAll(r => string.IsNullOrEmpty(r.Name) ? $"玩家 {r.Uid}" : r.Name))}";
                }
            }

            if (logLine != null) _log.LogDungeon(logLine);
            if (changed) RaiseStateChanged();
        }

        /// <summary>离开队伍的成员不再保留告警与播报去重记录，避免重新入队时带出旧告警。</summary>
        private void PruneDepartedMembersLocked()
        {
            if (_activeAlerts.Count == 0 && _alertAnnounced.Count == 0) return;
            var inRoster = new HashSet<long>(_roster.Count);
            foreach (var (uid, _) in _roster) inRoster.Add(uid);
            if (_activeAlerts.Count > 0)
            {
                var departed = new List<long>();
                foreach (var uid in _activeAlerts.Keys)
                {
                    if (!inRoster.Contains(uid)) departed.Add(uid);
                }
                foreach (var uid in departed) _activeAlerts.Remove(uid);
            }
            if (_alertAnnounced.Count > 0) _alertAnnounced.RemoveWhere(item => !inRoster.Contains(item.Uid));
        }

        // ───────────────────────────── 统计快照（仅补充玩家名字缓存）─────────────────────────────

        /// <summary>伤害统计里的玩家名只用来补名字缓存（Boss 锁定目标、队伍成员名字兜底），不参与队友名单。</summary>
        private void OnStatsUpdated(DpsSnapshot snapshot)
        {
            lock (_gate)
            {
                foreach (var p in snapshot.Players)
                {
                    if (!long.TryParse(p.Uid, out long uid) || uid == 0) continue;
                    if (string.IsNullOrWhiteSpace(p.Name) || p.Name == "未知玩家") continue;
                    RememberPlayerNameLocked(uid, p.Name);
                }
            }
        }

        // ───────────────────────────── 快照 ─────────────────────────────

        public DungeonMonitorSnapshot GetSnapshot(DateTime utcNow)
        {
            lock (_gate)
            {
                return BuildSnapshotLocked(utcNow);
            }
        }

        public DungeonMonitorSnapshot GetPreviewSnapshot(DateTime utcNow)
        {
            lock (_gate)
            {
                DungeonProfile profile = _profile;
                var deadly = FindRule(profile, EnemySkillSeverity.Deadly, "蛮血威压") ?? FindRule(profile, EnemySkillSeverity.Deadly, null);
                var warning = FindRule(profile, EnemySkillSeverity.Warning, "震慑斩波")
                              ?? FindRule(profile, EnemySkillSeverity.Warning, "斩波")
                              ?? FindRule(profile, EnemySkillSeverity.Warning, null);
                string previewBoss = profile.FindPhaseBossName(deadly?.SkillId ?? 0);

                var timers = new List<EnemySkillTimerData>();
                if (deadly != null)
                {
                    timers.Add(BuildPreviewTimer(deadly, 660040801, 15, 11.4, "猫柚桃桃"));
                }
                if (warning != null)
                {
                    timers.Add(BuildPreviewTimer(warning, warning.SkillId * 100 + 1, 15, 6.2, "猫柚桃桃"));
                }

                // 示例：敌方 Debuff（蛮血威压，全团持续掉血）命中 3 名队友 → 这 3 人名字标红，其余保持默认色
                string alertName = deadly?.Name ?? "蛮血威压";
                EnemySkillSeverity alertSeverity = deadly?.Severity ?? EnemySkillSeverity.Deadly;
                var team = new List<TeamMonitorRowData>
                {
                    new() { Uid = "1653615", Name = "猫柚桃桃", HasAlert = true, AlertText = alertName, Severity = alertSeverity },
                    new() { Uid = "100001", Name = "一只绣花鞋", HasAlert = true, AlertText = alertName, Severity = alertSeverity },
                    new() { Uid = "100002", Name = "水原正树", HasAlert = true, AlertText = alertName, Severity = alertSeverity },
                    new() { Uid = "100003", Name = "Phrolova" },
                    new() { Uid = "100004", Name = "南北" }
                };

                return new DungeonMonitorSnapshot
                {
                    ProfileName = profile.Name,
                    BossName = string.IsNullOrEmpty(previewBoss) ? profile.BossName : previewBoss,
                    BossTargetName = "猫柚桃桃",
                    EnemyTimers = timers,
                    CurrentCast = new EnemySkillCastData
                    {
                        EntityUuid = 0x8a0040,
                        SkillId = warning?.SkillId ?? 6600401,
                        Name = "普攻1 大剑下砸",
                        Severity = EnemySkillSeverity.Normal,
                        ElapsedSeconds = 1.6
                    },
                    TeamRows = team,
                    UpdatedAt = utcNow
                };
            }
        }

        private static DungeonSkillRule? FindRule(DungeonProfile profile, EnemySkillSeverity severity, string? nameContains)
        {
            foreach (var s in profile.Skills)
            {
                if (s.Severity != severity) continue;
                if (nameContains != null && !s.Name.Contains(nameContains, StringComparison.Ordinal)) continue;
                return s;
            }
            return null;
        }

        private static EnemySkillTimerData BuildPreviewTimer(DungeonSkillRule rule, int skillLevelId, double totalSeconds, double remainSeconds, string bossTarget)
        {
            return new EnemySkillTimerData
            {
                SkillLevelId = skillLevelId,
                SkillId = rule.SkillId,
                Name = rule.Name,
                TargetKind = rule.TargetKind,
                TargetHint = rule.TargetHint,
                TargetName = rule.TargetKind == "target" ? bossTarget : string.Empty,
                Advice = rule.Advice,
                Severity = rule.Severity,
                TotalSeconds = totalSeconds,
                RemainingSeconds = remainSeconds,
                RemainingFraction = Math.Clamp(remainSeconds / totalSeconds, 0, 1)
            };
        }

        private DungeonMonitorSnapshot BuildSnapshotLocked(DateTime utcNow)
        {
            // 超过各自 TTL 没续期的告警先清掉（BuffEffectSync 告警 60 秒；敌方 Debuff 命中告警停跳 3 秒即消退）
            PruneExpiredAlertsLocked(utcNow);
            PruneEnemiesLocked(utcNow, force: false);

            // 1) 倒计时（还没到点的）
            var timers = new List<EnemySkillTimerData>();
            foreach (var t in _timers)
            {
                double remain = (t.DeadlineUtc - utcNow).TotalSeconds;
                if (remain <= 0) continue;
                string targetName = t.TargetKind == "target" ? ResolveBossTargetNameLocked(utcNow) : string.Empty;
                timers.Add(new EnemySkillTimerData
                {
                    SkillLevelId = t.SkillLevelId,
                    SkillId = t.SkillId,
                    Name = t.Name,
                    TargetKind = t.TargetKind,
                    TargetHint = t.TargetHint,
                    TargetName = targetName,
                    Advice = t.Advice,
                    Severity = t.Severity,
                    TotalSeconds = t.TotalSeconds,
                    RemainingSeconds = remain,
                    RemainingFraction = t.TotalSeconds > 0 ? Math.Clamp(remain / t.TotalSeconds, 0, 1) : 0
                });
            }
            timers.Sort((a, b) => a.RemainingSeconds.CompareTo(b.RemainingSeconds));

            // 2) 当前读条：优先取「读条技能属于本副本方案技能池」的实体（排除开门圆形蒸汽这类副本机关/道中怪），
            //    同一优先级里取生命上限最大的（Boss 而不是召唤体）；方案技能池里一条都没命中时退回按生命上限最大取。
            EnemySkillCastData? cast = null;
            EnemyRuntime? casting = null;
            long castingUuid = 0;
            bool castingInPool = false;
            foreach (var kv in _enemies)
            {
                var st = kv.Value;
                if (st.State != 2 || st.SkillId == 0) continue;
                if ((utcNow - st.LastUpdateUtc).TotalSeconds > CastStaleSeconds) continue;
                bool inPool = _profile.FindSkill(st.SkillId) != null;
                bool better = casting == null
                              || (inPool && !castingInPool)
                              || (inPool == castingInPool && (st.MaxHp > casting.MaxHp || (st.MaxHp == casting.MaxHp && st.Hp > casting.Hp)));
                if (better)
                {
                    casting = st;
                    castingUuid = kv.Key;
                    castingInPool = inPool;
                }
            }
            if (casting != null)
            {
                var rule = _profile.FindSkill(casting.SkillId);
                cast = new EnemySkillCastData
                {
                    EntityUuid = castingUuid,
                    SkillId = casting.SkillId,
                    Name = ResolveSkillName(casting.SkillId, rule),
                    Severity = rule?.Severity ?? EnemySkillSeverity.Normal,
                    ElapsedSeconds = Math.Max(0, (utcNow - casting.CastStartedUtc).TotalSeconds)
                };
            }

            // 3) 队友列表：抓包社交推送的实时队伍名单（顺序即推送顺序，人数随队伍增减自动变化）
            var team = new List<TeamMonitorRowData>(_roster.Count);
            foreach (var (uid, rosterName) in _roster)
            {
                string name = _playerNames.TryGetValue(uid, out var known) && !string.IsNullOrWhiteSpace(known)
                    ? known
                    : (!string.IsNullOrWhiteSpace(rosterName) ? rosterName : $"玩家 {uid}");
                string alertText = string.Empty;
                bool hasAlert = false;
                EnemySkillSeverity severity = EnemySkillSeverity.Normal;
                if (_activeAlerts.TryGetValue(uid, out var alerts) && alerts.Count > 0)
                {
                    foreach (var a in alerts)
                    {
                        if (a.Severity > severity) severity = a.Severity;
                        alertText = alertText.Length == 0 ? a.Name : alertText + "、" + a.Name;
                    }
                    hasAlert = true;
                }
                team.Add(new TeamMonitorRowData
                {
                    Uid = uid.ToString(),
                    Name = name,
                    AlertText = alertText,
                    HasAlert = hasAlert,
                    Severity = severity
                });
            }

            // 4) Boss 当前锁定的玩家 + 当前阶段 BOSS 名（读条技能 > 最近 DBM 预告所属阶段 > 方案 BossName）
            string bossTarget = ResolveBossTargetNameLocked(utcNow);
            string phaseBoss = cast != null ? _profile.FindPhaseBossName(cast.SkillId) : string.Empty;
            if (string.IsNullOrEmpty(phaseBoss)) phaseBoss = _activePhaseBossName;
            if (string.IsNullOrEmpty(phaseBoss)) phaseBoss = _profile.BossName;

            return new DungeonMonitorSnapshot
            {
                ProfileName = _profile.Name,
                BossName = phaseBoss,
                BossTargetName = bossTarget,
                EnemyTimers = timers,
                CurrentCast = cast,
                TeamRows = team,
                UpdatedAt = utcNow
            };
        }

        // ───────────────────────────── 辅助 ─────────────────────────────

        private string ResolveSkillName(int skillId, DungeonSkillRule? rule)
        {
            if (rule != null && !string.IsNullOrWhiteSpace(rule.Name)) return rule.Name;
            string name = _catalog.GetSkillName(skillId);
            return string.IsNullOrWhiteSpace(name) ? $"技能 {skillId}" : name;
        }

        private List<ActiveAlert> GetAlertListLocked(long uid)
        {
            if (!_activeAlerts.TryGetValue(uid, out var list))
            {
                list = new List<ActiveAlert>();
                _activeAlerts[uid] = list;
            }
            return list;
        }

        /// <summary>清掉超过各自 TTL 没续期的告警，并释放播报去重记录（下次再中同一个 Buff 还能重新播报）。</summary>
        private void PruneExpiredAlertsLocked(DateTime utcNow)
        {
            if (_activeAlerts.Count == 0) return;
            List<long>? emptyOwners = null;
            foreach (var kv in _activeAlerts)
            {
                var list = kv.Value;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    var a = list[i];
                    if ((utcNow - a.LastSeenUtc).TotalSeconds <= a.ExpireSeconds) continue;
                    list.RemoveAt(i);
                    _alertAnnounced.Remove((kv.Key, a.BuffId));
                }
                if (list.Count == 0) (emptyOwners ??= new List<long>()).Add(kv.Key);
            }
            if (emptyOwners != null)
            {
                foreach (var owner in emptyOwners) _activeAlerts.Remove(owner);
            }
        }

        /// <summary>敌方读条实体按最近更新时间淘汰：长时间没再上报属性的实体已不在当前场景，保留只会累积内存。</summary>
        private void PruneEnemiesLocked(DateTime utcNow, bool force)
        {
            if (!force && (utcNow - _lastEnemyPruneUtc).TotalSeconds < 5) return;
            _lastEnemyPruneUtc = utcNow;
            if (_enemies.Count == 0) return;

            List<long>? expired = null;
            foreach (var kv in _enemies)
            {
                if ((utcNow - kv.Value.LastUpdateUtc).TotalSeconds <= EnemyRuntimeTtlSeconds) continue;
                (expired ??= new List<long>()).Add(kv.Key);
            }
            if (expired != null)
            {
                foreach (var id in expired) _enemies.Remove(id);
            }
            if (_enemies.Count <= MaxEnemyRuntimeEntries) return;

            var ordered = new List<KeyValuePair<long, EnemyRuntime>>(_enemies);
            ordered.Sort((a, b) => a.Value.LastUpdateUtc.CompareTo(b.Value.LastUpdateUtc));
            int removeCount = _enemies.Count - MaxEnemyRuntimeEntries;
            for (int i = 0; i < removeCount; i++)
                _enemies.Remove(ordered[i].Key);
        }

        /// <summary>玩家名缓存有界：超过上限先清理不在当前队伍里的名字，仍超限才整体清空后按新数据恢复。</summary>
        private void RememberPlayerNameLocked(long uid, string name)
        {
            if (uid == 0 || string.IsNullOrWhiteSpace(name)) return;
            if (_playerNames.TryGetValue(uid, out var existing) && existing == name) return;
            if (!_playerNames.ContainsKey(uid) && _playerNames.Count >= MaxPlayerNameEntries)
            {
                var rosterIds = new HashSet<long>(_roster.Count);
                foreach (var (memberUid, _) in _roster) rosterIds.Add(memberUid);
                var removable = new List<long>();
                foreach (var key in _playerNames.Keys)
                {
                    if (!rosterIds.Contains(key)) removable.Add(key);
                }
                foreach (var key in removable) _playerNames.Remove(key);
                if (_playerNames.Count >= MaxPlayerNameEntries) _playerNames.Clear();
            }
            _playerNames[uid] = name;
        }

        private string ResolvePlayerNameLocked(long uid)
        {
            return _playerNames.TryGetValue(uid, out var name) ? name : $"玩家 {uid}";
        }

        private string ResolveBossTargetNameLocked(DateTime utcNow)
        {
            if (_bossTargetUuid == 0) return string.Empty;
            // 目标信息 60 秒没刷新就认为过期（Boss 脱战/换场景）
            if (_bossTargetSeenUtc != DateTime.MinValue && (utcNow - _bossTargetSeenUtc).TotalSeconds > 60) return string.Empty;
            long targetUid = _bossTargetUuid >> 16;
            if (_playerNames.TryGetValue(targetUid, out var name)) return name;
            return string.Empty;
        }

        private void RaiseStateChanged()
        {
            try { StateChanged?.Invoke(); }
            catch (Exception ex) { _log.LogDebug($"[DUNGEON] StateChanged 处理异常：{ex.Message}"); }
        }

        private void RaiseVoice(DungeonMonitorVoiceCue cue)
        {
            try { VoiceRequested?.Invoke(cue); }
            catch (Exception ex) { _log.LogDebug($"[DUNGEON] VoiceRequested 处理异常：{ex.Message}"); }
        }
    }
}