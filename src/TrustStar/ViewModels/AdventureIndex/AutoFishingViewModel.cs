using TrustStar.Models.AdventureIndex;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.AdventureIndex
{
    /// <summary>冒险索引 · 自动钓鱼模块 ViewModel（服务层占位，玩法流程待接入）。</summary>
    public sealed class AutoFishingViewModel : AdventureModuleViewModelBase
    {
        public AutoFishingViewModel(IAdventureIndexService service, IDialogService dialog, ILogService log)
            : base(AdventureModuleId.AutoFishing, "自动钓鱼", "暂未接入，后续版本开放", service, dialog, log)
        {
        }
    }
}
