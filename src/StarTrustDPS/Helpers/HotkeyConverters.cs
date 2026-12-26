using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace StarTrustDPS.Helpers
{
    /// <summary>快捷键树层级 → 左侧缩进（每级 18 DIP）。</summary>
    public sealed class HotkeyIndentConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => new Thickness(value is int level && level > 0 ? level * 18 : 0, 0, 0, 0);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>true → Collapsed，false → Visible（目录行不显示按键绑定控件）。</summary>
    public sealed class InverseBooleanToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}