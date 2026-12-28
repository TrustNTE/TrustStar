using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TrustStar.Models.Automation;

namespace TrustStar.Views.Windows.Automation
{
    /// <summary>任务编辑对话框：纯代码构建，自动跟随应用深/浅主题。</summary>
    public static class TaskEditDialog
    {
        /// <summary>编辑任务副本；确定返回新对象，取消返回 null。Type/Target 不在此修改。</summary>
        public static SchedulerTaskItem? Show(SchedulerTaskItem task)
        {
            var content = new StackPanel { Margin = new Thickness(28, 4, 28, 20) };

            var nameBox = MakeField(content, "任务名称", task.Name);
            var runNumBox = MakeField(content, "执行次数（1~9999）", task.RunNum.ToString());
            var timeoutBox = MakeField(content, "单次超时秒数（0 = 不限时）", task.TimeoutSeconds.ToString());
            var retryBox = MakeField(content, "失败重试次数（0 = 不重试）", task.RetryCount.ToString());
            var delayBox = MakeField(content, "重试间隔毫秒（0~600000）", task.RetryDelayMs.ToString());

            var enabledBox = new CheckBox
            {
                Content = "启用该任务",
                IsChecked = task.Enabled,
                Margin = new Thickness(0, 0, 0, 16)
            };
            content.Children.Add(enabledBox);

            var ok = new Wpf.Ui.Controls.Button
            {
                Content = "确定",
                Appearance = Wpf.Ui.Controls.ControlAppearance.Primary,
                Width = 96,
                IsDefault = true,
                Margin = new Thickness(0, 0, 8, 0)
            };
            var cancel = new Wpf.Ui.Controls.Button { Content = "取消", Width = 96, IsCancel = true };
            var btns = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            btns.Children.Add(ok);
            btns.Children.Add(cancel);
            content.Children.Add(btns);

            var title = $"编辑任务 - {task.Name}";
            var titleBar = new Wpf.Ui.Controls.TitleBar { Title = title, ShowMinimize = false, ShowMaximize = false };

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(titleBar, 0);
            Grid.SetRow(content, 1);
            root.Children.Add(titleBar);
            root.Children.Add(content);

            var owner = Application.Current.Windows
                .OfType<Window>().FirstOrDefault(w => w.IsActive)
                ?? Application.Current.MainWindow;

            var win = new Wpf.Ui.Controls.FluentWindow
            {
                Title = title,
                Owner = owner,
                Width = 460,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ExtendsContentIntoTitleBar = true,
                WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Mica,
                Content = root
            };
            win.SetResourceReference(Window.ForegroundProperty, "TextFillColorPrimaryBrush");

            SchedulerTaskItem? result = null;
            ok.Click += (_, _) =>
            {
                if (!TryParseInt(runNumBox.Text, 1, 9999, "执行次数", out var runNum)) return;
                if (!TryParseInt(timeoutBox.Text, 0, 86400, "单次超时秒数", out var timeout)) return;
                if (!TryParseInt(retryBox.Text, 0, 99, "失败重试次数", out var retry)) return;
                if (!TryParseInt(delayBox.Text, 0, 600000, "重试间隔毫秒", out var delay)) return;

                result = new SchedulerTaskItem
                {
                    Name = nameBox.Text?.Trim() ?? string.Empty,
                    Type = task.Type,
                    Target = task.Target,
                    RunNum = runNum,
                    Enabled = enabledBox.IsChecked == true,
                    TimeoutSeconds = timeout,
                    RetryCount = retry,
                    RetryDelayMs = delay
                };
                win.Close();
            };

            nameBox.Focus();
            win.ShowDialog();
            return result;
        }

        /// <summary>小标签 + 输入框一行，返回输入框供校验。</summary>
        private static TextBox MakeField(StackPanel panel, string label, string initial)
        {
            panel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11,
                Opacity = 0.7,
                Margin = new Thickness(0, 0, 0, 2)
            });
            var tb = new Wpf.Ui.Controls.TextBox { Text = initial, Margin = new Thickness(0, 0, 0, 10) };
            panel.Children.Add(tb);
            return tb;
        }

        private static bool TryParseInt(string? text, int min, int max, string label, out int value)
        {
            if (!int.TryParse(text?.Trim(), out value) || value < min || value > max)
            {
                MessageBox.Show(
                    $"「{label}」需要 {min}~{max} 之间的整数",
                    "输入无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }
    }
}