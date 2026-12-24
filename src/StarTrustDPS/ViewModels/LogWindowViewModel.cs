using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
{
    public partial class LogWindowViewModel : ObservableObject, IDisposable
    {
        private const int MaxLines = 2000;
        private readonly ILogService _log;

        public ObservableCollection<string> Lines { get; } = new();

        [ObservableProperty] private bool _autoScroll = true;

        public LogWindowViewModel(ILogService log)
        {
            _log = log;
            _log.OnLogReceived += OnLogReceived;
            _log.LogInfo("[LOG] 日志窗口已打开");
        }

        private void OnLogReceived(string line)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            dispatcher.BeginInvoke(new Action(() =>
            {
                Lines.Add(line);
                while (Lines.Count > MaxLines) Lines.RemoveAt(0);
            }));
        }

        [RelayCommand]
        private void Clear()
        {
            Lines.Clear();
            int deleted = _log.ClearLogFiles();
            _log.LogInfo($"[LOG] 日志已清空（删除 {deleted} 个历史日志文件）");
        }

        public void Dispose() => _log.OnLogReceived -= OnLogReceived;
    }
}