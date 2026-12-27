using CommunityToolkit.Mvvm.ComponentModel;
using TrustStar.Services.ChildSession;
using Wpf.Ui.Controls;

namespace TrustStar.ViewModels.ChildSession
{
    /// <summary>
    /// 诊断面板中的一条检查项。
    /// 严重程度只在构造时映射一次图标，视图无需关心颜色/图标判断，新增检查项也不必同步改界面。
    /// </summary>
    public partial class ChildSessionDiagnosticItem : ObservableObject
    {
        internal ChildSessionDiagnosticItem(ChildSessionEnvironmentCheck.Issue issue)
        {
            Id = issue.Id;
            Title = issue.Title;
            Summary = issue.Summary;
            Detail = issue.Detail;
            CanAutoFix = issue.CanAutoFix;
            Severity = issue.Severity;

            Icon = issue.Severity switch
            {
                ChildSessionIssueSeverity.Warning => SymbolRegular.ErrorCircle24,
                ChildSessionIssueSeverity.Notice => SymbolRegular.Info24,
                _ => SymbolRegular.CheckmarkCircle24
            };
        }

        public string Id { get; }

        public string Title { get; }

        public string Summary { get; }

        public string Detail { get; }

        public bool CanAutoFix { get; }

        public ChildSessionIssueSeverity Severity { get; }

        public SymbolRegular Icon { get; }

        /// <summary>修复前提示本次操作会改动哪些系统设置，避免用户在不了解副作用时一键修复。</summary>
        public string FixHint => Id switch
        {
            "rdp-disabled" => "这会打开本机的远程桌面监听并重启远程桌面服务。",
            "rdp-wrapper" => "这会把 TermService 还原成系统原生的 termsrv.dll，并清理相关开机任务；"
                             + "还原后多用户并发远程桌面的能力会失效。",
            "termservice-disabled" => "这会把远程桌面服务的启动类型从「禁用」改回「手动」并启动它。",
            "termservice-stopped" => "这会启动远程桌面服务。",
            "termservice-dll-type" => "这会把 ServiceDll 写回原生路径与正确类型，然后重启服务。",
            "termservice-key-broken" => "这会恢复 TermService 服务键的默认值（依赖只追加），然后重启服务。",
            "rdp-tool-persistence" => "这会导出备份后删除这些开机任务与自启项。",
            "termsrv-dll-tampered" => "这会先用工具留下的备份还原 termsrv.dll（还原后会复核，不通过自动回滚）；"
                                      + "没有可用备份时，在服务停止的状态下用 sfc 只修这一个文件，几秒到几十秒、"
                                      + "当场生效、不需要重启；连它都修不好才会弹出命令行窗口跑完整扫描（5~15 分钟）。",
            _ => "这会修改系统设置。"
        };

        [ObservableProperty]
        private bool _isFixing;
    }
}