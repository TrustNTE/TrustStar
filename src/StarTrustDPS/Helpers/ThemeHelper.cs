using Wpf.Ui.Appearance;

namespace StarTrustDPS.Helpers
{
    /// <summary>主题外观切换（与 TrustSP 设置页一致：浅色 / 深色 / 跟随系统）。</summary>
    public static class ThemeHelper
    {
        public static void Apply(string? themeName)
        {
            try
            {
                switch (themeName)
                {
                    case "浅色":
                        ApplicationThemeManager.Apply(ApplicationTheme.Light);
                        break;
                    case "深色":
                        ApplicationThemeManager.Apply(ApplicationTheme.Dark);
                        break;
                    default:
                        ApplicationThemeManager.Apply(ApplicationTheme.Unknown);
                        break;
                }
            }
            catch
            {
                // 主题应用失败时保持当前主题，不影响主流程
            }
        }
    }
}