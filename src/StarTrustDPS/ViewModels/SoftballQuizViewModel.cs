using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models;
using StarTrustDPS.Services;
using StarTrustDPS.Services.Capture;
using StarTrustDPS.Services.Implementations;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.Views.Pages;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 「软弹弹问答时间」页 ViewModel：
    /// 1) 管理游戏窗口绑定（IGameWindowBindingService）与遮罩显隐（IWindowService → OverlayHostWindow）；
    /// 2) 把 ISoftballQuizService 的状态机快照/判定转换为页面与遮罩的展示属性；
    /// 3) 判定事件到达时调用 ISoftballQuizVoiceService 播报「正确/错误」，并写入最近播报日志；
    /// 4) 提供作答区坐标校准与题库重载等操作。
    /// 注意：在 App 启动时即被解析为单例，未打开页面也会持续驱动遮罩与倒计时。
    /// </summary>
    public partial class SoftballQuizViewModel : ObservableObject, IDisposable, ICaptureBusinessModule
    {
        private const int MaxEventRows = 40;
        private const int AutoBindIntervalMs = 1500;

        private readonly ISoftballQuizService _quiz;
        private readonly IGameWindowBindingService _binding;
        private readonly ISoftballQuizVoiceService _voice;
        private readonly IConfigService _config;
        private readonly IWindowService _windowService;
        private readonly IDpsEngine _engine;
        private readonly CaptureBusinessLifecycleService _lifecycle;
        private readonly ILogService _log;
        private readonly DispatcherTimer _timer;

        private SoftballQuizSnapshot _snapshot = SoftballQuizSnapshot.Empty;
        private bool _overlayShown;
        private bool _previewActive;
        private DateTime _previewDeadline;
        private int _lastVoiceHintSecond = -1;
        private long _lastAutoBindAttemptMs;
        private bool _autoBindEnabled = true;
        private bool _disposed;
        [ThreadStatic] private static string? _pendingCueText;

        public SoftballQuizOverlayViewModel Overlay { get; }

        public ObservableCollection<SoftballQuizEventRowViewModel> EventRows { get; } = new();

        /// <summary>遮罩位置下拉框选项：左上 / 中上 / 右上 / 正中 / 左下 / 中下 / 右下。</summary>
        public IReadOnlyList<OverlayAnchorOption> OverlayAnchorOptions { get; } =
            OverlayLayout.AllAnchors.Select(a => new OverlayAnchorOption(a)).ToList();

        // ── 版本活动运行状态 ──
        /// <summary>版本活动「启动/停止」控制：默认不启动，需用户手动启动且依赖截图引擎；停止后不再显示答题遮罩、不再播报判定语音。</summary>
        [ObservableProperty] private bool _isActivityRunning;

        public bool StartActivity()
        {
            if (!EngineGuard.EnsureReady()) return false;
            IsActivityRunning = true;
            OperationMessage = "软弹弹问答时间已启动：抓包识别、游戏遮罩与语音播报已生效";
            return true;
        }

        public void StopActivity()
        {
            bool wasActive = IsActivityRunning || _previewActive || _overlayShown;
            IsActivityRunning = false;
            _previewActive = false;
            PreviewButtonText = "预览遮罩";
            if (_overlayShown)
            {
                _windowService.HideSoftballQuizOverlay();
                _overlayShown = false;
            }
            try { _voice.Stop(); } catch { }
            if (wasActive) OperationMessage = "软弹弹问答已停止：已隐藏答题遮罩并暂停判定语音";
        }

        public string BusinessName => "软弹弹问答";

        /// <summary>截图引擎停止时终止软弹弹问答：关闭活动开关、隐藏遮罩、停止语音并清空当前题目状态。</summary>
        public bool StopForCaptureEngineStopped()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                if (dispatcher.HasShutdownStarted) return false;
                return (bool)dispatcher.Invoke(new Func<bool>(StopForCaptureEngineStopped));
            }

            if (_disposed) return false;
            bool wasActive = IsActivityRunning || _previewActive || _overlayShown;
            StopActivity();
            if (!wasActive) return false;

            _quiz.Reset();
            OperationMessage = "截图引擎已停止，软弹弹问答已自动终止";
            _log.LogInfo("[软弹弹问答] 截图引擎已停止，已终止问答业务并隐藏遮罩");
            return true;
        }

        // ── 标题 / 状态 ──
        [ObservableProperty] private string _headerBadgeText = "题库加载中…";
        [ObservableProperty] private string _bankStatusText = string.Empty;
        [ObservableProperty] private string _captureStatusText = "抓包：检查中…";
        [ObservableProperty] private bool _isCapturing;

        // ── 游戏窗口绑定 ──
        [ObservableProperty] private bool _isWindowBound;
        [ObservableProperty] private string _windowStatusText = "未绑定 · 正在自动查找《星痕共鸣》窗口…";
        [ObservableProperty] private string _windowBoundsText = "—";

        // ── 遮罩 / 语音开关 ──
        [ObservableProperty] private bool _showOverlay;
        [ObservableProperty] private bool _voiceEnabled;
        [ObservableProperty] private string _selectedOverlayAnchor = nameof(OverlayAnchor.Center);
        [ObservableProperty] private string _overlayLayoutHintText = "遮罩只覆盖题目卡片区域（非全屏遮罩），位置相对游戏客户区计算";
        [ObservableProperty] private string _gameWindowSizeText = "游戏窗口大小：—";
        [ObservableProperty] private string _previewButtonText = "预览遮罩";
        [ObservableProperty] private string _voiceHintText = string.Empty;
        [ObservableProperty] private string _lastCueText = "尚无播报";
        [ObservableProperty] private string _operationMessage = string.Empty;

        // ── 当前题目 / 判定 ──
        [ObservableProperty] private bool _hasQuestion;
        [ObservableProperty] private string _questionMetaText = "等待出题…";
        [ObservableProperty] private string _questionTitleText = "尚未收到题目推送（抓包收到出题消息后，此处与游戏窗口遮罩自动显示）";
        [ObservableProperty] private string _optionAText = "A. —";
        [ObservableProperty] private string _optionBText = "B. —";
        [ObservableProperty] private bool _isOptionACorrect;
        [ObservableProperty] private bool _isOptionBCorrect;
        [ObservableProperty] private string _answerLineText = "正确答案：—";
        [ObservableProperty] private string _phaseText = "等待出题";
        [ObservableProperty] private string _countdownText = "—";
        [ObservableProperty] private string _zoneText = "你当前所在：尚未收到自身坐标";
        [ObservableProperty] private string _judgmentText = "—";
        /// <summary>"None" / "Correct" / "Wrong"，页面与遮罩用它切换配色。</summary>
        [ObservableProperty] private string _judgmentKind = "None";

        // ── 判定参数（可校准） ──
        [ObservableProperty] private double _zoneACenterX;
        [ObservableProperty] private double _zoneACenterZ;
        [ObservableProperty] private double _zoneBCenterX;
        [ObservableProperty] private double _zoneBCenterZ;
        [ObservableProperty] private double _zoneRadius;
        [ObservableProperty] private int _holdMs;
        [ObservableProperty] private string _selfPoseText = "自身坐标：尚未收到";
        [ObservableProperty] private bool _canUsePose;

        public SoftballQuizViewModel(
            ISoftballQuizService quiz,
            IGameWindowBindingService binding,
            ISoftballQuizVoiceService voice,
            SoftballQuizOverlayViewModel overlay,
            IConfigService config,
            IWindowService windowService,
            IDpsEngine engine,
            CaptureBusinessLifecycleService lifecycle,
            ILogService log)
        {
            _quiz = quiz;
            _binding = binding;
            _voice = voice;
            Overlay = overlay;
            _config = config;
            _windowService = windowService;
            _engine = engine;
            _lifecycle = lifecycle;
            _log = log;

            var cfg = _config.Current;
            _showOverlay = cfg.SoftballQuizOverlayEnabled;
            _voiceEnabled = cfg.SoftballQuizVoiceEnabled;
            _zoneACenterX = cfg.SoftballQuizZoneACenterX;
            _zoneACenterZ = cfg.SoftballQuizZoneACenterZ;
            _zoneBCenterX = cfg.SoftballQuizZoneBCenterX;
            _zoneBCenterZ = cfg.SoftballQuizZoneBCenterZ;
            _zoneRadius = cfg.SoftballQuizZoneRadius;
            _holdMs = cfg.SoftballQuizHoldMs;

            OverlayAnchor overlayAnchor = OverlayLayout.ParseOrDefault(cfg.SoftballQuizOverlayAnchor);
            _selectedOverlayAnchor = overlayAnchor.ToString();
            _windowService.SetSoftballQuizOverlayAnchor(overlayAnchor);
            Overlay.UpdateGameWindowInfo(0, 0, overlayAnchor);

            _voice.IsEnabled = _voiceEnabled;
            _voice.IsTtsFallbackEnabled = cfg.SoftballQuizVoiceTtsFallback;

            _quiz.SnapshotChanged += OnSnapshotChanged;
            _quiz.JudgmentEvaluated += OnJudgmentEvaluated;
            _voice.CuePlayed += OnVoiceCuePlayed;
            _binding.BindingChanged += OnBindingChanged;
            _binding.BoundsChanged += OnBindingBoundsChanged;
            _engine.StateChanged += OnEngineStateChanged;

            RefreshBankStatus();
            RefreshEngineState();
            RefreshWindowState();
            RefreshVoiceHint();
            ApplySnapshot(_quiz.Snapshot);

            _timer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(100)
            };
            _timer.Tick += OnTimerTick;
            _timer.Start();
            _lifecycle.Register(this);
        }

        // ───────────── 事件订阅（来自后台线程，统一切 UI）─────────────

        private void OnSnapshotChanged(SoftballQuizSnapshot snapshot) => RunOnUi(() =>
        {
            _snapshot = snapshot;
            // 答题开始还没绑定时立刻补一次自动查找（平时由定时器每 1.5 秒自动探测）
            if (snapshot.IsActive && _autoBindEnabled && !_binding.IsBound) TryAutoBindGameWindow(force: true);
            ApplySnapshot(snapshot);
        });

        private void OnJudgmentEvaluated(SoftballQuizJudgmentEvent e)
        {
            if (!IsActivityRunning) return;
            // 语音直接在抓包/定时器线程触发：VoiceService 内部会自己切 UI 线程播放文件或在后台线程 TTS
            string voiceText;
            if (_voice.IsEnabled)
            {
                _pendingCueText = null;
                _voice.Play(e.Judgment == SoftballQuizJudgment.Correct ? SoftballQuizVoiceCue.Correct : SoftballQuizVoiceCue.Wrong);
                voiceText = _pendingCueText ?? _voice.DescribeCueSource(e.Judgment == SoftballQuizJudgment.Correct ? SoftballQuizVoiceCue.Correct : SoftballQuizVoiceCue.Wrong);
            }
            else
            {
                voiceText = "语音播报已关闭";
            }

            var row = new SoftballQuizEventRowViewModel
            {
                TimeText = DateTime.Now.ToString("HH:mm:ss"),
                QuestionText = $"#{e.Question.SerialNo} {e.Question.Title}",
                ZoneText = SoftballQuizService.ZoneLabel(e.Zone),
                JudgmentText = (e.Judgment == SoftballQuizJudgment.Correct ? "回答正确 ✓" : "回答错误 ✗") + (e.IsFinal ? "（最终）" : string.Empty),
                VoiceText = voiceText,
                JudgmentKind = e.Judgment == SoftballQuizJudgment.Correct ? "Correct" : "Wrong"
            };
            RunOnUi(() => AddEventRow(row));
        }

        private void OnVoiceCuePlayed(string description)
        {
            _pendingCueText = description;
            RunOnUi(() => LastCueText = $"最近播报：{description}");
        }

        private void OnBindingChanged() => RunOnUi(RefreshWindowState);
        private void OnBindingBoundsChanged() => RunOnUi(RefreshWindowState);
        private void OnEngineStateChanged() => RunOnUi(RefreshEngineState);

        // ───────────── 定时驱动：倒计时 / 自身坐标 / 遮罩显隐 ─────────────

        private void OnTimerTick(object? sender, EventArgs e)
        {
            if (_disposed) return;
            DateTime now = DateTime.Now;
            var snapshot = _quiz.Snapshot;

            // 自动绑定游戏窗口句柄：启动后/游戏重新打开后无需手动点「绑定游戏窗口」，每 1.5 秒探测一次
            TryAutoBindGameWindow();

            UpdateTimeDependentUi(snapshot, now);

            // 预览 20 秒后自动关闭
            if (_previewActive && now >= _previewDeadline)
            {
                _previewActive = false;
                PreviewButtonText = "预览遮罩";
                OperationMessage = "遮罩预览已自动关闭";
            }

            bool realActive = snapshot.IsActive && IsActivityRunning;
            bool previewNow = _previewActive && !realActive;
            SoftballQuizSnapshot? overlaySnapshot = null;
            if (realActive) overlaySnapshot = snapshot;
            else if (previewNow) overlaySnapshot = BuildPreviewSnapshot(now);

            if (overlaySnapshot != null)
                Overlay.Update(overlaySnapshot, now, previewNow);

            // 把游戏窗口客户区宽高与当前遮罩位置传给遮罩 VM（布局由 OverlayHostWindow 按同一份客户区数据计算）
            WindowClientBounds clientBounds = _binding.ClientBounds;
            Overlay.UpdateGameWindowInfo(clientBounds.Width, clientBounds.Height, CurrentOverlayAnchor);

            bool shouldShow = ShowOverlay && _binding.IsBound && _binding.IsGameVisible && overlaySnapshot != null;
            if (shouldShow && !_overlayShown)
            {
                _windowService.ShowSoftballQuizOverlay();
                _overlayShown = true;
            }
            else if (!shouldShow && _overlayShown)
            {
                _windowService.HideSoftballQuizOverlay();
                _overlayShown = false;
            }

            // 题目/选项文字变化会改变卡片高度，遮罩显示期间持续校准卡片位置与尺寸（无变化时宿主会跳过 SetWindowPos）
            if (_overlayShown) _windowService.RefreshSoftballQuizOverlay();

            // 音源说明（语音文件可能随时被替换）每秒刷新一次
            int second = now.Second;
            if (second != _lastVoiceHintSecond)
            {
                _lastVoiceHintSecond = second;
                RefreshVoiceHint();
            }
        }

        private void UpdateTimeDependentUi(SoftballQuizSnapshot snapshot, DateTime now)
        {
            if (snapshot.IsActive && snapshot.PhaseDeadline is { } deadline)
            {
                double remain = Math.Max(0, (deadline - now).TotalSeconds);
                PhaseText = snapshot.Phase == SoftballQuizPhase.Revealed ? "答案公布" : "作答中";
                CountdownText = snapshot.Phase == SoftballQuizPhase.Revealed
                    ? $"公布答案 · 剩余 {remain:0} 秒"
                    : $"剩余 {remain:0} 秒";
            }
            else
            {
                PhaseText = snapshot.Question != null ? "已结束（等待下一题）" : "等待出题";
                CountdownText = "—";
            }

            if (_quiz.LastSelfPose is { } pose)
            {
                SelfPoseText = $"自身坐标：X={pose.X:0.00}  Y={pose.Y:0.00}  Z={pose.Z:0.00}";
                CanUsePose = true;
            }
            else
            {
                SelfPoseText = "自身坐标：尚未收到（需启动抓包并进入游戏，移动一下角色即可）";
                CanUsePose = false;
            }
        }

        private SoftballQuizSnapshot BuildPreviewSnapshot(DateTime now)
        {
            var q = _quiz.GetFirstQuestion();
            if (q == null) return SoftballQuizSnapshot.Empty;
            var demoZone = q.CorrectLetter == "B" ? SoftballQuizZone.B : SoftballQuizZone.A;
            return new SoftballQuizSnapshot
            {
                Phase = SoftballQuizPhase.Answering,
                Question = q,
                RoundOrder = "预览",
                Zone = demoZone,
                Judgment = SoftballQuizJudgment.Correct,
                PhaseStartedAt = _previewDeadline.AddSeconds(-20),
                PhaseDeadline = _previewDeadline
            };
        }

        // ───────────── 页面展示同步 ─────────────

        private void RefreshBankStatus()
        {
            if (_quiz.IsBankLoaded)
            {
                HeaderBadgeText = $"题库 {_quiz.QuestionCount} 题";
                BankStatusText = $"题库已加载：{_quiz.QuestionCount} 题 · {_quiz.BankFilePath}";
            }
            else
            {
                HeaderBadgeText = "题库未加载";
                BankStatusText = $"题库未加载：请检查文件 {_quiz.BankFilePath}";
            }
        }

        private void RefreshEngineState()
        {
            IsCapturing = _engine.IsCapturing;
            CaptureStatusText = IsCapturing
                ? "抓包：运行中（出题 / 公布答案 / 自身坐标均来自当前抓包链路）"
                : "抓包：未启动 · 请先到「启动」页点击启动";
        }

        private void RefreshWindowState()
        {
            IsWindowBound = _binding.IsBound;
            if (!IsWindowBound)
            {
                WindowStatusText = _autoBindEnabled
                    ? "未绑定 · 正在自动查找《星痕共鸣》窗口…（游戏启动后会自动绑定）"
                    : "未绑定 · 自动绑定已暂停（点击「绑定游戏窗口」恢复）";
                WindowBoundsText = "—";
                GameWindowSizeText = "游戏窗口大小：未绑定";
                UpdateOverlayLayoutHint();
                return;
            }

            var b = _binding.ClientBounds;
            string visible = !b.IsVisible ? "最小化/隐藏" : (b.IsForeground ? "前台" : "后台");
            WindowStatusText = $"已绑定：{_binding.WindowTitle}（0x{_binding.Handle.ToInt64():X}）";
            WindowBoundsText = $"客户区 {b.Width}×{b.Height} @({b.Left},{b.Top}) · DPI {b.DpiScale:0.##}x · {visible}";
            GameWindowSizeText = $"游戏窗口大小：{b.Width} × {b.Height} 像素（DPI {b.DpiScale:0.##}x）";
            UpdateOverlayLayoutHint();
        }

        private OverlayAnchor CurrentOverlayAnchor => OverlayLayout.ParseOrDefault(SelectedOverlayAnchor);

        private void UpdateOverlayLayoutHint()
        {
            OverlayAnchor anchor = CurrentOverlayAnchor;
            string label = OverlayLayout.Label(anchor);
            if (!_binding.IsBound)
            {
                OverlayLayoutHintText = $"当前位置：{label} · 遮罩只覆盖题目卡片区域（非全屏遮罩），绑定窗口后按游戏客户区宽高自动定位";
                return;
            }

            var b = _binding.ClientBounds;
            double scale = b.DpiScale > 0.1 ? b.DpiScale : 1.0;
            double widthDip = b.Width / scale;
            double heightDip = b.Height / scale;
            double panelWidthDip = OverlayLayout.ComputePanelWidthDip(widthDip);
            OverlayLayoutHintText = $"当前位置：{label} · 遮罩只覆盖题目卡片（宽约 {panelWidthDip:0} DIP，高随内容）· 游戏客户区 {b.Width}×{b.Height} 像素（{widthDip:0}×{heightDip:0} DIP）";
        }

        private void RefreshVoiceHint()
        {
            VoiceHintText = $"当前音源 → 正确：{_voice.DescribeCueSource(SoftballQuizVoiceCue.Correct)} ｜ 错误：{_voice.DescribeCueSource(SoftballQuizVoiceCue.Wrong)}";
        }

        private void ApplySnapshot(SoftballQuizSnapshot snapshot)
        {
            var q = snapshot.Question;
            HasQuestion = q != null;
            if (q == null)
            {
                QuestionMetaText = "等待出题…";
                QuestionTitleText = "尚未收到题目推送（抓包收到出题消息后，此处与游戏窗口遮罩自动显示）";
                OptionAText = "A. —";
                OptionBText = "B. —";
                IsOptionACorrect = false;
                IsOptionBCorrect = false;
                AnswerLineText = "正确答案：—";
                ZoneText = "你当前所在：尚未收到自身坐标";
                JudgmentText = "—";
                JudgmentKind = "None";
                return;
            }

            string order = string.IsNullOrWhiteSpace(snapshot.RoundOrder) ? string.Empty : $" · 本轮第 {snapshot.RoundOrder} 题";
            QuestionMetaText = $"题库 #{q.SerialNo}{order}";
            QuestionTitleText = q.Title;
            OptionAText = q.OptionAWithLetter;
            OptionBText = q.OptionBWithLetter;
            IsOptionACorrect = q.CorrectLetter == "A";
            IsOptionBCorrect = q.CorrectLetter == "B";
            AnswerLineText = $"正确答案：{q.CorrectLine}";

            if (_quiz.HasSelfPose)
            {
                ZoneText = snapshot.Zone switch
                {
                    SoftballQuizZone.A => "你当前所在：A 区",
                    SoftballQuizZone.B => "你当前所在：B 区",
                    _ => "你当前所在：未在作答区"
                };
            }
            else
            {
                ZoneText = "你当前所在：尚未收到自身坐标";
            }

            if (snapshot.Zone == SoftballQuizZone.None || snapshot.Judgment == SoftballQuizJudgment.None)
            {
                JudgmentKind = "None";
                JudgmentText = snapshot.IsActive
                    ? "等待站区（站到 A 区或 B 区自动判定）"
                    : "本题未在作答区 · 已结束";
            }
            else if (snapshot.Judgment == SoftballQuizJudgment.Correct)
            {
                JudgmentKind = "Correct";
                JudgmentText = snapshot.IsActive ? "回答正确 ✓" : "回答正确 ✓（本题已结束）";
            }
            else
            {
                JudgmentKind = "Wrong";
                JudgmentText = snapshot.IsActive ? "回答错误 ✗" : "回答错误 ✗（本题已结束）";
            }
        }

        private void AddEventRow(SoftballQuizEventRowViewModel row)
        {
            EventRows.Insert(0, row);
            while (EventRows.Count > MaxEventRows) EventRows.RemoveAt(EventRows.Count - 1);
        }

        // ───────────── 命令 ─────────────

        private void TryAutoBindGameWindow(bool force = false)
        {
            if (!_autoBindEnabled || _binding.IsBound) return;
            long nowMs = Environment.TickCount64;
            if (!force && nowMs - _lastAutoBindAttemptMs < AutoBindIntervalMs) return;
            _lastAutoBindAttemptMs = nowMs;
            _binding.BindToGameWindow(quiet: true);
        }

        [RelayCommand]
        private void BindWindow()
        {
            _autoBindEnabled = true;
            if (_binding.BindToGameWindow())
                OperationMessage = $"已绑定游戏窗口：0x{_binding.Handle.ToInt64():X}";
            else
                OperationMessage = "未找到《星痕共鸣》窗口：请先启动游戏（标题「星痕共鸣」/ 类名 UnityWndClass），启动后会自动绑定";
            RefreshWindowState();
        }

        [RelayCommand]
        private void UnbindWindow()
        {
            _autoBindEnabled = false;
            _binding.Unbind();
            OperationMessage = "已解除游戏窗口绑定并暂停自动绑定；点「绑定游戏窗口」可重新开启自动绑定";
            RefreshWindowState();
        }

        [RelayCommand]
        private void PreviewOverlay()
        {
            if (_previewActive)
            {
                _previewActive = false;
                PreviewButtonText = "预览遮罩";
                OperationMessage = "已关闭遮罩预览";
                return;
            }

            if (!_binding.IsBound && !_binding.BindToGameWindow())
            {
                OperationMessage = "请先绑定游戏窗口，再预览遮罩";
                RefreshWindowState();
                return;
            }
            if (_quiz.GetFirstQuestion() == null)
            {
                OperationMessage = "题库未加载，无法预览遮罩";
                return;
            }

            _previewActive = true;
            _previewDeadline = DateTime.Now.AddSeconds(20);
            PreviewButtonText = "关闭遮罩预览";
            OperationMessage = "正在游戏窗口内显示遮罩预览（只覆盖题目卡片区域，20 秒后自动关闭）";
            RefreshWindowState();
        }

        [RelayCommand]
        private void ReloadBank()
        {
            bool ok = _quiz.ReloadBank();
            RefreshBankStatus();
            ApplySnapshot(_quiz.Snapshot);
            OperationMessage = ok ? $"题库已重新加载：{_quiz.QuestionCount} 题" : "题库重新加载失败，请检查文件是否存在";
        }

        [RelayCommand]
        private void SaveCalibration()
        {
            if (!IsFinite(ZoneACenterX) || !IsFinite(ZoneACenterZ) || !IsFinite(ZoneBCenterX) || !IsFinite(ZoneBCenterZ))
            {
                OperationMessage = "坐标必须是有效数字";
                return;
            }
            if (!IsFinite(ZoneRadius) || ZoneRadius < 0.5 || ZoneRadius > 30)
            {
                OperationMessage = "判定半径需在 0.5 ~ 30 米之间";
                return;
            }
            int hold = Math.Clamp(HoldMs, 0, 5000);
            HoldMs = hold;

            var cfg = _config.Current;
            cfg.SoftballQuizZoneACenterX = ZoneACenterX;
            cfg.SoftballQuizZoneACenterZ = ZoneACenterZ;
            cfg.SoftballQuizZoneBCenterX = ZoneBCenterX;
            cfg.SoftballQuizZoneBCenterZ = ZoneBCenterZ;
            cfg.SoftballQuizZoneRadius = ZoneRadius;
            cfg.SoftballQuizHoldMs = hold;
            _config.Save();
            _quiz.RefreshZoneConfig();

            OperationMessage = $"判定参数已保存并生效：A({ZoneACenterX:0.00}, {ZoneACenterZ:0.00}) · B({ZoneBCenterX:0.00}, {ZoneBCenterZ:0.00}) · 半径 {ZoneRadius:0.00}m · 稳定 {hold}ms";
        }

        [RelayCommand]
        private void SetZoneACenter()
        {
            if (_quiz.LastSelfPose is not { } pose)
            {
                OperationMessage = "尚未收到自身坐标：请先绑定游戏窗口并启动抓包，进入游戏后移动一下角色";
                return;
            }
            ZoneACenterX = Math.Round(pose.X, 2);
            ZoneACenterZ = Math.Round(pose.Z, 2);
            SaveCalibration();
        }

        [RelayCommand]
        private void SetZoneBCenter()
        {
            if (_quiz.LastSelfPose is not { } pose)
            {
                OperationMessage = "尚未收到自身坐标：请先绑定游戏窗口并启动抓包，进入游戏后移动一下角色";
                return;
            }
            ZoneBCenterX = Math.Round(pose.X, 2);
            ZoneBCenterZ = Math.Round(pose.Z, 2);
            SaveCalibration();
        }

        [RelayCommand]
        private void ResetQuiz()
        {
            _previewActive = false;
            PreviewButtonText = "预览遮罩";
            _quiz.Reset();
            EventRows.Clear();
            OperationMessage = "已清除当前题目与判定状态";
        }

        [RelayCommand]
        private async Task GoStartPageAsync()
        {
            await _windowService.ShowPageAsync(typeof(StartPage));
        }

        // ───────────── 开关变更：写配置 ─────────────

        partial void OnShowOverlayChanged(bool value)
        {
            _config.Current.SoftballQuizOverlayEnabled = value;
            _config.Save();
        }

        partial void OnSelectedOverlayAnchorChanged(string value)
        {
            OverlayAnchor anchor = OverlayLayout.ParseOrDefault(value);
            string normalized = anchor.ToString();
            if (!string.Equals(value, normalized, StringComparison.Ordinal))
            {
                SelectedOverlayAnchor = normalized;
                return;
            }

            _config.Current.SoftballQuizOverlayAnchor = normalized;
            _config.Save();
            _windowService.SetSoftballQuizOverlayAnchor(anchor);
            Overlay.UpdateGameWindowInfo(_binding.ClientWidth, _binding.ClientHeight, anchor);
            UpdateOverlayLayoutHint();
            OperationMessage = $"遮罩位置已切换：{OverlayLayout.Label(anchor)}（只遮罩题目卡片区域）";
        }

        partial void OnVoiceEnabledChanged(bool value)
        {
            _voice.IsEnabled = value;
            _config.Current.SoftballQuizVoiceEnabled = value;
            _config.Save();
            RefreshVoiceHint();
        }

        // ───────────── 工具 ─────────────

        private void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifecycle.Unregister(this); } catch { }
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            _quiz.SnapshotChanged -= OnSnapshotChanged;
            _quiz.JudgmentEvaluated -= OnJudgmentEvaluated;
            _voice.CuePlayed -= OnVoiceCuePlayed;
            _binding.BindingChanged -= OnBindingChanged;
            _binding.BoundsChanged -= OnBindingBoundsChanged;
            _engine.StateChanged -= OnEngineStateChanged;
            if (_overlayShown)
            {
                _windowService.HideSoftballQuizOverlay();
                _overlayShown = false;
            }
        }
    }

    /// <summary>「最近播报」列表的一行。</summary>
    public sealed class SoftballQuizEventRowViewModel
    {
        public string TimeText { get; init; } = string.Empty;
        public string QuestionText { get; init; } = string.Empty;
        public string ZoneText { get; init; } = string.Empty;
        public string JudgmentText { get; init; } = string.Empty;
        public string VoiceText { get; init; } = string.Empty;
        /// <summary>"Correct" / "Wrong"。</summary>
        public string JudgmentKind { get; init; } = "None";
    }
}