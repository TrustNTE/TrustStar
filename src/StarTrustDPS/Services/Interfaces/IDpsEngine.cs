using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IDpsEngine
    {
        event Action<DpsSnapshot>? StatsUpdated;
        event Action? StateChanged;

        /// <summary>场景服 0x08 文本消息推送（MessageTable 消息 ID + 参数）。在抓包线程触发，订阅方自行切 UI 线程。</summary>
        event Action<ShowMessageEvent>? ShowMessageReceived;

        /// <summary>自身实体世界坐标更新（0x2e 的 attr 52/53，移动时约 3.5 条/秒，静止不发包）。在抓包线程触发。</summary>
        event Action<SelfWorldPose>? SelfPoseUpdated;

        bool IsCapturing { get; }
        string? CurrentPlayerUid { get; }
        int DummyTimerSeconds { get; set; }

        /// <summary>枚举可抓包网卡（Npcap）。</summary>
        IReadOnlyList<CaptureDeviceInfo> GetDevices();

        void Start(string deviceName);
        void Stop();
        void Clear();

        /// <summary>
        /// 刷新统计：清空当前伤害/治疗/技能/时间轴并重新开始计算，但保留抓包连接、TCP 重组状态与已识别的玩家资料。
        /// 返回刷新后的空快照，调用方可据此丢弃刷新前生成的旧快照。
        /// </summary>
        DpsSnapshot ResetStats();

        DpsSnapshot GetSnapshot();
    }

    public sealed class CaptureDeviceInfo
    {
        public string Name { get; init; } = string.Empty;
        public string Description { get; init; } = string.Empty;
        public override string ToString() => Description;
    }
}