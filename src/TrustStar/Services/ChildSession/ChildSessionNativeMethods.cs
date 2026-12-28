using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace TrustStar.Services.ChildSession;

internal static class ChildSessionNativeMethods
{
    private const int DefaultRdpPort = 3389;
    private const int ErrorFileNotFound = 2;
    private const int ErrorNotFound = 1168;
    private const int ErrorCtxWinStationNotFound = 7022;
    private const int RpcServerUnavailable = 1722;
    private const int RpcCallFailed = 1726;
    private const int RpcCallFailedDne = 1727;
    private const int RpcProtocolError = 1728;
    // TermService 在会话销毁或服务重启期间会短暂撤掉 RPC 端点，此时 WTSLogoffSession 返回 1753。
    private const int EptNotRegistered = 1753;
    private const int WtsWinStationName = 0;
    private const int WtsConnectState = 8;
    private const int WtsReset = 7;
    private const int WtsDown = 8;
    private const int LogoffAttemptCount = 6;
    private const int LogoffRetryDelayMilliseconds = 250;
    private const string RdpTcpRegistryPath =
        @"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp";
    private const string TermServiceParametersRegistryPath =
        @"SYSTEM\CurrentControlSet\Services\TermService\Parameters";
    private const string RdpWrapperLibraryName = "rdpwrap.dll";
    private const uint NoChildSessionId = uint.MaxValue;
    private static readonly IntPtr CurrentServerHandle = IntPtr.Zero;
    private static readonly ConcurrentDictionary<IntPtr, IntPtr> RdpInputWindows = new();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnableChildSessions(
        [MarshalAs(UnmanagedType.Bool)] bool enable);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSIsChildSessionsEnabled(
        [MarshalAs(UnmanagedType.Bool)] out bool enabled);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSGetChildSessionId(out uint sessionId);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSLogoffSession(
        IntPtr serverHandle,
        uint sessionId,
        [MarshalAs(UnmanagedType.Bool)] bool wait);

