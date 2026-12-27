using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace TrustStar.Helpers.ChildSession
{
    /// <summary>
    /// 布尔值取反后转可见性：关闭、隐藏类状态只在条件不成立时展示对应控件，
    /// 避免在视图模型里为每个否定状态再维护一份镜像属性。
    /// </summary>
    public sealed class InverseBooleanToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is true ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => value is Visibility.Visible ? false : true;
    }
}