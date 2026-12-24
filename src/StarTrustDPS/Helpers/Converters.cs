using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace StarTrustDPS.Helpers
{
    public sealed class NullOrEmptyToCollapsedConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is string s && !string.IsNullOrEmpty(s) ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class NullToCollapsedConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is null || (value is string s && s.Length == 0) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    public sealed class InverseBooleanConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is bool b && !b;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is bool b && !b;
    }

    /// <summary>伤害进度条宽度：BarRatio(0~1) × 容器实际宽度，非零占比至少保留 4px 可见。</summary>
    public sealed class BarWidthConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values == null || values.Length < 2) return 0d;
            double ratio = ToDouble(values[0]);
            double totalWidth = ToDouble(values[1]);
            if (totalWidth <= 0 || ratio <= 0) return 0d;
            double width = Math.Clamp(ratio, 0d, 1d) * totalWidth;
            return width < 4d ? Math.Min(4d, totalWidth) : width;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();

        private static double ToDouble(object? value) => value switch
        {
            double d => d,
            float f => f,
            int i => i,
            long l => l,
            _ => 0d
        };
    }

    /// <summary>日志行按级别着色：ERROR 红 / WARN 橙 / DEBUG 灰 / TRACE 淡紫青 / INFO 主文字色。</summary>
    public sealed class LogLevelToBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush ErrorBrush = Freeze(Color.FromRgb(0xFF, 0x6B, 0x6B));
        private static readonly SolidColorBrush WarnBrush = Freeze(Color.FromRgb(0xFF, 0xB4, 0x54));
        private static readonly SolidColorBrush DebugBrush = Freeze(Color.FromRgb(0x8E, 0x8E, 0xA8));
        private static readonly SolidColorBrush TraceBrush = Freeze(Color.FromRgb(0x6F, 0xB7, 0xC7));
        private static readonly SolidColorBrush InfoBrush = Freeze(Color.FromRgb(0xE8, 0xE8, 0xF2));

        private static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            string line = value as string ?? string.Empty;
            if (line.Contains("] [ERROR]", StringComparison.Ordinal)) return ErrorBrush;
            if (line.Contains("] [WARN]", StringComparison.Ordinal)) return WarnBrush;
            if (line.Contains("] [DEBUG]", StringComparison.Ordinal)) return DebugBrush;
            if (line.Contains("] [TRACE]", StringComparison.Ordinal)) return TraceBrush;
            return InfoBrush;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}