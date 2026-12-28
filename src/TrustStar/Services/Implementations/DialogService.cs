using System.Windows;
using TrustStar.Helpers.Presentation;
using TrustStar.Services.Interfaces;
using TrustStar.Views.Windows;

namespace TrustStar.Services.Implementations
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

        public Task ShowInfoAsync(string title, string message)
        {
            Application.Current.Dispatcher.Invoke(() => UiMessageBox.Info(title, message));
            return Task.CompletedTask;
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

        public Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "确定", string cancelText = "取消")
        {
            return Task.FromResult(Application.Current.Dispatcher.Invoke(
                () => UiMessageBox.Confirm(title, message, confirmText, cancelText)));
        }

        public Task<string?> ShowInputAsync(string title, string? initialText = null)
        {
            return Task.FromResult(Application.Current.Dispatcher.Invoke(
                () => RenameDialog.Show(title, initialText ?? string.Empty)));
        }
    }
}