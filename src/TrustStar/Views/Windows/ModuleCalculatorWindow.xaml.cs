using TrustStar.ViewModels.ModuleCalculator;
using Wpf.Ui.Controls;

namespace TrustStar.Views.Windows
{
    public partial class ModuleCalculatorWindow : FluentWindow
    {
        private readonly ModuleCalculatorViewModel _viewModel;

        public ModuleCalculatorWindow(ModuleCalculatorViewModel viewModel)
        {
            _viewModel = viewModel;
            InitializeComponent();
            DataContext = viewModel;
            Closed += (_, _) => _viewModel.Dispose();
        }
    }
}