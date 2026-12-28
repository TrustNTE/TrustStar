using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace TrustStar.Services.ChildSession
{
    /// <summary>
    /// 把进程放进 RDP 子会话（桌面分身）里启动。
    /// 直接用 CreateProcess 只能落在当前会话，因此借助计划任务程序的 RunEx 指定会话 ID；
    /// 任务创建后立即删除，避免在系统里留下残留项。
    /// </summary>
    internal static class ChildSessionProcessLauncher
    {
        private const int TaskActionExecute = 0;
        private const int TaskCreate = 2;
        private const int TaskLogonInteractiveToken = 3;
        private const int TaskRunLevelHighest = 1;
        private const int TaskRunUseSessionId = 0x4;

        /// <summary>在桌面分身中启动当前程序本体，启动参数带上 --child-session 便于子实例识别自身身份。</summary>
        internal static Task LaunchSelfAsync(uint childSessionId, string? extraArguments = null)
        {
            var startInfo = CreateSelfStartInfo(extraArguments);
            return LaunchElevatedAsync(
                childSessionId,
                startInfo.ExecutablePath,
                startInfo.Arguments,
                startInfo.WorkingDirectory);
        }

        internal static Task LaunchElevatedAsync(uint childSessionId, string executablePath)
        {
            var fullPath = ValidateExecutablePath(executablePath);
            return LaunchElevatedAsync(childSessionId, fullPath, string.Empty, Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory);
        }

        internal static Task LaunchElevatedAsync(uint childSessionId, string executablePath, string arguments)
        {
            var fullPath = ValidateExecutablePath(executablePath);
            return LaunchElevatedAsync(childSessionId, fullPath, arguments, Path.GetDirectoryName(fullPath) ?? AppContext.BaseDirectory);
        }

        private static Task LaunchElevatedAsync(
            uint childSessionId,
            string executablePath,
            string arguments,
            string workingDirectory)
        {
            return Task.Run(() => LaunchWithTemporaryTask(childSessionId, executablePath, arguments, workingDirectory));
        }

        private static ProcessLaunchInfo CreateSelfStartInfo(string? extraArguments = null)
        {
            var currentProcessPath = Environment.ProcessPath
                ?? throw new InvalidOperationException("无法取得 TrustStar 程序路径。");
            var fullProcessPath = Path.GetFullPath(currentProcessPath);
            var instanceArguments = "--child-session";
            if (!string.IsNullOrWhiteSpace(extraArguments))
                instanceArguments += " " + extraArguments.Trim();

            // 通过 dotnet 运行调试时，计划任务也必须用 dotnet 作为入口，否则找不到程序集。
            if (string.Equals(
                    Path.GetFileNameWithoutExtension(fullProcessPath),
                    "dotnet",
                    StringComparison.OrdinalIgnoreCase))
            {
                var entryAssemblyPath = Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrWhiteSpace(entryAssemblyPath))
                    throw new InvalidOperationException("无法取得 TrustStar 入口程序集路径。");

                return new ProcessLaunchInfo(
                    fullProcessPath,
                    $"{QuoteArgument(Path.GetFullPath(entryAssemblyPath))} {instanceArguments}",
                    AppContext.BaseDirectory);
            }

            return new ProcessLaunchInfo(
                ValidateExecutablePath(fullProcessPath),
                instanceArguments,
                AppContext.BaseDirectory);
        }

        private static void LaunchWithTemporaryTask(
            uint childSessionId,
            string executablePath,
            string arguments,
            string workingDirectory)
        {
            var actualChildSessionId = ChildSessionNativeMethods.TryGetChildSessionId();
            if (actualChildSessionId != childSessionId)
            {
                throw new InvalidOperationException(
                    $"目标桌面分身会话已变化。请求会话为 {childSessionId}，当前会话为 "
                    + (actualChildSessionId?.ToString(CultureInfo.InvariantCulture) ?? "无") + "。");
            }

            var schedulerType = Type.GetTypeFromProgID("Schedule.Service")
                ?? throw new InvalidOperationException("当前 Windows 未提供任务计划程序 COM 服务。");
            var taskName = $"TrustStar-ChildSession-Launch-{Guid.NewGuid():N}";
            string accountName;
            using (var currentIdentity = WindowsIdentity.GetCurrent())
            {
                accountName = currentIdentity.Name;
            }

            object? schedulerObject = null;
            object? rootFolderObject = null;
            object? taskDefinitionObject = null;
            object? actionObject = null;
            object? registeredTaskObject = null;
            object? runningTaskObject = null;
            object? registrationInfoObject = null;
            object? settingsObject = null;
            object? principalObject = null;
            object? actionsObject = null;
            var taskRegistered = false;

            try
            {
                schedulerObject = Activator.CreateInstance(schedulerType)
                    ?? throw new InvalidOperationException("无法创建任务计划程序 COM 对象。");
                dynamic scheduler = schedulerObject;
                scheduler.Connect();

                rootFolderObject = scheduler.GetFolder("\\");
                dynamic rootFolder = rootFolderObject;
                taskDefinitionObject = scheduler.NewTask(0);
                dynamic taskDefinition = taskDefinitionObject;

                // 中间属性每次访问都会返回新的 COM RCW；先存成局部对象，退出时统一释放，避免长期运行累积 COM 引用。
                registrationInfoObject = taskDefinition.RegistrationInfo;
                dynamic registrationInfo = registrationInfoObject;
                registrationInfo.Author = "TrustStar";
                registrationInfo.Description =
                    $"临时启动 {Path.GetFileName(executablePath)} 到桌面分身会话 {childSessionId}";

                settingsObject = taskDefinition.Settings;
                dynamic settings = settingsObject;
                settings.Enabled = true;
                settings.Hidden = true;
                settings.AllowDemandStart = true;
                settings.DisallowStartIfOnBatteries = false;
                settings.StopIfGoingOnBatteries = false;
                settings.ExecutionTimeLimit = "PT0S";

                principalObject = taskDefinition.Principal;
                dynamic principal = principalObject;
                principal.UserId = accountName;
                principal.LogonType = TaskLogonInteractiveToken;
                principal.RunLevel = TaskRunLevelHighest;

                actionsObject = taskDefinition.Actions;
                dynamic actions = actionsObject;
                actionObject = actions.Create(TaskActionExecute);
                dynamic action = actionObject;
                action.Path = executablePath;
                action.Arguments = arguments;
                action.WorkingDirectory = workingDirectory;

                registeredTaskObject = rootFolder.RegisterTaskDefinition(
                    taskName,
                    taskDefinition,
                    TaskCreate,
                    accountName,
                    null,
                    TaskLogonInteractiveToken,
                    null);
                taskRegistered = true;

                dynamic registeredTask = registeredTaskObject;
                runningTaskObject = registeredTask.RunEx(
                    null,
                    TaskRunUseSessionId,
                    checked((int)childSessionId),
                    null);

                if (runningTaskObject is null)
                    throw new InvalidOperationException("任务计划程序没有返回运行实例。");
            }
            finally
            {
                if (taskRegistered && rootFolderObject is not null)
                {
                    try
                    {
                        dynamic rootFolder = rootFolderObject;
                        rootFolder.DeleteTask(taskName, 0);
                    }
                    catch (COMException)
                    {
                        // 临时任务启动成功后，清理失败不应中断已经启动的目标程序。
                    }
                }

                ReleaseComObject(runningTaskObject);
                ReleaseComObject(registeredTaskObject);
                ReleaseComObject(actionObject);
                ReleaseComObject(actionsObject);
                ReleaseComObject(principalObject);
                ReleaseComObject(settingsObject);
                ReleaseComObject(registrationInfoObject);
                ReleaseComObject(taskDefinitionObject);
                ReleaseComObject(rootFolderObject);
                ReleaseComObject(schedulerObject);
            }
        }

        private static string ValidateExecutablePath(string executablePath)
        {
            var fullPath = Path.GetFullPath(executablePath);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("要启动的程序不存在。", fullPath);

            if (!string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("当前只允许选择 .exe 程序。", nameof(executablePath));

            return fullPath;
        }

        // 与命令行入口共用同一套 Windows 参数转义，避免路径带空格或引号时参数被拆散。
        private static string QuoteArgument(string argument) => ChildSessionCli.QuoteArgument(argument);

        private static void ReleaseComObject(object? value)
        {
            if (value is not null && Marshal.IsComObject(value))
                Marshal.FinalReleaseComObject(value);
        }

        private sealed record ProcessLaunchInfo(string ExecutablePath, string Arguments, string WorkingDirectory);
    }
}