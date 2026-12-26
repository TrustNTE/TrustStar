using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Capture
{
    /// <summary>
    /// 截图引擎业务生命周期协调器：截图引擎开始停止时统一终止所有已登记的业务模块，
    /// 避免出现「截图引擎已停止但实时触发/问答/副本监控仍在运行」或业务在停止过程中重新拉起引擎。
    /// </summary>
    public sealed class CaptureBusinessLifecycleService : IDisposable
    {
        private readonly ICaptureEngineService _capture;
        private readonly ILogService _log;
        private readonly object _gate = new();
        private readonly List<ICaptureBusinessModule> _modules = new();
        private bool _disposed;

        public CaptureBusinessLifecycleService(ICaptureEngineService capture, ILogService log)
        {
            _capture = capture;
            _log = log;
            _capture.Stopping += OnCaptureStopping;
        }

        public void Register(ICaptureBusinessModule module)
        {
            if (module == null) return;
            lock (_gate)
            {
                if (!_modules.Contains(module)) _modules.Add(module);
            }
        }

        public void Unregister(ICaptureBusinessModule module)
        {
            lock (_gate) _modules.Remove(module);
        }

        private void OnCaptureStopping()
        {
            ICaptureBusinessModule[] snapshot;
            lock (_gate) snapshot = _modules.ToArray();

            int stoppedCount = 0;
            foreach (var module in snapshot)
            {
                try
                {
                    if (!module.StopForCaptureEngineStopped()) continue;
                    stoppedCount++;
                    _log.LogInfo($"[截图引擎] 已终止业务模块：{module.BusinessName}");
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[截图引擎] 终止业务模块「{module.BusinessName}」失败：{ex.Message}");
                }
            }

            if (stoppedCount > 0)
                _log.LogInfo($"[截图引擎] 已停止并清空全部正在运行的业务模块（共 {stoppedCount} 个）");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _capture.Stopping -= OnCaptureStopping; } catch { }
            lock (_gate) _modules.Clear();
        }
    }
}