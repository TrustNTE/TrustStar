using TrustStar.Models;

namespace TrustStar.Services.RealtimeTriggers
{
    /// <summary>单帧画面识别结果（自动 C 本会话内）。</summary>
    public enum DungeonOpeningScreenObservation
    {
        /// <summary>画面无法确认（采集失败、与主界面/人物页均不匹配）。</summary>
        Unclear = 0,
        /// <summary>主界面（主界面模板命中）。</summary>
        MainInterface = 1,
        /// <summary>人物页已打开（人物图标 + 「信息」页签像素命中）。</summary>
        PanelOpen = 2,
        /// <summary>非人物页（当前阶段未做/不需要做完整主界面模板识别）。</summary>
        NotPanel = 3
    }

    public readonly record struct DungeonOpeningObservation(
        bool IsForeground,
        bool WindowGeometryValid,
        bool CaptureValid,
        bool CursorLocked,
        bool ManualPanelKeyDown,
        DungeonOpeningScreenObservation Screen);

    public enum DungeonOpeningActionKind
    {
        None = 0,
        PressOpen = 1,
        PressReopen = 2,
        PressClose = 3,
        PressCloseRetry = 4,
        Finish = 5
    }

    public readonly record struct DungeonOpeningAction(DungeonOpeningActionKind Kind)
    {
        public static readonly DungeonOpeningAction None = new(DungeonOpeningActionKind.None);
        public static readonly DungeonOpeningAction PressOpen = new(DungeonOpeningActionKind.PressOpen);
        public static readonly DungeonOpeningAction PressReopen = new(DungeonOpeningActionKind.PressReopen);
        public static readonly DungeonOpeningAction PressClose = new(DungeonOpeningActionKind.PressClose);
        public static readonly DungeonOpeningAction PressCloseRetry = new(DungeonOpeningActionKind.PressCloseRetry);
        public static readonly DungeonOpeningAction Finish = new(DungeonOpeningActionKind.Finish);
    }

    public sealed class DungeonOpeningSessionResult
    {
        public bool Success { get; init; }
        public string Status { get; init; } = string.Empty;
        public int Presses { get; init; }
        /// <summary>首按相对开场的毫秒数；没按过为 null。</summary>
        public double? FirstPressMs { get; init; }
        /// <summary>第一次关页键相对开场的毫秒数；没按过为 null。</summary>
        public double? ClosePressMs { get; init; }
        /// <summary>确认回到主界面相对开场的毫秒数；未确认返回为 null。</summary>
        public double? ReturnMs { get; init; }
        public bool StillOpenAtEnd { get; init; }
        public bool ReopenUsed { get; init; }
        public bool ReopenAndCloseShareSpent { get; init; }
        public bool ManualKeyDetected { get; init; }
    }

    /// <summary>
    /// 自动 C 本单场状态机（纯逻辑，可单测，不依赖 WPF / OpenCV / 真实时钟）：
    /// 首按延迟 → 首按 → 人物页确认/135ms 内补开 → 关页（补开过/手动抢按/画面不清先复核）
    /// → 两次主界面+光标锁定确认 → 观察至开场后约 2.4s（响应慢最多延长到约 4s）。
    /// 补开与补关共用一次机会，每场最多请求 3 次面板键；切场/失前台/窗口异常立即中止。
    /// </summary>
    public sealed class DungeonOpeningStateMachine
    {
        public const double OpeningSettleMs = 32;
        public const double CenterStableMs = 6;
        public const double CenterWaitLimitMs = 450;
        public const double FirstPressLimitMs = 500;
        public const double ReopenWindowMs = 135;
        public const double ProfileLimitMs = 750;
        public const double ReturnLimitMs = 900;
        public const double ObserveBaseMs = 2400;
        public const double ObserveHardLimitMs = 4000;
        public const double CloseRetryHoldoffMs = 80;
        public const int MaxPresses = 3;

        private enum State
        {
            Preflight,
            AwaitingPanelAfterFirstPress,
            AwaitingPanelAfterReopen,
            PressPending,
            ClosePanel,
            VerifyClosed,
            Observing,
            Finished
        }

        private readonly DungeonOpeningSessionSpec _spec;
        private readonly double _openingAtMs;
        private readonly double _firstDelayMs;

