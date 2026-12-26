namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>实时触发执行引擎（自动剧情 / 不稳定空间）：坐标判定、模板匹配、输入模拟与队伍协议状态机。</summary>
    public interface IRealtimeTriggerService : IDisposable
    {
        /// <summary>供实时触发页显示的运行状态。</summary>
        string StatusText { get; }

        event Action? StatusChanged;
    }
}