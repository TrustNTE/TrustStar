using System.Windows;
using StarTrustDPS.Helpers.Presentation;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.Views.Windows;

namespace StarTrustDPS.Services.Implementations
{
    public sealed class DialogService : IDialogService
    {
        public bool Confirm(string title, string message)
        {
            return Application.Current.Dispatcher.Invoke(() => UiMessageBox.Confirm(title, message));
        }

        public void ShowInfo(string title, string message)
        {
            Application.Current.Dispatcher.Invoke(() => UiMessageBox.Info(title, message));
        }

        public void ShowError(string title, string message)
        {
            Application.Current.Dispatcher.Invoke(() => UiMessageBox.Error(title, message));
        }

        public string? PickColor(string currentHex)
        {
            return Application.Current.Dispatcher.Invoke(() =>
            {
                var owner = Application.Current.MainWindow;
                var dialog = new ColorPickerWindow(currentHex);
                if (owner != null && owner != dialog && owner.IsLoaded)
                    dialog.Owner = owner;
                return dialog.ShowDialog() == true ? dialog.SelectedHex : null;
            });
        }
    }
}