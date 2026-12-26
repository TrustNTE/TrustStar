using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace StarTrustDPS.Views.Windows
{
    public partial class MirrorCdkInputDialog : FluentWindow
    {
        /// <summary>用户输入并确认后的 CDK（已 Trim）。</summary>
        public string? Cdk => CdkBox.Text?.Trim();

        public MirrorCdkInputDialog()
        {
            InitializeComponent();
            Loaded += (_, _) => CdkBox.Focus();
        }

        private void OnCdkBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) OnConfirmClick(sender, new RoutedEventArgs());
        }

        private void OnConfirmClick(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(CdkBox.Text))
            {
                CdkBox.Focus();
                return;
            }
            DialogResult = true;
            Close();
        }

        private void OnCancelClick(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void OnGetCdkClick(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("https://mirrorchyan.com/zh/get-start") { UseShellExecute = true });
            }
            catch { }
        }
    }
}