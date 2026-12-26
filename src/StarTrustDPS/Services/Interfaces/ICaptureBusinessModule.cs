namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 依赖截图引擎运行状态的业务模块（实时触发、软弹弹问答、副本监控等）。
    /// 截图引擎停止时由生命周期协调器统一调用，确保不会出现引擎已停但业务仍在执行的情况。
    /// </summary>
    public interface ICaptureBusinessModule
    {
        /// <summary>业务模块名称（日志展示用）。</summary>
        string BusinessName { get; }

        /// <summary>
        /// 截图引擎停止时立即终止并复位本模块的运行状态（停止自动操作、关闭遮罩、停止语音/队列、清空状态）。
        /// 返回是否确实终止了正在运行的业务，供上层记录日志。
        /// </summary>
        bool StopForCaptureEngineStopped();
    }
}