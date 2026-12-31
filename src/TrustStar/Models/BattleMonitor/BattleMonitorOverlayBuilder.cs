using TrustStar.Models;
using TrustStar.Models.PlayerState;

namespace TrustStar.Models.BattleMonitor
{
    /// <summary>
    /// 战斗监控台遮罩的纯计算层：所有「当前生效」数据都来自抓包（DpsSnapshot / ActiveBuffData / TeamRosterUpdatedEvent /
    /// CharacterLoadoutSnapshot）；这里不保存任何假状态，也不为队友猜测阶数。
    /// </summary>
    public static class BattleMonitorOverlayBuilder
    {
        /// <summary>只从 0x15 角色配置解析自身已装备意志的改造阶段（0~5 阶）；队友不返回任何值。</summary>
        public static IReadOnlyDictionary<int, int> ResolveSelfWillTiers(CharacterLoadoutSnapshot? loadout)
        {
            var result = new Dictionary<int, int>();
            if (loadout == null || !loadout.HasData) return result;

            foreach (int slotId in new[] { 7, 8 })
            {
                LoadoutSkillSlot? slot = null;
                foreach (var item in loadout.Slots)
                {
                    if (item.SlotId == slotId) { slot = item; break; }
                }
                if (slot == null || slot.SkillId <= 0) continue;

                int willId = slot.SkillId;
                int? tier = FindTier(loadout, willId);
                if (tier.HasValue) result[willId] = tier.Value;
            }

            // 槽位没下发时也允许按已拥有意志池补齐（仍然只用于自身）
            foreach (var owned in loadout.OwnedWills)
            {
                if (owned.SkillId <= 0 || result.ContainsKey(owned.SkillId)) continue;
                int? tier = WillTierFormatter.Normalize(owned.RemodelLevel);
                if (tier.HasValue) result[owned.SkillId] = tier.Value;
            }
            return result;
        }

        private static int? FindTier(CharacterLoadoutSnapshot loadout, int willId)
        {
            foreach (var owned in loadout.OwnedWills)
            {
                if (owned.SkillId == willId) return WillTierFormatter.Normalize(owned.RemodelLevel);
            }
            if (loadout.SkillProgress.TryGetValue(willId, out var progress))
                return WillTierFormatter.Normalize(progress.RemodelLevel);
            return null;
        }

        public static IReadOnlyList<WillBuffOverlayRowData> BuildWillRows(
            DpsSnapshot? snapshot,
            IReadOnlyDictionary<int, WillBuffRule> rules,
            IReadOnlySet<int>? excludedBuffIds,
            IReadOnlyDictionary<int, int> selfTiers,
            Func<int, string?>? iconResolver,
            DateTime now,
            long selfCharId = 0)
        {
            var rows = new List<WillBuffOverlayRowData>();
            if (snapshot == null || snapshot.ActiveBuffs.Count == 0) return rows;

            string selfUid = snapshot.CurrentPlayerUid ?? string.Empty;
            string loadoutSelfUid = selfCharId > 0 ? selfCharId.ToString() : string.Empty;
            double age = 0;
            if (snapshot.Timestamp > DateTime.MinValue)
            {
                age = (now - snapshot.Timestamp).TotalSeconds;
                if (age < 0) age = 0;
                if (age > 60) age = 60;
            }

            foreach (var buff in snapshot.ActiveBuffs)
            {
                if (buff == null || buff.BuffId <= 0) continue;
                if (excludedBuffIds != null && excludedBuffIds.Contains(buff.BuffId)) continue;
                if (!rules.TryGetValue(buff.BuffId, out var rule)) continue;

                bool isSelf = (!string.IsNullOrEmpty(selfUid) && string.Equals(buff.Uid, selfUid, StringComparison.Ordinal))
                    || (!string.IsNullOrEmpty(loadoutSelfUid) && string.Equals(buff.Uid, loadoutSelfUid, StringComparison.Ordinal));
                int? tier = isSelf && rule.WillId > 0 && selfTiers.TryGetValue(rule.WillId, out int t)
                    ? t
                    : null;

                double elapsed = Math.Max(0, buff.ElapsedSeconds + age);
                bool hasDuration = rule.HasDuration;
                double remaining = hasDuration ? Math.Max(0, rule.DurationSeconds - elapsed) : 0;
                // 抓包可能没下发 Remove（或抓包中途才启动），到期 Buff 不能以 0.0s 幽灵行继续挂在遮罩上
                if (hasDuration && remaining <= 0) continue;
                double progress = hasDuration ? Math.Clamp(remaining / rule.DurationSeconds, 0, 1) : 0;

                string playerName = !string.IsNullOrWhiteSpace(buff.PlayerName)
                    ? buff.PlayerName
                    : (isSelf ? "自己" : $"玩家 {buff.Uid}");

                string subtitle = rule.IsCooldownGate
                    ? (string.IsNullOrWhiteSpace(rule.SkillName) ? rule.BuffName : rule.SkillName)
                    : rule.BuffName;

                rows.Add(new WillBuffOverlayRowData
                {
                    Key = $"{buff.Uid}|{buff.BuffId}",
                    PlayerUid = buff.Uid ?? string.Empty,
                    PlayerName = playerName,
                    IconPath = rule.WillId > 0 ? iconResolver?.Invoke(rule.WillId) ?? string.Empty : string.Empty,
                    WillId = rule.WillId,
                    Tier = tier,
                    Title = rule.DisplayName,
                    Subtitle = subtitle ?? string.Empty,
                    BuffName = rule.BuffName,
                    Role = rule.Role,
                    IsCooldownGate = rule.IsCooldownGate,
                    IsDanger = rule.IsDanger,
                    HasDuration = hasDuration,
                    RemainingSeconds = remaining,
                    ElapsedSeconds = elapsed,
                    Progress = progress,
                    AlertText = rule.AlertText,
                });
            }

            rows.Sort(static (a, b) =>
            {
                int cmp = b.IsDanger.CompareTo(a.IsDanger);
                if (cmp != 0) return cmp;
                cmp = a.IsCooldownGate.CompareTo(b.IsCooldownGate);
                if (cmp != 0) return cmp;
                cmp = string.Compare(a.Title, b.Title, StringComparison.Ordinal);
                if (cmp != 0) return cmp;
                return string.Compare(a.PlayerName, b.PlayerName, StringComparison.Ordinal);
            });
            return rows;
        }

