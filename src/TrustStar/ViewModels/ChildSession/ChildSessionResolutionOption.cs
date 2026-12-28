using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models.ChildSession;

namespace TrustStar.ViewModels.ChildSession
{
    /// <summary>桌面分辨率下拉菜单中的一档选项，选中状态与命令都随选项自身走，XAML 只需绑定集合。</summary>
    public partial class ChildSessionResolutionOption : ObservableObject
    {
        private readonly ChildSessionResolution _resolution;
        private readonly Action<ChildSessionResolution> _selectAction;

        public ChildSessionResolutionOption(
            ChildSessionResolution resolution,
            Action<ChildSessionResolution> selectAction)
        {
            _resolution = resolution;
            _selectAction = selectAction;
        }

        public string DisplayText => _resolution.DisplayText;

        public ChildSessionResolution Resolution => _resolution;

        [ObservableProperty]
        private bool _isSelected;

        [RelayCommand]
        private void Select() => _selectAction(_resolution);
    }
}