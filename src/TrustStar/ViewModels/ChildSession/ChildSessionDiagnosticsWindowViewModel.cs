using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Helpers.Presentation;
using TrustStar.Services.ChildSession;

namespace TrustStar.ViewModels.ChildSession
{
    /// <summary>
    /// 桌面分身「诊断与修复」窗口的视图模型。
    /// 检查与修复都在服务层完成，这里只做异步调度、结果分组和展示；
    /// 耗时检测放到线程池，避免打开面板时卡住界面线程。
    /// </summary>
    public partial class ChildSessionDiagnosticsWindowViewModel : ObservableObject, IDisposable
    {
        private readonly CancellationTokenSource _lifetimeCts = new();
        private bool _disposed;

        private static readonly TimeSpan TermsrvWaitTimeout = TimeSpan.FromSeconds(20);

        private bool _checkFailed;
        private bool _refreshAfterVerificationPending;
        private bool _confirmDialogOpen;
        private bool _refreshAbandonedByDialog;

        [ObservableProperty]
        private string _statusText = "正在检测…";

        [ObservableProperty]
        private bool _isBusy;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(HasLastFixResult))]
        private string _lastFixResult = string.Empty;

        public bool HasLastFixResult => !string.IsNullOrWhiteSpace(LastFixResult);

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(ShowResults))]
        private bool _isChecking = true;

        public bool ShowResults => !IsChecking;

        public ObservableCollection<ChildSessionDiagnosticItem> Warnings { get; } = [];

        public ObservableCollection<ChildSessionDiagnosticItem> Notices { get; } = [];

        public ObservableCollection<ChildSessionDiagnosticItem> NormalItems { get; } = [];

        public bool HasWarnings => Warnings.Count > 0;

        public bool HasNotices => Notices.Count > 0;

        public bool HasNormalItems => NormalItems.Count > 0;

        public bool IsAllGood => !IsChecking && !_checkFailed && Warnings.Count == 0 && Notices.Count == 0;

        partial void OnIsCheckingChanged(bool value) => OnPropertyChanged(nameof(IsAllGood));

        public ChildSessionDiagnosticsWindowViewModel()
        {
            // 打开窗口走缓存路径：五分钟内的结论直接复用，避免每次开面板都重复跑系统文件校验。
            _ = RecheckCoreAsync(forceVerify: false, _lifetimeCts.Token);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _lifetimeCts.Cancel(); } catch { }
            _lifetimeCts.Dispose();
        }

        [RelayCommand]
        private Task RecheckAsync() => RecheckCoreAsync(forceVerify: true, _lifetimeCts.Token);

        private async Task RecheckCoreAsync(bool forceVerify, CancellationToken token)
        {
            if (IsBusy || _disposed || token.IsCancellationRequested) return;

            _refreshAbandonedByDialog = false;
            if (forceVerify)
                ChildSessionEnvironmentCheck.InvalidateScanCache();

            IsBusy = true;
            IsChecking = true;
            _checkFailed = false;
            StatusText = "正在检测…";

            try
            {
                // termsrv.dll 只能靠 sfc 校验，耗时明显高于注册表读取。先触发后台校验并等待结果，
                // 再只做一次 CollectAll，既不会先亮假警报，也避免重复跑整套系统检查拖慢面板。
                if (ChildSessionEnvironmentCheck.IsElevated())
                {
                    var state = await Task.Run(ChildSessionEnvironmentCheck.GetTermsrvState, token);
                    if (!state.Verified)
                    {
                        var deadline = DateTime.UtcNow + TermsrvWaitTimeout;
                        var noticeShown = false;

                        while (ChildSessionEnvironmentCheck.IsTermsrvVerifying && DateTime.UtcNow < deadline)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!noticeShown)
                            {
                                noticeShown = true;
                                StatusText = "正在校验系统组件库（termsrv.dll）…";
                            }

                            await Task.Delay(200, token);
                        }
                    }
                }

                var issues = await Task.Run(ChildSessionEnvironmentCheck.CollectAll, token);
                if (_disposed) return;

                Warnings.Clear();
                Notices.Clear();
                NormalItems.Clear();

                var warningCount = 0;
                var noticeCount = 0;
                foreach (var issue in issues)
                {
                    var item = new ChildSessionDiagnosticItem(issue);
                    switch (issue.Severity)
                    {
                        case ChildSessionIssueSeverity.Warning:
                            Warnings.Add(item);
                            warningCount++;
                            break;
                        case ChildSessionIssueSeverity.Notice:
                            Notices.Add(item);
                            noticeCount++;
                            break;
                        default:
                            NormalItems.Add(item);
                            break;
                    }
                }

                OnPropertyChanged(nameof(HasWarnings));
                OnPropertyChanged(nameof(HasNotices));
                OnPropertyChanged(nameof(HasNormalItems));
                OnPropertyChanged(nameof(IsAllGood));

                var status = warningCount == 0 && noticeCount == 0
                    ? "检查完成：没有发现问题。"
                    : $"检查完成：{warningCount} 个需要处理，{noticeCount} 个建议处理。";

                if (!ChildSessionEnvironmentCheck.GetTermsrvState().Verified)
                {
                    status += ChildSessionEnvironmentCheck.IsElevated()
                        ? "（termsrv.dll 完整性本次未能校验，可重新检测）"
                        : "（未以管理员身份运行，termsrv.dll 完整性未校验）";
                }

                StatusText = status;

                // 等待超时但后台校验仍在进行时，等后台结束后自动补刷一次，避免面板长期停留在「未验证」。
                if (ChildSessionEnvironmentCheck.IsElevated() && ChildSessionEnvironmentCheck.IsTermsrvVerifying)
                    _ = RefreshAfterVerificationAsync(token);
            }
            catch (OperationCanceledException)
            {
                // 窗口已关闭：取消等待并结束诊断，不再回写界面。
            }
            catch (Exception exception)
            {
                if (_disposed) return;
                _checkFailed = true;
                OnPropertyChanged(nameof(IsAllGood));
                StatusText = $"检查失败：{exception.Message}";
            }
            finally
            {
                if (!_disposed)
                {
                    IsChecking = false;
                    IsBusy = false;
                }
            }
        }

        private async Task RefreshAfterVerificationAsync(CancellationToken token)
        {
            if (_refreshAfterVerificationPending || _disposed) return;
            _refreshAfterVerificationPending = true;

            try
            {
                var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(2);
                while (ChildSessionEnvironmentCheck.IsTermsrvVerifying && DateTime.UtcNow < deadline)
                    await Task.Delay(500, token);

                // 修复确认框打开期间不刷新列表，防止用户确认时列表项已被替换。
                var dialogDeadline = DateTime.UtcNow + TimeSpan.FromMinutes(5);
                while (_confirmDialogOpen && DateTime.UtcNow < dialogDeadline)
                    await Task.Delay(200, token);

                if (_confirmDialogOpen)
                {
                    _refreshAbandonedByDialog = true;
                    return;
                }

                if (ChildSessionEnvironmentCheck.IsTermsrvVerifying || IsBusy || IsChecking || _disposed) return;

                await RecheckCoreAsync(forceVerify: false, token);
            }
            catch (OperationCanceledException)
            {
                // 窗口关闭后停止后续刷新循环，异步链随取消令牌释放，不再保留已关闭窗口的 ViewModel。
            }
            finally
            {
                _refreshAfterVerificationPending = false;
            }
        }

        [RelayCommand]
        private async Task FixAsync(ChildSessionDiagnosticItem? item)
        {
            if (item is null || item.IsFixing || IsBusy) return;

            var confirmed = false;
            _confirmDialogOpen = true;
            try
            {
                confirmed = UiMessageBox.Confirm(
                    "确认修复",
                    $"即将修复：{item.Title}{Environment.NewLine}{Environment.NewLine}{item.FixHint}"
                    + $"{Environment.NewLine}{Environment.NewLine}是否继续？",
                    owner: Application.Current.Windows.OfType<Views.ChildSession.ChildSessionDiagnosticsWindow>().FirstOrDefault());
            }
            finally
            {
                _confirmDialogOpen = false;
            }

            if (!confirmed)
            {
                if (_refreshAbandonedByDialog
                    && ChildSessionEnvironmentCheck.IsElevated()
                    && !IsBusy)
                {
                    _refreshAbandonedByDialog = false;
                    _ = RefreshAfterVerificationAsync(_lifetimeCts.Token);
                }
                return;
            }

            _refreshAbandonedByDialog = false;
            item.IsFixing = true;
            IsBusy = true;
            StatusText = $"正在修复：{item.Title}…";

            try
            {
                var result = await Task.Run(() => ChildSessionEnvironmentFixer.Fix(item.Id));
                StatusText = result.Message;
                LastFixResult = result.Message;

                // 仅成功时作废缓存：失败分支可能已经在新窗口拉起 sfc，立刻重检会与它并发运行。
                if (result.Success)
                    ChildSessionEnvironmentCheck.InvalidateScanCache();
            }
            catch (Exception exception)
            {
                StatusText = $"修复失败：{exception.Message}";
                LastFixResult = StatusText;
            }
            finally
            {
                item.IsFixing = false;
                IsBusy = false;
            }

            if (!_disposed)
                await RecheckCoreAsync(forceVerify: false, _lifetimeCts.Token);
        }

        [RelayCommand]
        private void CopyEnvironment()
        {
            var builder = new StringBuilder();
            builder.AppendLine("桌面分身环境检查");
            builder.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            builder.AppendLine($"管理员：{ChildSessionEnvironmentCheck.IsElevated()}");
            builder.AppendLine();

            AppendSection(builder, "需要处理", Warnings);
            AppendSection(builder, "建议处理", Notices);
            AppendSection(builder, "未触发", NormalItems);

            try
            {
                Clipboard.SetText(builder.ToString());
                StatusText = "环境信息已复制到剪贴板。";
            }
            catch (Exception exception)
            {
                StatusText = $"复制失败：{exception.Message}";
            }
        }

        private static void AppendSection(
            StringBuilder builder,
            string title,
            ObservableCollection<ChildSessionDiagnosticItem> items)
        {
            if (items.Count == 0) return;

            builder.AppendLine($"【{title}】");
            foreach (var item in items)
                builder.AppendLine($"- {item.Title}：{item.Summary}");
            builder.AppendLine();
        }
    }
}