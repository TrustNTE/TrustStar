using System.Collections.ObjectModel;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>
    /// 进程级日志环形缓冲（对应 TrustSP StartPageViewModel.Logs：cap 200，每 200ms 在 UI 线程批量刷新）。
    /// 日志窗口打开时用它回填历史，主界面/其它视图也可共享同一集合。
    /// </summary>
    public interface ILogBufferService
    {
        ObservableCollection<string> Logs { get; }
    }
}