using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace StarTrustDPS.Update
{
    public sealed class UpdaterViewModel : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (!EqualityComparer<T>.Default.Equals(field, value))
            {
                field = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            }
        }

        private string _statusText = "正在初始化...";
        public string StatusText { get => _statusText; set => Set(ref _statusText, value); }

        private string _detailText = string.Empty;
        public string DetailText { get => _detailText; set => Set(ref _detailText, value); }

        private string _progressText = string.Empty;
        public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }

        private double _progressPercent;
        public double ProgressPercent { get => _progressPercent; set => Set(ref _progressPercent, value); }
    }
}