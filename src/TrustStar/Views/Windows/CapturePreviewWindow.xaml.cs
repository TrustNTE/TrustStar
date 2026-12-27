using TrustStar.ViewModels;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows
{
    public partial class CapturePreviewWindow : FluentWindow
    {
        private readonly Action _onClosed;

        public CapturePreviewWindow(CaptureEngineViewModel viewModel, Action onClosed)
        {
            InitializeComponent();
            DataContext = viewModel;
            _onClosed = onClosed;
            Closed += (_, _) => _onClosed();
        }
    }
}