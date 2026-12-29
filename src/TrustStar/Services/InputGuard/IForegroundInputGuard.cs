using System;
using System.Collections.Generic;
using System.Threading;

namespace TrustStar.Services.InputGuard
{
    /// <summary>
    /// 游戏窗口前台保护：所有按键/点击的统一入口。
    /// 负责判断窗口是否前台、按玩家设置处理「窗口不在前台」、执行动作前后防误点校验，
    /// 并在动作结束后只释放临时置顶（不归还焦点，避免切前台来回闪烁导致点击失效）。
    /// </summary>
    public interface IForegroundInputGuard
    {
        /// <summary>当前策略，实时读取设置页「窗口前台保护 → 游戏未在前台时」选项，运行中切换立即生效。</summary>
        ForegroundInputStrategy CurrentStrategy { get; }

        /// <summary>判断指定窗口是否处于系统前台（GetForegroundWindow() == hwnd）。</summary>
        bool IsForeground(IntPtr hwnd);

        /// <summary>
        /// 按当前策略准备一次输入。
        /// 返回非 null 表示可以执行，Dispose 时自动释放临时置顶（不归还焦点）；
        /// 返回 null 表示本次不执行（窗口无效、等待超时/取消或临时置顶激活失败），调用方应跳过本次动作。
        /// </summary>
        /// <param name="hwnd">目标游戏窗口句柄。</param>
        /// <param name="ct">取消令牌：暂停等待期间取消会立即结束等待并返回 null。</param>
        /// <param name="waitTimeout">暂停等待的最长时长，null 默认 30 秒；传入 <see cref="Timeout.InfiniteTimeSpan"/> 表示只靠取消结束。</param>
        ForegroundInputLease? Acquire(IntPtr hwnd, CancellationToken ct = default, TimeSpan? waitTimeout = null);

        /// <summary>
        /// 安全按键：经过窗口归属校验、前台策略门控后发送一次物理按键（按下→保持→抬起）。
        /// 返回是否实际执行；false 表示本次按键没有发出去，调用方应跳过本次动作（不要推进状态）。
        /// </summary>
        bool TryPressKey(IntPtr hwnd, ushort virtualKey, CancellationToken ct = default);

        /// <summary>
        /// 在已持有的前台租约内按住一组按键 holdMs 毫秒：全部按下 → 保持 → 按相反顺序抬起。
        /// 用于需要持续按住的方向键走位；执行前再次校验窗口存活、游戏窗口归属与前台状态，
        /// 任一不满足或已取消时一个键都不发，返回 false（fail-closed）。
        /// </summary>
        bool TryHoldKeys(ForegroundInputLease lease, IReadOnlyList<ushort> virtualKeys, int holdMs, CancellationToken ct = default);

        /// <summary>
        /// 安全点击（客户区像素坐标）：经过坐标越界校验、窗口归属校验、前台策略门控后发送一次物理左键点击（执行后恢复光标位置）。
        /// 返回是否实际执行；false 表示本次点击没有发出去，调用方应跳过本次动作（不要推进状态）。
        /// </summary>
        bool TryClickWindow(IntPtr hwnd, int clientX, int clientY, CancellationToken ct = default);

        /// <summary>
        /// 按指定鼠标键（Left / Right / Middle）执行一次带注入校验的窗口内点击；
        /// 返回 true 仅表示按键按下与抬起都已注入成功，不代表游戏已经处理该点击。
        /// </summary>
        bool TryClickWindowButton(IntPtr hwnd, int clientX, int clientY, string button, CancellationToken ct = default);

        /// <summary>鼠标抬起故障锁是否已置位：置位后所有自动点击都会被拒绝，直到程序重启。</summary>
        bool IsInputFaulted { get; }

        /// <summary>尽力补发一次鼠标抬起（供拖拽等非整次点击流程复用同一故障锁）。</summary>
        bool TryReleaseMouseButton(string button);
    }
}