namespace TrustStar.Models.Input
{
    /// <summary>键鼠驱动方式：物理键鼠 / 通用键鼠 / 后台键鼠；星痕共鸣默认且仅支持物理键鼠。</summary>
    public enum InputDriveType
    {
        Physical,
        Trick,
        Background
    }

    public static class InputDriveTypeExtensions
    {
        public const string PhysicalLabel = "物理键鼠";
        public const string TrickLabel = "通用键鼠";
        public const string BackgroundLabel = "后台键鼠";

        public static readonly string[] DisplayNames = { PhysicalLabel, TrickLabel, BackgroundLabel };

        /// <summary>把配置值或界面文字归一化为驱动类型，兼容旧配置中的「物理点击 / 通用点击 / 后台点击」。未知值回退物理键鼠。</summary>
        public static InputDriveType Parse(string? value) => value?.Trim() switch
        {
            PhysicalLabel or "物理点击" or "Physical" => InputDriveType.Physical,
            BackgroundLabel or "后台点击" or "Background" => InputDriveType.Background,
            TrickLabel or "通用点击" or "Trick" => InputDriveType.Trick,
            _ => InputDriveType.Physical
        };

        public static string ToConfigString(this InputDriveType type) => type switch
        {
            InputDriveType.Physical => PhysicalLabel,
            InputDriveType.Background => BackgroundLabel,
            _ => TrickLabel
        };

        public static string ToDisplayName(this InputDriveType type) => type.ToConfigString();
    }
}