using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    /// <summary>字体下载窗口 VM：进度、状态开关、取消（移植自 TrustSP）。</summary>
    public partial class FontDownloadWindowViewModel : ObservableObject
    {
        private readonly IFontDownloadService _downloadService;
        private readonly CancellationTokenSource _cts = new();

        [ObservableProperty] private double _progressPercent;
        [ObservableProperty] private bool _isDownloading = true;
        [ObservableProperty] private bool _isDone;
        [ObservableProperty] private bool _isCancelled;
        [ObservableProperty] private bool _isFailed;
        [ObservableProperty] private int _extractedCount;
        [ObservableProperty] private string _errorDetail = "";

        public Action? CloseRequested;

        public FontDownloadWindowViewModel(IFontDownloadService downloadService)
            => _downloadService = downloadService;

        public void Start() => _ = RunAsync();

        private async Task RunAsync()
        {
            try
            {
                var progress = new Progress<double>(p => ProgressPercent = Math.Min(p, 100));
                int count = await _downloadService.DownloadAndExtractAsync(progress, _cts.Token);
                ProgressPercent = 100;
                ExtractedCount = count;
                IsDownloading = false;
                IsDone = true;
                await Task.Delay(1200);
                CloseRequested?.Invoke();
            }
            catch (OperationCanceledException)
            {
                IsDownloading = false;
                IsCancelled = true;
            }
            catch (Exception ex)
            {
                ErrorDetail = ex.Message;
                IsDownloading = false;
                IsFailed = true;
            }
        }

        [RelayCommand]
        private void CancelOrClose()
        {
            _cts.Cancel();
            CloseRequested?.Invoke();
        }

        public void Cancel() => _cts.Cancel();
    }
}