        private State _state = State.Preflight;
        private DungeonOpeningActionKind _pendingAction = DungeonOpeningActionKind.None;
        private double? _centerStableSinceMs;
        private double? _firstPressAtMs;
        private double? _lastOpenPressAtMs;
        private double? _closePressAtMs;
        private double? _returnConfirmAtMs;
        private double _lastProgressAtMs;
        private int _presses;
        private bool _extraUsed;
        private bool _reopenUsed;
        private bool _manualSeen;
        private bool _unclearSeen;
        private bool _cursorUnlockedSeen;
        private int _consecutiveMainFrames;
        private int _consecutivePanelFrames;
        private int _consecutiveReturnFrames;
        private bool _finished;
        private DungeonOpeningActionKind _lastReturnedAction = DungeonOpeningActionKind.None;

        public DungeonOpeningStateMachine(DungeonOpeningSessionSpec spec, int firstPressDelayMs)
        {
            _spec = spec ?? throw new ArgumentNullException(nameof(spec));
            if (double.IsNaN(spec.PlayAtMs) || double.IsInfinity(spec.PlayAtMs))
                throw new ArgumentOutOfRangeException(nameof(spec), "开场时间无效");
            if (firstPressDelayMs < 0 || firstPressDelayMs > DungeonOpeningKeyCatalog.MaxFirstDelayMs)
                throw new ArgumentOutOfRangeException(nameof(firstPressDelayMs));
            _openingAtMs = spec.PlayAtMs;
            _firstDelayMs = firstPressDelayMs;
            _lastProgressAtMs = _openingAtMs;
        }

        public bool IsFinished => _finished;
        public int Presses => _presses;
        public bool ExtraOpportunityUsed => _extraUsed;
        public bool ReopenUsed => _reopenUsed;
        public bool ManualKeyDetected => _manualSeen;
        public DungeonOpeningSessionResult? Result { get; private set; }
        public double FirstDelayMs => _firstDelayMs;

        /// <summary>
        /// 当前是否需要运行时调用主界面模板判断（其余阶段只需像素级人物页检测，避免 2.4s 观察期频繁模板匹配）。
        /// </summary>
        public bool NeedsMainInterfaceCheck(double nowMs)
        {
            switch (_state)
            {
                case State.Preflight:
                case State.ClosePanel:
                case State.VerifyClosed:
                    return true;
                case State.AwaitingPanelAfterFirstPress:
                    return CanAttemptReopen(nowMs);
                default:
                    return false;
            }
        }

        /// <summary>推进一次状态机；返回需要运行时执行的动作（按键请求或结束）。</summary>
        public DungeonOpeningAction Tick(double nowMs, in DungeonOpeningObservation obs)
        {
            if (double.IsNaN(nowMs) || double.IsInfinity(nowMs))
                throw new ArgumentOutOfRangeException(nameof(nowMs));
            if (_finished || _state == State.PressPending) return DungeonOpeningAction.None;
            if (_lastReturnedAction == DungeonOpeningActionKind.Finish) return DungeonOpeningAction.None;

            if (!obs.IsForeground)
                return Finish(false, "游戏窗口不在前台或切出游戏，已中止");
            if (!obs.WindowGeometryValid)
                return Finish(false, "请使用 16:9 游戏窗口");

            var screen = obs.CaptureValid ? obs.Screen : DungeonOpeningScreenObservation.Unclear;
            DungeonOpeningAction action;
            switch (_state)
            {
                case State.Preflight:
                    action = TickPreflight(nowMs, obs, screen);
                    break;
                case State.AwaitingPanelAfterFirstPress:
                case State.AwaitingPanelAfterReopen:
                    action = TickAwaitPanel(nowMs, obs, screen);
                    break;
                case State.ClosePanel:
                    action = TickClosePanel(nowMs, obs, screen);
                    break;
                case State.VerifyClosed:
                    action = TickVerifyClosed(nowMs, obs, screen);
                    break;
                case State.Observing:
                    action = TickObserving(nowMs, obs, screen);
                    break;
                default:
                    action = DungeonOpeningAction.None;
                    break;
            }
            _lastReturnedAction = action.Kind;
            return action;
        }

        /// <summary>运行时执行完一次面板键后调用；sent=false 表示按键未发送，立即以失败结束。</summary>
        public void OnPressResult(bool sent, double nowMs)
        {
            if (_finished || _state != State.PressPending) return;
            if (!sent)
            {
                Finish(false, "按键未发送（游戏窗口不可用或前台保护阻止）");
                return;
            }

            var action = _pendingAction;
            _pendingAction = DungeonOpeningActionKind.None;
            _presses++;
            _lastProgressAtMs = nowMs;
            ResetSequenceCounters();
            switch (action)
            {
                case DungeonOpeningActionKind.PressOpen:
                    _firstPressAtMs = nowMs;
                    _lastOpenPressAtMs = nowMs;
                    _state = State.AwaitingPanelAfterFirstPress;
                    break;
                case DungeonOpeningActionKind.PressReopen:
                    _extraUsed = true;
                    _reopenUsed = true;
                    _lastOpenPressAtMs = nowMs;
                    _state = State.AwaitingPanelAfterReopen;
                    break;
                case DungeonOpeningActionKind.PressClose:
                    _closePressAtMs = nowMs;
                    _state = State.VerifyClosed;
                    break;
                case DungeonOpeningActionKind.PressCloseRetry:
                    _extraUsed = true;
                    _closePressAtMs = nowMs;
                    _state = State.VerifyClosed;
                    break;
                default:
                    Finish(false, "内部状态异常，已中止");
                    break;
            }
        }

