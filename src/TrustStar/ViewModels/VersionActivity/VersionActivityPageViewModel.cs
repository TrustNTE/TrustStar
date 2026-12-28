using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Models.VersionActivity;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels.Yiciyuan;

namespace TrustStar.ViewModels.VersionActivity
{
    /// <summary>左侧分类（与 XAML 里 RadioButton 的 CommandParameter 字符串一一对应）。</summary>
    public enum VersionActivityCategory
    {
        Favorites,
        Likes,
        Youxingdao,
        Current,
        All,
        History,
    }

    /// <summary>版本活动总页面 VM：左侧分类 + 右侧活动列表，行内展开该活动的设置视图。</summary>
    public partial class VersionActivityPageViewModel : ObservableObject, IDisposable
    {
        private const int SearchDebounceMilliseconds = 250;

        /// <summary>route → 行内设置 View 类型（由 DI 解析创建）。新活动在此加一行。</summary>
        private static readonly Dictionary<string, Type> RouteViewTypes =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["SoftballQuiz"] = typeof(TrustStar.Views.Pages.SoftballQuizPage),
                ["Yiciyuan"] = typeof(TrustStar.Views.Pages.YiciyuanPage),
            };

        private readonly IVersionActivityCatalogService _catalogService;
        private readonly IVersionActivityStateService _stateService;
        private readonly ILogService _log;
        private readonly IServiceProvider _serviceProvider;
        private readonly SoftballQuizViewModel _quizViewModel;
        private readonly YiciyuanViewModel _yiciyuanViewModel;

        private CancellationTokenSource? _searchCts;
        private bool _disposed;

        private readonly List<VersionActivityItemViewModel> _orderedItems = new();
        private readonly Dictionary<string, VersionActivityItemViewModel> _itemsById =
            new(StringComparer.OrdinalIgnoreCase);
        // 行内设置页按路由复用同一个实例：目录刷新重建活动项时不重复创建页面，也不丢失页面内部状态。
        private readonly Dictionary<string, object> _settingsContentByRoute =
            new(StringComparer.OrdinalIgnoreCase);

        public ObservableCollection<VersionActivityItemViewModel> FilteredItems { get; } = new();

        [ObservableProperty]
        private VersionActivityCategory _selectedCategory = VersionActivityCategory.All;

        public bool IsCategoryAll => SelectedCategory == VersionActivityCategory.All;

        partial void OnSelectedCategoryChanged(VersionActivityCategory value)
            => OnPropertyChanged(nameof(IsCategoryAll));

        [ObservableProperty]
        private string _searchText = string.Empty;

        public bool ShowNoFavorites { get; private set; }
        public bool ShowNoLikes { get; private set; }
        public bool ShowNoSearchResult { get; private set; }
        public bool ShowNoActivities { get; private set; }

        public VersionActivityPageViewModel(
            IVersionActivityCatalogService catalogService,
            IVersionActivityStateService stateService,
            ILogService log,
            IServiceProvider serviceProvider,
            SoftballQuizViewModel quizViewModel,
            YiciyuanViewModel yiciyuanViewModel)
        {
            _catalogService = catalogService;
            _stateService = stateService;
            _log = log;
            _serviceProvider = serviceProvider;
            _quizViewModel = quizViewModel;
            _yiciyuanViewModel = yiciyuanViewModel;
            _catalogService.CatalogChanged += OnCatalogChanged;
            _stateService.StateChanged += OnStateChanged;
            RebuildItems();
        }

        private void OnCatalogChanged(object? sender, EventArgs e) => RebuildItems();

        private void OnStateChanged(object? sender, EventArgs e) => RefreshFiltered();

