using System;
using System.Windows;
using TrustStar.Models.AdventureIndex;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.AdventureIndex
{
    /// <summary>冒险索引 · 不稳定空间模块 ViewModel：状态文本跟随抓包自动化服务实时刷新。</summary>
    public sealed class UnstableSpaceViewModel : AdventureModuleViewModelBase, IDisposable
    {
        private readonly IUnstableSpaceService _automation;
        private bool _disposed;

        /// <summary>展开卡片后展示的模块说明（实际运行状态看头部 StatusText）。</summary>
        public string DetailText =>
            "适配副本：卡尼曼试炼（场景 6024）· 镜中的审判（场景 6595）。\n" +
            "进本沿用实时触发抓包（队伍活动 TeamActivity 的 Voting 状态 + 场景 ID）：随机到 6024 / 6595 进本，随机到其它副本自动取消重随；不对副本标题做模板匹配。\n" +
            "卡尼曼试炼 / 镜中的审判按各自线路自动执行（大师 6 池：三次跳台 + Boss 机关），战斗 / 脱战 / 死亡 / 附近实体判定走抓包。\n" +
            "赛季商店购买按「设置 → 不稳定空间 · 赛季商店购买」的配置执行（开关 / 每通关 N 次 / 商品序号 / 限购优先）。";

        public UnstableSpaceViewModel(
            IUnstableSpaceService automation,
            IAdventureIndexService service,
            IDialogService dialog,
            ILogService log)
            : base(AdventureModuleId.UnstableSpace, "不稳定空间",
                "抓包进本 · 卡尼曼试炼 6024 / 镜中的审判 6595 · 赛季商店按设置购买",
                service, dialog, log)
        {
            _automation = automation ?? throw new ArgumentNullException(nameof(automation));
            _automation.StatusChanged += OnAutomationStatusChanged;
        }

        private void OnAutomationStatusChanged()
        {
            if (_disposed) return;
            string status = _automation.StatusText;
            void Apply()
            {
                if (_disposed) return;
                if (IsRunning && !_automation.IsRunning)
                {
                    IsRunning = false;
                    StatusText = "未启动";
                    return;
                }
                StatusText = status;
            }
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) Apply();
            else dispatcher.BeginInvoke(new Action(Apply));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _automation.StatusChanged -= OnAutomationStatusChanged;
        }
    }
}
