using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TrustStar.Helpers;
using Brush = System.Windows.Media.Brush;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace TrustStar.Views.Controls
{
    // 追加 Trace = 4、Capture = 5、Packet = 6（必须追加在末尾，不能插队——枚举值即过滤优先级）
    public enum LogEntryLevel { Debug = 0, Info = 1, Warn = 2, Error = 3, Trace = 4, Capture = 5, Packet = 6 }

    public sealed class LogEntry
    {
        public string Text { get; }
        public LogEntryLevel Level { get; }
        public Brush Brush { get; }

        public LogEntry(string text, LogEntryLevel level, Brush brush)
        {
            Text = text;
            Level = level;
            Brush = brush;
        }
    }

    /// <summary>
    /// 日志控制台控件（完整复刻自 TrustSP）：
    /// 虚拟化 ListBox + 200ms 批量落盘 + 2000 条上限 + 自动滚底 + 级别 chip 过滤 +
    /// 右键复制所选/全选 + 一键复制整缓冲（Win32 剪贴板）。
    /// </summary>
    public partial class LogConsoleControl : UserControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(LogConsoleControl), new PropertyMetadata("运行日志", OnTitleChanged));

        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

        private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LogConsoleControl c && c.TitleText != null) c.TitleText.Text = e.NewValue as string;
        }

        private readonly ObservableCollection<LogEntry> _entries = new();
        private readonly Queue<LogEntry> _normalQueue = new();
        private readonly Queue<LogEntry> _packetQueue = new();
        private readonly ICollectionView _view;
        private readonly Queue<LogEntry> _pending = new();
        private readonly object _gate = new();
        private readonly DispatcherTimer _flushTimer;
        private ScrollViewer? _listScrollViewer;
        private bool _atBottom = true;
        private bool _scrollTracked;

        /// <summary>缓冲上限（条）。虚拟化下 2000 条无压力。</summary>
        public int MaxVisibleLines { get; set; } = 5000;

        /// <summary>抓包级（PKT）独立缓冲上限，禁止高频抓包日志挤掉普通 INFO/WARN/ERROR 日志。</summary>
        public int MaxPacketLines { get; set; } = 2000;

        /// <summary>显示过滤下限。仅影响显示，不影响生成与复制。</summary>
        public LogEntryLevel MinLevel { get; set; } = LogEntryLevel.Debug;

        /// <summary>DEBUG 专用 chip：true 时忽略 MinLevel，仅显示 Debug 级条目。</summary>
        public bool DebugOnly { get; private set; }

        /// <summary>TRACE 专用 chip：true 时忽略 MinLevel，仅显示 Trace 级条目。</summary>
        public bool TraceOnly { get; private set; }

        /// <summary>截图专用 chip：true 时忽略 MinLevel，仅显示 Capture 级（截图引擎/抓帧心跳/截图失败）条目。</summary>
        public bool CaptureOnly { get; private set; }

        /// <summary>抓包专用 chip：true 时忽略 MinLevel，仅显示 Packet 级（游戏协议抓包数据）条目。</summary>
        public bool PacketOnly { get; private set; }

        /// <summary>
        /// 遮罩专用的「允许级别集合」过滤。非 null 时 Matches 改走纯并集语义（只显示集合内的级别），
        /// 与日志窗口的 MinLevel/DebugOnly/TraceOnly 三套单选逻辑完全隔离——本控件日志窗口实例不调用此方法，字段保持 null 不受影响。
        /// </summary>
        private HashSet<LogEntryLevel>? _maskAllowedLevels;

        public LogConsoleControl()
        {
            InitializeComponent();
            TitleText.Text = Title;
            _view = CollectionViewSource.GetDefaultView(_entries);
            _view.Filter = o => o is LogEntry e && Matches(e);
            LogList.ItemsSource = _view;
            _flushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _flushTimer.Tick += OnFlushTimerTick;
            this.Loaded += OnControlLoaded;
            this.Unloaded += OnControlUnloaded;
            this.IsVisibleChanged += OnControlIsVisibleChanged;
        }

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            EnsureScrollViewerTracked();
            // 遮罩窗口会先创建再按前台状态反复 Show/Hide；定时器常驻运行，避免显示瞬间 IsVisible 尚未刷新导致不刷新列表
            if (!_flushTimer.IsEnabled) _flushTimer.Start();
        }

        private void OnControlUnloaded(object sender, RoutedEventArgs e)
        {
            _flushTimer.Stop();
            DetachScrollViewer();
        }

        private void OnControlIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible && !_flushTimer.IsEnabled) _flushTimer.Start();
        }

        private void OnFlushTimerTick(object? sender, EventArgs e) => FlushLogs();

        public void EnqueueLine(string line)
        {
            LogEntry entry = Parse(line);
            lock (_gate)
            {
                while (_pending.Count >= 2000) _pending.Dequeue();
                _pending.Enqueue(entry);
            }
        }

        public void Clear()
        {
            lock (_gate) _pending.Clear();
            _entries.Clear();
            _normalQueue.Clear();
            _packetQueue.Clear();
        }

        private static LogEntry Parse(string line) => new(line, DetectLevel(line), LogPalette.Pick(line));

        private static LogEntryLevel DetectLevel(string line)
        {
            // 实锤格式："[16:39:18.003] [INFO] 正文"
            int first = line.IndexOf(']');
            if (first <= 0 || first + 2 >= line.Length || line[first + 1] != ' ' || line[first + 2] != '[')
                return LogEntryLevel.Info;
            int end = line.IndexOf(']', first + 2);
            if (end < 0) return LogEntryLevel.Info;
            var tag = line.Substring(first + 3, end - first - 3);
            if (tag.Equals("DEBUG", StringComparison.OrdinalIgnoreCase)) return LogEntryLevel.Debug;
            if (tag.Equals("WARN", StringComparison.OrdinalIgnoreCase)) return LogEntryLevel.Warn;
            if (tag.Equals("ERROR", StringComparison.OrdinalIgnoreCase)) return LogEntryLevel.Error;
            if (tag.Equals("TRACE", StringComparison.OrdinalIgnoreCase)) return LogEntryLevel.Trace;
            if (tag.Equals("CAPTURE", StringComparison.OrdinalIgnoreCase)) return LogEntryLevel.Capture;
            if (tag.Equals("PKT", StringComparison.OrdinalIgnoreCase)) return LogEntryLevel.Packet;
            return LogEntryLevel.Info;
        }

        private void FlushLogs()
        {
            LogEntry[] batch;
            lock (_gate)
            {
                if (_pending.Count == 0) return;
                batch = _pending.ToArray();
                _pending.Clear();
            }
            foreach (var entry in batch)
            {
                // 遮罩模式（_maskAllowedLevels != null）先按勾选级别过滤再入缓冲：
                // 被过滤掉的刷屏日志不会把真正显示的 INFO 挤出缓冲；
                // 日志窗口实例不设置 _maskAllowedLevels，行为保持原样（仍保留全量历史供切换级别查看）。
                if (_maskAllowedLevels != null && !_maskAllowedLevels.Contains(entry.Level)) continue;
                _entries.Add(entry);
                if (entry.Level == LogEntryLevel.Packet)
                {
                    // 抓包日志单独限长：高频 PKT 只淘汰旧的 PKT，普通日志保留给「全部/信息/警告/错误」查看
                    _packetQueue.Enqueue(entry);
                    TrimOldest(_packetQueue, MaxPacketLines);
                }
                else
                {
                    _normalQueue.Enqueue(entry);
                    TrimOldest(_normalQueue, MaxVisibleLines);
                }
            }
            if (_atBottom && _entries.Count > 0) LogList.ScrollIntoView(_entries[^1]);
        }

        /// <summary>按队列上限批量淘汰旧项；只移除队头记录，避免高频 PKT 时反复遍历整个列表。</summary>
        private void TrimOldest(Queue<LogEntry> queue, int maxCount)
        {
            while (queue.Count > maxCount)
            {
                var oldest = queue.Dequeue();
                // ObservableCollection 没有 RemoveRange；一次只删队头，并让 WPF 批量刷新在 Flush 结束后统一布局。
                if (!_entries.Remove(oldest))
                    continue;
            }
        }

        private void EnsureScrollViewerTracked()
        {
            if (_listScrollViewer == null) _listScrollViewer = FindScrollViewer(LogList);
            if (_listScrollViewer != null && !_scrollTracked)
            {
                _listScrollViewer.ScrollChanged += OnListScrollChanged;
                _scrollTracked = true;
            }
        }

        private void DetachScrollViewer()
        {
            if (_listScrollViewer != null && _scrollTracked)
            {
                _listScrollViewer.ScrollChanged -= OnListScrollChanged;
                _scrollTracked = false;
            }
        }

        private void OnListScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_listScrollViewer != null && e.ExtentHeightChange == 0)
                _atBottom = _listScrollViewer.VerticalOffset + _listScrollViewer.ViewportHeight >= _listScrollViewer.ExtentHeight - 24;
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            if (root is ScrollViewer sv) return sv;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var r = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
                if (r != null) return r;
            }
            return null;
        }

        /// <summary>切换显示过滤（级别 chips 调用）。debugOnly/traceOnly/captureOnly=true 时只看对应级别。</summary>
        public void ApplyMinLevel(LogEntryLevel level, bool debugOnly = false, bool traceOnly = false, bool captureOnly = false, bool packetOnly = false)
        {
            MinLevel = level;
            DebugOnly = debugOnly;
            TraceOnly = traceOnly;
            CaptureOnly = captureOnly;
            PacketOnly = packetOnly;
            _view.Refresh();
        }

        /// <summary>
        /// 遮罩专用：设置允许显示的级别集合（纯并集，勾哪些显示哪些）。传 null 恢复为日志窗口的 MinLevel 逻辑。
        /// </summary>
        public void SetMaskAllowedLevels(IEnumerable<LogEntryLevel>? levels)
        {
            _maskAllowedLevels = levels is null ? null : new HashSet<LogEntryLevel>(levels);
            _view.Refresh();
        }

        /// <summary>遮罩专用：设置日志正文与标题的文字透明度（0~1），不改变列表背景。</summary>
        public void SetContentOpacity(double opacity)
        {
            double value = double.IsFinite(opacity) ? Math.Clamp(opacity, 0.0, 1.0) : 1.0;
            LogList.Opacity = value;
            TitleText.Opacity = value;
        }

        /// <summary>统一过滤判定：DebugOnly/TraceOnly/CaptureOnly 只看对应级别；TRACE、CAPTURE 行仅在「全部」跟随显示。</summary>
        private bool Matches(LogEntry e)
        {
            // 遮罩模式优先：纯并集，只显示勾选的级别（含 TRACE，不再受"全部才显示"约束）
            if (_maskAllowedLevels != null) return _maskAllowedLevels.Contains(e.Level);
            if (DebugOnly) return e.Level == LogEntryLevel.Debug;
            if (TraceOnly) return e.Level == LogEntryLevel.Trace;
            if (CaptureOnly) return e.Level == LogEntryLevel.Capture;
            if (PacketOnly) return e.Level == LogEntryLevel.Packet;
            // 抓包数据只属于「抓包」chip：不混入全部/信息/警告/错误，避免高频报文把普通日志挤掉
            if (e.Level == LogEntryLevel.Packet) return false;
            // TRACE / CAPTURE 是正交通道：只在「全部」(MinLevel=Debug) 跟随显示，INFO/WARN/ERROR chip 不夹带
            if (e.Level == LogEntryLevel.Trace || e.Level == LogEntryLevel.Capture) return MinLevel == LogEntryLevel.Debug;
            return e.Level >= MinLevel;
        }

        private void CopySelected_Click(object sender, RoutedEventArgs e) => CopySelected();
        private void SelectAll_Click(object sender, RoutedEventArgs e) => LogList.SelectAll();

        private void LogList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && LogList.SelectedItems.Count > 0)
            {
                CopySelected();
                e.Handled = true;
            }
        }

        public void CopySelected()
        {
            if (LogList.SelectedItems.Count == 0) return;
            var sb = new System.Text.StringBuilder();
            foreach (var item in LogList.SelectedItems)
                if (item is LogEntry le) sb.AppendLine(le.Text);
            // 走 Win32 版：内部已重试且全程吞异常，不会把 CLIPBRD_E_CANT_OPEN 抛到调试器。
            ClipboardHelper.SetText(sb.ToString());
        }

        /// <summary>全选并复制整个缓冲，返回复制的行数。</summary>
        public int CopyAllBuffered()
        {
            if (_entries.Count == 0) return 0;
            LogList.SelectAll();
            int n = LogList.SelectedItems.Count;
            CopySelected();
            return n;
        }
    }
}