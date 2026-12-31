namespace TrustStar.Models.AdventureIndex
{
    /// <summary>冒险索引 · 任务追踪的持久化设置（AppConfig.QuestTracking）。</summary>
    public sealed class QuestTrackingConfig
    {
        public const int DefaultHoldKeyMs = 3000;
        public const int MinHoldKeyMs = 500;
        public const int MaxHoldKeyMs = 10000;

        public const int DefaultMainInterfacePollIntervalMs = 500;
        public const int MinMainInterfacePollIntervalMs = 100;
        public const int MaxMainInterfacePollIntervalMs = 5000;

        /// <summary>主界面识别到当前任务后，按住 V 键的时长（毫秒），默认 3000（3 秒）。</summary>
        public int HoldKeyMs { get; set; } = DefaultHoldKeyMs;

        /// <summary>识别当前任务后检测主界面的轮询间隔（毫秒），默认 500。</summary>
        public int MainInterfacePollIntervalMs { get; set; } = DefaultMainInterfacePollIntervalMs;
    }
}
