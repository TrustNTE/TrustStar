using System;
using System.Threading;

namespace TrustStar.Services.InputGuard
{
    /// <summary>
    /// 一次按键/点击动作的前台租约：Dispose 时按需释放临时置顶并归还原始焦点，可安全重复调用。
    /// 用于「按下→保持→抬起」或拖拽这类需要跨多个底层调用的连续动作：整段用一个租约包住。
    /// </summary>
    public sealed class ForegroundInputLease : IDisposable
    {
        private readonly Action? _release;
        private int _disposed;

        internal ForegroundInputLease(IntPtr hwnd, bool addedTempTopMost, Action? release)
        {
            Hwnd = hwnd;
            AddedTempTopMost = addedTempTopMost;
            _release = release;
        }

        /// <summary>租约对应的目标窗口。</summary>
        public IntPtr Hwnd { get; }

        /// <summary>本次租约是否给窗口加了临时置顶（窗口原本就已置顶时为 false，释放时不会取消用户自己的置顶）。</summary>
        public bool AddedTempTopMost { get; }

        /// <summary>租约是否已释放（已释放的租约不能再用于发送输入）。</summary>
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _release?.Invoke();
        }
    }
}