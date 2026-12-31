using TrustStar.Helpers;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    /// <summary>排行/统计页共用：把 PlayerStatData 映射成当前页签口径的技能明细、阵亡记录与标题 Meta。</summary>
    internal static class PlayerDetailBuilder
    {
        public static void FillSkills(PlayerStatData p, RankingMetric metric, ICollection<SkillDetailRowViewModel> target)
        {
            if (metric == RankingMetric.Healing)
            {
                long teamTotal = p.TeamHealing;
                foreach (var sk in p.Skills.Where(s => s.HealingHitCount > 0)
                             .OrderByDescending(s => s.TeamHealing)
                             .ThenByDescending(s => s.Healing))
                {
                    double share = teamTotal > 0 ? sk.TeamHealing * 100.0 / teamTotal : 0;
                    target.Add(new SkillDetailRowViewModel
                    {
                        SkillId = sk.SkillId,
                        Name = sk.Name,
                        Description = sk.Description,
                        IconInitial = sk.Name.Length > 0 ? sk.Name.Substring(0, 1) : "技",
                        ValueText = RankFormatter.FormatNumber(sk.TeamHealing),
                        ShareText = share.ToString("0.0") + "%",
                        SharePercent = Math.Min(100, share),
                        HitCountText = sk.HealingHitCount.ToString("N0"),
                        CritRateText = FormatCritRate(sk.HealingCritCount, sk.HealingHitCount),
                        MaxHitText = RankFormatter.FormatNumber(sk.HealingMaxHit),
                        ExtraText = RankFormatter.FormatNumber(sk.SelfHealing),
                    });
                }
                return;
            }

            if (metric == RankingMetric.DamageTaken || metric == RankingMetric.Deaths)
            {
                long effectiveTotal = p.EffectiveTakenDamage;
                long rawTotal = p.TotalTakenDamage;
                foreach (var ts in p.TakenSkills
                             .OrderByDescending(t => t.EffectiveDamage)
                             .ThenByDescending(t => t.RawDamage))
                {
                    double share = effectiveTotal > 0
                        ? ts.EffectiveDamage * 100.0 / effectiveTotal
                        : (rawTotal > 0 ? ts.RawDamage * 100.0 / rawTotal : 0);
                    string maxHitTip = $"最大单次：原始 {RankFormatter.FormatNumber(ts.MaxRawHit)} / 实际掉血 {RankFormatter.FormatNumber(ts.MaxEffectiveHit)}";
                    target.Add(new SkillDetailRowViewModel
                    {
                        SkillId = ts.SkillId,
                        Name = ts.Name,
                        Description = string.IsNullOrWhiteSpace(ts.Description) ? maxHitTip : $"{ts.Description}\n{maxHitTip}",
                        IconInitial = ts.Name.Length > 0 ? ts.Name.Substring(0, 1) : "技",
                        ValueText = RankFormatter.FormatNumber(ts.EffectiveDamage),
                        ShareText = share.ToString("0.0") + "%",
                        SharePercent = Math.Min(100, share),
                        HitCountText = ts.HitCount.ToString("N0"),
                        CritRateText = "—",
                        MaxHitText = RankFormatter.FormatNumber(ts.MaxEffectiveHit),
                        ExtraText = RankFormatter.FormatNumber(ts.RawDamage),
                    });
                }
                return;
            }

            long totalDamage = p.TotalDamage;
            foreach (var sk in p.Skills.Where(s => s.DamageHitCount > 0)
                         .OrderByDescending(s => s.Damage))
            {
                double share = totalDamage > 0 ? sk.Damage * 100.0 / totalDamage : 0;
                target.Add(new SkillDetailRowViewModel
                {
                    SkillId = sk.SkillId,
                    Name = sk.Name,
                    Description = sk.Description,
                    IconInitial = sk.Name.Length > 0 ? sk.Name.Substring(0, 1) : "技",
                    ValueText = RankFormatter.FormatNumber(sk.Damage),
                    ShareText = share.ToString("0.0") + "%",
                    SharePercent = Math.Min(100, share),
                    HitCountText = sk.DamageHitCount.ToString("N0"),
                    CritRateText = FormatCritRate(sk.DamageCritCount, sk.DamageHitCount),
                    MaxHitText = RankFormatter.FormatNumber(sk.DamageMaxHit),
                    ExtraText = RankFormatter.FormatNumber(sk.Healing),
                });
            }
        }

        public static void FillDeaths(PlayerStatData p, ICollection<DeathDetailRowViewModel> target)
        {
            foreach (var d in p.Deaths)
            {
                string time = RankFormatter.FormatDuration(TimeSpan.FromSeconds(Math.Max(0, d.CombatSecond)));
                string cause = $"{d.CauseName}{(d.IsCrit ? "（暴击）" : "")}";
                string fatalRaw = RankFormatter.FormatNumber(d.FatalDamage);
                string fatalLoss = RankFormatter.FormatNumber(d.FatalHpLoss);
                string maxRaw = RankFormatter.FormatNumber(d.MaxHitBeforeDeath);
                string maxLoss = RankFormatter.FormatNumber(d.MaxHpLossBeforeDeath);
                target.Add(new DeathDetailRowViewModel
                {
                    IndexText = $"#{d.Index}",
                    TimeText = time,
                    CauseText = cause,
                    FatalDamageText = $"{fatalRaw} / {fatalLoss}",
                    MaxHitBeforeDeathText = $"{maxRaw} / {maxLoss}",
                    DetailToolTip = $"第 {d.Index} 次阵亡 · 战斗时间 {time}\n阵亡原因：{cause}（技能/效果 {d.CauseSkillId}）\n致命一击：原始伤害 {fatalRaw} / 实际掉血 {fatalLoss}\n阵亡前最大单次：原始伤害 {maxRaw} / 实际掉血 {maxLoss}"
                });
            }
        }

        public static void FillTalents(int schoolId, ICatalogService catalog, ICollection<TalentChipViewModel> target)
        {
            if (schoolId == 0) return;
            foreach (var t in catalog.GetSchoolTalents(schoolId))
            {
                target.Add(new TalentChipViewModel
                {
                    Name = t.Name,
                    Description = t.Description,
                    Effect = string.IsNullOrEmpty(t.TargetName) ? t.Effect : $"{t.Effect} → {t.TargetName}",
                    IconPath = t.IconPath,
                    IconInitial = t.Name.Length > 0 ? t.Name.Substring(0, 1) : "天",
                });
            }
        }

        public static string BuildMeta(PlayerStatData p)
        {
            string profession = string.IsNullOrWhiteSpace(p.ProfessionName) ? "未知职业" : p.ProfessionName!;
            string school = p.SchoolName == null ? "—" : (p.SchoolInferred ? p.SchoolName + "（推断）" : p.SchoolName);
            string season = p.SeasonStrength > 0 ? p.SeasonStrength.ToString() : "—";
            string fight = p.FightPoint > 0 ? p.FightPoint.ToString() : "—";
            string level = RankFormatter.FormatSeasonLevel(p.RoleLevel, p.SeasonLevel);
            return $"职业：{profession} · 流派：{school} · 赛季等级：{level} · 巡游强度：{season} · 能力评分：{fight} · UID {p.Uid}";
        }

        private static string FormatCritRate(int critCount, int hitCount)
            => hitCount > 0 ? (critCount * 100.0 / hitCount).ToString("0.0") + "%" : "0.0%";
    }
}