using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models;
using TrustStar.Models.ModuleOptimizer;
using TrustStar.Services.Interfaces;
using TrustStar.Services.ModuleOptimizer;

namespace TrustStar.ViewModels.ModuleCalculator
{
    public partial class ModuleCalculatorViewModel : ObservableObject, IDisposable
    {
        private readonly IModuleInventoryService _inventory;
        private readonly IModuleOptimizerService _optimizer;
        private readonly IDialogService _dialog;
        private readonly ILogService _log;
        private readonly IDpsEngine _dpsEngine;
        private IReadOnlyList<GameModule> _currentModules = Array.Empty<GameModule>();
        private HashSet<int> _currentRecommendedIds = new();
        private HashSet<int> _lastAppliedRecommendationIds = new();
        private PlayerIdentitySnapshot? _lastIdentity;
        private string _lastIdentityKey = string.Empty;
        private CancellationTokenSource? _calculationCts;
        private int _recommendationRefreshQueued;
        private bool _disposed;

        public ModuleCalculatorViewModel(
            IModuleInventoryService inventory,
            IModuleOptimizerService optimizer,
            IDialogService dialog,
            ILogService log,
            IDpsEngine dpsEngine)
        {
            _inventory = inventory;
            _optimizer = optimizer;
            _dialog = dialog;
            _log = log;
            _dpsEngine = dpsEngine;

            CategoryOptions =
            [
                new ModuleCategoryOption("攻击", ModuleCategory.Attack),
                new ModuleCategoryOption("守护", ModuleCategory.Guardian),
                new ModuleCategoryOption("辅助", ModuleCategory.Support),
                new ModuleCategoryOption("全部", ModuleCategory.All)
            ];
            CombinationSizeOptions =
            [
                new CombinationSizeOption(4, "4 个模组"),
                new CombinationSizeOption(5, "5 个模组"),
                new CombinationSizeOption(6, "6 个模组")
            ];
            AttributeOptions = new ObservableCollection<ModuleAttributeOptionViewModel>(
                ModuleEffectCatalog.All.Select(effect => new ModuleAttributeOptionViewModel(effect)));

            _inventory.InventoryChanged += OnInventoryChanged;
            _dpsEngine.StatsUpdated += OnDpsStatsUpdated;
            RefreshInventoryState(clearResults: false);
            RefreshPlayerRecommendation();
        }

        public IReadOnlyList<ModuleCategoryOption> CategoryOptions { get; }
        public IReadOnlyList<CombinationSizeOption> CombinationSizeOptions { get; }
        public ObservableCollection<ModuleAttributeOptionViewModel> AttributeOptions { get; }
        public ObservableCollection<ModuleInventoryRowViewModel> InventoryRows { get; } = new();
        public ObservableCollection<ModuleSolutionRowViewModel> Solutions { get; } = new();
        public ObservableCollection<ModuleEffectInfo> RecommendedEffects { get; } = new();
        public ObservableCollection<ModuleSchoolOptionViewModel> SchoolOptions { get; } = new();

