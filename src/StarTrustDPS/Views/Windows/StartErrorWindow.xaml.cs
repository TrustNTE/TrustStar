using System;
using System.Windows;
using StarTrustDPS.Services.Interfaces;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    public partial class StartErrorWindow : FluentWindow
    {
        private readonly IStartPageNavigator _startPageNavigator;

        public StartErrorWindow(IStartPageNavigator startPageNavigator)
        {
            InitializeComponent();
            _startPageNavigator = startPageNavigator;

            // 无 Owner（如快捷键触发、主窗未就绪）时 CenterOwner 会退化为屏幕左上角，这里统一兜底居中
            Loaded += (_, _) =>
            {
                if (Owner == null)
                {
                    WindowStartupLocation = WindowStartupLocation.CenterScreen;
                    var wa = SystemParameters.WorkArea;
                    Left = wa.Left + (wa.Width - ActualWidth) / 2;
                    Top = wa.Top + (wa.Height - ActualHeight) / 2;
                }
            };
        }

        private void GotoCapture_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // goto-interval 让启动页展开截图设置面板并滚动到截图器卡片
                _startPageNavigator.NavigateTo("goto-interval");
                Close();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[StartErrorWindow] 跳转失败: {ex.Message}");
                Close();
            }
        }
    }
}