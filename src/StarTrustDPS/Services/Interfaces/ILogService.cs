namespace StarTrustDPS.Services.Interfaces
{
    public interface ILogService
    {
        event Action<string>? OnLogReceived;

        bool IsEnabled { get; set; }
        /// <summary>DEBUG 级别总闸（设置页开关驱动）。</summary>
        bool VerboseEnabled { get; set; }
        /// <summary>TRACE 级别总闸（原始报文高频通道，默认关）。</summary>
        bool TraceEnabled { get; set; }

        void LogInfo(string message);
        void LogDebug(string message);
        void LogWarning(string message);
        void LogError(string message);
        void LogTrace(string message);

        int ClearLogFiles();
        void Flush();
    }
}