using CommunityToolkit.Mvvm.ComponentModel;
using StarTrustDPS.Models;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 游戏窗口遮罩专用 ViewModel：把问答快照转换成正对玩家展示的文案/状态（题目、选项、正确答案、所站区块与判定）。
    /// 由 SoftballQuizViewModel 的 100ms DispatcherTimer 驱动 Update（含倒计时），遮罩视图只做绑定。
    /// </summary>
    public partial class SoftballQuizOverlayViewModel : ObservableObject
    {
        [ObservableProperty] private string _metaText = "软弹弹问答时间";
        [ObservableProperty] private string _phaseTagText = "作答中";
        [ObservableProperty] private string _countdownText = "剩余 20.0 秒";
        [ObservableProperty] private string _questionText = string.Empty;
        [ObservableProperty] private string _optionAText = string.Empty;
        [ObservableProperty] private string _optionBText = string.Empty;
        [ObservableProperty] private bool _isOptionACorrect;
        [ObservableProperty] private bool _isOptionBCorrect;
        [ObservableProperty] private string _answerLineText = string.Empty;
        [ObservableProperty] private string _judgmentText = "尚未进入作答区 · 请站到 A 区或 B 区";
        /// <summary>"None" / "Correct" / "Wrong"，供遮罩切换状态栏配色。</summary>
        [ObservableProperty] private string _judgmentKind = "None";

        /// <summary>游戏窗口客户区大小（物理像素），由页面 VM 从 IGameWindowBindingService 传入。</summary>
        [ObservableProperty] private int _gameWindowWidth;
        [ObservableProperty] private int _gameWindowHeight;
        /// <summary>当前遮罩卡片停靠位置标签（左上/中上/右上/正中/左下/中下/右下）。</summary>
        [ObservableProperty] private string _anchorLabel = "正中";

        /// <summary>同步游戏窗口大小与遮罩位置信息（供遮罩侧展示/调试，布局本身由宿主窗口按同一份客户区数据计算）。</summary>
        public void UpdateGameWindowInfo(int width, int height, OverlayAnchor anchor)
        {
            GameWindowWidth = width;
            GameWindowHeight = height;
            AnchorLabel = OverlayLayout.Label(anchor);
        }

        public void Update(SoftballQuizSnapshot snapshot, DateTime now, bool isPreview)
        {
            var q = snapshot.Question;
            if (q == null) return;

            string orderPrefix = string.IsNullOrWhiteSpace(snapshot.RoundOrder) || snapshot.RoundOrder == "预览"
                ? string.Empty
                : $"本轮第 {snapshot.RoundOrder} 题 · ";
            MetaText = $"{(isPreview ? "遮罩预览 · " : string.Empty)}{orderPrefix}题库 #{q.SerialNo}";
            PhaseTagText = isPreview ? "遮罩预览" : (snapshot.Phase == SoftballQuizPhase.Revealed ? "答案公布" : "作答中");

            double remain = 0;
            if (snapshot.PhaseDeadline is { } deadline)
                remain = Math.Max(0, (deadline - now).TotalSeconds);
            // 倒计时按整秒刷新：减少全屏透明遮罩的重绘频率（遮罩窗口跟随游戏窗口，尽量轻量）
            if (isPreview)
                CountdownText = $"预览 · 剩余 {remain:0} 秒";
            else if (snapshot.Phase == SoftballQuizPhase.Revealed)
                CountdownText = $"公布答案 · 剩余 {remain:0} 秒";
            else
                CountdownText = $"剩余 {remain:0} 秒";

            QuestionText = q.Title;
            OptionAText = q.OptionA;
            OptionBText = q.OptionB;
            IsOptionACorrect = q.CorrectLetter == "A";
            IsOptionBCorrect = q.CorrectLetter == "B";
            AnswerLineText = $"正确答案：{q.CorrectLine}";

            string zoneLabel = snapshot.Zone == SoftballQuizZone.A ? "A 区"
                : snapshot.Zone == SoftballQuizZone.B ? "B 区" : string.Empty;

            if (snapshot.Zone == SoftballQuizZone.None || snapshot.Judgment == SoftballQuizJudgment.None)
            {
                JudgmentKind = "None";
                JudgmentText = "尚未进入作答区 · 请站到 A 区或 B 区";
            }
            else if (snapshot.Judgment == SoftballQuizJudgment.Correct)
            {
                JudgmentKind = "Correct";
                JudgmentText = $"你站在 {zoneLabel} · 回答正确 ✓";
            }
            else
            {
                JudgmentKind = "Wrong";
                JudgmentText = $"你站在 {zoneLabel} · 回答错误 ✗";
            }
        }
    }
}