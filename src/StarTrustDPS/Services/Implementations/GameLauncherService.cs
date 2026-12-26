using System.Diagnostics;
using System.IO;
using StarTrustDPS.Helpers;
using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 同时启动《星痕共鸣》：WeGame 版客户端直接起 Star.exe 缺少登录票据跑不起来，
    /// 这里用 wegame.exe /StartFor=2001991 让 WeGame 跳过商店页、直接停在星痕共鸣启动页。
    /// WeGame 路径优先取用户在启动页选择的路径，为空/失效时从注册表探测。
    /// 启动前先判断 WeGame 是否已在运行：已运行则唤醒已有窗口，未运行才从注册表取路径启动。
    /// </summary>
    public sealed class GameLauncherService : IGameLauncherService
    {
        private readonly ILogService _log;
        private readonly object _gate = new();

        public GameLauncherService(ILogService log)
        {
            _log = log;
        }

        public bool IsGameRunning()
        {
            try
            {
                var processes = Process.GetProcessesByName(GameConstants.GameProcessName);
                foreach (var p in processes) p.Dispose();
                return processes.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        public bool IsWeGameRunning()
        {
            try
            {
                var processes = Process.GetProcessesByName("wegame");
                foreach (var p in processes) p.Dispose();
                return processes.Length > 0;
            }
            catch
            {
                return false;
            }
        }

        public bool TryLaunchGame(string? configuredLauncherPath)
        {
            lock (_gate)
            {
                if (IsGameRunning())
                {
                    _log.LogDebug("[启动器] 《星痕共鸣》已在运行，跳过启动 WeGame。");
                    return true;
                }

                // WeGame 已在运行：像启动器一样直接唤醒已有窗口（最小化到任务栏/隐藏到托盘都恢复显示），不再重复拉起进程
                bool weGameRunning = IsWeGameRunning();
                if (weGameRunning)
                {
                    IntPtr existingTop = IntPtr.Zero;
                    bool found = WeGameWindowLocator.TryFindWeGameWindows(out existingTop, out _)
                        || WeGameWindowLocator.TryFindWeGameTopWindow(out existingTop);
                    if (found && WeGameWindowLocator.RestoreWindowVisibility(existingTop))
                    {
                        _log.LogDebug($"[启动器] 检测到 WeGame 已在运行，已唤醒已有窗口 0x{existingTop.ToInt64():X}（最小化/托盘恢复显示）。");
                        return true;
                    }
                    _log.LogDebug("[启动器] 检测到 WeGame 进程已在运行但未找到可唤醒窗口，尝试通过 /StartFor 唤起已有实例。");
                    // 进程在但窗口找不到（托盘只留进程/窗口被销毁）时，继续走下面的 /StartFor 唤起已有实例
                }

                string? launcherPath = configuredLauncherPath?.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath))
                    launcherPath = RegistryHelper.FindWeGamePath();

                if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath))
                {
                    _log.LogWarning("[启动器] 未找到 WeGame：注册表未探测到 wegame.exe，请到启动页「同时启动星痕共鸣」手动浏览选择。");
                    return false;
                }

                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = launcherPath,
                        Arguments = GameConstants.StartForArgument,
                        UseShellExecute = true
                    });
                    _log.LogDebug(weGameRunning
                        ? $"[启动器] 已通过 /StartFor 唤起已有 WeGame 实例：{launcherPath} {GameConstants.StartForArgument}"
                        : $"[启动器] WeGame 未启动，已从注册表/配置获取路径并启动：{launcherPath} {GameConstants.StartForArgument}");
                    return true;
                }
                catch (Exception ex)
                {
                    _log.LogError($"[启动器] 启动 WeGame 失败：{ex.Message}");
                    return false;
                }
            }
        }
    }
}