        public static IReadOnlyList<AllyWillOverlayRowData> BuildAllyRows(
            IReadOnlyList<TeamRosterMember>? roster,
            IReadOnlyList<PlayerStatData>? players,
            IReadOnlyList<ActiveBuffData>? activeBuffs,
            IReadOnlyDictionary<int, WillBuffRule> rules,
            IReadOnlySet<int>? excludedBuffIds)
        {
            var result = new List<AllyWillOverlayRowData>();
            var playerByUid = new Dictionary<string, PlayerStatData>();
            if (players != null)
            {
                foreach (var player in players)
                {
                    if (!string.IsNullOrEmpty(player.Uid)) playerByUid[player.Uid] = player;
                }
            }

            var members = new List<(string Uid, string Name)>();
            if (roster != null && roster.Count > 0)
            {
                foreach (var member in roster)
                    members.Add((member.Uid.ToString(), member.Name ?? string.Empty));
            }
            else if (players != null)
            {
                foreach (var player in players)
                    members.Add((player.Uid, player.Name));
            }

            foreach (var (uid, rosterName) in members)
            {
                playerByUid.TryGetValue(uid, out var player);
                string name = !string.IsNullOrWhiteSpace(rosterName)
                    ? rosterName
                    : (player != null && !string.IsNullOrWhiteSpace(player.Name) ? player.Name : $"玩家 {uid}");

                string profession = player?.ProfessionName ?? string.Empty;
                if (string.IsNullOrWhiteSpace(profession)) profession = player?.SchoolName ?? string.Empty;
                if (string.IsNullOrWhiteSpace(profession)) profession = "职业未知";

                var tags = new List<AllyWillTagData>();
                string dangerText = string.Empty;
                if (activeBuffs != null)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var buff in activeBuffs)
                    {
                        if (buff == null || !string.Equals(buff.Uid, uid, StringComparison.Ordinal)) continue;
                        if (excludedBuffIds != null && excludedBuffIds.Contains(buff.BuffId)) continue;
                        if (!rules.TryGetValue(buff.BuffId, out var rule)) continue;
                        if (!rule.IsDanger && !rule.AllyBenefit) continue;
                        // 同样过滤已到期但残留的 ActiveBuff，避免队友身上长期挂着旧意志标签
                        if (rule.HasDuration && Math.Max(0, buff.ElapsedSeconds) >= rule.DurationSeconds) continue;

                        string text = rule.IsCooldownGate ? $"{rule.DisplayName}·冷却" : rule.DisplayName;
                        string sig = $"{text}|{rule.IsDanger}|{rule.IsCooldownGate}";
                        if (!seen.Add(sig)) continue;
                        tags.Add(new AllyWillTagData { Text = text, IsDanger = rule.IsDanger, IsCooldownGate = rule.IsCooldownGate });
                        if (rule.IsDanger && string.IsNullOrEmpty(dangerText))
                        {
                            dangerText = string.IsNullOrWhiteSpace(rule.AlertText)
                                ? $"{name} 释放了 {rule.DisplayName}，注意远离"
                                : $"{name} 释放了 {rule.DisplayName}：{rule.AlertText}";
                        }
                    }
                }

