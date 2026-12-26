using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>
    /// 取色对话框（WPF 自绘，用来替代 TrustSP 里的 WinForms ColorDialog，避免启用 UseWindowsForms 造成命名冲突）。
    /// 支持十六进制输入 + RGB 滑块，返回 #RRGGBB。
    /// </summary>
    public partial class ColorPickerWindow : FluentWindow
    {
        private bool _loading;
        private Color _current = Colors.White;

        public string SelectedHex { get; private set; } = "#FFFFFF";

        public ColorPickerWindow(string? initialHex = null)
        {
            InitializeComponent();
            _loading = true;
            _current = TryParseHex(initialHex, out var color) ? color : Colors.White;
            ApplyColor(_current, updateHexBox: true);
            _loading = false;
        }

        private void ApplyColor(Color c, bool updateHexBox)
        {
            _current = c;
            RSlider.Value = c.R;
            GSlider.Value = c.G;
            BSlider.Value = c.B;
            RValue.Text = c.R.ToString();
            GValue.Text = c.G.ToString();
            BValue.Text = c.B.ToString();
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            PreviewBorder.Background = brush;
            SelectedHex = Format(c);
            if (updateHexBox) HexBox.Text = SelectedHex;
        }

        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_loading || RSlider == null || GSlider == null || BSlider == null) return;
            var c = Color.FromRgb(
                (byte)Math.Round(RSlider.Value),
                (byte)Math.Round(GSlider.Value),
                (byte)Math.Round(BSlider.Value));
            _loading = true;
            ApplyColor(c, updateHexBox: true);
            _loading = false;
        }

        private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            if (TryParseHex(HexBox.Text, out var c))
            {
                _loading = true;
                ApplyColor(c, updateHexBox: false);
                _loading = false;
            }
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (TryParseHex(HexBox.Text, out var c))
                _current = c;
            SelectedHex = Format(_current);
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private static bool TryParseHex(string? hex, out Color color)
        {
            color = Colors.White;
            if (string.IsNullOrWhiteSpace(hex)) return false;
            string s = hex.Trim();
            if (!s.StartsWith('#')) s = "#" + s;
            if (s.Length != 7) return false;
            if (!byte.TryParse(s.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte r)
                || !byte.TryParse(s.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte g)
                || !byte.TryParse(s.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                return false;
            color = Color.FromRgb(r, g, b);
            return true;
        }

        private static string Format(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }
}