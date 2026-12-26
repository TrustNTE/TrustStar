using StarTrustDPS.Helpers;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>排行/统计页共用：把 PlayerStatData 映射成技能明细、推荐天赋与标题 Meta。</summary>
    internal static class PlayerDetailBuilder
    {
        public static void FillSkills(PlayerStatData p, ICollection<SkillDetailRowViewModel> target)
        {
            long totalDamage = p.TotalDamage;
            foreach (var sk in p.Skills)
            {
                double share = totalDamage > 0 ? sk.Damage * 100.0 / totalDamage : 0;
                double critRate = sk.HitCount > 0 ? sk.CritCount * 100.0 / sk.HitCount : 0;
                target.Add(new SkillDetailRowViewModel
                {
                    SkillId = sk.SkillId,
                    Name = sk.Name,
                    Description = sk.Description,
                    IconInitial = sk.Name.Length > 0 ? sk.Name.Substring(0, 1) : "技",
                    DamageText = RankFormatter.FormatNumber(sk.Damage),
                    ShareText = share.ToString("0.0") + "%",
                    SharePercent = Math.Min(100, share),
                    HitCountText = sk.HitCount.ToString("N0"),
                    CritRateText = critRate.ToString("0.0") + "%",
                    MaxHitText = RankFormatter.FormatNumber(sk.MaxHit),
                    HealingText = RankFormatter.FormatNumber(sk.Healing),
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
    }
}