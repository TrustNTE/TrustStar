namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>应用内跳转到启动页并定位到指定配置区域。</summary>
    public interface IStartPageNavigator
    {
        /// <param name="target">跳转标识，例如 "goto-interval"（展开并定位到截图引擎配置）。</param>
        void NavigateTo(string target);
    }
}