using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    public partial class AboutWindow : FluentWindow
    {
        public AboutWindow(string? version = null)
        {
            InitializeComponent();
            if (!string.IsNullOrWhiteSpace(version))
                VersionText.Text = $"版本：v{version.TrimStart('v', 'V')}";
        }

        private void Hyperlink_OnRequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = e.Uri.AbsoluteUri,
                    UseShellExecute = true
                });
            }
            catch { }
            e.Handled = true;
        }

        private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();
    }
}