        private DungeonOpeningAction EmitPress(DungeonOpeningActionKind kind)
        {
            _pendingAction = kind;
            _state = State.PressPending;
            return new DungeonOpeningAction(kind);
        }

        private void ResetSequenceCounters()
        {
            _consecutiveMainFrames = 0;
            _consecutivePanelFrames = 0;
            _consecutiveReturnFrames = 0;
        }

        private bool CanAttemptReopen(double nowMs)
        {
            return _state == State.AwaitingPanelAfterFirstPress
                   && _firstDelayMs == 0
                   && !_extraUsed
                   && _presses == 1
                   && _firstPressAtMs.HasValue
                   && !_manualSeen
                   && !_cursorUnlockedSeen
                   && nowMs - _openingAtMs <= ReopenWindowMs;
        }

        private double EffectiveDeadlineMs()
        {
            double hard = _openingAtMs + ObserveHardLimitMs;
            double baseDeadline = _openingAtMs + ObserveBaseMs;
            double progressDeadline = _lastProgressAtMs + ReturnLimitMs;
            return Math.Min(hard, Math.Max(baseDeadline, progressDeadline));
        }

        private DungeonOpeningAction TickPreflight(double nowMs, in DungeonOpeningObservation obs, DungeonOpeningScreenObservation screen)
        {
            // 首按前只记录光标回中稳定起点；此时光标还没回中属于正常情况，不算「位移」
            if (obs.CursorLocked)
            {
                _centerStableSinceMs ??= nowMs;
            }
            else
            {
                _centerStableSinceMs = null;
            }

            if (obs.ManualPanelKeyDown)
            {
                _manualSeen = true;
                _consecutiveMainFrames = 0;
                if (screen == DungeonOpeningScreenObservation.PanelOpen)
                {
                    _state = State.ClosePanel;
                    _lastProgressAtMs = nowMs;
                    ResetSequenceCounters();
                }
                return DungeonOpeningAction.None;
            }

            double firstDeadline = _openingAtMs + FirstPressLimitMs;
            if (nowMs > firstDeadline)
                return Finish(false, "错过开场时机，已停止");

            if (screen == DungeonOpeningScreenObservation.PanelOpen)
            {
                // 人物页已经打开：不按首开，走协助关页（需要复核）
                _state = State.ClosePanel;
                _lastProgressAtMs = nowMs;
                ResetSequenceCounters();
                return DungeonOpeningAction.None;
            }

            if (screen != DungeonOpeningScreenObservation.MainInterface)
            {
                if (screen == DungeonOpeningScreenObservation.Unclear) _unclearSeen = true;
                if (!obs.CursorLocked && nowMs - _openingAtMs > CenterWaitLimitMs)
                    return Finish(false, "读秒面板未退场，已停止");
                return DungeonOpeningAction.None;
            }

            if (!obs.CursorLocked || !_centerStableSinceMs.HasValue)
            {
                if (nowMs - _openingAtMs > CenterWaitLimitMs && !obs.CursorLocked)
                    return Finish(false, "读秒面板未退场，已停止");
                return DungeonOpeningAction.None;
            }

            double earliest = Math.Max(_openingAtMs + OpeningSettleMs, _centerStableSinceMs.Value + CenterStableMs) + _firstDelayMs;
            if (nowMs >= earliest)
                return EmitPress(DungeonOpeningActionKind.PressOpen);
            return DungeonOpeningAction.None;
        }

