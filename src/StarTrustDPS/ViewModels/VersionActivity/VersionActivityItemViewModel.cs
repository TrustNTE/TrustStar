using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models.VersionActivity;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels.VersionActivity
{
    /// <summary>单个版本活动展示项：列表行与行内展开设置共用，状态以用户状态服务为单一事实源。</summary>
    public partial class VersionActivityItemViewModel : ObservableObject
    {
        private readonly IVersionActivityStateService _stateService;
        private readonly ILogService _log;
        private readonly SoftballQuizViewModel? _quizViewModel;

        public VersionActivityItemViewModel(
            VersionActivityInfo info,
            bool isDetailEnabled,
            IVersionActivityStateService stateService,
            ILogService log,
            SoftballQuizViewModel? quizViewModel)
        {
            Info = info;
            IsDetailEnabled = isDetailEnabled;
            _stateService = stateService;
            _log = log;

            // 当前唯一活动「软弹弹问答时间」的启停直接驱动问答自动化：停止后不再弹出答题遮罩与语音播报。
            if (IsSoftballQuizActivity(info) && quizViewModel != null)
            {
                _quizViewModel = quizViewModel;
                _isRunningForUi = quizViewModel.IsActivityRunning;
                _quizViewModel.PropertyChanged += OnQuizViewModelPropertyChanged;
            }

            _stateService.StateChanged += OnStateChanged;
            SyncFromState();
        }

        private static bool IsSoftballQuizActivity(VersionActivityInfo info) =>
            string.Equals(info.Route, "SoftballQuiz", StringComparison.OrdinalIgnoreCase)
            || (info.Id?.Contains("softball", StringComparison.OrdinalIgnoreCase) ?? false)
            || (info.Title?.Contains("软弹弹", StringComparison.Ordinal) ?? false);

        public VersionActivityInfo Info { get; }
        public string Id => Info.Id;
        public string Title => Info.Title;
        public string Version => Info.Version;
        public string Description => Info.Description;
        public VersionStage StageKind => Info.StageKind;

        public bool IsCurrent => Info.StageKind == VersionStage.Current;
        public bool IsDetailEnabled { get; }

        public bool HasSettings => SettingsContent != null;

        public object? SettingsContent { get; private set; }

        public void SetSettingsContent(object? content)
        {
            SettingsContent = content;
            OnPropertyChanged(nameof(SettingsContent));
            OnPropertyChanged(nameof(HasSettings));
        }

        [ObservableProperty]
        private bool _isExpanded;

        partial void OnIsExpandedChanged(bool value)
        {
            if (value && SettingsContent is null)
                IsExpanded = false;
        }

        // —— 启动按钮：问答自动化单例的状态与命令 ——
        public bool CanToggle => _quizViewModel != null;

        [ObservableProperty]
        private bool _isRunningForUi;

        public string ToggleText => IsRunningForUi ? "停止" : "启动";
        public bool ShowStartButton => !IsRunningForUi;
        public bool ShowStopButton => IsRunningForUi;

        partial void OnIsRunningForUiChanged(bool value)
        {
            OnPropertyChanged(nameof(ToggleText));
            OnPropertyChanged(nameof(ShowStartButton));
            OnPropertyChanged(nameof(ShowStopButton));
        }

        private void OnQuizViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null || e.PropertyName == nameof(SoftballQuizViewModel.IsActivityRunning))
                IsRunningForUi = _quizViewModel!.IsActivityRunning;
        }

        [RelayCommand(CanExecute = nameof(CanToggle))]
        private void Toggle()
        {
            if (_quizViewModel == null) return;
            if (_quizViewModel.IsActivityRunning)
            {
                _quizViewModel.StopActivity();
                _log.Log($"[版本活动] 停止：{Title}（{Id}）");
            }
            else
            {
                if (_quizViewModel.StartActivity())
                    _log.Log($"[版本活动] 启动：{Title}（{Id}）");
            }
        }

        [ObservableProperty]
        private bool _isFavorited;

        [ObservableProperty]
        private bool _isLiked;

        public bool ShowFavoriteHollow => !IsFavorited;
        public bool ShowFavoriteFilled => IsFavorited;
        public bool ShowLikeHollow => !IsLiked;
        public bool ShowLikeFilled => IsLiked;

        partial void OnIsFavoritedChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowFavoriteHollow));
            OnPropertyChanged(nameof(ShowFavoriteFilled));
        }

        partial void OnIsLikedChanged(bool value)
        {
            OnPropertyChanged(nameof(ShowLikeHollow));
            OnPropertyChanged(nameof(ShowLikeFilled));
        }

        [RelayCommand]
        private void ToggleFavorite()
        {
            bool now = _stateService.ToggleFavorite(Id);
            _log.Log($"[版本活动] {(now ? "收藏" : "取消收藏")}：{Title}（{Id}）");
            IsFavorited = now;
        }

        [RelayCommand]
        private void ToggleLike()
        {
            bool now = _stateService.ToggleLike(Id);
            _log.Log($"[版本活动] {(now ? "喜欢" : "取消喜欢")}：{Title}（{Id}）");
            IsLiked = now;
        }

        private void SyncFromState()
        {
            IsFavorited = _stateService.IsFavorite(Id);
            IsLiked = _stateService.IsLiked(Id);
        }

        private void OnStateChanged(object? sender, EventArgs e) => SyncFromState();

        public void Detach()
        {
            _stateService.StateChanged -= OnStateChanged;
            if (_quizViewModel != null)
                _quizViewModel.PropertyChanged -= OnQuizViewModelPropertyChanged;
        }
    }
}