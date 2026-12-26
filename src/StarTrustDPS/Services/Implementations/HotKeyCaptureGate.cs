namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 快捷键录入闸门：绑定框聚焦期间静音快捷键分发，并通知协调器临时注销全局模式热键。
    /// </summary>
    public static class HotKeyCaptureGate
    {
        private static bool _isCapturing;

        public static bool IsCapturing => _isCapturing;

        public static event Action? Started;
        public static event Action? Ended;

        public static void Begin()
        {
            if (_isCapturing) return;
            _isCapturing = true;
            try { Started?.Invoke(); } catch { }
        }

        public static void End()
        {
            if (!_isCapturing) return;
            _isCapturing = false;
            try { Ended?.Invoke(); } catch { }
        }
    }
}