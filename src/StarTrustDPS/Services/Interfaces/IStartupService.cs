namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>开机自启动（Windows 计划任务，登录时静默启动到托盘）。</summary>
    public interface IStartupService
    {
        bool IsEnabled();
        bool Enable();
        bool Disable();
    }
}