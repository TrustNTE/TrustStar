using System.Text.Json.Serialization;

namespace StarTrustDPS.Models
{
    // ───────────── 题库（Assets\Data\softball\软弹弹问答时间_题库.json）─────────────

    /// <summary>题库 JSON 文件根对象（字段名与解包产物保持一致）。</summary>
    public sealed class SoftballQuizBankDto
    {
        [JsonPropertyName("活动信息")]
        public SoftballQuizActivityInfoDto? Activity { get; set; }

        [JsonPropertyName("题库")]
        public List<SoftballQuizQuestionDto> Questions { get; set; } = new();
    }

    public sealed class SoftballQuizActivityInfoDto
    {
        [JsonPropertyName("活动名称")]
        public string? Name { get; set; }

        [JsonPropertyName("题量")]
        public int QuestionCount { get; set; }
    }

    public sealed class SoftballQuizQuestionDto
    {
        [JsonPropertyName("序号")]
        public int SerialNo { get; set; }

        /// <summary>题目消息 ID（50329013~50329052）；解包产物里这个字段叫「题号」。</summary>
        [JsonPropertyName("题号")]
        public long QuestionMsgId { get; set; }

        [JsonPropertyName("题目")]
        public string? Title { get; set; }

        [JsonPropertyName("选项A")]
        public string? OptionA { get; set; }

        [JsonPropertyName("选项B")]
        public string? OptionB { get; set; }

        /// <summary>"A" 或 "B"。</summary>
        [JsonPropertyName("正确答案")]
        public string? CorrectLetter { get; set; }

        [JsonPropertyName("答案内容")]
        public string? CorrectText { get; set; }

        /// <summary>公布答案消息 ID（= 题目消息 ID + 40）。</summary>
        [JsonPropertyName("答案消息ID")]
        public long AnswerMsgId { get; set; }

        [JsonPropertyName("答题显示秒数")]
        public double AnswerSeconds { get; set; } = 20;

        [JsonPropertyName("答案显示秒数")]
        public double RevealSeconds { get; set; } = 8;
    }

    /// <summary>运行期题目对象（由题库 DTO 校验转换而来）。</summary>
    public sealed class SoftballQuizQuestion
    {
        public int SerialNo { get; init; }
        public string QuestionMsgId { get; init; } = string.Empty;
        public string AnswerMsgId { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string OptionA { get; init; } = string.Empty;
        public string OptionB { get; init; } = string.Empty;

        /// <summary>正确答案字母："A" 或 "B"。</summary>
        public string CorrectLetter { get; init; } = "A";

        /// <summary>正确答案文字（选项内容）。</summary>
        public string CorrectText { get; init; } = string.Empty;

        public double AnswerSeconds { get; init; } = 20;
        public double RevealSeconds { get; init; } = 8;

        public string OptionAWithLetter => $"A. {OptionA}";
        public string OptionBWithLetter => $"B. {OptionB}";
        public string CorrectLine => $"{CorrectLetter}. {CorrectText}";
    }

    // ───────────── 问答状态机 ─────────────

    public enum SoftballQuizPhase
    {
        /// <summary>没有进行中的题目（等待/结算）。</summary>
        Idle = 0,
        /// <summary>出题后 20 秒作答阶段。</summary>
        Answering = 1,
        /// <summary>公布答案后 8 秒展示阶段。</summary>
        Revealed = 2
    }

    /// <summary>玩家当前所站作答区块。</summary>
    public enum SoftballQuizZone
    {
        None = 0,
        A = 1,
        B = 2
    }

    public enum SoftballQuizJudgment
    {
        None = 0,
        Correct = 1,
        Wrong = 2
    }

    /// <summary>一次题目状态的快照（不可变，供页面/遮罩/日志消费）。</summary>
    public sealed class SoftballQuizSnapshot
    {
        public static SoftballQuizSnapshot Empty { get; } = new();

        public SoftballQuizPhase Phase { get; init; } = SoftballQuizPhase.Idle;

        /// <summary>当前（或最近一题）；Idle 时保留最近一题用于页面回显。</summary>
        public SoftballQuizQuestion? Question { get; init; }

        /// <summary>出题消息携带的本轮顺序（"1"~"5"），没有则为空。</summary>
        public string RoundOrder { get; init; } = string.Empty;

        /// <summary>当前稳定所站区块。</summary>
        public SoftballQuizZone Zone { get; init; } = SoftballQuizZone.None;

        /// <summary>按当前区块与正确答案得出的判定（未站区为 None）。</summary>
        public SoftballQuizJudgment Judgment { get; init; } = SoftballQuizJudgment.None;

        public DateTime? PhaseStartedAt { get; init; }
        public DateTime? PhaseDeadline { get; init; }

        public bool IsActive => Phase != SoftballQuizPhase.Idle && Question != null;
    }

    /// <summary>玩家站到有效区块且判定（正确/错误）确定时触发，用于语音播报与事件日志。</summary>
    public sealed class SoftballQuizJudgmentEvent
    {
        public SoftballQuizQuestion Question { get; init; } = null!;
        public SoftballQuizZone Zone { get; init; }
        public SoftballQuizJudgment Judgment { get; init; }
        /// <summary>true = 公布答案阶段的最终判定。</summary>
        public bool IsFinal { get; init; }
    }

    public enum SoftballQuizVoiceCue
    {
        Correct = 0,
        Wrong = 1
    }
}