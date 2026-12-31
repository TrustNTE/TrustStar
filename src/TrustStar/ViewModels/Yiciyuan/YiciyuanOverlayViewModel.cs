using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Models.Yiciyuan;

namespace TrustStar.ViewModels.Yiciyuan
{
    /// <summary>
    /// 异次元惩戒游戏内状态遮罩 ViewModel：显示活动名、当前执行策略与执行进度（0/12 或 0/∞）。
    /// 由 YiciyuanViewModel 在快照刷新时调用 Update；本类只负责文案，显隐与位置由宿主窗口控制。
    /// </summary>
    public partial class YiciyuanOverlayViewModel : ObservableObject
    {
        [ObservableProperty] private string _strategyText = "当前执行策略：—";
        [ObservableProperty] private string _progressText = "当前执行进度：0/0";

        public void Update(YiciyuanSnapshot snapshot)
        {
            string strategy = string.IsNullOrWhiteSpace(snapshot.FarmModeText) ? "—" : snapshot.FarmModeText;
            StrategyText = $"当前执行策略：{strategy}";

            string target = snapshot.TargetRounds > 0 ? snapshot.TargetRounds.ToString() : "∞";
            ProgressText = $"当前执行进度：{snapshot.Round}/{target}";
        }
    }
}