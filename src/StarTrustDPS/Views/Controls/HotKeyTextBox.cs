using System.Windows;
using System.Windows.Input;
using StarTrustDPS.Models.Hotkey;
using StarTrustDPS.Services.Implementations;

namespace StarTrustDPS.Views.Controls
{
    /// <summary>
    /// 快捷键录制框：只读，聚焦后直接按键即可录制；Delete / Backspace / Esc 清空。
    /// 聚焦期间通过 HotKeyCaptureGate 暂停快捷键分发，避免录入时误触发功能。
    /// </summary>
    public sealed class HotKeyTextBox : Wpf.Ui.Controls.TextBox
    {
        public static readonly DependencyProperty HotKeyProperty =
            DependencyProperty.Register(nameof(HotKey), typeof(HotKey), typeof(HotKeyTextBox),
                new FrameworkPropertyMetadata(HotKey.None, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHotKeyChanged));

        public HotKey HotKey
        {
            get => (HotKey)GetValue(HotKeyProperty);
            set => SetValue(HotKeyProperty, value);
        }

        private static void OnHotKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is HotKeyTextBox textBox)
                textBox.Text = (e.NewValue as HotKey)?.ToString() ?? "< None >";
        }

        public HotKeyTextBox()
        {
            IsReadOnly = true;
            Focusable = true;
            Text = "< None >";
            TextAlignment = TextAlignment.Center;
            VerticalContentAlignment = VerticalAlignment.Center;

            SetResourceReference(BackgroundProperty, "ControlFillColorDefaultBrush");
            SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");
            BorderThickness = new Thickness(0);
            Padding = new Thickness(8, 4, 8, 4);

            PreviewKeyDown += OnPreviewKeyDown;
            // 页面切换或控件卸载时可能来不及触发失焦，这里兜底释放录入闸门，避免快捷键被永久静音。
            Unloaded += (_, _) => HotKeyCaptureGate.End();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;

            // Alt 组合键在 WPF 里主键会落到 SystemKey，取真实键避免录出 "Alt+System"。
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key is Key.Delete or Key.Back or Key.Escape)
            {
                HotKey = HotKey.None;
                return;
            }

            // 修饰键单按、Tab、IME 中间态只吞掉不提交。
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
                or Key.None or Key.System or Key.Tab
                or Key.ImeProcessed or Key.DeadCharProcessed)
            {
                return;
            }

            HotKey = new HotKey { Key = key, Modifiers = Keyboard.Modifiers };
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            HotKeyCaptureGate.Begin();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            HotKeyCaptureGate.End();
        }
    }
}