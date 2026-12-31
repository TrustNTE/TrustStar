using TrustStar.Models.AdventureIndex;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.AdventureIndex
{
    /// <summary>冒险索引 · 自动采集模块 ViewModel（服务层占位，玩法流程待接入）。</summary>
    public sealed class AutoGatherViewModel : AdventureModuleViewModelBase
    {
        public AutoGatherViewModel(IAdventureIndexService service, IDialogService dialog, ILogService log)
            : base(AdventureModuleId.AutoGather, "自动采集", "暂未接入，后续版本开放", service, dialog, log)
        {
        }
    }
}
