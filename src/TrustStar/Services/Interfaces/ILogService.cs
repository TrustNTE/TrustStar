namespace TrustStar.Services.Interfaces
{
    public interface ILogService
    {
        event Action<string>? OnLogReceived;

        bool IsEnabled { get; set; }

        /// <summary>DEBUG 级别总闸（开发者模式/设置页开关驱动）。</summary>
        bool VerboseEnabled { get; set; }

        /// <summary>抓包日志总闸（PKT 通道，默认开；只影响抓包日志，不影响普通 INFO 日志）。</summary>
        bool PacketEnabled { get; set; }

        /// <summary>普通日志（等同 LogInfo），与 TrustSP 接口保持一致。</summary>
        void Log(string message);

        void LogInfo(string message);
        void LogDebug(string message);
        void LogWarning(string message);
        void LogError(string message);

        /// <summary>
        /// 抓包通道（级别 PKT）：承载全部游戏协议报文摘要与解析诊断，
        /// 绕过连发折叠；只在日志窗口「抓包」chip 与遮罩勾选「抓包」时显示，不混入 INFO。
        /// </summary>
        void LogPacket(string message);

        /// <summary>
        /// 截图诊断通道（级别 CAPTURE）：不受 VerboseEnabled / PacketEnabled 门控，
        /// 绕过连发折叠，供日志窗口「截图」chip 单独查看。
        /// </summary>
        void LogCapture(string message);

        /// <summary>
        /// 副本监控专用通道：Boss 读条 / 技能预告 / 敌方 Debuff / 队友告警 / 队伍名单更新等高频事件
        /// 只写入独立日志文件 Logs\Dungeon\Dungeon_yyyyMMdd_HHmmss.txt（20MB / 14 份轮转），
        /// 不进入主日志文件，也不推送到日志窗口和游戏内遮罩，避免刷屏。
        /// </summary>
        void LogDungeon(string message);

        /// <summary>
        /// 清空产出的日志文件：丢弃尚未落盘的队列并删除 Logs 目录里全部 Log_*.txt（含 Dungeon 专用日志），返回删除的文件数。
        /// 之后的日志会从新建的空文件继续写，不影响当前运行和日志窗口已显示的内容。
        /// </summary>
        int ClearLogFiles();

        /// <summary>立即把队列里尚未落盘的日志写入文件。</summary>
        void Flush();
    }
}