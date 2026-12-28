using System;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows.Automation
{
    public partial class JsEditorWindow : FluentWindow
    {
        public JsEditorWindow(object viewModel)
        {
            InitializeComponent();
            DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        }
    }
}