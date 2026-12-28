using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.ViewModels.ModuleCalculator
{
    public partial class ModuleAttributeOptionViewModel : ObservableObject
    {
        public ModuleAttributeOptionViewModel(ModuleEffectInfo effect)
        {
            EffectId = effect.EffectId;
            Name = effect.Name;
            CategoryName = effect.CategoryName;
            IconUri = effect.IconUri;
            IsExtreme = effect.IsExtreme;
        }

        public int EffectId { get; }

        public string Name { get; }

        public string CategoryName { get; }

        public string IconUri { get; }

        public bool IsExtreme { get; }

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(RecommendedText))]
        private bool _isRecommended;

        public string RecommendedText => IsRecommended ? "流派推荐" : string.Empty;

        [ObservableProperty]
        private bool _isTarget;

        [ObservableProperty]
        private bool _isExcluded;

        [ObservableProperty]
        private string _minValueText = string.Empty;
    }
}