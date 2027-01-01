using System;

namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 冒险索引 · 不稳定空间模块服务：
    /// 通过实时触发同源的团队活动抓包（场景 ID）判定是否进入目标副本，
    /// 只处理卡尼曼试炼与镜中的审判两个副本的自动化流程，通关后可按设置自动购买赛季商店商品。
    /// </summary>
    public interface IUnstableSpaceService : IAdventureModuleService, ICaptureBusinessModule, IDisposable
    {
        /// <summary>当前运行状态文案（供界面绑定展示，可能在后台线程更新）。</summary>
        string StatusText { get; }

        /// <summary>状态文案变化（订阅方自行切回 UI 线程）。</summary>
        event Action? StatusChanged;
    }
}
