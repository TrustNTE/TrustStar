using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrustStar.Helpers.Presentation;
using TrustStar.ViewModels.Automation;
using TrustStar.Views.Windows.Automation;

namespace TrustStar.Views.Pages.Automation
{
    public partial class JsScriptPage : UserControl
    {
        private JsEditorWindow? _editorWindow;

        public JsScriptPage(JsScriptViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            ForeignList.ItemsSource = AiMod.Models.Where(m => m.Region == "国外").ToList();
            ChinaList.ItemsSource = AiMod.Models.Where(m => m.Region == "国内").ToList();
        }

        private async void OnAiCardClick(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is AiInfo ai)
                await AiMod.ShowAsync(ai);
        }

        private async void OnCopyDocClick(object sender, RoutedEventArgs e)
            => await ApiDoc.CopyToClipboardAsync();

        private void OnOpenEditorClick(object sender, RoutedEventArgs e)
        {
            if (_editorWindow != null && _editorWindow.IsLoaded)
            {
                _editorWindow.Activate();
                return;
            }
            var editor = new JsEditorWindow(DataContext!)
            {
                Owner = Window.GetWindow(this)
            };
            editor.Closed += (_, _) => _editorWindow = null;
            _editorWindow = editor;
            editor.Show();
        }
    }
}