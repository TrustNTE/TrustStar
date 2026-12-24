using System.Globalization;
using System.Windows.Data;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Helpers
{
    /// <summary>截图引擎启动/停止按钮：运行中红色停止，否则主色启动。</summary>
    public sealed class ButtonAppearanceConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? ControlAppearance.Danger : ControlAppearance.Primary;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public sealed class ButtonIconConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is true ? SymbolRegular.Stop24 : SymbolRegular.Play24;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}