using System.Windows;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.Services.Implementations
{
    public sealed class DialogService : IDialogService
    {
        public bool Confirm(string title, string message)
        {
            var result = Application.Current.Dispatcher.Invoke(() =>
                MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.OKCancel, MessageBoxImage.Question));
            return result == MessageBoxResult.OK;
        }

        public void ShowInfo(string title, string message)
        {
            Application.Current.Dispatcher.Invoke(() =>
                MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.OK, MessageBoxImage.Information));
        }

        public void ShowError(string title, string message)
        {
            Application.Current.Dispatcher.Invoke(() =>
                MessageBox.Show(Application.Current.MainWindow, message, title, MessageBoxButton.OK, MessageBoxImage.Error));
        }
    }
}