                tags.Sort(static (a, b) =>
                {
                    int cmp = b.IsDanger.CompareTo(a.IsDanger);
                    if (cmp != 0) return cmp;
                    cmp = a.IsCooldownGate.CompareTo(b.IsCooldownGate);
                    if (cmp != 0) return cmp;
                    return string.Compare(a.Text, b.Text, StringComparison.Ordinal);
                });

                string signature = string.Join("|", name, profession, dangerText,
                    string.Join(",", tags.Select(t => $"{t.Text}:{t.IsDanger}:{t.IsCooldownGate}")));

                result.Add(new AllyWillOverlayRowData
                {
                    Key = uid,
                    PlayerName = name,
                    ProfessionText = profession,
                    Tags = tags,
                    IsDanger = !string.IsNullOrEmpty(dangerText),
                    DangerText = dangerText,
                    Signature = signature,
                });
            }

            return result;
        }

        /// <summary>
        /// 构建某一类冷却监控的当前生效行：
        /// - 只展示当前玩家（已知 UID 时按抓包 UID / 0x15 CharId 过滤；两者都未知时才退回展示抓包里的全部玩家）；
        /// - 行只在抓包中确实处于生效状态（ActiveBuffs，未收到 Remove）时出现；
        /// - 倒计时总时长只使用本次运行从抓包 AddTo→Remove 学到的实测时长（observedDurations），没有学到时只显示已持续时长。
        /// </summary>
        public static IReadOnlyList<CooldownOverlayRowData> BuildCooldownRows(
            DpsSnapshot? snapshot,
            IReadOnlyDictionary<int, CooldownBuffRule> rules,
            CooldownBuffCategory category,
            IReadOnlySet<int>? excludedBuffIds,
            IReadOnlyDictionary<int, double>? observedDurations,
            DateTime now,
            long selfCharId = 0)
        {
            var rows = new List<CooldownOverlayRowData>();
            if (snapshot == null || snapshot.ActiveBuffs.Count == 0) return rows;

            string selfUid = snapshot.CurrentPlayerUid ?? string.Empty;
            string loadoutSelfUid = selfCharId > 0 ? selfCharId.ToString() : string.Empty;
            bool haveSelf = selfUid.Length > 0 || loadoutSelfUid.Length > 0;

            double age = 0;
            if (snapshot.Timestamp > DateTime.MinValue)
            {
                age = (now - snapshot.Timestamp).TotalSeconds;
                if (age < 0) age = 0;
                if (age > 60) age = 60;
            }

            foreach (var buff in snapshot.ActiveBuffs)
            {
                if (buff == null || buff.BuffId <= 0) continue;
                if (!rules.TryGetValue(buff.BuffId, out var rule) || rule.Category != category) continue;
                if (excludedBuffIds != null && excludedBuffIds.Contains(buff.BuffId)) continue;
                if (haveSelf)
                {
                    bool isSelf = (!string.IsNullOrEmpty(selfUid) && string.Equals(buff.Uid, selfUid, StringComparison.Ordinal))
                        || (!string.IsNullOrEmpty(loadoutSelfUid) && string.Equals(buff.Uid, loadoutSelfUid, StringComparison.Ordinal));
                    if (!isSelf) continue;
                }

                double elapsed = Math.Max(0, buff.ElapsedSeconds + age);
                double observedDuration = 0;
                bool hasCountdown = observedDurations != null
                    && observedDurations.TryGetValue(buff.BuffId, out observedDuration)
                    && observedDuration > 0.05;
                double remaining = hasCountdown ? Math.Max(0, observedDuration - elapsed) : 0;
                double progress = hasCountdown ? Math.Clamp(remaining / observedDuration, 0, 1) : 0;

                rows.Add(new CooldownOverlayRowData
                {
                    Key = $"{buff.Uid}|{buff.BuffId}",
                    BuffId = buff.BuffId,
                    Category = category,
                    Title = rule.DisplayName,
                    Subtitle = rule.DetailText,
                    HasCountdown = hasCountdown,
                    RemainingSeconds = remaining,
                    ElapsedSeconds = elapsed,
                    Progress = progress,
                });
            }

            rows.Sort(static (a, b) =>
            {
                int cmp = a.BuffId.CompareTo(b.BuffId);
                if (cmp != 0) return cmp;
                return string.Compare(a.Key, b.Key, StringComparison.Ordinal);
            });
            return rows;
        }
    }
}
