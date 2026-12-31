using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models.AdventureIndex;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.AdventureIndex
{
    /// <summary>
    /// 冒险索引 · 任务追踪模块 ViewModel：
    /// 手动加载解包任务库 → 显示抓包识别到的当前任务 / 赛季 / 步骤 / 目标距离 → 启动后在主界面按住 V 3 秒追踪。
    /// </summary>
    public sealed partial class QuestTrackingViewModel : AdventureModuleViewModelBase, IDisposable
    {
        private const string HelpDocFileName = "quest-tracking-guide.md";
        private readonly IQuestTrackingService _questService;
        private readonly IWindowService _windowService;
        private readonly IDialogService _dialog;
        private readonly ILogService _log;
        private readonly Dispatcher? _dispatcher;
        private QuestTrackingSnapshot? _pendingSnapshot;
        private int _applyQueued;
        private bool _disposed;

        [ObservableProperty] private bool _isDatasetLoaded;
        [ObservableProperty] private string _datasetText = "尚未加载任务数据";
        [ObservableProperty] private string _datasetHintText = "请先点击「加载任务数据」；加载后抓包识别到的任务会出现在这里。";
        [ObservableProperty] private string _loadButtonText = "加载任务数据";
        [ObservableProperty] private bool _isLoadingDataset;
        [ObservableProperty] private string _loadErrorText = string.Empty;

        [ObservableProperty] private bool _hasCurrentQuest;
        [ObservableProperty] private string _currentTitle = string.Empty;
        [ObservableProperty] private string _currentMetaText = string.Empty;
        [ObservableProperty] private string _currentStepText = string.Empty;
        [ObservableProperty] private string _currentGoalText = string.Empty;
        [ObservableProperty] private string _currentActionText = string.Empty;
        [ObservableProperty] private string _distanceText = string.Empty;
        [ObservableProperty] private string _positionText = string.Empty;
        [ObservableProperty] private string _automationStatusText = "未启动";
        [ObservableProperty] private string _activeQuestCountText = "已接任务（0）";

        public ObservableCollection<QuestProgressItem> ActiveQuests { get; } = new();
        public bool HasActiveQuests => ActiveQuests.Count > 0;

        public QuestTrackingViewModel(
            IQuestTrackingService questService,
            IAdventureIndexService service,
            IDialogService dialog,
            IWindowService windowService,
            ILogService log)
            : base(AdventureModuleId.QuestTracking, "任务追踪", "识别任务 · 赛季与步骤 · 目标距离 · 主界面按住 V 3 秒追踪", service, dialog, log)
        {
            _questService = questService ?? throw new ArgumentNullException(nameof(questService));
            _dialog = dialog ?? throw new ArgumentNullException(nameof(dialog));
            _windowService = windowService ?? throw new ArgumentNullException(nameof(windowService));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _dispatcher = Application.Current?.Dispatcher;
            IsExpanded = true; // 首次打开冒险索引就展开任务追踪，让玩家看到「先手动加载任务数据」的提醒
            _questService.SnapshotChanged += OnSnapshotChanged;
            ApplySnapshot(_questService.Snapshot);
        }

        private void OnSnapshotChanged(QuestTrackingSnapshot snapshot)
        {
            if (_disposed) return;
            Interlocked.Exchange(ref _pendingSnapshot, snapshot);
            if (Interlocked.Exchange(ref _applyQueued, 1) != 0) return;

            var dispatcher = _dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                ApplyPendingSnapshot();
                return;
            }
            try
            {
                dispatcher.BeginInvoke(new Action(ApplyPendingSnapshot));
            }
            catch
            {
                Interlocked.Exchange(ref _applyQueued, 0);
            }
        }

        private void ApplyPendingSnapshot()
        {
            Interlocked.Exchange(ref _applyQueued, 0);
            var snapshot = Interlocked.Exchange(ref _pendingSnapshot, null);
            if (snapshot == null || _disposed) return;
            ApplySnapshot(snapshot);
        }

        private void ApplySnapshot(QuestTrackingSnapshot snapshot)
        {
            IsDatasetLoaded = snapshot.DatasetLoaded;
            DatasetText = snapshot.DatasetText;
            DatasetHintText = snapshot.DatasetLoaded
                ? "任务库已加载：抓包识别到的任务会显示在下方，识别到当前任务后自动计算目标距离；启动模块后在主界面按住 V 3 秒即可追踪。"
                : "请先点击「加载任务数据」；加载后抓包识别到的任务会出现在这里，并显示任务名称、赛季、步骤与目标距离。";
            LoadButtonText = IsLoadingDataset ? "加载中…" : snapshot.DatasetLoaded ? "重新加载" : "加载任务数据";

            HasCurrentQuest = snapshot.HasCurrentQuest;
            CurrentTitle = snapshot.CurrentTitle;
            CurrentMetaText = snapshot.CurrentMetaText;
            CurrentStepText = snapshot.CurrentStepText;
            CurrentGoalText = snapshot.CurrentGoalText;
            CurrentActionText = snapshot.CurrentActionText;
            DistanceText = snapshot.DistanceText;
            PositionText = snapshot.PositionText;
            AutomationStatusText = snapshot.AutomationStatusText;
            // 截图引擎停止时服务会被生命周期回调自动停掉，这里同步卡片按钮状态，避免仍显示“停止”。
            if (!IsBusy && IsRunning != _questService.IsRunning)
            {
                IsRunning = _questService.IsRunning;
                if (!IsRunning && StatusText == "运行中") StatusText = "未启动";
            }

            ActiveQuestCountText = $"已接任务（{snapshot.ActiveQuests.Count}）";
            if (!SequenceEquals(ActiveQuests, snapshot.ActiveQuests))
            {
                ActiveQuests.Clear();
                foreach (var item in snapshot.ActiveQuests) ActiveQuests.Add(item);
                OnPropertyChanged(nameof(HasActiveQuests));
            }
        }

        private static bool SequenceEquals(ObservableCollection<QuestProgressItem> current, IReadOnlyList<QuestProgressItem> next)
        {
            if (current.Count != next.Count) return false;
            for (int i = 0; i < current.Count; i++)
            {
                var a = current[i];
                var b = next[i];
                if (a.QuestId != b.QuestId || !string.Equals(a.DisplayText, b.DisplayText, StringComparison.Ordinal)) return false;
            }
            return true;
        }

        [RelayCommand]
        private async Task LoadDatasetAsync()
        {
            if (IsLoadingDataset) return;
            IsLoadingDataset = true;
            LoadErrorText = string.Empty;
            LoadButtonText = "加载中…";
            try
            {
                var result = await _questService.LoadDatasetAsync();
                if (!result.Success)
                {
                    LoadErrorText = result.Message;
                    _log.LogWarning($"[任务追踪] {result.Message}");
                }
                ApplySnapshot(_questService.Snapshot);
            }
            catch (OperationCanceledException)
            {
                LoadButtonText = IsDatasetLoaded ? "重新加载" : "加载任务数据";
            }
            catch (Exception ex)
            {
                LoadErrorText = $"加载任务数据失败：{ex.GetType().Name}: {ex.Message}";
                _log.LogError($"[任务追踪] 加载任务数据异常：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[任务追踪] 加载任务数据异常堆栈：{ex}");
                LoadButtonText = IsDatasetLoaded ? "重新加载" : "加载任务数据";
            }
            finally
            {
                IsLoadingDataset = false;
                LoadButtonText = IsDatasetLoaded ? "重新加载" : "加载任务数据";
            }
        }

        [RelayCommand]
        private async Task OpenHelpAsync(CancellationToken cancellationToken)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Docs", HelpDocFileName);
            string markdown;
            try
            {
                markdown = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                _log.LogWarning($"[任务追踪] 读取说明文档失败：{ex.GetType().Name}: {ex.Message}");
                _dialog.ShowError("任务追踪说明", $"读取说明文档失败：{ex.Message}\n请确认文件存在且可读取：{path}");
                return;
            }

            try
            {
                var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                            ?? Application.Current?.MainWindow;
                _windowService.ShowDocViewerDialog("任务追踪说明", markdown, owner);
            }
            catch (Exception ex)
            {
                _log.LogError($"[任务追踪] 打开说明文档失败：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[任务追踪] 打开说明文档异常堆栈：{ex}");
                _dialog.ShowError("任务追踪说明", $"打开说明文档失败：{ex.Message}");
            }
        }

        [RelayCommand]
        private void SelectQuest(int questId)
        {
            _questService.SelectQuest(questId);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _questService.SnapshotChanged -= OnSnapshotChanged;
        }
    }
}
