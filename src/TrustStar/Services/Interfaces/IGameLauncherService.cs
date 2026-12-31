namespace TrustStar.Services.Interfaces
{
    /// <summary>通过 WeGame 打开《星痕共鸣》启动页（启动时“同时启动星痕共鸣”）。</summary>
    public interface IGameLauncherService
    {
        /// <summary>当前 Windows 会话中的《星痕共鸣》游戏进程（Star）是否在运行。</summary>
        bool IsGameRunning();

        /// <summary>当前 Windows 会话中的 WeGame 进程（wegame）是否在运行。</summary>
        bool IsWeGameRunning();

        /// <summary>
        /// 游戏未运行时：如果其他 Windows 会话已有 WeGame，先提示关闭旧实例；
        /// 当前会话 WeGame 已运行则唤醒已有窗口，并同样执行 wegame.exe /StartFor=2001991
        /// 把 WeGame 切到《星痕共鸣》启动页；当前会话 WeGame 未运行则取配置/注册表/运行中进程路径启动。
        /// 游戏本来就在运行、或已成功发起启动/切换返回 true。
        /// </summary>
        bool TryLaunchGame(string? configuredLauncherPath);
    }
}