        private DungeonOpeningAction TickAwaitPanel(double nowMs, in DungeonOpeningObservation obs, DungeonOpeningScreenObservation screen)
        {
            if (!obs.CursorLocked)
            {
                _cursorUnlockedSeen = true;
                _centerStableSinceMs = null;
            }
            else if (_centerStableSinceMs == null)
            {
                _centerStableSinceMs = nowMs;
            }

            if (obs.ManualPanelKeyDown)
            {
                _manualSeen = true;
                _consecutiveMainFrames = 0;
                if (screen == DungeonOpeningScreenObservation.PanelOpen)
                {
                    _state = State.ClosePanel;
                    _lastProgressAtMs = nowMs;
                    ResetSequenceCounters();
                }
                return DungeonOpeningAction.None;
            }

            if (screen == DungeonOpeningScreenObservation.PanelOpen)
            {
                _lastProgressAtMs = nowMs;
                _state = State.ClosePanel;
                ResetSequenceCounters();
                return DungeonOpeningAction.None;
            }

            if (screen == DungeonOpeningScreenObservation.Unclear)
            {
                _unclearSeen = true;
                _consecutiveMainFrames = 0;
            }
            else if (screen == DungeonOpeningScreenObservation.MainInterface)
            {
                if (CanAttemptReopen(nowMs) && obs.CursorLocked)
                {
                    _consecutiveMainFrames++;
                    if (_consecutiveMainFrames >= 2 && nowMs - _openingAtMs <= ReopenWindowMs)
                        return EmitPress(DungeonOpeningActionKind.PressReopen);
                }
                else
                {
                    _consecutiveMainFrames = 0;
                }
            }
            else
            {
                _consecutiveMainFrames = 0;
            }

            double panelDeadline = (_lastOpenPressAtMs ?? _firstPressAtMs ?? _openingAtMs) + ProfileLimitMs;
            if (nowMs > panelDeadline)
            {
                if (_cursorUnlockedSeen && !obs.CursorLocked)
                    return Finish(false, "未确认人物页，鼠标已离开中心，已停止");
                return Finish(false, "未确认人物页，已停止");
            }
            return DungeonOpeningAction.None;
        }

        private DungeonOpeningAction TickClosePanel(double nowMs, in DungeonOpeningObservation obs, DungeonOpeningScreenObservation screen)
        {
            if (obs.ManualPanelKeyDown) _manualSeen = true;

            if (screen == DungeonOpeningScreenObservation.PanelOpen)
            {
                _consecutiveReturnFrames = 0;
                _lastProgressAtMs = nowMs;
                if (!obs.ManualPanelKeyDown)
                {
                    _consecutivePanelFrames++;
                    // 补开过、手动抢按或画面不清时，关页前要求连续两帧确认人物页
                    int required = (_reopenUsed || _manualSeen || _unclearSeen) ? 2 : 1;
                    if (_consecutivePanelFrames >= required)
                    {
                        if (nowMs > EffectiveDeadlineMs())
                            return Finish(false, "人物页仍开着，观察已结束，请手动关闭");
                        return EmitPress(DungeonOpeningActionKind.PressClose);
                    }
                }
                if (nowMs > EffectiveDeadlineMs() && !obs.ManualPanelKeyDown)
                    return Finish(false, "人物页仍开着，观察已结束，请手动关闭");
                return DungeonOpeningAction.None;
            }

            _consecutivePanelFrames = 0;

            if (screen == DungeonOpeningScreenObservation.MainInterface && !obs.ManualPanelKeyDown && obs.CursorLocked)
            {
                _consecutiveReturnFrames++;
                if (_consecutiveReturnFrames >= 2)
                {
                    // 还没发关页键，人物页已经恢复主界面（例如玩家自己关闭）
                    EnterObservingAfterReturn(nowMs);
                    return _finished ? DungeonOpeningAction.Finish : DungeonOpeningAction.None;
                }
                return DungeonOpeningAction.None;
            }

            _consecutiveReturnFrames = 0;
            if (screen == DungeonOpeningScreenObservation.Unclear) _unclearSeen = true;
            if (nowMs > EffectiveDeadlineMs() && !obs.ManualPanelKeyDown)
                return Finish(false, "人物页仍开着，观察已结束，请手动关闭");
            return DungeonOpeningAction.None;
        }

