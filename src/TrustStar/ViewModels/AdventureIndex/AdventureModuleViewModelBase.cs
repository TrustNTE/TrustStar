using System;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models.AdventureIndex;
using TrustStar.Services;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels.AdventureIndex
{
    /// <summary>
    /// 冒险索引模块卡片公共 ViewModel：布局与截图引擎卡片一致的进度环 + 启动/停止按钮，
    /// 卡片可展开查看详情；具体玩法内容当前为 TODO 占位。
    /// </summary>
    public abstract partial class AdventureModuleViewModelBase : ObservableObject
    {
        private readonly IAdventureIndexService _service;
        private readonly IDialogService _dialog;
        private readonly ILogService _log;

        public AdventureModuleId ModuleId { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public string PlaceholderText => $"「{Title}」功能暂未接入，后续版本开放。";

        [ObservableProperty] private bool _isExpanded;
        [ObservableProperty] private bool _isRunning;
        [ObservableProperty] private bool _isBusy;
        [ObservableProperty] private string _startButtonText = "启动";
        [ObservableProperty] private string _statusText = "未启动";

        public bool IsToggleActive => IsRunning || IsBusy;

        public event EventHandler? StateChanged;

        protected AdventureModuleViewModelBase(AdventureModuleId moduleId, string title, string subtitle,
            IAdventureIndexService service, IDialogService dialog, ILogService log)
        {
            ArgumentNullException.ThrowIfNull(service);
            ArgumentNullException.ThrowIfNull(dialog);
            ArgumentNullException.ThrowIfNull(log);
            ArgumentException.ThrowIfNullOrWhiteSpace(title);
            ArgumentException.ThrowIfNullOrWhiteSpace(subtitle);

            ModuleId = moduleId;
            Title = title;
            Subtitle = subtitle;
            _service = service;
            _dialog = dialog;
            _log = log;
        }

        partial void OnIsRunningChanged(bool value) => RefreshToggleState();

        partial void OnIsBusyChanged(bool value) => RefreshToggleState();

        private void RefreshToggleState()
        {
            OnPropertyChanged(nameof(IsToggleActive));
            StartButtonText = IsToggleActive ? "停止" : "启动";
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        [RelayCommand]
        private async Task ToggleAsync(CancellationToken cancellationToken)
        {
            if (IsBusy) return;

            if (IsRunning)
            {
                IsBusy = true;
                try
                {
                    await _service.StopAsync(ModuleId, cancellationToken);
                    IsRunning = false;
                    StatusText = "未启动";
                }
                catch (OperationCanceledException)
                {
                    // 用户取消：保持当前运行状态，不做故障处理。
                }
                catch (Exception ex)
                {
                    _log.LogError($"[冒险索引] {Title}停止失败：{ex.GetType().Name}: {ex.Message}");
                    _log.LogDebug($"[冒险索引] {Title}停止失败堆栈：{ex}");
                    StatusText = "停止失败";
                    _dialog.ShowError($"{Title}停止失败", ex.Message);
                }
                finally
                {
                    IsBusy = false;
                }
                return;
            }

            // 所有玩法启动前置判断只由截图引擎决定。
            if (!EngineGuard.EnsureReady()) return;

            IsBusy = true;
            try
            {
                StatusText = "启动中…";
                bool started = await _service.StartAsync(ModuleId, cancellationToken);
                if (!started)
                {
                    StatusText = "暂未接入";
                    IsBusy = false;
                    await _dialog.ShowInfoAsync(Title, $"「{Title}」功能暂未接入，敬请期待。");
                    return;
                }

                IsRunning = true;
                StatusText = "运行中";
            }
            catch (OperationCanceledException)
            {
                StatusText = IsRunning ? "运行中" : "未启动";
            }
            catch (Exception ex)
            {
                _log.LogError($"[冒险索引] {Title}启动失败：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[冒险索引] {Title}启动失败堆栈：{ex}");
                StatusText = "启动失败";
                _dialog.ShowError($"{Title}启动失败", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
