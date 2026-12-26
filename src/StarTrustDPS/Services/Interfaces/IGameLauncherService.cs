namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>通过 WeGame 打开《星痕共鸣》启动页（启动时“同时启动星痕共鸣”）。</summary>
    public interface IGameLauncherService
    {
        /// <summary>《星痕共鸣》游戏进程（Star）是否在运行。</summary>
        bool IsGameRunning();

        /// <summary>WeGame 进程（wegame）是否在运行。</summary>
        bool IsWeGameRunning();

        /// <summary>
        /// 游戏未运行时：WeGame 已运行则唤醒已有窗口；WeGame 未运行则取配置/注册表路径执行 wegame.exe /StartFor=2001991
        /// 把 WeGame 拉到《星痕共鸣》启动页。游戏本来就在运行、或已成功发起启动返回 true。
        /// </summary>
        bool TryLaunchGame(string? configuredLauncherPath);
    }
}