    [DllImport("wtsapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(
        IntPtr serverHandle,
        uint sessionId,
        int informationClass,
        out IntPtr buffer,
        out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(
        IntPtr parentWindow,
        EnumChildWindowCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(
        IntPtr window,
        StringBuilder text,
        int maximumLength);

    [DllImport("user32.dll")]
    private static extern IntPtr SetFocus(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(IntPtr parentWindow, IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnableWindow(
        IntPtr window,
        [MarshalAs(UnmanagedType.Bool)] bool enabled);

    internal static void EnableChildSessions()
    {
        if (!WTSEnableChildSessions(true))
        {
            throw CreateLastWin32Exception("无法启用 RDP Child Session");
        }
    }

    internal static int GetConfiguredRdpPort()
    {
        try
        {
            using var localMachine = RegistryKey.OpenBaseKey(
                RegistryHive.LocalMachine,
                RegistryView.Registry64);
            using var rdpTcpKey = localMachine.OpenSubKey(RdpTcpRegistryPath);
            var configuredPort = rdpTcpKey?.GetValue("PortNumber");
            return configuredPort is int port and > 0 and <= ushort.MaxValue
                ? port
                : DefaultRdpPort;
        }
        catch (Exception exception) when (exception is SecurityException
                                              or UnauthorizedAccessException
                                              or IOException)
        {
            return DefaultRdpPort;
        }
    }

    internal static bool IsRdpWrapperEnabled()
    {
        try
        {
            using var localMachine = RegistryKey.OpenBaseKey(
                RegistryHive.LocalMachine,
                RegistryView.Registry64);
            using var termServiceParametersKey =
                localMachine.OpenSubKey(TermServiceParametersRegistryPath);
            var serviceLibraryPath =
                termServiceParametersKey?.GetValue("ServiceDll") as string;
            return serviceLibraryPath?.Contains(
                RdpWrapperLibraryName,
                StringComparison.OrdinalIgnoreCase) == true;
        }
        catch (Exception exception) when (exception is SecurityException
                                              or UnauthorizedAccessException
                                              or IOException)
        {
            return false;
        }
    }

    internal static bool IsChildSessionsEnabled()
    {
        if (!WTSIsChildSessionsEnabled(out var enabled))
        {
            throw CreateLastWin32Exception("无法读取 RDP Child Session 状态");
        }

        return enabled;
    }

    internal static uint? TryGetChildSessionId()
    {
        if (!WTSGetChildSessionId(out var sessionId) || sessionId == NoChildSessionId)
            return null;

        // WTSGetChildSessionId 在子会话注销后仍可能一直返回已经消失的旧会话 ID，
        // 如果不校验会话是否真的存在，卡片会永远显示“停止中/运行中”且无法再次启动。
        return IsSessionExisting(sessionId) ? sessionId : null;
    }

    private static bool IsSessionExisting(uint sessionId)
    {
        if (!WTSQuerySessionInformation(
                CurrentServerHandle,
                sessionId,
                WtsWinStationName,
                out var buffer,
                out _))
        {
            return false;
        }

        if (buffer != IntPtr.Zero)
            WTSFreeMemory(buffer);

        // 会话进入 Reset/Down 说明正在销毁或已经结束；如果还把它当作活跃会话，
        // 关闭流程会反复对一个正在消失的会话发注销请求，更容易触发 TermService 的 RPC 错误。
        if (TryQuerySessionConnectState(sessionId, out var connectState)
            && connectState is WtsReset or WtsDown)
        {
            return false;
        }

        return true;
    }

    private static bool TryQuerySessionConnectState(uint sessionId, out int connectState)
    {
        connectState = -1;
        if (!WTSQuerySessionInformation(
                CurrentServerHandle,
                sessionId,
                WtsConnectState,
                out var buffer,
                out var bytesReturned)
            || buffer == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (bytesReturned < sizeof(int))
                return false;

            connectState = Marshal.ReadInt32(buffer);
            return true;
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    internal static uint? TerminateChildSession()
    {
        return TerminateChildSession(expectedSessionId: null, wait: true);
    }

    internal static uint? TerminateChildSession(bool wait)
    {
        return TerminateChildSession(expectedSessionId: null, wait: wait);
    }

    /// <summary>
    /// 仅当当前 Child Session 与预期标识一致时注销会话，避免旧界面操作误伤新会话。
    /// </summary>
    /// <param name="expectedSessionId">用户请求关闭的 Child Session 标识。</param>
    internal static uint? TerminateChildSession(uint expectedSessionId)
    {
        return TerminateChildSession(expectedSessionId, wait: true);
    }

    internal static uint? TerminateChildSession(uint expectedSessionId, bool wait)
    {
        return TerminateChildSession((uint?)expectedSessionId, wait);
    }

    /// <summary>
    /// 查询并注销当前 Child Session，可选校验预期会话标识。
    /// </summary>
    /// <param name="expectedSessionId">需要匹配的会话标识；为空时注销当前 Child Session。</param>
    /// <param name="wait">是否等待注销操作完成。</param>
    private static uint? TerminateChildSession(uint? expectedSessionId, bool wait)
    {
        var currentSessionId = TryGetChildSessionId();
        if (currentSessionId is null)
            return null;

        var childSessionId = currentSessionId.Value;
        if (expectedSessionId is { } expectedId && childSessionId != expectedId)
        {
            throw new InvalidOperationException(
                $"桌面分身会话已从 {expectedId} 变更为 {childSessionId}，已取消注销操作。");
        }

        var loggedOff = false;
        var lastError = 0;
        var attemptCount = wait ? LogoffAttemptCount : 2;

        // 先发非阻塞注销请求：阻塞等待期间 TermService 销毁会话会撤掉自己的 RPC 端点，
        // 系统已经完成注销却仍返回 1753，旧逻辑会把这种正常收尾误报成注销异常。
        for (var attempt = 0; attempt < attemptCount; attempt++)
        {
            if (TryRequestLogoff(childSessionId, out lastError))
            {
                loggedOff = true;
                break;
            }

            // 会话可能在查询后、注销前已经自行退出；按已注销处理，避免残留归属记录卡住界面。
            if (IsSessionGoneError(lastError))
            {
                loggedOff = true;
                break;
            }

            if (!IsTransientLogoffError(lastError))
                break;

            // TermService 重启 RPC 端点通常只需几百毫秒，留出重试窗口比直接把异常甩给界面更稳。
            Thread.Sleep(LogoffRetryDelayMilliseconds);
        }

        if (!loggedOff)
        {
            if (IsTransientLogoffError(lastError))
            {
                // 1753 等 RPC 错误只表示注销调用时端点暂时不可达，会话可能已经进入系统异步注销流程；
                // 这里不再强杀会话内进程（强杀会破坏子会话状态，导致下一次 RDP 连接报“管理员结束了会话”），
                // 也不把异常抛给界面，由系统完成剩余清理并在下次启动时重新校验会话状态。
                TryRequestLogoff(childSessionId, out _);
            }
            else
            {
                throw new Win32Exception(
                    lastError,
                    $"无法注销 Child Session {childSessionId}（Win32 错误 {lastError}）");
            }
        }

        if (wait)
        {
            // 用轮询替代 WTSLogoffSession 的阻塞等待，超时后也不再无限卡住关闭流程。
            if (!WaitForSessionToExit(childSessionId, TimeSpan.FromSeconds(5)))
                TryRequestLogoff(childSessionId, out _);
        }

        return childSessionId;
    }

    private static bool TryRequestLogoff(uint sessionId, out int error)
    {
        if (WTSLogoffSession(CurrentServerHandle, sessionId, false))
        {
            error = 0;
            return true;
        }

        error = Marshal.GetLastPInvokeError();
        return false;
    }

    private static bool IsSessionGoneError(int error)
    {
        // 1168/2 是会话已不存在；7022 是 ERROR_CTX_WINSTATION_NOT_FOUND，同样表示无需再注销。
        return error is ErrorNotFound or ErrorFileNotFound or ErrorCtxWinStationNotFound;
    }

    private static bool IsTransientLogoffError(int error)
    {
        // 这些错误都说明调用时 TermService 的 RPC 端点暂时不可达或正在切换，
        // 注销请求可能已经生效，需要重试并做最终状态确认，而不是直接抛异常。
        return error is EptNotRegistered
            or RpcServerUnavailable
            or RpcCallFailed
            or RpcCallFailedDne
            or RpcProtocolError;
    }

    private static bool WaitForSessionToExit(uint sessionId, TimeSpan timeout)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            if (!IsSessionExisting(sessionId))
                return true;

            if (Environment.TickCount64 >= deadline)
                return false;

            Thread.Sleep(100);
        }
    }

    internal static bool TryFocusRdpInputWindow(IntPtr rdpHostWindow)
    {
        var inputWindow = FindRdpInputWindow(rdpHostWindow);
        if (inputWindow == IntPtr.Zero)
        {
            return false;
        }

        _ = SetFocus(inputWindow);
        return GetFocus() == inputWindow;
    }

    internal static bool IsRdpInputWindowFocused(IntPtr rdpHostWindow)
    {
        var inputWindow = FindRdpInputWindow(rdpHostWindow);
        return inputWindow != IntPtr.Zero && GetFocus() == inputWindow;
    }

    /// <summary>
    /// 禁用或恢复 RDP 的输入窗口。禁用后本机鼠标与键盘都不会进入桌面分身，
    /// 画面渲染不受影响。输入窗口尚未创建时不做任何处理。
    /// </summary>
    internal static void SetRdpInputWindowEnabled(IntPtr rdpHostWindow, bool enabled)
    {
        var inputWindow = FindRdpInputWindow(rdpHostWindow);
        if (inputWindow != IntPtr.Zero)
        {
            _ = EnableWindow(inputWindow, enabled);
        }
    }

    internal static void ClearRdpInputWindowCache(IntPtr rdpHostWindow)
    {
        RdpInputWindows.TryRemove(rdpHostWindow, out _);
    }

    private static IntPtr FindRdpInputWindow(IntPtr rdpHostWindow)
    {
        if (rdpHostWindow == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        if (RdpInputWindows.TryGetValue(rdpHostWindow, out var cachedInputWindow))
        {
            if (IsWindow(cachedInputWindow) && IsChild(rdpHostWindow, cachedInputWindow))
            {
                return cachedInputWindow;
            }

            RdpInputWindows.TryRemove(rdpHostWindow, out _);
        }

        var inputWindow = IntPtr.Zero;
        EnumChildWindowCallback callback = (window, _) =>
        {
            const int windowTextCapacity = 256;
            var windowText = new StringBuilder(windowTextCapacity);
            _ = GetWindowText(window, windowText, windowText.Capacity);
            if (!string.Equals(
                    windowText.ToString(),
                    "Input Capture Window",
                    StringComparison.Ordinal))
            {
                return true;
            }

            inputWindow = window;
            return false;
        };

        _ = EnumChildWindows(rdpHostWindow, callback, IntPtr.Zero);
        if (inputWindow != IntPtr.Zero)
        {
            RdpInputWindows[rdpHostWindow] = inputWindow;
        }
        return inputWindow;
    }

    private static Win32Exception CreateLastWin32Exception(string operation)
    {
        var error = Marshal.GetLastPInvokeError();
        return new Win32Exception(error, $"{operation}（Win32 错误 {error}）");
    }

    private delegate bool EnumChildWindowCallback(IntPtr window, IntPtr parameter);
}
