using System.Diagnostics;
using System.IO;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 开机自启动（移植自 TrustSP）：用 Windows 计划任务在用户登录时静默启动到托盘。
    /// 使用 /RL HIGHEST，避免登录时弹出 UAC。
    /// </summary>
    public class StartupService : IStartupService
    {
        private const string TaskName = "TrustStarDPS_AutoStart";
        private readonly ILogService _logService;

        public StartupService(ILogService logService)
        {
            _logService = logService;
        }

        public bool IsEnabled()
        {
            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "schtasks",
                        Arguments = $"/query /tn \"{TaskName}\"",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                process.Start();
                process.WaitForExit();
                return process.ExitCode == 0;
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Startup] 查询自启状态失败: {ex.Message}");
                return false;
            }
        }

        public bool Enable()
        {
            try
            {
                string exePath = Environment.ProcessPath ?? string.Empty;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    return false;

                // /SC ONLOGON: 登录时触发；/RL HIGHEST: 最高权限运行；--auto: 启动后隐藏主界面、驻留托盘
                string arguments = $"/Create /TN \"{TaskName}\" /TR \"\\\"{exePath}\\\" --auto\" /SC ONLOGON /RL HIGHEST /F";

                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = arguments,
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                process.Start();
                string stdErr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    _logService.LogError($"[Startup] 创建计划任务失败。输出: {stdErr}");
                    return false;
                }
                _logService.Log("[Startup] 自启已开启（模式：--auto 登录静默到托盘）");
                return true;
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Startup] 创建自启异常: {ex.Message}");
                return false;
            }
        }

        public bool Disable()
        {
            try
            {
                using var process = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = $"/Delete /TN \"{TaskName}\" /F",
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    }
                };
                process.Start();
                string stdErr = process.StandardError.ReadToEnd();
                process.WaitForExit();

                // 幂等关闭：任务不存在也视为成功
                if (process.ExitCode != 0
                    && !stdErr.Contains("不存在", StringComparison.OrdinalIgnoreCase)
                    && !stdErr.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
                {
                    _logService.LogError($"[Startup] 删除计划任务失败。输出: {stdErr}");
                    return false;
                }
                _logService.Log("[Startup] 自启已关闭");
                return true;
            }
            catch (Exception ex)
            {
                _logService.LogError($"[Startup] 删除自启异常: {ex.Message}");
                return false;
            }
        }
    }
}