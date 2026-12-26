using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Helpers
{
    /// <summary>
    /// 给 CardExpander 增加平滑的「高度」展开/收起动画（样式移植自 TrustSP）：
    /// 内容区高度从 0 平滑增长到实际高度（收起时平滑收回 0），列表下方随之平滑推移，同时内容淡入。
    /// 模板中需要有名为 PART_SmoothContentHost 的 Border 承载内容。
    /// </summary>
    public static class SmoothExpandBehavior
    {
        private const string HostPartName = "PART_SmoothContentHost";
        private static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(240);

        public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
            "Enabled", typeof(bool), typeof(SmoothExpandBehavior), new PropertyMetadata(false, OnEnabledChanged));

        public static void SetEnabled(DependencyObject d, bool value) => d.SetValue(EnabledProperty, value);
        public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Expander exp) return;
            if ((bool)e.NewValue)
            {
                exp.Expanded += OnExpanded;
                exp.Collapsed += OnCollapsed;
                exp.Loaded += OnLoaded;
            }
            else
            {
                exp.Expanded -= OnExpanded;
                exp.Collapsed -= OnCollapsed;
                exp.Loaded -= OnLoaded;
            }
        }

        private static Border? GetHost(Expander exp)
        {
            if (exp.Template == null) exp.ApplyTemplate();
            return exp.Template?.FindName(HostPartName, exp) as Border;
        }

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander exp) return;
            var host = GetHost(exp);
            if (host == null || exp.IsExpanded) return;
            host.BeginAnimation(FrameworkElement.HeightProperty, null);
            host.Height = 0;
        }

        private static void OnExpanded(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander exp) return;
            var host = GetHost(exp);
            if (host == null) return;

            host.BeginAnimation(FrameworkElement.HeightProperty, null);
            host.BeginAnimation(UIElement.OpacityProperty, null);
            host.Height = double.NaN;
            host.Opacity = 1;

            // 卡片详情可能是懒加载模板（IsExpanded 触发后才实例化），要等这一轮布局/绑定完成后才能量到真实目标高度，
            // 否则会量到空内容，展开动画不生效。
            exp.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!exp.IsExpanded) return;
                var currentHost = GetHost(exp);
                if (currentHost == null) return;

                currentHost.BeginAnimation(FrameworkElement.HeightProperty, null);
                currentHost.BeginAnimation(UIElement.OpacityProperty, null);
                currentHost.Height = double.NaN;
                currentHost.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double target = currentHost.DesiredSize.Height;
                if (target <= 0 || double.IsInfinity(target))
                {
                    currentHost.Opacity = 1;
                    return;
                }

                currentHost.Height = 0;
                var grow = new DoubleAnimation(0, target, Duration)
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                grow.Completed += (_, _) =>
                {
                    currentHost.BeginAnimation(FrameworkElement.HeightProperty, null);
                    currentHost.Height = double.NaN;
                };
                currentHost.BeginAnimation(FrameworkElement.HeightProperty, grow);

                var fade = new DoubleAnimation(0, 1, Duration) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
                currentHost.Opacity = 0;
                currentHost.BeginAnimation(UIElement.OpacityProperty, fade);
            }));
        }

        private static void OnCollapsed(object sender, RoutedEventArgs e)
        {
            if (sender is not Expander exp) return;
            var host = GetHost(exp);
            if (host == null) return;

            host.BeginAnimation(FrameworkElement.HeightProperty, null);
            host.BeginAnimation(UIElement.OpacityProperty, null);

            double current = host.ActualHeight;
            if (double.IsNaN(host.Height) || current <= 0.5)
            {
                host.Height = 0;
                host.Opacity = 1;
                return;
            }

            host.Height = current;
            var shrink = new DoubleAnimation(current, 0, Duration)
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
            };
            shrink.Completed += (_, _) =>
            {
                host.BeginAnimation(FrameworkElement.HeightProperty, null);
                host.Height = 0;
            };
            host.BeginAnimation(FrameworkElement.HeightProperty, shrink);
        }
    }
}