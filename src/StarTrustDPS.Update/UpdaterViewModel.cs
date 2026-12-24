using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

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

        private string _statusText = "正在检查更新...";
        public string StatusText { get => _statusText; set => Set(ref _statusText, value); }

        private string _detailText = string.Empty;
        public string DetailText { get => _detailText; set => Set(ref _detailText, value); }

        private string _progressText = string.Empty;
        public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }

        private double _progressPercent;
        public double ProgressPercent { get => _progressPercent; set => Set(ref _progressPercent, value); }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                Set(ref _isBusy, value);
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNotBusy)));
                (UpdateMainCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (UpdateUpdaterCommand as RelayCommand)?.RaiseCanExecuteChanged();
                (StartMainCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }
        public bool IsNotBusy => !_isBusy;

        private bool _showUpdateMain;
        public bool ShowUpdateMain { get => _showUpdateMain; set => Set(ref _showUpdateMain, value); }

        private bool _showUpdateUpdater;
        public bool ShowUpdateUpdater { get => _showUpdateUpdater; set => Set(ref _showUpdateUpdater, value); }

        private bool _showStartMain;
        public bool ShowStartMain { get => _showStartMain; set => Set(ref _showStartMain, value); }

        public Func<Task>? UpdateMainAction { get; set; }
        public Func<Task>? UpdateUpdaterAction { get; set; }
        public Action? StartMainAction { get; set; }

        public RelayCommand UpdateMainCommand { get; }
        public RelayCommand UpdateUpdaterCommand { get; }
        public RelayCommand StartMainCommand { get; }
        public RelayCommand ExitCommand { get; }

        public UpdaterViewModel()
        {
            UpdateMainCommand = new RelayCommand(async () => { if (UpdateMainAction != null) await UpdateMainAction(); }, () => !IsBusy && ShowUpdateMain);
            UpdateUpdaterCommand = new RelayCommand(async () => { if (UpdateUpdaterAction != null) await UpdateUpdaterAction(); }, () => !IsBusy && ShowUpdateUpdater);
            StartMainCommand = new RelayCommand(() => StartMainAction?.Invoke(), () => !IsBusy && ShowStartMain);
            ExitCommand = new RelayCommand(() => System.Windows.Application.Current.Shutdown());
        }

        public void RefreshCommands()
        {
            UpdateMainCommand.RaiseCanExecuteChanged();
            UpdateUpdaterCommand.RaiseCanExecuteChanged();
            StartMainCommand.RaiseCanExecuteChanged();
        }
    }

    public sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool>? _canExecute;
        public RelayCommand(Action execute, Func<bool>? canExecute = null) { _execute = execute; _canExecute = canExecute; }
        public event EventHandler? CanExecuteChanged;
        public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;
        public void Execute(object? parameter) => _execute();
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}