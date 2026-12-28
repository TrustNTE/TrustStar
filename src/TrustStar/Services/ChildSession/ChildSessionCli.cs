using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.ChildSession;

/// <summary>
/// 命令行入口：允许快捷方式或计划任务通过 `TrustStar.exe startChildSession` 直接拉起桌面分身，
/// 已运行的主实例通过命名管道接收请求，避免再次启动一个完整的主界面。
/// </summary>
internal static class ChildSessionCli
{
    private const string StartCommand = "startChildSession";
    private const string CloseOnCompleteFlag = "--close-on-complete";
    private const string ShowFlag = "--show";
    private const char ArgumentSeparator = '\u001F';

    private static string PipeName
    {
        get
        {
            var sid = WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
            return $"TrustStar.ChildSessionCli.{sid}";
        }
    }

    /// <summary>若命令行包含 startChildSession，返回该标记之后的所有参数；否则返回 null。</summary>
    public static string[]? TryExtractStartChildSessionArguments(string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (IsStartCommand(args[index]))
                return args.Skip(index + 1).ToArray();
        }

        return null;
    }

    public static bool TryForwardToRunningInstance(string[] cliArguments)
    {
        try
        {
            using var client = new NamedPipeClientStream(
                ".",
                PipeName,
                PipeDirection.InOut,
                PipeOptions.None);
            client.Connect(3000);

            var payload = string.Join(
                ArgumentSeparator,
                new[] { StartCommand }.Concat(cliArguments));
            using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true)
            {
                AutoFlush = true
            };
            using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, leaveOpen: true);
            writer.WriteLine(payload);
            var responseTask = reader.ReadLineAsync();
            return responseTask.Wait(1500)
                   && string.Equals(responseTask.Result, "OK", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    public static void StartPipeServer(CancellationToken cancellationToken)
    {
        _ = Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.InOut,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync(cancellationToken);
                    using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
                    using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true)
                    {
                        AutoFlush = true
                    };

                    // 单个管道实例只能服务一个客户端；若客户端连上后不写数据，没有超时会永久占住实例导致后续命令全部超时。
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    readCts.CancelAfter(TimeSpan.FromSeconds(3));
                    string? line;
                    try
                    {
                        line = await reader.ReadLineAsync(readCts.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var parts = line.Split(ArgumentSeparator);
                    if (parts.Length == 0 || !IsStartCommand(parts[0]))
                    {
                        await writer.WriteLineAsync("ERR");
                        continue;
                    }

                    var cliArguments = parts.Skip(1).ToArray();
                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    {
                        await writer.WriteLineAsync("ERR");
                        continue;
                    }

                    await writer.WriteLineAsync("OK");
                    _ = dispatcher.BeginInvoke(
                        new Action(() => _ = RunStartChildSessionAsync(cliArguments)));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    try
                    {
                        await Task.Delay(500, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }, cancellationToken);
    }

    public static async Task RunStartChildSessionAsync(string[] cliArguments)
    {
        IChildSessionService? service = null;
        ILogService? logger = null;

        var showWindow = false;
        var closeOnComplete = false;
        var forwardedArguments = new List<string>();
        foreach (var argument in cliArguments)
        {
            if (string.Equals(argument, ShowFlag, StringComparison.OrdinalIgnoreCase))
                showWindow = true;
            else if (string.Equals(argument, CloseOnCompleteFlag, StringComparison.OrdinalIgnoreCase))
                closeOnComplete = true;
            else
                forwardedArguments.Add(argument);
        }

        try
        {
            // 退出或服务容器已释放时 GetRequiredService 会抛异常；放进 try 内避免 fire-and-forget 任务吞掉异常。
            service = App.Services.GetRequiredService<IChildSessionService>();
            logger = App.Services.GetRequiredService<ILogService>();
            service.AutoLogoffWhenChildTrustStarExits = closeOnComplete;
            service.ExtraChildSessionArguments = forwardedArguments.Count == 0
                ? null
                : string.Join(" ", forwardedArguments.Select(QuoteArgument));

            logger.LogInfo("[桌面分身] 已通过命令行启动桌面分身");
            logger.LogDebug(
                $"[桌面分身] 命令行启动详情：显示窗口={showWindow}，子实例退出后自动注销={closeOnComplete}"
                + (service.ExtraChildSessionArguments is null
                    ? string.Empty
                    : $"，转发给子实例的参数：{service.ExtraChildSessionArguments}"));

            var startTask = service.StartAsync();
            // StartAsync 会同步发起 RDP 连接并创建窗口；命令行未指定 --show 时立刻隐藏，等连接完成即可。
            if (!showWindow)
                service.HideWindow();
            await startTask;
            if (showWindow)
                service.ShowWindow();
        }
        catch (Exception exception)
        {
            logger?.LogError($"[桌面分身] 命令行启动桌面分身失败：{exception.GetBaseException().Message}");
            if (service is not null)
            {
                service.ExtraChildSessionArguments = null;
                service.AutoLogoffWhenChildTrustStarExits = false;
            }
            try
            {
                Application.Current?.Dispatcher.Invoke(() =>
                    Helpers.Presentation.UiMessageBox.Error(
                        "TrustStar 桌面分身",
                        $"命令行启动桌面分身失败：{exception.GetBaseException().Message}"));
            }
            catch
            {
                // 命令行可能运行在无界面环境，弹框失败不影响日志记录。
            }
        }
    }

    private static bool IsStartCommand(string argument) =>
        string.Equals(argument, StartCommand, StringComparison.OrdinalIgnoreCase)
        || string.Equals(argument, "--" + StartCommand, StringComparison.OrdinalIgnoreCase)
        || string.Equals(argument, "-" + StartCommand, StringComparison.OrdinalIgnoreCase);

    internal static string QuoteArgument(string argument)
    {
        if (argument.Length > 0 && argument.All(ch => !char.IsWhiteSpace(ch) && ch != '"'))
            return argument;

        var builder = new StringBuilder();
        builder.Append('"');
        var backslashes = 0;
        foreach (var ch in argument)
        {
            if (ch == '\\')
            {
                backslashes++;
                continue;
            }

            if (ch == '"')
            {
                builder.Append('\\', backslashes * 2 + 1);
                builder.Append('"');
                backslashes = 0;
                continue;
            }

            builder.Append('\\', backslashes);
            backslashes = 0;
            builder.Append(ch);
        }

        builder.Append('\\', backslashes * 2);
        builder.Append('"');
        return builder.ToString();
    }
}