        public string EffectCountText => $"{ModuleEffectCatalog.All.Count} 个词条";

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasInventory))]
        private int _inventoryCount;

        [ObservableProperty]
        private int _solutionCount;

        [ObservableProperty]
        private string _accelerationText = "待计算";

        [ObservableProperty]
        private ModuleCategoryOption _selectedCategory = new("全部", ModuleCategory.All);

        [ObservableProperty]
        private int _selectedCombinationSize = 5;

        [ObservableProperty]
        private string _topNText = "10";

        [ObservableProperty]
        private string _matchCountText = "1";

        [ObservableProperty]
        private bool _isEnumerationMode;

        [ObservableProperty]
        private bool _isInventoryExpanded;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsResultVerticalLayout))]
        private bool _isResultHorizontalLayout = true;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsLeftRightLayout))]
        private bool _isTopBottomLayout;

        [ObservableProperty]
        private string _inventoryStatus = "等待抓包读取模组数据";

        [ObservableProperty]
        private string _inventoryCountText = "0 个模组";

        [ObservableProperty]
        private string _inventorySourceText = "启动抓包后进入/退出协会、进出场景或切换角色会自动读取模组数据";

        [ObservableProperty]
        private string _resultMessage = "设置条件后点击开始计算";

        [ObservableProperty]
        private string _resultMetaText = string.Empty;

        [ObservableProperty]
        private string _recommendationTitle = "等待抓包识别流派";

        [ObservableProperty]
        private string _recommendationProfessionText = "等待识别职业";

        [ObservableProperty]
        private string _recommendationSummary = "启动抓包并进入场景后，将按当前职业流派自动加载推荐词条";

        [ObservableProperty]
        private string _recommendationCountText = "等待识别";

        [ObservableProperty]
        private string _recommendationActionToolTip = "启动抓包并识别当前职业流派后可套用推荐词条";

        [ObservableProperty]
        private bool _hasRecommendation;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanCalculate))]
        private bool _isBusy;

        [ObservableProperty]
        private bool _hasSolutions;

        public bool HasInventory => InventoryCount > 0;

        public bool IsResultVerticalLayout => !IsResultHorizontalLayout;

        public bool IsLeftRightLayout => !IsTopBottomLayout;

        public bool CanCalculate => !IsBusy;

        public bool IsAllCategorySelected => SelectedCategory?.Category == ModuleCategory.All;

        partial void OnSelectedCategoryChanged(ModuleCategoryOption value)
        {
            OnPropertyChanged(nameof(IsAllCategorySelected));
        }

        [RelayCommand]
        private void SelectSchool(ModuleSchoolOptionViewModel? option)
        {
            if (option == null || !SchoolOptions.Contains(option) || option.IsSelected) return;

            foreach (var item in SchoolOptions)
            {
                item.IsSelected = ReferenceEquals(item, option);
            }

            bool targetsMatchPreviousRecommendation =
                _lastAppliedRecommendationIds.Count > 0 &&
                CurrentTargetsMatch(_lastAppliedRecommendationIds);
            ApplySelectedSchool(_lastIdentity, option.Recommendation, targetsMatchPreviousRecommendation);
        }

        [RelayCommand]
        private void ApplyRecommended()
        {
            if (!HasRecommendation || _currentRecommendedIds.Count == 0)
            {
                ResultMessage = "当前还没有识别到职业流派推荐，请先启动抓包并进入场景";
                return;
            }

            ApplyRecommendedSelection(_currentRecommendedIds);
            ResultMessage = $"已套用 {RecommendationTitle} 的 {_currentRecommendedIds.Count} 个推荐词条，可继续调整条件后开始计算";
        }

        [RelayCommand]
        private void ClearConditions()
        {
            foreach (var option in AttributeOptions)
            {
                option.IsTarget = false;
                option.IsExcluded = false;
                option.MinValueText = string.Empty;
            }
            _lastAppliedRecommendationIds.Clear();
            ResultMessage = "已清空属性条件";
        }

        [RelayCommand]
        private void UseVerticalResultLayout()
        {
            IsResultHorizontalLayout = false;
        }

        [RelayCommand]
        private void UseHorizontalResultLayout()
        {
            IsResultHorizontalLayout = true;
        }

        [RelayCommand]
        private void UseLeftRightLayout()
        {
            IsTopBottomLayout = false;
        }

        [RelayCommand]
        private void UseTopBottomLayout()
        {
            IsTopBottomLayout = true;
        }

        [RelayCommand]
        private async Task CalculateAsync()
        {
            if (IsBusy) return;
            if (_currentModules.Count == 0)
            {
                ResultMessage = "当前没有模组数据：请保持抓包运行后进入/退出协会、切换场景或重新登录";
                return;
            }

            if (!TryBuildRequest(out var request, out var validationError))
            {
                ResultMessage = validationError;
                return;
            }

            IsBusy = true;
            Solutions.Clear();
            HasSolutions = false;
            ResultMetaText = string.Empty;
            ResultMessage = "正在计算，请稍候…";
            _calculationCts?.Dispose();
            _calculationCts = new CancellationTokenSource();
            var cancellationToken = _calculationCts.Token;

            try
            {
                var result = await _optimizer.OptimizeAsync(
                    _currentModules,
                    request!,
                    cancellationToken);

                foreach (var solution in result.Solutions)
                {
                    Solutions.Add(ModuleSolutionRowViewModel.FromSolution(solution, _currentRecommendedIds));
                }
                SolutionCount = Solutions.Count;
                HasSolutions = Solutions.Count > 0;
                AccelerationText = result.CudaAvailable ? "CUDA" : (result.OpenClAvailable ? "OpenCL" : "CPU");
                ResultMessage = result.Message;
                ResultMetaText = BuildMetaText(result);
            }
            catch (OperationCanceledException)
            {
                ResultMessage = "计算已取消";
            }
            catch (Exception ex)
            {
                _log.LogError($"[模组计算] 计算失败：{ex.Message}");
                ResultMessage = $"计算失败：{ex.Message}";
                _dialog.ShowError("模组计算器", $"计算失败：{ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool TryBuildRequest(out ModuleOptimizationRequest? request, out string error)
        {
            request = null;
            error = string.Empty;

            if (!int.TryParse(TopNText.Trim(), out var topN) || topN < 1 || topN > 100)
            {
                error = "返回数量需要是 1~100 的整数";
                return false;
            }

            if (SelectedCategory == null)
            {
                error = "请选择模组类型";
                return false;
            }
            if (SelectedCombinationSize is not (4 or 5 or 6))
            {
                error = "组合数量只支持 4、5 或 6";
                return false;
            }

            var targetAttributes = new List<string>();
            var excludeAttributes = new List<string>();
            var minRequirements = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var option in AttributeOptions)
            {
                if (option.IsTarget && option.IsExcluded)
                {
                    error = $"属性“{option.Name}”不能同时选为目标词条和排除词条";
                    return false;
                }
                if (option.IsTarget) targetAttributes.Add(option.Name);
                if (option.IsExcluded) excludeAttributes.Add(option.Name);

                if (!string.IsNullOrWhiteSpace(option.MinValueText))
                {
                    if (!int.TryParse(option.MinValueText.Trim(), out var minValue) || minValue <= 0)
                    {
                        error = $"属性“{option.Name}”的最低数值需要是正整数";
                        return false;
                    }
                    minRequirements[option.Name] = minValue;
                }
            }

            if (targetAttributes.Count > 0 &&
                (!int.TryParse(MatchCountText.Trim(), out var matchCount) || matchCount < 1 || matchCount > 5))
            {
                error = "目标词条至少命中数量需要是 1~5 的整数";
                return false;
            }
            var parsedMatchCount = targetAttributes.Count > 0 && int.TryParse(MatchCountText.Trim(), out var mc)
                ? mc
                : 1;

            request = new ModuleOptimizationRequest
            {
                Category = SelectedCategory.Category,
                TargetAttributes = targetAttributes,
                ExcludeAttributes = excludeAttributes,
                MinAttrSumRequirements = minRequirements,
                MatchCount = parsedMatchCount,
                CombinationSize = SelectedCombinationSize,
                EnumerationMode = IsEnumerationMode,
                TopN = topN
            };
            return true;
        }

        private static string BuildMetaText(ModuleOptimizationResult result)
        {
            var acceleration = result.CudaAvailable ? "CUDA" : (result.OpenClAvailable ? "OpenCL" : "CPU");
            return $"策略：{result.Strategy} · 加速：{acceleration} · 库存：{result.TotalModules} · 筛选后：{result.FilteredModules} · 候选：{result.CandidateModules} · 耗时：{result.Elapsed.TotalSeconds:F2}s";
        }

        private void OnInventoryChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                if (_disposed) return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_disposed) RefreshInventoryState(clearResults: true);
                }));
                return;
            }
            if (!_disposed) RefreshInventoryState(clearResults: true);
        }

        private void OnDpsStatsUpdated(DpsSnapshot snapshot)
        {
            if (_disposed) return;
            var identity = _dpsEngine.GetCurrentPlayerIdentity();
            string key = BuildIdentityKey(identity);
            if (string.Equals(key, Volatile.Read(ref _lastIdentityKey), StringComparison.Ordinal)) return;
            QueuePlayerRecommendationRefresh();
        }

        private void QueuePlayerRecommendationRefresh()
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _recommendationRefreshQueued, 1) == 1) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    Interlocked.Exchange(ref _recommendationRefreshQueued, 0);
                    if (!_disposed) RefreshPlayerRecommendation();
                }));
                return;
            }

            Interlocked.Exchange(ref _recommendationRefreshQueued, 0);
            RefreshPlayerRecommendation();
        }

        /// <summary>
        /// 从 DPS 统计读取当前玩家职业/流派，并动态刷新当前职业的两个流派页签与推荐词条。
        /// 抓包识别到的流派默认选中；用户也可以手动切到同职业的另一个流派预览推荐。
        /// </summary>
        private void RefreshPlayerRecommendation()
        {
            var identity = _dpsEngine.GetCurrentPlayerIdentity();
            string identityKey = BuildIdentityKey(identity);
            if (string.Equals(identityKey, _lastIdentityKey, StringComparison.Ordinal)) return;
            _lastIdentityKey = identityKey;
            _lastIdentity = identity;

            bool targetsMatchPreviousRecommendation =
                _lastAppliedRecommendationIds.Count > 0 &&
                CurrentTargetsMatch(_lastAppliedRecommendationIds);

            var schools = identity == null
                ? Array.Empty<SchoolModuleRecommendation>()
                : ModuleRecommendationCatalog.GetSchoolsByProfession(identity.ProfessionId);

            var captured = identity == null
                ? null
                : ModuleRecommendationCatalog.Resolve(
                    identity.StageCfgId > 0 ? identity.StageCfgId : null,
                    identity.SchoolId > 0 ? identity.SchoolId : null);

            SchoolModuleRecommendation? selected = null;
            if (captured != null && schools.Count > 0)
            {
                selected = schools.FirstOrDefault(school => school.SchoolId == captured.SchoolId);
            }

            SchoolOptions.Clear();
            foreach (var school in schools)
            {
                SchoolOptions.Add(new ModuleSchoolOptionViewModel(
                    school,
                    selected != null && school.SchoolId == selected.SchoolId));
            }

            ApplySelectedSchool(identity, selected, targetsMatchPreviousRecommendation);
        }

        private void ApplySelectedSchool(
            PlayerIdentitySnapshot? identity,
            SchoolModuleRecommendation? selected,
            bool targetsMatchPreviousRecommendation)
        {
            _currentRecommendedIds = selected != null
                ? selected.Effects.Select(effect => effect.EffectId).ToHashSet()
                : new HashSet<int>();

            RecommendedEffects.Clear();
            if (selected != null)
            {
                foreach (var effect in selected.Effects)
                {
                    RecommendedEffects.Add(effect);
                }
            }

            foreach (var option in AttributeOptions)
            {
                option.IsRecommended = _currentRecommendedIds.Contains(option.EffectId);
            }
            ReorderAttributesByRecommendation();
            UpdateRecommendationTexts(identity, selected);

            if (targetsMatchPreviousRecommendation && selected != null && selected.Effects.Count > 0)
            {
                ApplyRecommendedSelection(_currentRecommendedIds);
                ResultMessage = $"已按 {RecommendationTitle} 更新推荐词条，可继续调整条件后开始计算";
            }
        }

        private void UpdateRecommendationTexts(PlayerIdentitySnapshot? identity, SchoolModuleRecommendation? selected)
        {
            RecommendationProfessionText = identity == null
                ? "等待识别职业"
                : !string.IsNullOrWhiteSpace(identity.ProfessionName)
                    ? identity.ProfessionName
                    : identity.ProfessionId > 0
                        ? $"职业 {identity.ProfessionId}"
                        : "等待识别职业";

            if (identity == null)
            {
                RecommendationTitle = "等待抓包识别流派";
                RecommendationSummary = "启动抓包并进入场景后，将按当前职业流派自动加载推荐词条";
                RecommendationCountText = "等待识别";
                RecommendationActionToolTip = "启动抓包并识别当前职业流派后可套用推荐词条";
                HasRecommendation = false;
                return;
            }

            if (selected != null && selected.Effects.Count > 0)
            {
                RecommendationTitle = selected.Title;
                RecommendationSummary = selected.Summary;
                RecommendationCountText = $"{selected.Effects.Count} 个推荐词条";
                RecommendationActionToolTip = $"一键勾选 {selected.Title} 的 {selected.Effects.Count} 个推荐词条";
                HasRecommendation = true;
                return;
            }

            if (SchoolOptions.Count > 0)
            {
                string profession = RecommendationProfessionText;
                RecommendationTitle = $"{profession} · 请选择流派";
                RecommendationSummary = $"{profession}有 {SchoolOptions.Count} 个流派，点击上方流派查看对应推荐词条";
                RecommendationCountText = "请选择流派";
                RecommendationActionToolTip = "先选择流派，再套用对应推荐词条";
                HasRecommendation = false;
                return;
            }

            RecommendationTitle = string.IsNullOrWhiteSpace(BuildIdentityTitle(identity))
                ? "等待抓包识别流派"
                : BuildIdentityTitle(identity);
            if (!string.IsNullOrWhiteSpace(identity.SchoolName))
            {
                RecommendationSummary = $"当前流派（{identity.SchoolName}）暂无模组推荐数据";
                RecommendationCountText = "暂无推荐";
                RecommendationActionToolTip = "当前流派没有可用的模组推荐数据";
            }
            else if (!string.IsNullOrWhiteSpace(identity.ProfessionName) || identity.ProfessionId > 0)
            {
                RecommendationSummary = "已识别当前职业，等待抓包同步当前流派阶段…";
                RecommendationCountText = "等待流派";
                RecommendationActionToolTip = "等待抓包同步当前流派阶段后可套用推荐词条";
            }
            else
            {
                RecommendationSummary = "启动抓包并进入场景后，将按当前职业流派自动加载推荐词条";
                RecommendationCountText = "等待识别";
                RecommendationActionToolTip = "启动抓包并识别当前职业流派后可套用推荐词条";
            }
            HasRecommendation = false;
        }

        private static string BuildIdentityTitle(PlayerIdentitySnapshot identity)
        {
            string profession = identity.ProfessionName?.Trim() ?? string.Empty;
            string school = identity.SchoolName?.Trim() ?? string.Empty;
            if (profession.Length > 0 && school.Length > 0) return $"{profession} · {school}";
            if (profession.Length > 0) return $"{profession} · 流派识别中";
            if (school.Length > 0) return school;
            return string.Empty;
        }

        private static string BuildIdentityKey(PlayerIdentitySnapshot? identity)
        {
            if (identity == null) return "none";
            return string.Join('|',
                identity.ProfessionId.ToString(),
                identity.ProfessionName ?? string.Empty,
                identity.StageCfgId.ToString(),
                identity.SchoolId.ToString(),
                identity.SchoolName ?? string.Empty);
        }

        private void ApplyRecommendedSelection(IReadOnlySet<int> recommendedEffectIds)
        {
            foreach (var option in AttributeOptions)
            {
                option.IsTarget = recommendedEffectIds.Contains(option.EffectId);
                option.IsExcluded = false;
                option.MinValueText = string.Empty;
            }

            _lastAppliedRecommendationIds = recommendedEffectIds.ToHashSet();
        }

        private bool CurrentTargetsMatch(HashSet<int> expectedEffectIds)
        {
            var currentTargets = AttributeOptions
                .Where(option => option.IsTarget)
                .Select(option => option.EffectId)
                .ToHashSet();
            return currentTargets.SetEquals(expectedEffectIds);
        }

        private void ReorderAttributesByRecommendation()
        {
            var ordered = AttributeOptions
                .OrderByDescending(option => _currentRecommendedIds.Contains(option.EffectId))
                .ThenBy(option => option.EffectId)
                .ToList();
            for (int i = 0; i < ordered.Count; i++)
            {
                int oldIndex = AttributeOptions.IndexOf(ordered[i]);
                if (oldIndex != i) AttributeOptions.Move(oldIndex, i);
            }
        }

        private void RefreshInventoryState(bool clearResults)
        {
            var snapshot = _inventory.Current;
            _currentModules = snapshot?.Modules ?? Array.Empty<GameModule>();
            InventoryRows.Clear();
            for (var i = 0; i < _currentModules.Count; i++)
            {
                InventoryRows.Add(ModuleInventoryRowViewModel.FromModule(_currentModules[i], i + 1));
            }

            InventoryStatus = _inventory.StatusText;
            InventoryCount = _currentModules.Count;
            InventoryCountText = $"共 {_currentModules.Count} 个模组";
            InventorySourceText = snapshot == null
                ? "启动抓包后进入/退出协会、进出场景或切换角色会自动读取模组数据"
                : $"{snapshot.Source} · 更新于 {snapshot.UpdatedAt:MM-dd HH:mm:ss}";

            if (clearResults)
            {
                Solutions.Clear();
                SolutionCount = 0;
                HasSolutions = false;
                AccelerationText = "待计算";
                ResultMetaText = string.Empty;
                ResultMessage = _currentModules.Count > 0
                    ? "模组数据已更新，请重新计算"
                    : "设置条件后点击开始计算";
            }

            RefreshPlayerRecommendation();
            OnPropertyChanged(nameof(HasInventory));
            OnPropertyChanged(nameof(CanCalculate));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _inventory.InventoryChanged -= OnInventoryChanged;
            _dpsEngine.StatsUpdated -= OnDpsStatsUpdated;
            _calculationCts?.Cancel();
            _calculationCts?.Dispose();
            _calculationCts = null;
        }
    }
}