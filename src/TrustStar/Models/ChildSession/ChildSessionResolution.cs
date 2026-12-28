namespace TrustStar.Models.ChildSession
{
    /// <summary>
    /// 桌面分身可选的 RDP 分辨率档位。只提供 16:9 常用档位，避免用户配出非标准比例后游戏画面变形。
    /// </summary>
    public sealed record ChildSessionResolution(int Width, int Height)
    {
        public static readonly ChildSessionResolution Default = new(1920, 1080);

        public static IReadOnlyList<ChildSessionResolution> Presets { get; } =
        [
            new(1280, 720),
            new(1600, 900),
            Default,
            new(2560, 1440),
            new(3840, 2160)
        ];

        public string DisplayText => $"{Width} × {Height}";

        /// <summary>把配置里可能过期或手改出来的分辨率归一到最近的可用档位，避免 ActiveX 收到异常尺寸。</summary>
        public static ChildSessionResolution Normalize(int width, int height)
        {
            foreach (var preset in Presets)
            {
                if (preset.Width == width && preset.Height == height)
                    return preset;
            }

            return Default;
        }
    }
}