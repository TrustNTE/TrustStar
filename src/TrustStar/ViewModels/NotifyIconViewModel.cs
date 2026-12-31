using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Services.ChildSession;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    /// <summary>托盘菜单 ViewModel：承接托盘右键菜单与左键双击的显示/隐藏、截图、日志、更新和退出。</summary>
    public partial class NotifyIconViewModel : ObservableObject, IDisposable
    {
        private readonly IWindowService _windows;
        private readonly IChildSessionService _childSession;
        private readonly CaptureEngineViewModel _capture;
        private readonly MainWindowViewModel _mainWindow;
        private bool _disposed;

        public bool IsChildSessionMenuVisible => !App.IsChildSessionInstance;

        public string ToggleCaptureText => _capture.IsRunning ? "停止截图" : "启动截图";

        public NotifyIconViewModel(
            IWindowService windows,
            IChildSessionService childSession,
            CaptureEngineViewModel capture,
            MainWindowViewModel mainWindow)
        {
            _windows = windows;
            _childSession = childSession;
            _capture = capture;
            _mainWindow = mainWindow;
            _capture.PropertyChanged += OnCapturePropertyChanged;
        }

        [RelayCommand]
        public void ShowOrHide()
        {
            var window = Application.Current?.MainWindow;
            if (window == null) return;

            if (window.Visibility == Visibility.Visible && window.WindowState != WindowState.Minimized)
                _windows.HideMainWindow();
            else
                _windows.ShowMainWindow();
        }

        [RelayCommand]
        private void ToggleCapture()
        {
            if (_capture.ToggleCaptureCommand.CanExecute(null))
                _capture.ToggleCaptureCommand.Execute(null);
        }

        [RelayCommand]
        private void OpenChildSession()
        {
            if (App.IsChildSessionInstance) return;
            _childSession.ShowWindow();
        }

        [RelayCommand]
        private void OpenLog()
        {
            (App.Services.GetService(typeof(StartPageViewModel)) as StartPageViewModel)
                ?.OpenLogWindowCommand.Execute(null);
        }

        [RelayCommand]
        private void CheckUpdate()
        {
            _mainWindow.CheckUpdateFromTrayCommand.Execute(null);
        }

        [RelayCommand]
        private void Exit()
        {
            _windows.ExitApplication();
        }

        private void OnCapturePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(CaptureEngineViewModel.IsRunning))
                OnPropertyChanged(nameof(ToggleCaptureText));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _capture.PropertyChanged -= OnCapturePropertyChanged;
        }
    }
}