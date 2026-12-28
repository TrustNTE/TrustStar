using System.IO;
using System.Text.Json;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 软弹弹问答时间状态机实现。
    /// 线程模型：抓包线程写入坐标 / 推送消息，100ms 定时器推进「稳定站区判定」与阶段超时兜底；
    /// 所有状态修改都在 _gate 锁内完成，事件统一在锁外触发。
    /// </summary>
    public sealed class SoftballQuizService : ISoftballQuizService
    {
        private const string BankRelativePath = @"Assets\Data\softball\软弹弹问答时间_题库.json";
        private const int TimerIntervalMs = 100;

        private const long QuestionMsgIdMin = 50329013;
        private const long QuestionMsgIdMax = 50329052;
        private const long OpeningMsgIdStart = 50329010;
        private const long EndingMsgId = 50329012;

        private readonly IDpsEngine _engine;
        private readonly IConfigService _config;
        private readonly ILogService _log;
        private readonly object _gate = new();
        private readonly Dictionary<long, SoftballQuizQuestion> _byQuestionMsgId = new();
        private readonly Dictionary<long, SoftballQuizQuestion> _byAnswerMsgId = new();

        private readonly Timer _timer;
        private SoftballQuizSnapshot _snapshot = SoftballQuizSnapshot.Empty;
        private SelfWorldPose? _lastPose;
        private bool _bankLoaded;
        private bool _disposed;

        // 站区判定：_rawZone 随坐标实时变，持续 holdMs 后才成为 _stableZone；
        // _announcedZone 记录本题已播报过的区块，避免同一判定重复播报。
        private SoftballQuizZone _rawZone = SoftballQuizZone.None;
        private SoftballQuizZone _stableZone = SoftballQuizZone.None;
        private SoftballQuizZone _announcedZone = SoftballQuizZone.None;
        private long _rawZoneSinceMs;

        public SoftballQuizService(IDpsEngine engine, IConfigService config, ILogService log)
        {
            _engine = engine;
            _config = config;
            _log = log;
            BankFilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, BankRelativePath);

            ReloadBank();
            _engine.ShowMessageReceived += OnShowMessage;
            _engine.SelfPoseUpdated += OnSelfPose;
            _timer = new Timer(_ => OnTimer(), null, TimerIntervalMs, TimerIntervalMs);
        }

        public bool IsBankLoaded { get { lock (_gate) return _bankLoaded; } }
        public string BankFilePath { get; }
        public int QuestionCount { get { lock (_gate) return _byQuestionMsgId.Count; } }
        public SoftballQuizSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
        public SelfWorldPose? LastSelfPose { get { lock (_gate) return _lastPose; } }
        public bool HasSelfPose { get { lock (_gate) return _lastPose.HasValue; } }

        public event Action<SoftballQuizSnapshot>? SnapshotChanged;
        public event Action<SoftballQuizJudgmentEvent>? JudgmentEvaluated;

        // ───────────── 题库 ─────────────

        public bool ReloadBank()
        {
            try
            {
                if (!File.Exists(BankFilePath))
                {
                    _log.LogWarning("[QUIZ] 题库文件不存在，无法加载题库");
            _log.LogDebug($"[QUIZ] 题库文件路径：{BankFilePath}");
                    lock (_gate) { _byQuestionMsgId.Clear(); _byAnswerMsgId.Clear(); _bankLoaded = false; }
                    return false;
                }

                var dto = JsonSerializer.Deserialize<SoftballQuizBankDto>(File.ReadAllText(BankFilePath));
                var byQuestion = new Dictionary<long, SoftballQuizQuestion>();
                var byAnswer = new Dictionary<long, SoftballQuizQuestion>();

                foreach (var item in dto?.Questions ?? new List<SoftballQuizQuestionDto>())
                {
                    if (item.QuestionMsgId < QuestionMsgIdMin || item.QuestionMsgId > QuestionMsgIdMax) continue;
                    if (item.AnswerMsgId <= 0) continue;
                    if (string.IsNullOrWhiteSpace(item.Title)) continue;

                    string letter = (item.CorrectLetter ?? string.Empty).Trim().ToUpperInvariant();
                    if (letter != "A" && letter != "B") continue;

                    string optionA = item.OptionA ?? string.Empty;
                    string optionB = item.OptionB ?? string.Empty;
                    string correctText = string.IsNullOrWhiteSpace(item.CorrectText)
                        ? (letter == "A" ? optionA : optionB)
                        : item.CorrectText!.Trim();

                    var question = new SoftballQuizQuestion
                    {
                        SerialNo = item.SerialNo,
                        QuestionMsgId = item.QuestionMsgId.ToString(),
                        AnswerMsgId = item.AnswerMsgId.ToString(),
                        Title = item.Title!.Trim(),
                        OptionA = optionA,
                        OptionB = optionB,
                        CorrectLetter = letter,
                        CorrectText = correctText,
                        AnswerSeconds = item.AnswerSeconds > 0 ? item.AnswerSeconds : 20,
                        RevealSeconds = item.RevealSeconds > 0 ? item.RevealSeconds : 8
                    };
                    byQuestion[item.QuestionMsgId] = question;
                    byAnswer[item.AnswerMsgId] = question;
                }

                lock (_gate)
                {
                    _byQuestionMsgId.Clear();
                    _byAnswerMsgId.Clear();
                    foreach (var kv in byQuestion) _byQuestionMsgId[kv.Key] = kv.Value;
                    foreach (var kv in byAnswer) _byAnswerMsgId[kv.Key] = kv.Value;
                    _bankLoaded = _byQuestionMsgId.Count > 0;
                }

                if (_bankLoaded) _log.LogDebug($"[QUIZ] 题库已加载：{byQuestion.Count} 题（{BankFilePath}）");
                else
                {
                    _log.LogWarning("[QUIZ] 题库为空或格式不符，无法加载");
                    _log.LogDebug($"[QUIZ] 题库文件：{BankFilePath}");
                }
                return _bankLoaded;
            }
            catch (Exception ex)
            {
                _log.LogError($"[QUIZ] 加载题库失败：{ex.Message}");
                lock (_gate) { _bankLoaded = false; }
                return false;
            }
        }

        public void Reset()
        {
            SoftballQuizSnapshot snapshot;
            lock (_gate)
            {
                _announcedZone = SoftballQuizZone.None;
                _stableZone = _rawZone;
                _snapshot = SoftballQuizSnapshot.Empty;
                snapshot = _snapshot;
            }
            SnapshotChanged?.Invoke(snapshot);
        }

        public void RefreshZoneConfig()
        {
            lock (_gate)
            {
                if (_lastPose is not { } pose) return;
                var raw = DetermineZoneLocked(pose.X, pose.Z);
                if (raw != _rawZone)
                {
                    _rawZone = raw;
                    _rawZoneSinceMs = Environment.TickCount64;
                }
            }
        }

        public SoftballQuizQuestion? GetFirstQuestion()
        {
            lock (_gate)
                return _byQuestionMsgId.Values.OrderBy(q => q.SerialNo).FirstOrDefault();
        }

        // ───────────── 抓包事件入口 ─────────────

        private void OnShowMessage(ShowMessageEvent message)
        {
            if (_disposed) return;
            if (!long.TryParse(message.MessageId, out long msgId)) return;

            SoftballQuizSnapshot? changed = null;
            SoftballQuizJudgmentEvent? announced = null;
            DateTime now = DateTime.Now;

            lock (_gate)
            {
                if (_byQuestionMsgId.TryGetValue(msgId, out var question))
                {
                    StartQuestionLocked(question, message.FirstArg, now, out changed, out announced);
                }
                else if (_byAnswerMsgId.TryGetValue(msgId, out var answered))
                {
                    RevealAnswerLocked(answered, now, out changed, out announced);
                }
                else if (msgId == EndingMsgId)
                {
                    if (_snapshot.Phase != SoftballQuizPhase.Idle)
                    {
                        _announcedZone = SoftballQuizZone.None;
                        _stableZone = _rawZone;
                        _snapshot = new SoftballQuizSnapshot
                        {
                            Phase = SoftballQuizPhase.Idle,
                            Question = _snapshot.Question,
                            RoundOrder = _snapshot.RoundOrder,
                            Zone = _snapshot.Zone,
                            Judgment = _snapshot.Judgment,
                            PhaseStartedAt = now
                        };
                        changed = _snapshot;
                    }
                    _log.LogDebug("[QUIZ] 收到活动结束语（50329012）");
                }
                else if (msgId >= OpeningMsgIdStart && msgId < QuestionMsgIdMin)
                {
                    _log.LogDebug($"[QUIZ] 收到活动开场/提示消息 {msgId}");
                }
            }

            if (changed != null) SnapshotChanged?.Invoke(changed);
            if (announced != null) RaiseJudgment(announced);
        }

        private void OnSelfPose(SelfWorldPose pose)
        {
            if (_disposed) return;
            lock (_gate)
            {
                _lastPose = pose;
                var raw = DetermineZoneLocked(pose.X, pose.Z);
                if (raw != _rawZone)
                {
                    _rawZone = raw;
                    _rawZoneSinceMs = Environment.TickCount64;
                }
            }
        }

        // ───────────── 状态机（均需持有 _gate）─────────────

        private void StartQuestionLocked(SoftballQuizQuestion question, string roundOrder, DateTime now,
            out SoftballQuizSnapshot changed, out SoftballQuizJudgmentEvent? announced)
        {
            long nowMs = Environment.TickCount64;
            SoftballQuizZone zone = _lastPose is { } pose ? DetermineZoneLocked(pose.X, pose.Z) : SoftballQuizZone.None;
            _rawZone = zone;
            _stableZone = zone;
            _rawZoneSinceMs = nowMs;
            _announcedZone = zone;

            var judgment = ComputeJudgment(question, zone);
            _snapshot = new SoftballQuizSnapshot
            {
                Phase = SoftballQuizPhase.Answering,
                Question = question,
                RoundOrder = roundOrder ?? string.Empty,
                Zone = zone,
                Judgment = judgment,
                PhaseStartedAt = now,
                PhaseDeadline = now.AddSeconds(question.AnswerSeconds)
            };
            changed = _snapshot;
            announced = zone == SoftballQuizZone.None
                ? null
                : new SoftballQuizJudgmentEvent { Question = question, Zone = zone, Judgment = judgment, IsFinal = false };

            _log.LogInfo($"[QUIZ] 出题 题库#{question.SerialNo}「{question.Title}」正确答案 {question.CorrectLine}（本轮第 {(string.IsNullOrEmpty(roundOrder) ? "?" : roundOrder)} 题）");
        }

        private void RevealAnswerLocked(SoftballQuizQuestion question, DateTime now,
            out SoftballQuizSnapshot changed, out SoftballQuizJudgmentEvent? announced)
        {
            long nowMs = Environment.TickCount64;
            SoftballQuizZone zone = _lastPose is { } pose ? DetermineZoneLocked(pose.X, pose.Z) : _stableZone;
            _rawZone = zone;
            _stableZone = zone;
            _rawZoneSinceMs = nowMs;

            var judgment = ComputeJudgment(question, zone);
            string roundOrder = _snapshot.Question?.QuestionMsgId == question.QuestionMsgId ? _snapshot.RoundOrder : string.Empty;

            announced = null;
            if (zone != SoftballQuizZone.None && _announcedZone != zone)
            {
                _announcedZone = zone;
                announced = new SoftballQuizJudgmentEvent { Question = question, Zone = zone, Judgment = judgment, IsFinal = true };
            }
            else if (zone == SoftballQuizZone.None)
            {
                _announcedZone = SoftballQuizZone.None;
            }

            _snapshot = new SoftballQuizSnapshot
            {
                Phase = SoftballQuizPhase.Revealed,
                Question = question,
                RoundOrder = roundOrder,
                Zone = zone,
                Judgment = judgment,
                PhaseStartedAt = now,
                PhaseDeadline = now.AddSeconds(question.RevealSeconds)
            };
            changed = _snapshot;

            _log.LogInfo($"[QUIZ] 公布答案 题库#{question.SerialNo} 正确答案 {question.CorrectLine}，玩家站区 {ZoneLabel(zone)}，判定 {JudgmentLabel(judgment)}");
        }

        private void OnTimer()
        {
            if (_disposed) return;

            SoftballQuizSnapshot? changed = null;
            SoftballQuizJudgmentEvent? announced = null;
            DateTime now = DateTime.Now;
            long nowMs = Environment.TickCount64;

            lock (_gate)
            {
                var snap = _snapshot;

                // 1) 阶段超时兜底：答案消息丢失时，20s 自动进入公布阶段；8s 后自动回到 Idle
                if (snap.Phase == SoftballQuizPhase.Answering && snap.Question != null && snap.PhaseDeadline is { } answerDeadline && now >= answerDeadline)
                {
                    RevealAnswerLocked(snap.Question, now, out changed, out announced);
                    snap = _snapshot;
                }
                else if (snap.Phase == SoftballQuizPhase.Revealed && snap.PhaseDeadline is { } revealDeadline && now >= revealDeadline)
                {
                    _announcedZone = SoftballQuizZone.None;
                    _stableZone = _rawZone;
                    _snapshot = new SoftballQuizSnapshot
                    {
                        Phase = SoftballQuizPhase.Idle,
                        Question = snap.Question,
                        RoundOrder = snap.RoundOrder,
                        Zone = snap.Zone,
                        Judgment = snap.Judgment,
                        PhaseStartedAt = now,
                        PhaseDeadline = null
                    };
                    changed = _snapshot;
                    snap = _snapshot;
                }

                // 2) 稳定站区判定：只有持续站在同一区块 ≥ HoldMs 才确认，避免路过/边缘抖动误播报
                if ((snap.Phase == SoftballQuizPhase.Answering || snap.Phase == SoftballQuizPhase.Revealed) && snap.Question != null)
                {
                    int holdMs = Math.Clamp(_config.Current.SoftballQuizHoldMs, 0, 5000);
                    if (_rawZone != _stableZone && nowMs - _rawZoneSinceMs >= holdMs)
                    {
                        _stableZone = _rawZone;
                        if (_stableZone == SoftballQuizZone.None)
                        {
                            _announcedZone = SoftballQuizZone.None;
                            if (snap.Zone != SoftballQuizZone.None || snap.Judgment != SoftballQuizJudgment.None)
                            {
                                _snapshot = new SoftballQuizSnapshot
                                {
                                    Phase = snap.Phase,
                                    Question = snap.Question,
                                    RoundOrder = snap.RoundOrder,
                                    Zone = SoftballQuizZone.None,
                                    Judgment = SoftballQuizJudgment.None,
                                    PhaseStartedAt = snap.PhaseStartedAt,
                                    PhaseDeadline = snap.PhaseDeadline
                                };
                                changed = _snapshot;
                                snap = _snapshot;
                            }
                        }
                        else
                        {
                            var judgment = ComputeJudgment(snap.Question, _stableZone);
                            if (_stableZone != _announcedZone)
                            {
                                _announcedZone = _stableZone;
                                _snapshot = new SoftballQuizSnapshot
                                {
                                    Phase = snap.Phase,
                                    Question = snap.Question,
                                    RoundOrder = snap.RoundOrder,
                                    Zone = _stableZone,
                                    Judgment = judgment,
                                    PhaseStartedAt = snap.PhaseStartedAt,
                                    PhaseDeadline = snap.PhaseDeadline
                                };
                                changed = _snapshot;
                                snap = _snapshot;
                                announced = new SoftballQuizJudgmentEvent
                                {
                                    Question = snap.Question,
                                    Zone = _stableZone,
                                    Judgment = judgment,
                                    IsFinal = snap.Phase == SoftballQuizPhase.Revealed
                                };
                            }
                            else if (snap.Zone != _stableZone || snap.Judgment != judgment)
                            {
                                _snapshot = new SoftballQuizSnapshot
                                {
                                    Phase = snap.Phase,
                                    Question = snap.Question,
                                    RoundOrder = snap.RoundOrder,
                                    Zone = _stableZone,
                                    Judgment = judgment,
                                    PhaseStartedAt = snap.PhaseStartedAt,
                                    PhaseDeadline = snap.PhaseDeadline
                                };
                                changed = _snapshot;
                            }
                        }
                    }
                }
            }

            if (changed != null) SnapshotChanged?.Invoke(changed);
            if (announced != null) RaiseJudgment(announced);
        }

        private void RaiseJudgment(SoftballQuizJudgmentEvent e)
        {
            _log.LogInfo($"[QUIZ] 判定 题库#{e.Question.SerialNo}：站 {ZoneLabel(e.Zone)} → {JudgmentLabel(e.Judgment)}{(e.IsFinal ? "（最终）" : string.Empty)}");
            try { JudgmentEvaluated?.Invoke(e); }
            catch (Exception ex) { _log.LogDebug($"[QUIZ] 判定事件处理异常：{ex.Message}"); }
        }

        private SoftballQuizZone DetermineZoneLocked(float x, float z)
        {
            var cfg = _config.Current;
            double radius = cfg.SoftballQuizZoneRadius;
            if (radius <= 0) return SoftballQuizZone.None;
            double r2 = radius * radius;

            double dxA = x - cfg.SoftballQuizZoneACenterX;
            double dzA = z - cfg.SoftballQuizZoneACenterZ;
            if (dxA * dxA + dzA * dzA <= r2) return SoftballQuizZone.A;

            double dxB = x - cfg.SoftballQuizZoneBCenterX;
            double dzB = z - cfg.SoftballQuizZoneBCenterZ;
            if (dxB * dxB + dzB * dzB <= r2) return SoftballQuizZone.B;

            return SoftballQuizZone.None;
        }

        private static SoftballQuizJudgment ComputeJudgment(SoftballQuizQuestion question, SoftballQuizZone zone)
        {
            if (zone == SoftballQuizZone.None) return SoftballQuizJudgment.None;
            var correctZone = question.CorrectLetter == "B" ? SoftballQuizZone.B : SoftballQuizZone.A;
            return zone == correctZone ? SoftballQuizJudgment.Correct : SoftballQuizJudgment.Wrong;
        }

        public static string ZoneLabel(SoftballQuizZone zone) => zone switch
        {
            SoftballQuizZone.A => "A 区",
            SoftballQuizZone.B => "B 区",
            _ => "未在作答区"
        };

        public static string JudgmentLabel(SoftballQuizJudgment judgment) => judgment switch
        {
            SoftballQuizJudgment.Correct => "回答正确",
            SoftballQuizJudgment.Wrong => "回答错误",
            _ => "未判定"
        };

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _timer.Dispose(); } catch { }
            _engine.ShowMessageReceived -= OnShowMessage;
            _engine.SelfPoseUpdated -= OnSelfPose;
        }
    }
}