namespace TrustStar.Models.ModuleOptimizer
{
    public sealed record ModuleEffectInfo(
        int EffectId,
        string Name,
        string CategoryName,
        int EffectType,
        int IconNumber,
        bool IsExtreme)
    {
        public string IconUri =>
            $"pack://application:,,,/Assets/ModuleEffects/mod_effect_icon_{IconNumber:000}.png";

        public string TypeBadgeText => CategoryName;
    }
}