using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustStar.ViewModels.PersonalPanel
{
    /// <summary>个人面板单条人物属性：名称固定，数值随抓包刷新（还没抓到自身属性包时显示「—」）；IsSelected=是否勾选显示该属性。</summary>
    public partial class PersonalPanelAttributeItemViewModel : ObservableObject
    {
        private string _value = "—";

        public PersonalPanelAttributeItemViewModel(int attrId, string name)
        {
            AttrId = attrId;
            Name = name;
        }

        /// <summary>FightAttrTable 的属性 ID。</summary>
        public int AttrId { get; }

        public string Name { get; }

        /// <summary>已格式化的显示值（万分比属性显示为 %）。</summary>
        public string Value
        {
            get => _value;
            set => SetProperty(ref _value, value);
        }

        [ObservableProperty]
        private bool _isSelected = true;
    }

    /// <summary>个人面板的人物属性分组（暴击与几率 / 基础属性 / 伤害与治疗 / 速度与元素）。</summary>
    public sealed class PersonalPanelAttributeGroupViewModel
    {
        public PersonalPanelAttributeGroupViewModel(string title, IReadOnlyList<PersonalPanelAttributeItemViewModel> items)
        {
            Title = title;
            Items = items;
        }

        public string Title { get; }

        public IReadOnlyList<PersonalPanelAttributeItemViewModel> Items { get; }
    }
}
