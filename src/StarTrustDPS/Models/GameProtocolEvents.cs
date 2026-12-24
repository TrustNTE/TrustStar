namespace StarTrustDPS.Models
{
    /// <summary>
    /// 场景服 Notify method 0x08（展示 MessageTable 消息）推送：
    /// 载荷只带消息 ID 字符串 + 若干参数，文本内容需按消息 ID 查表（软弹弹问答题库见 Assets\Data\softball）。
    /// </summary>
    public sealed class ShowMessageEvent
    {
        /// <summary>消息体内固定字段（抓包样本恒为 1）。</summary>
        public int Code { get; init; }

        /// <summary>消息 ID 字符串，例如 "50329036"。</summary>
        public string MessageId { get; init; } = string.Empty;

        /// <summary>消息参数（例如出题消息的「本轮顺序」"1"）。</summary>
        public IReadOnlyList<string> Args { get; init; } = Array.Empty<string>();

        public string FirstArg => Args.Count > 0 ? Args[0] : string.Empty;
    }

    /// <summary>
    /// 自身实体世界坐标（来自 0x2e SyncToMeDeltaInfo 的 attr 52，单位：米）。
    /// Forward 为 attr 53「朝向前方点」，没有该属性时 HasForward=false。
    /// </summary>
    public readonly record struct SelfWorldPose(
        float X,
        float Y,
        float Z,
        bool HasForward,
        float ForwardX,
        float ForwardY,
        float ForwardZ);
}