        private void RebuildItems()
        {
            if (_disposed) return;
            foreach (var old in _itemsById.Values)
                old.Detach();

            _itemsById.Clear();
            _orderedItems.Clear();

            foreach (var info in _catalogService.Activities)
            {
                bool detailEnabled =
                    !string.IsNullOrWhiteSpace(info.Route)
                    && RouteViewTypes.ContainsKey(info.Route);

                var item = new VersionActivityItemViewModel(info, detailEnabled, _stateService, _log, _quizViewModel, _yiciyuanViewModel);

                if (detailEnabled)
                {
                    if (!_settingsContentByRoute.TryGetValue(info.Route, out var settingsContent))
                    {
                        settingsContent = _serviceProvider.GetRequiredService(RouteViewTypes[info.Route]);
                        _settingsContentByRoute[info.Route] = settingsContent;
                    }
                    item.SetSettingsContent(settingsContent);
                }

                _itemsById[info.Id] = item;
                _orderedItems.Add(item);
            }

            RefreshFiltered();
        }

        [RelayCommand]
        private void SelectCategory(string category)
        {
            if (Enum.TryParse(category, out VersionActivityCategory parsed))
                SelectedCategory = parsed;

            RefreshFiltered();
        }

        partial void OnSearchTextChanged(string value)
        {
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            _ = DebounceRefreshAsync(_searchCts.Token);
        }

        private async Task DebounceRefreshAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(SearchDebounceMilliseconds, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_disposed || token.IsCancellationRequested) return;
            RefreshFiltered();
        }

        private void RefreshFiltered()
        {
            IEnumerable<VersionActivityItemViewModel> query = _orderedItems;

            query = SelectedCategory switch
            {
                VersionActivityCategory.Favorites => query.Where(i => i.IsFavorited),
                VersionActivityCategory.Likes => query.Where(i => i.IsLiked),
                VersionActivityCategory.Youxingdao => query.Where(i => i.StageKind == VersionStage.Youxingdao),
                VersionActivityCategory.Current => query.Where(i => i.StageKind == VersionStage.Current),
                VersionActivityCategory.History => query.Where(i => i.StageKind == VersionStage.History),
                _ => query,
            };

            string keyword = (SearchText ?? string.Empty).Trim();
            if (keyword.Length > 0)
            {
                query = query.Where(i =>
                    i.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Version.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Description.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                    i.Info.Tags.Any(t => t.Contains(keyword, StringComparison.OrdinalIgnoreCase)));
            }

            FilteredItems.Clear();
            foreach (var item in query)
                FilteredItems.Add(item);

            ShowNoFavorites = SelectedCategory == VersionActivityCategory.Favorites
                && FilteredItems.Count == 0 && keyword.Length == 0;
            ShowNoLikes = SelectedCategory == VersionActivityCategory.Likes
                && FilteredItems.Count == 0 && keyword.Length == 0;
            ShowNoSearchResult = keyword.Length > 0 && FilteredItems.Count == 0;
            ShowNoActivities = keyword.Length == 0
                && FilteredItems.Count == 0
                && SelectedCategory is not (VersionActivityCategory.Favorites or VersionActivityCategory.Likes);

            OnPropertyChanged(nameof(ShowNoFavorites));
            OnPropertyChanged(nameof(ShowNoLikes));
            OnPropertyChanged(nameof(ShowNoSearchResult));
            OnPropertyChanged(nameof(ShowNoActivities));
        }

        /// <summary>快速启动：当前 S5 活动为问答自动化启停切换；其余活动提示走行内展开区。</summary>
        [RelayCommand]
        private void QuickStart(string? activityId)
        {
            if (!string.IsNullOrWhiteSpace(activityId)
                && _itemsById.TryGetValue(activityId, out var item)
                && item.CanToggle)
            {
                item.ToggleCommand.Execute(null);
                return;
            }

            _log.Log("[版本活动] 该活动暂未接入快速启动，可展开活动行查看设置");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _searchCts?.Cancel(); } catch { }
            _searchCts?.Dispose();
            _searchCts = null;
            _catalogService.CatalogChanged -= OnCatalogChanged;
            _stateService.StateChanged -= OnStateChanged;
            foreach (var item in _itemsById.Values)
                item.Detach();
            _itemsById.Clear();
            _orderedItems.Clear();
            _settingsContentByRoute.Clear();
            FilteredItems.Clear();
        }
    }
}