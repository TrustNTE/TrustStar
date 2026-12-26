using System.Collections.ObjectModel;

namespace StarTrustDPS.Models
{
    /// <summary>
    /// 表示持有日志集合的 ViewModel 契约（移植自 TrustSP），供日志窗口/日志遮罩等视图组件依赖抽象而不依赖具体类型。
    /// </summary>
    public interface ILogCollectionProvider
    {
        /// <summary>日志集合。</summary>
        ObservableCollection<string> Logs { get; }
    }
}