        private DungeonOpeningAction TickVerifyClosed(double nowMs, in DungeonOpeningObservation obs, DungeonOpeningScreenObservation screen)
        {
            if (obs.ManualPanelKeyDown) _manualSeen = true;
            double closeAt = _closePressAtMs ?? _openingAtMs;
            double verifyDeadline = Math.Min(closeAt + ReturnLimitMs, _openingAtMs + ObserveHardLimitMs);

            if (screen == DungeonOpeningScreenObservation.PanelOpen)
            {
                _consecutiveReturnFrames = 0;
                _consecutivePanelFrames++;
                _lastProgressAtMs = nowMs;

                if (!obs.ManualPanelKeyDown && nowMs - closeAt >= CloseRetryHoldoffMs
                    && !_extraUsed && _presses < MaxPresses && nowMs <= EffectiveDeadlineMs())
                {
                    // 关页键后人物页仍在（且补开/补关机会未用）：补关一次（与补开共用机会）
                    return EmitPress(DungeonOpeningActionKind.PressCloseRetry);
                }

                if (nowMs > verifyDeadline)
                    return Finish(false, "人物页仍开着，请手动关闭", stillOpen: true);
                return DungeonOpeningAction.None;
            }

            _consecutivePanelFrames = 0;

            if (screen == DungeonOpeningScreenObservation.MainInterface && obs.CursorLocked)
            {
                _consecutiveReturnFrames++;
                _lastProgressAtMs = nowMs;
                if (_consecutiveReturnFrames >= 2)
                {
                    EnterObservingAfterReturn(nowMs);
                    return _finished ? DungeonOpeningAction.Finish : DungeonOpeningAction.None;
                }
                return DungeonOpeningAction.None;
            }

            _consecutiveReturnFrames = 0;
            if (screen == DungeonOpeningScreenObservation.Unclear) _unclearSeen = true;
            if (nowMs > verifyDeadline)
                return Finish(false, "已按面板键，未确认返回主界面，请检查画面");
            return DungeonOpeningAction.None;
        }

        private void EnterObservingAfterReturn(double nowMs)
        {
            _returnConfirmAtMs = nowMs;
            _lastProgressAtMs = nowMs;
            ResetSequenceCounters();
            if (nowMs >= _openingAtMs + ObserveBaseMs)
            {
                FinishSuccess();
                return;
            }
            _state = State.Observing;
        }

        private DungeonOpeningAction TickObserving(double nowMs, in DungeonOpeningObservation obs, DungeonOpeningScreenObservation screen)
        {
            if (obs.ManualPanelKeyDown) _manualSeen = true;

            if (screen == DungeonOpeningScreenObservation.PanelOpen)
            {
                _lastProgressAtMs = nowMs;
                // 观察期间人物页又被打开（含玩家手动打开）：还有机会就复核后协助关闭，否则等观察结束提示手动关闭
                if (!_extraUsed && _presses < MaxPresses && nowMs <= EffectiveDeadlineMs())
                {
                    _state = State.ClosePanel;
                    ResetSequenceCounters();
                    return DungeonOpeningAction.None;
                }
            }
            else
            {
                ResetSequenceCounters();
            }

            if (nowMs >= _openingAtMs + ObserveBaseMs)
            {
                if (screen == DungeonOpeningScreenObservation.PanelOpen)
                    return Finish(false, "人物页仍开着，请手动关闭", stillOpen: true);
                return FinishSuccess();
            }
            return DungeonOpeningAction.None;
        }

        private DungeonOpeningAction FinishSuccess()
        {
            string status;
            if (_firstPressAtMs.HasValue)
            {
                var parts = new List<string>(4) { $"{_presses} 次面板键" };
                parts.Add($"首按 +{RelativeRoundedMs(_firstPressAtMs)} ms");
                if (_closePressAtMs.HasValue) parts.Add($"关页 +{RelativeRoundedMs(_closePressAtMs)} ms");
                if (_returnConfirmAtMs.HasValue) parts.Add($"确认 +{RelativeRoundedMs(_returnConfirmAtMs)} ms");
                status = $"已返回主界面（{string.Join("，", parts)}）";
            }
            else
            {
                status = _presses > 0
                    ? $"人物页已关闭（{_presses} 次面板键）"
                    : "人物页已关闭（无需按键）";
            }
            return Finish(true, status);
        }

        private double? RelativeMs(double? absoluteMs) => absoluteMs.HasValue ? absoluteMs.Value - _openingAtMs : null;

        private int RelativeRoundedMs(double? absoluteMs) => absoluteMs.HasValue ? (int)Math.Round(absoluteMs.Value - _openingAtMs) : 0;

        private DungeonOpeningAction Finish(bool success, string status, bool stillOpen = false)
        {
            _finished = true;
            _state = State.Finished;
            _pendingAction = DungeonOpeningActionKind.None;
            Result = new DungeonOpeningSessionResult
            {
                Success = success,
                Status = status,
                Presses = _presses,
                FirstPressMs = RelativeMs(_firstPressAtMs),
                ClosePressMs = RelativeMs(_closePressAtMs),
                ReturnMs = RelativeMs(_returnConfirmAtMs),
                StillOpenAtEnd = stillOpen,
                ReopenUsed = _reopenUsed,
                ReopenAndCloseShareSpent = _extraUsed,
                ManualKeyDetected = _manualSeen
            };
            return DungeonOpeningAction.Finish;
        }
    }
}
