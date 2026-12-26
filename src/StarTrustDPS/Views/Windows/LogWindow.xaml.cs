using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.ViewModels;
using StarTrustDPS.Views.Controls;
using Wpf.Ui.Controls;

namespace StarTrustDPS.Views.Windows
{
    /// <summary>运行日志窗口（完整复刻自 TrustSP）：级别 chips、开发者模式开关、一键复制、清空界面。</summary>
    public partial class LogWindow : FluentWindow
    {
        private readonly LogWindowViewModel _viewModel;
        private readonly IConfigService _configService;
        private readonly ILogService _logService;
        private bool _closed;

        public LogWindow(LogWindowViewModel viewModel, IConfigService configService, ILogService logService)
        {
            InitializeComponent();
            _viewModel = viewModel;
            _configService = configService;
            _logService = logService;
            DataContext = viewModel;

            // 开发者模式初始化：读配置 + 兜底推送（不依赖事件是否触发）
            bool devMode = _configService.Current.IsDeveloperMode;
            DevToggle.IsChecked = devMode;
            _logService.VerboseEnabled = devMode || _configService.Current.EnableDebugLog || Debugger.IsAttached;
            MainConsole.MaxVisibleLines = 5000;
            if (devMode) ChipAll.IsChecked = true;
            else ChipInfo.IsChecked = true;

            // 回填共享缓冲（cap 200）里的历史日志，再订阅实时日志
            foreach (var log in _viewModel.Logs)
                MainConsole.EnqueueLine(log);
            _logService.OnLogReceived += OnLogReceived;
        }

        private void OnLogReceived(string message)
        {
            if (_closed || MainConsole == null) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_closed) MainConsole.EnqueueLine(message);
                }));
                return;
            }
            MainConsole.EnqueueLine(message);
        }

        // 供 WindowService 调用的接收日志接口
        public void ReceiveLog(string message) => MainConsole.EnqueueLine(message);

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.Logs.Clear();
            MainConsole.Clear();
        }

        // 复制 = 窗口缓冲全量（共享集合只有 200 条，窗口缓冲 2000 条）
        private void CopyButton_Click(object sender, RoutedEventArgs e)
            => _viewModel.ShowCopyFeedback(MainConsole.CopyAllBuffered());

        private void Chip_Checked(object sender, RoutedEventArgs e)
        {
            if (MainConsole == null) return;
            // XAML 解析期"全部"默认 Checked 会提前触发
            if (sender is RadioButton rb && rb.Tag is string s)
            {
                // DEBUG 专用 chip：Tag=DebugOnly → 只看 DEBUG 级条目；TraceOnly/CaptureOnly 同理
                if (s == "DebugOnly")
                {
                    MainConsole.ApplyMinLevel(LogEntryLevel.Debug, debugOnly: true);
                    return;
                }
                if (s == "TraceOnly")
                {
                    MainConsole.ApplyMinLevel(LogEntryLevel.Debug, traceOnly: true);
                    return;
                }
                if (s == "CaptureOnly")
                {
                    MainConsole.ApplyMinLevel(LogEntryLevel.Debug, captureOnly: true);
                    return;
                }
                if (s == "PacketOnly")
                {
                    MainConsole.ApplyMinLevel(LogEntryLevel.Debug, packetOnly: true);
                    return;
                }
                if (Enum.TryParse<LogEntryLevel>(s, out var lvl))
                    MainConsole.ApplyMinLevel(lvl);
            }
        }

        private void DevToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (MainConsole == null) return;
            bool on = DevToggle.IsChecked == true;
            var cfg = _configService.Current;
            if (cfg.IsDeveloperMode != on || cfg.EnableDebugLog != on)
            {
                cfg.IsDeveloperMode = on;
                cfg.EnableDebugLog = on;
                _configService.Save();
            }
            _logService.VerboseEnabled = on || Debugger.IsAttached;

            // 开=显示全部；关=立即藏掉存量 DEBUG 行
            if (on) ChipAll.IsChecked = true;
            else ChipInfo.IsChecked = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            _closed = true;
            _logService.OnLogReceived -= OnLogReceived;
            _viewModel.Dispose();
            // 应用退出时主窗口可能已关闭，Activate 已关闭窗口会抛 InvalidOperationException
            var target = Owner ?? Application.Current?.MainWindow;
            if (target != null && target.IsLoaded)
            {
                try { target.Activate(); }
                catch (InvalidOperationException) { /* 目标窗口恰好被关闭，忽略 */ }
            }
            base.OnClosed(e);
        }
    }
}