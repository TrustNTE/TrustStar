using System.Diagnostics;
using System.IO;
using TrustStar.Helpers;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 同时启动《星痕共鸣》：WeGame 版客户端直接起 Star.exe 缺少登录票据跑不起来，
    /// 这里用 wegame.exe /StartFor=2001991 让 WeGame 跳过商店页、直接停在星痕共鸣启动页。
    /// WeGame 路径优先取用户在启动页选择的路径，为空/失效时从注册表或运行中进程探测。
    /// 启动前先判断 WeGame 是否已在运行：已运行则先唤醒已有窗口，再同样发送 /StartFor=2001991 切换到星痕共鸣启动页；
    /// 未运行才从注册表/配置取路径启动。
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
                    _log.LogInfo("[启动器] 《星痕共鸣》已在运行，跳过启动 WeGame。");
                    return true;
                }

                // WeGame 已在运行（可能在托盘/任务栏/别的页面）：先唤醒已有窗口，再发送 /StartFor=2001991
                // 让 WeGame 切换到《星痕共鸣》启动页，不能只唤醒就返回，否则可能停留在别的页面导致误点或黑屏。
                bool weGameRunning = IsWeGameRunning();
                bool wokeExisting = false;
                if (weGameRunning)
                {
                    if (WeGameWindowLocator.TryWakeWeGame(out IntPtr existingTop, out _, out bool wasVisible))
                    {
                        wokeExisting = true;
                        _log.LogInfo("[启动器] 已唤醒 WeGame 已有窗口");
                        _log.LogDebug($"[启动器] 唤醒详情：窗口=0x{existingTop.ToInt64():X}，原已显示={wasVisible}");
                    }
                    else
                    {
                        _log.LogDebug("[启动器] 检测到 WeGame 进程已在运行但未找到窗口，将通过 /StartFor 唤起已有实例并切换到星痕共鸣启动页。");
                    }
                }

                string? launcherPath = configuredLauncherPath?.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath))
                    launcherPath = RegistryHelper.FindWeGamePath();
                if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath))
                    launcherPath = TryGetRunningWeGamePath();

                if (string.IsNullOrWhiteSpace(launcherPath) || !File.Exists(launcherPath))
                {
                    if (weGameRunning && wokeExisting)
                    {
                        _log.LogWarning("[启动器] 未找到 wegame.exe 路径，仅唤醒已有 WeGame 窗口；如未进入星痕共鸣启动页请手动切换。");
                        return true;
                    }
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
                    _log.LogInfo(weGameRunning
                        ? "[启动器] WeGame 已在运行：已通过 /StartFor 将已有实例切换到《星痕共鸣》启动页"
                        : "[启动器] WeGame 未启动，已从注册表/配置获取路径并启动");
                    _log.LogDebug($"[启动器] WeGame 启动详情：{launcherPath} {GameConstants.StartForArgument}");
                    return true;
                }
                catch (Exception ex)
                {
                    if (weGameRunning && wokeExisting)
                    {
                        _log.LogWarning($"[启动器] 发送 /StartFor 失败（{ex.Message}），保留已唤醒的 WeGame 窗口继续等待启动页。");
                        return true;
                    }
                    _log.LogError($"[启动器] 启动 WeGame 失败：{ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>WeGame 进程已运行但配置/注册表路径失效时，从运行中的进程取出 wegame.exe 路径。</summary>
        private static string? TryGetRunningWeGamePath()
        {
            try
            {
                foreach (var process in Process.GetProcessesByName("wegame"))
                {
                    using (process)
                    {
                        try
                        {
                            string? path = process.MainModule?.FileName;
                            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return path;
                        }
                        catch
                        {
                            // 进程权限不足时忽略，继续尝试下一个
                        }
                    }
                }
            }
            catch
            {
                // 枚举进程失败时返回空，由上层给出提示
            }
            return null;
        }
    }
}