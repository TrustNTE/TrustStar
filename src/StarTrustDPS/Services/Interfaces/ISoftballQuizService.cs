using StarTrustDPS.Models;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 软弹弹问答时间状态机：
    /// 订阅抓包链路 0x08 文本推送（出题 / 公布答案）与 0x2e 自身坐标，按题库映射题目与正确答案，
    /// 判定玩家当前所站 A/B 区块是否正确，并对外抛出快照与判定事件（供遮罩、语音、日志消费）。
    /// </summary>
    public interface ISoftballQuizService : IDisposable
    {
        bool IsBankLoaded { get; }

        /// <summary>题库 JSON 的运行时路径（输出目录下 Assets\Data\softball\...）。</summary>
        string BankFilePath { get; }

        int QuestionCount { get; }

        SoftballQuizSnapshot Snapshot { get; }

        /// <summary>最近一次收到的自身世界坐标（未收到过为 null）。</summary>
        SelfWorldPose? LastSelfPose { get; }

        bool HasSelfPose { get; }

        /// <summary>题目/阶段/所站区块/判定发生变化（抓包线程触发，订阅方自行切 UI 线程）。</summary>
        event Action<SoftballQuizSnapshot>? SnapshotChanged;

        /// <summary>玩家稳定站在 A/B 区并得到判定（正确/错误）时触发，用于语音播报（抓包线程触发）。</summary>
        event Action<SoftballQuizJudgmentEvent>? JudgmentEvaluated;

        /// <summary>重新加载题库 JSON（替换文件后无需重启）。</summary>
        bool ReloadBank();

        /// <summary>清空当前题目与判定状态（不影响抓包与窗口绑定）。</summary>
        void Reset();

        /// <summary>作答区中心/半径配置被修改后调用，立即按当前坐标重新计算所在区块。</summary>
        void RefreshZoneConfig();

        /// <summary>取题库里序号最小的一题（遮罩预览用）。</summary>
        SoftballQuizQuestion? GetFirstQuestion();
    }
}