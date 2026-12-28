using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.ViewModels.ModuleCalculator
{
    /// <summary>顶部流派页签：当前职业的两个转职流派二选一。</summary>
    public partial class ModuleSchoolOptionViewModel : ObservableObject
    {
        public ModuleSchoolOptionViewModel(SchoolModuleRecommendation recommendation, bool isSelected)
        {
            Recommendation = recommendation;
            SchoolId = recommendation.SchoolId;
            SchoolName = recommendation.SchoolName;
            _isSelected = isSelected;
        }

        public SchoolModuleRecommendation Recommendation { get; }
        public int SchoolId { get; }
        public string SchoolName { get; }

        [ObservableProperty]
        private bool _isSelected;
    }
}