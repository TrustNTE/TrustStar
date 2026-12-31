using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using TrustStar.Helpers;
using TrustStar.Helpers.Presentation;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.ChildSession
{
    internal enum WeGameSessionLaunchGuardResult
    {
        Ready,
        Cancelled,
        CleanupFailed
    }

    /// <summary>
    /// 同一个 Windows 用户下，WeGame 的浏览器缓存不能跨会话同时使用。
    /// 主桌面和桌面分身同时运行 WeGame 会导致浏览器缓存被占用、界面黑屏或报错；
    /// 这里统一做按 Windows 会话过滤的进程检测、跨会话冲突提示和旧实例关闭。
    /// </summary>
    internal static class WeGameSessionGuard
    {
        private const string WeGameProcessName = "wegame";
        private const string WeGameEnvironmentProcessName = "wegame_env";
        private const string WeGameBrowserProcessName = "browser";
        private const int OtherSessionExitTimeoutMs = 10000;
        private const int ExitPollIntervalMs = 200;

        internal static int GetCurrentSessionId()
        {
            using var process = Process.GetCurrentProcess();
            return process.SessionId;
        }

        internal static bool IsGameRunningInCurrentSession() =>
            HasProcessInSession(GameConstants.GameProcessName, GetCurrentSessionId());

        internal static bool IsWeGameRunningInCurrentSession() =>
            HasProcessInSession(WeGameProcessName, GetCurrentSessionId());

        /// <summary>优先返回当前会话中的 WeGame 路径，找不到时再回退到其他会话中的运行中进程路径。</summary>
        internal static string? TryGetRunningWeGamePath()
        {
            var currentSessionId = GetCurrentSessionId();
            string? fallback = null;

            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(WeGameProcessName);
            }
            catch
            {
                return null;
            }

            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        string? path = process.MainModule?.FileName;
                        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                        if (process.SessionId == currentSessionId) return path;
                        fallback ??= path;
                    }
                    catch
                    {
                        // 进程权限不足或已退出时忽略，继续尝试下一个。
                    }
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }

            return fallback;
        }

        /// <summary>
        /// 在目标会话启动 WeGame 前调用：如果其他 Windows 会话已有 WeGame，先提示用户关闭，
        /// 关闭完成后等待相关进程真正退出，避免共享浏览器缓存仍被占用。
        /// </summary>
        internal static WeGameSessionLaunchGuardResult EnsureCanLaunch(
            int targetSessionId,
            string? weGamePath,
            string logPrefix,
            ILogService logger)
        {
            List<WeGameProcessSnapshot> otherSessionProcesses;
            try
            {
                otherSessionProcesses = FindOtherSessionWeGameProcesses(targetSessionId, weGamePath);
            }
            catch (Exception exception)
            {
                logger.LogWarning($"{logPrefix} 检测其他桌面的 WeGame 进程失败：{exception.GetBaseException().Message}");
                return WeGameSessionLaunchGuardResult.CleanupFailed;
            }

            if (otherSessionProcesses.Count == 0)
                return WeGameSessionLaunchGuardResult.Ready;

            logger.LogDebug(
                $"{logPrefix} 检测到其他 Windows 会话正在运行 WeGame：目标会话={targetSessionId}，"
                + $"进程={DescribeProcesses(otherSessionProcesses)}");

            if (!ConfirmCloseOtherSessionWeGame())
            {
                logger.LogWarning($"{logPrefix} 另一个桌面正在运行 WeGame，已取消启动。");
                return WeGameSessionLaunchGuardResult.Cancelled;
            }

            KillProcessSnapshots(otherSessionProcesses, logPrefix, logger);
            if (!WaitForOtherSessionWeGameExit(targetSessionId, weGamePath, logPrefix, logger))
            {
                logger.LogWarning(
                    $"{logPrefix} 关闭其他桌面的 WeGame 超时，WeGame 相关进程仍未全部退出，已中止启动。");
                return WeGameSessionLaunchGuardResult.CleanupFailed;
            }

            logger.LogDebug($"{logPrefix} 其他桌面的 WeGame 已关闭，继续在当前桌面启动。");
            return WeGameSessionLaunchGuardResult.Ready;
        }

        private static bool HasProcessInSession(string processName, int sessionId)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(processName);
            }
            catch
            {
                return false;
            }

            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (process.SessionId == sessionId) return true;
                    }
                    catch
                    {
                        // 进程可能刚好退出，忽略后继续检查。
                    }
                }
            }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }

            return false;
        }

        private static List<WeGameProcessSnapshot> FindOtherSessionWeGameProcesses(
            int targetSessionId,
            string? weGamePath)
        {
            var candidates = EnumerateCandidateProcesses();
            var weGameRoot = ResolveWeGameRoot(weGamePath, candidates);
            var result = new List<WeGameProcessSnapshot>();
            foreach (var candidate in candidates)
            {
                if (candidate.SessionId == targetSessionId) continue;
                if (IsWeGameRelatedProcess(candidate, weGameRoot))
                    result.Add(candidate);
            }
            return result;
        }

        private static List<WeGameProcessSnapshot> EnumerateCandidateProcesses()
        {
            var snapshots = new List<WeGameProcessSnapshot>();
            var processNames = new[]
            {
                WeGameProcessName,
                WeGameEnvironmentProcessName,
                WeGameBrowserProcessName
            };

            foreach (var processName in processNames)
            {
                Process[] processes;
                try
                {
                    processes = Process.GetProcessesByName(processName);
                }
                catch
                {
                    continue;
                }

                try
                {
                    foreach (var process in processes)
                    {
                        try
                        {
                            snapshots.Add(new WeGameProcessSnapshot(
                                process.Id,
                                process.SessionId,
                                processName,
                                TryGetExecutablePath(process)));
                        }
                        catch
                        {
                            // 进程可能刚好退出，忽略。
                        }
                    }
                }
                finally
                {
                    foreach (var process in processes) process.Dispose();
                }
            }

            return snapshots;
        }

        private static string? TryGetExecutablePath(Process process)
        {
            try
            {
                return process.MainModule?.FileName;
            }
            catch
            {
                return null;
            }
        }

        private static string? ResolveWeGameRoot(
            string? weGamePath,
            IReadOnlyList<WeGameProcessSnapshot> candidates)
        {
            string? registryPath = null;
            try
            {
                registryPath = RegistryHelper.FindWeGamePath();
            }
            catch
            {
                // 注册表读取失败时继续使用传入路径或运行中进程路径。
            }

            string? runningPath = null;
            foreach (var candidate in candidates)
            {
                if (!candidate.ProcessName.Equals(WeGameProcessName, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrWhiteSpace(candidate.ExecutablePath)) continue;
                runningPath = candidate.ExecutablePath;
                break;
            }

            foreach (var candidatePath in new[] { weGamePath, registryPath, runningPath })
            {
                if (string.IsNullOrWhiteSpace(candidatePath)) continue;
                try
                {
                    var fullPath = Path.GetFullPath(candidatePath.Trim().Trim('"'));
                    if (!File.Exists(fullPath)) continue;
                    return Path.GetDirectoryName(fullPath)?
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }
                catch
                {
                    // 路径无效时尝试下一个候选。
                }
            }

            return null;
        }

        private static bool IsWeGameRelatedProcess(WeGameProcessSnapshot snapshot, string? weGameRoot)
        {
            if (snapshot.ProcessName.Equals(WeGameProcessName, StringComparison.OrdinalIgnoreCase))
                return true;

            if (string.IsNullOrWhiteSpace(weGameRoot) || string.IsNullOrWhiteSpace(snapshot.ExecutablePath))
                return false;

            try
            {
                var fullPath = Path.GetFullPath(snapshot.ExecutablePath);
                return fullPath.StartsWith(weGameRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool ConfirmCloseOtherSessionWeGame()
        {
            var application = Application.Current;
            if (application is null) return false;

            return application.Dispatcher.Invoke(() =>
            {
                var owner = application.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive && window.IsLoaded)
                            ?? application.MainWindow;
                return UiMessageBox.Confirm(
                    "WeGame 正在另一个桌面运行",
                    "主桌面或桌面分身中正在运行 WeGame，同一个用户不能同时运行两个 WeGame，否则窗口会黑屏或无法加载。\n\n"
                    + "是否关闭另一个桌面的 WeGame 并在当前桌面启动？只会关闭 WeGame 及其浏览器进程，不会结束《星痕共鸣》游戏进程。",
                    "关闭并继续",
                    "取消",
                    owner);
            });
        }

        private static void KillProcessSnapshots(
            IReadOnlyList<WeGameProcessSnapshot> snapshots,
            string logPrefix,
            ILogService logger)
        {
            foreach (var snapshot in snapshots)
            {
                try
                {
                    using var process = Process.GetProcessById(snapshot.ProcessId);
                    if (process.SessionId != snapshot.SessionId) continue;
                    if (!process.ProcessName.Equals(snapshot.ProcessName, StringComparison.OrdinalIgnoreCase)) continue;

                    process.Kill(entireProcessTree: false);
                    logger.LogDebug(
                        $"{logPrefix} 已结束其他会话的 WeGame 相关进程：{snapshot.ProcessName}"
                        + $"（PID {snapshot.ProcessId}，会话 {snapshot.SessionId}）");
                }
                catch (Exception exception) when (
                    exception is ArgumentException
                    or InvalidOperationException
                    or Win32Exception)
                {
                    logger.LogDebug(
                        $"{logPrefix} 结束其他会话的 WeGame 相关进程失败：{snapshot.ProcessName}"
                        + $"（PID {snapshot.ProcessId}）：{exception.GetBaseException().Message}");
                }
                catch (Exception exception)
                {
                    logger.LogDebug(
                        $"{logPrefix} 结束其他会话的 WeGame 相关进程异常：{snapshot.ProcessName}"
                        + $"（PID {snapshot.ProcessId}）：{exception.GetBaseException().Message}");
                }
            }
        }

        private static bool WaitForOtherSessionWeGameExit(
            int targetSessionId,
            string? weGamePath,
            string logPrefix,
            ILogService logger)
        {
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < OtherSessionExitTimeoutMs)
            {
                var remaining = FindOtherSessionWeGameProcesses(targetSessionId, weGamePath);
                if (remaining.Count == 0) return true;

                KillProcessSnapshots(remaining, logPrefix, logger);
                Thread.Sleep(ExitPollIntervalMs);
            }

            return FindOtherSessionWeGameProcesses(targetSessionId, weGamePath).Count == 0;
        }

        private static string DescribeProcesses(IReadOnlyList<WeGameProcessSnapshot> processes) =>
            string.Join(", ", processes.Select(p => $"{p.ProcessName}({p.ProcessId})@session{p.SessionId}"));

        private sealed record WeGameProcessSnapshot(
            int ProcessId,
            int SessionId,
            string ProcessName,
            string? ExecutablePath);
    }
}