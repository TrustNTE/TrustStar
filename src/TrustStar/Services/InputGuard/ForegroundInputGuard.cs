using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using TrustStar.Helpers.Input;
using TrustStar.Models;
using TrustStar.Services.Capture;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.InputGuard
{
    /// <summary>
    /// 游戏窗口前台保护实现：所有按键/点击统一走这里。
    /// 窗口已在前台直接放行；不在前台时按设置页策略「暂停等待」或「临时置顶」处理。
    /// 临时置顶使用租约：动作结束（Dispose）只取消自己加的置顶，不归还/切换焦点，
    /// 避免每次动作都在游戏与原窗口之间来回切前台导致闪烁和点击失效。
    /// 等待超时、取消、置顶激活失败、坐标越界或目标不是游戏窗口时一律不执行（fail-closed），
    /// 返回 false 让调用方跳过本次动作。
    /// </summary>
    public sealed class ForegroundInputGuard : IForegroundInputGuard
    {
        private const int DefaultWaitTimeoutMs = 30_000;
        private const int WaitPollIntervalMs = 60;
        private const int ActivateRetryCount = 15;
        private const int ActivateRetryDelayMs = 20;
        private const int KeyHoldMs = 25;
        private const int DefaultClickHoldMs = 20;
        private const int MinClickHoldMs = 5;
        private const int MaxClickHoldMs = 500;
        private const int CursorSettleMs = 35;
        private const int CursorMoveAttempts = 2;
        // 松开左键后光标需在目标位置停留一段时间再移回：游戏按帧轮询光标位置判定点击，
        // 立刻把光标移走会让这一帧读到的位置已经离开目标，表现为点击静默失效。
        private const int ClickPostSettleMs = 150;
        private const long ForceFailureWarnIntervalMs = 5_000;

        private readonly IConfigService _config;
        private readonly ILogService _log;
        private long _lastForceFailureWarnMs;
        private long _lastInputFaultBlockedWarnMs;
        // 抬起注入失败后置位：可能遗留鼠标按下状态，必须禁止后续自动点击直到用户处理
        private volatile bool _mouseOutputFaulted;

        public ForegroundInputGuard(IConfigService config, ILogService log)
        {
            _config = config;
            _log = log;
        }

        public ForegroundInputStrategy CurrentStrategy =>
            string.Equals(_config.Current.RealtimeNotForegroundAction, AppConfig.RealtimeNotForegroundActivate, StringComparison.Ordinal)
                ? ForegroundInputStrategy.ForceTopMost
                : ForegroundInputStrategy.WaitForForeground;

        public bool IsForeground(IntPtr hwnd) => hwnd != IntPtr.Zero && GameWindowFinder.IsForeground(hwnd);

        public bool IsInputFaulted => _mouseOutputFaulted;

        public bool TryReleaseMouseButton(string button) => ReleaseMouseButtonGuaranteed(button, out _);

        public ForegroundInputLease? Acquire(IntPtr hwnd, CancellationToken ct = default, TimeSpan? waitTimeout = null)
        {
            if (hwnd == IntPtr.Zero || !GameWindowFinder.IsWindowAlive(hwnd))
            {
                _log.LogDebug("[前台保护] 目标窗口无效或已关闭，本次不执行输入");
                return null;
            }

            if (IsForeground(hwnd))
                return new ForegroundInputLease(hwnd, addedTempTopMost: false, release: null);

            return CurrentStrategy == ForegroundInputStrategy.ForceTopMost
                ? AcquireByForceTopMost(hwnd)
                : AcquireByWaiting(hwnd, ct, waitTimeout);
        }

        public bool TryPressKey(IntPtr hwnd, ushort virtualKey, CancellationToken ct = default)
        {
            if (virtualKey == 0) return false;
            if (!ValidateGameWindow(hwnd, "按键")) return false;

            using ForegroundInputLease? lease = Acquire(hwnd, ct);
            if (lease == null) return false;

            if (!IsForeground(hwnd))
            {
                _log.LogDebug("[前台保护] 执行按键前游戏窗口已不在前台，本次按键跳过");
                return false;
            }

            Win32Input.KeyDown(virtualKey);
            Thread.Sleep(KeyHoldMs);
            Win32Input.KeyUp(virtualKey);

            _log.LogDebug($"[前台保护] 按键 0x{virtualKey:X2} 已执行（策略={DescribeStrategy(CurrentStrategy)}，临时置顶={lease.AddedTempTopMost}）");
            return true;
        }

        public bool TryHoldKeys(ForegroundInputLease lease, IReadOnlyList<ushort> virtualKeys, int holdMs, CancellationToken ct = default)
        {
            if (lease == null || lease.IsDisposed) return false;
            if (virtualKeys == null || virtualKeys.Count == 0) return false;
            IntPtr hwnd = lease.Hwnd;
            if (!ValidateGameWindow(hwnd, "按住按键")) return false;

            var keys = new List<ushort>(virtualKeys.Count);
            for (int i = 0; i < virtualKeys.Count; i++)
            {
                ushort vk = virtualKeys[i];
                if (vk != 0 && !keys.Contains(vk)) keys.Add(vk);
            }
            if (keys.Count == 0) return false;
            if (ct.IsCancellationRequested)
            {
                _log.LogDebug("[前台保护] 按住按键前已取消，本次不执行输入");
                return false;
            }
            if (!IsForeground(hwnd))
            {
                _log.LogDebug("[前台保护] 按住按键前游戏窗口已不在前台，本次按键跳过");
                return false;
            }

            int waitMs = Math.Max(1, holdMs);
            int pressed = 0;
            try
            {
                for (int i = 0; i < keys.Count; i++)
                {
                    Win32Input.KeyDown(keys[i]);
                    pressed = i + 1;
                }
                if (ct.CanBeCanceled) ct.WaitHandle.WaitOne(waitMs);
                else Thread.Sleep(waitMs);
            }
            finally
            {
                // 无论保持期间是否被取消/异常，已经按下的键都要按相反顺序抬起，避免方向键卡住
                for (int i = pressed - 1; i >= 0; i--)
                {
                    try { Win32Input.KeyUp(keys[i]); } catch { }
                }
            }

            if (ct.IsCancellationRequested)
            {
                _log.LogDebug("[前台保护] 按住按键期间被取消，已抬起按键");
                return false;
            }

            _log.LogDebug($"[前台保护] 按住按键 [{string.Join(",", keys.ConvertAll(k => $"0x{k:X2}"))}] {waitMs}ms 已执行（策略={DescribeStrategy(CurrentStrategy)}，临时置顶={lease.AddedTempTopMost}）");
            return true;
        }

        public bool TryClickWindow(IntPtr hwnd, int clientX, int clientY, CancellationToken ct = default)
            => TryClickWindowButton(hwnd, clientX, clientY, "Left", ct);

        public bool TryClickWindowButton(IntPtr hwnd, int clientX, int clientY, string button, CancellationToken ct = default)
        {
            if (_mouseOutputFaulted)
            {
                LogInputFaultBlocked();
                return false;
            }

            // 防误点校验放在最前面：窗口存活、未最小化、客户区尺寸有效、坐标未越界
            if (!ClickGuard.TryCreate(hwnd, out ClickGuard.TargetGuard guard, out string reason)
                || !ClickGuard.IsInsideClient(in guard, clientX, clientY, out reason))
            {
                _log.LogWarning($"[前台保护] 点击安全校验未通过，已跳过本次点击：{reason}");
                return false;
            }
            if (!ValidateGameWindow(hwnd, "点击")) return false;

            using ForegroundInputLease? lease = Acquire(hwnd, ct);
            if (lease == null) return false;

            // 等待/置顶期间窗口可能被关闭、最小化、改尺寸或句柄被复用，执行前再校验一次
            if (!ClickGuard.IsAlive(in guard, out reason)
                || !ClickGuard.IsInsideClient(in guard, clientX, clientY, out reason))
            {
                _log.LogWarning($"[前台保护] 点击安全校验未通过，已跳过本次点击：{reason}");
                return false;
            }
            if (!IsForeground(hwnd))
            {
                _log.LogDebug("[前台保护] 执行点击前游戏窗口已不在前台，本次点击跳过");
                return false;
            }
            if (ct.IsCancellationRequested)
            {
                _log.LogDebug("[前台保护] 执行点击前已取消，本次点击跳过");
                return false;
            }

            var target = new Win32Input.POINT { X = clientX, Y = clientY };
            if (!Win32Input.ClientToScreen(hwnd, ref target))
            {
                _log.LogWarning("[前台保护] 点击安全校验未通过，已跳过本次点击：ClientToScreen 失败（窗口句柄可能已失效）");
                return false;
            }

            bool hasOldPoint = Win32Input.GetCursorPos(out Win32Input.POINT oldPoint);
            bool dispatchOk = false;
            try
            {
                if (!TryMoveCursorToTarget(target.X, target.Y, out reason))
                {
                    _log.LogWarning($"[前台保护] 点击安全校验未通过，已跳过本次点击：{reason}");
                    return false;
                }
                if (!IsForeground(hwnd))
                {
                    _log.LogDebug("[前台保护] 光标就位后游戏窗口已不在前台，本次点击跳过");
                    return false;
                }
                if (ct.IsCancellationRequested)
                {
                    _log.LogDebug("[前台保护] 光标就位后已取消，本次点击跳过");
                    return false;
                }

                bool upOk = false;
                string releaseDetail = string.Empty;
                try
                {
                    // 先按“可能已注入”置位再调用：即使托管封装在返回前抛异常，finally 也会补发抬起
                    bool downMayHaveInjected = true;
                    InputInjectOutcome downOutcome = InputInjectOutcome.Failed;
                    try
                    {
                        downOutcome = Win32Input.MouseClick(button, down: true);
                        if (downOutcome == InputInjectOutcome.Failed)
                        {
                            downMayHaveInjected = false;
                            _log.LogWarning($"[前台保护] {button} 键按下注入失败（Win32Error={Marshal.GetLastWin32Error()}），本次点击未执行");
                            return false;
                        }
                        Thread.Sleep(ResolveClickHoldMs());
                    }
                    finally
                    {
                        if (downMayHaveInjected)
                            upOk = ReleaseMouseButtonGuaranteed(button, out releaseDetail);
                    }

                    if (downOutcome == InputInjectOutcome.Success && upOk)
                    {
                        dispatchOk = true;
                    }
                    else if (downOutcome == InputInjectOutcome.Unknown)
                    {
                        _log.LogWarning($"[前台保护] {button} 键按下注入结果未知，已补发抬起并跳过本次点击");
                    }
                }
                finally
                {
                    // 松开后光标在目标位置停留一段时间再移回：游戏按帧轮询光标位置判定点击
                    if (dispatchOk) Thread.Sleep(ClickPostSettleMs);
                }
            }
            finally
            {
                if (hasOldPoint) Win32Input.SetCursorPos(oldPoint.X, oldPoint.Y);
            }

            if (dispatchOk)
                _log.LogDebug($"[前台保护] {button} 键已注入：客户区坐标=({clientX},{clientY})，屏幕坐标=({target.X},{target.Y})，策略={DescribeStrategy(CurrentStrategy)}，临时置顶={lease.AddedTempTopMost}");
            return dispatchOk;
        }

        private int ResolveClickHoldMs()
        {
            int holdMs = _config.Current.ClickHoldMs;
            if (holdMs <= 0) return DefaultClickHoldMs;
            return Math.Clamp(holdMs, MinClickHoldMs, MaxClickHoldMs);
        }

        private bool TryMoveCursorToTarget(int screenX, int screenY, out string reason)
        {
            reason = string.Empty;
            for (int attempt = 0; attempt < CursorMoveAttempts; attempt++)
            {
                Win32Input.SetCursorPos(screenX, screenY);
                Thread.Sleep(CursorSettleMs);
                if (ClickGuard.IsCursorAt(screenX, screenY, out reason)) return true;
            }
            return false;
        }

        /// <summary>
        /// 尽力补发鼠标抬起；成功/未知都按“可能已按下”重试一次，明确失败或持续未知时置输入故障锁，
        /// 记录 ERROR 并禁止后续自动点击，避免在鼠标可能仍处于按下状态时继续操作。
        /// </summary>
        private bool ReleaseMouseButtonGuaranteed(string button, out string detail)
        {
            detail = string.Empty;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                InputInjectOutcome outcome = Win32Input.MouseClick(button, down: false);
                if (outcome == InputInjectOutcome.Success)
                {
                    detail = string.Empty;
                    return true;
                }
                if (outcome == InputInjectOutcome.Failed)
                    detail = $"Win32Error={Marshal.GetLastWin32Error()}";
                else
                    detail = "结果未知";
            }

            _mouseOutputFaulted = true;
            _log.LogError($"[输入故障] 鼠标 {button} 键抬起注入失败（{detail}），可能遗留按下状态；已禁止后续自动点击，请检查游戏窗口与输入权限后重启程序");
            return false;
        }

        private void LogInputFaultBlocked()
        {
            long now = Environment.TickCount64;
            if (now - _lastInputFaultBlockedWarnMs < ForceFailureWarnIntervalMs)
            {
                _log.LogDebug("[输入故障] 输入故障状态未解除，已跳过本次自动点击");
                return;
            }
            _lastInputFaultBlockedWarnMs = now;
            _log.LogWarning("[输入故障] 存在未恢复的鼠标抬起故障，已禁止本次自动点击");
        }

        // ───────────── 策略实现 ─────────────

        /// <summary>暂停等待：轮询到游戏窗口回到前台才放行；取消、超时或窗口关闭都返回 null 不执行。</summary>
        private ForegroundInputLease? AcquireByWaiting(IntPtr hwnd, CancellationToken ct, TimeSpan? waitTimeout)
        {
            TimeSpan timeout = waitTimeout ?? TimeSpan.FromMilliseconds(DefaultWaitTimeoutMs);
            bool infinite = timeout == Timeout.InfiniteTimeSpan;
            long startMs = Environment.TickCount64;
            _log.LogDebug($"[前台保护] 游戏窗口不在前台，按「暂停等待」策略等待回到前台（超时={(infinite ? "无限" : $"{timeout.TotalSeconds:0.#}秒")}）");

            while (true)
            {
                if (ct.IsCancellationRequested)
                {
                    _log.LogDebug("[前台保护] 等待游戏窗口回到前台期间被取消，本次不执行输入");
                    return null;
                }
                if (!GameWindowFinder.IsWindowAlive(hwnd))
                {
                    _log.LogWarning("[前台保护] 等待游戏窗口回到前台期间游戏窗口已关闭，本次不执行输入");
                    return null;
                }
                if (GameWindowFinder.IsForeground(hwnd))
                {
                    _log.LogDebug("[前台保护] 游戏窗口已回到前台，继续执行输入");
                    return new ForegroundInputLease(hwnd, addedTempTopMost: false, release: null);
                }
                if (!infinite && Environment.TickCount64 - startMs >= timeout.TotalMilliseconds)
                {
                    _log.LogWarning($"[前台保护] 暂停等待超过 {timeout.TotalSeconds:0.#} 秒游戏窗口仍未回到前台，本次不执行输入");
                    return null;
                }

                if (ct.CanBeCanceled) ct.WaitHandle.WaitOne(WaitPollIntervalMs);
                else Thread.Sleep(WaitPollIntervalMs);
            }
        }

        /// <summary>临时置顶：置顶并激活后返回租约，Dispose 时只取消自己加的置顶（不归还焦点）；激活失败撤销置顶并返回 null。</summary>
        private ForegroundInputLease? AcquireByForceTopMost(IntPtr hwnd)
        {
            bool wasTopMost = (GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() & WsExTopMost) != 0;

            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            else ShowWindow(hwnd, SwShow);

            // 先强制置顶再切前台：被其他窗口压住时物理按键/点击会失效
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            bool foreground = IsForeground(hwnd) || ActivateWindowCore(hwnd);
            if (!foreground)
            {
                // 激活失败：撤销自己刚加的置顶，本次不执行输入，避免误发到其他窗口
                if (!wasTopMost && GameWindowFinder.IsWindowAlive(hwnd))
                    SetWindowPos(hwnd, HwndNotTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
                LogForceFailureThrottled("[前台保护] 临时置顶并激活游戏窗口失败（前台锁或句柄失效），本次不执行输入，防止误发到其他窗口");
                return null;
            }

            // 激活后再确认一次置顶，避免切换前台过程中被其他窗口抢到上面
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);

            // 原本就置顶的窗口不归自己管：释放时不取消用户自己的置顶
            bool addedTempTopMost = !wasTopMost;
            _log.LogDebug($"[前台保护] 已临时置顶并激活游戏窗口（原本已置顶={wasTopMost}）");

            return new ForegroundInputLease(hwnd, addedTempTopMost,
                () => ReleaseLease(hwnd, addedTempTopMost));
        }

        private void ReleaseLease(IntPtr hwnd, bool addedTempTopMost)
        {
            try
            {
                if (addedTempTopMost && GameWindowFinder.IsWindowAlive(hwnd))
                {
                    // 只取消自己加的临时置顶；SWP_NOACTIVATE 不改变当前前台状态，也不把焦点还给原窗口
                    SetWindowPos(hwnd, HwndNotTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug($"[前台保护] 释放临时置顶异常：{ex.Message}");
            }
        }

        /// <summary>把目标窗口激活到前台（AttachThreadInput + SetForegroundWindow），返回最终是否前台。</summary>
        private static bool ActivateWindowCore(IntPtr hwnd)
        {
            if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
            else ShowWindow(hwnd, SwShow);

            IntPtr foreground = GetForegroundWindow();
            uint foregroundThread = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out _) : 0;
            uint currentThread = GetCurrentThreadId();
            bool attached = foregroundThread != 0 && foregroundThread != currentThread
                && AttachThreadInput(currentThread, foregroundThread, true);
            try
            {
                BringWindowToTop(hwnd);
                SetForegroundWindow(hwnd);
                SetActiveWindow(hwnd);
                SetFocus(hwnd);
            }
            finally
            {
                if (attached) AttachThreadInput(currentThread, foregroundThread, false);
            }

            return WaitUntilForeground(hwnd, ActivateRetryCount);
        }

        private static bool WaitUntilForeground(IntPtr target, int retries)
        {
            for (int i = 0; i < retries && GetForegroundWindow() != target; i++)
                Thread.Sleep(ActivateRetryDelayMs);
            return GetForegroundWindow() == target;
        }

        // ───────────── 校验与日志 ─────────────

        private bool ValidateGameWindow(IntPtr hwnd, string actionName)
        {
            if (hwnd == IntPtr.Zero || !GameWindowFinder.IsWindowAlive(hwnd))
            {
                _log.LogWarning($"[前台保护] {actionName}跳过：目标窗口无效或已关闭");
                return false;
            }
            if (!GameWindowFinder.IsGameWindow(hwnd))
            {
                _log.LogWarning($"[前台保护] {actionName}跳过：目标窗口不是《星痕共鸣》游戏窗口，防止误操作其他程序");
                return false;
            }
            return true;
        }

        private void LogForceFailureThrottled(string message)
        {
            long now = Environment.TickCount64;
            if (now - _lastForceFailureWarnMs < ForceFailureWarnIntervalMs)
            {
                _log.LogDebug(message);
                return;
            }
            _lastForceFailureWarnMs = now;
            _log.LogWarning(message);
        }

        private static string DescribeStrategy(ForegroundInputStrategy strategy) =>
            strategy == ForegroundInputStrategy.ForceTopMost ? "临时置顶" : "暂停等待";

        // ───────────── Win32 ─────────────

        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetActiveWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        private static readonly IntPtr HwndTopMost = new(-1);
        private static readonly IntPtr HwndNotTopMost = new(-2);
        private const int GwlExStyle = -20;
        private const long WsExTopMost = 0x00000008L;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpShowWindow = 0x0040;
        private const int SwShow = 5;
        private const int SwRestore = 9;
    }
}