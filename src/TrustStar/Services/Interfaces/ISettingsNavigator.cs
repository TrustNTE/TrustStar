namespace TrustStar.Services.Interfaces
{
    /// <summary>应用内跳转到设置页并定位到指定配置卡片。</summary>
    public interface ISettingsNavigator
    {
        /// <summary>显示主窗口并跳转到设置页，展开并定位到「DPS 统计与排行显示」卡片。</summary>
        void NavigateToDpsRankingDisplay();
    }
}