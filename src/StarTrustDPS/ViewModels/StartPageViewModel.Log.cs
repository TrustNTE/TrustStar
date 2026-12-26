using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Helpers;
using StarTrustDPS.Models;

namespace StarTrustDPS.ViewModels
{
    /// <summary>
    /// 「启动」页日志部分：日志开关 / 日志窗口 / 颜色自定义 / 游戏内日志遮罩 /
    /// 快捷键遮罩提示 / ALT 拖动模式（3 分钟自动取消）。
    /// </summary>
    public partial class StartPageViewModel
    {
        private const int MaskMoveTimeoutSeconds = 180;

        /// <summary>与日志窗口共享的日志集合（cap 200）。</summary>
        public ObservableCollection<string> Logs => _logBuffer.Logs;

        /// <summary>暴露给界面用于颜色绑定（LogCardControl 绑定 Config.LogColor*）。</summary>
        public AppConfig Config => _config.Current;

        [ObservableProperty] private bool _enableDebugLog;
        [ObservableProperty] private bool _enablePacketLog = true;
        [ObservableProperty] private bool _isLogEnabled = true;
        [ObservableProperty] private string _logWindowBtnText = "打开日志";
        [ObservableProperty] private string _logStatusText = "日志写入程序目录 Logs\\ 下，按 20MB / 14 份自动轮转";

        // ───────────── 游戏内日志遮罩 ─────────────
        [ObservableProperty] private bool _isLogMaskEnabled = true;
        [ObservableProperty] private string _maskBtnText = "关闭日志遮罩";
        [ObservableProperty] private double _maskOpacity = 0.1;
        [ObservableProperty] private double _maskTextOpacity = 1.0;
        [ObservableProperty] private bool _maskLogInfo = true;
        [ObservableProperty] private bool _maskLogWarn;
        [ObservableProperty] private bool _maskLogError;
        [ObservableProperty] private bool _maskLogDebug;
        [ObservableProperty] private bool _maskLogPacket;
        [ObservableProperty] private bool _maskLogCapture;
        [ObservableProperty] private int _maskPositionIndex = 1; // 0=左下 1=右下 2=左上 3=右上
        [ObservableProperty] private bool _maskMoveMode;
        [ObservableProperty] private string _maskMoveRemainingText = string.Empty;

        // ───────────── 快捷键遮罩提示 ─────────────
        [ObservableProperty] private int _hotkeyHintMaskIndex; // 0=启用 1=禁用
        [ObservableProperty] private int _hotkeyHintRowCount = 4;
        [ObservableProperty] private int _hotkeyHintScrollSpeed = 20;

        public string MaskOpacityPercentText => $"{Math.Round(MaskOpacity * 100):0}%";
        public string MaskTextOpacityPercentText => $"{Math.Round(MaskTextOpacity * 100):0}%";

        /// <summary>遮罩显示内容「全部」：勾选后全选六个级别，六个全勾时自动显示为已勾选。</summary>
        public bool MaskLogAll
        {
            get => MaskLogInfo && MaskLogWarn && MaskLogError && MaskLogDebug && MaskLogPacket && MaskLogCapture;
            set
            {
                if (_isInitializing || _syncingLogConfig) return;
                _syncingLogConfig = true;
                try
                {
                    MaskLogInfo = value;
                    MaskLogWarn = value;
                    MaskLogError = value;
                    MaskLogDebug = value;
                    MaskLogPacket = value;
                    MaskLogCapture = value;
                }
                finally
                {
                    _syncingLogConfig = false;
                }
                var c = _config.Current;
                c.LogMaskLogInfo = value;
                c.LogMaskLogWarn = value;
                c.LogMaskLogError = value;
                c.LogMaskLogDebug = value;
                c.LogMaskLogPacket = value;
                c.LogMaskLogCapture = value;
                _config.Save();
                _logOverlay.RefreshFromConfig();
                OnPropertyChanged(nameof(MaskLogAll));
            }
        }

        private bool _isLogWindowOpen;
        private bool _syncingLogConfig;
        private bool _maskMoveAutoCanceling;
        private DateTime _maskMoveDeadlineUtc;
        private DispatcherTimer? _maskMoveTimer;

        private void InitializeLogSettings()
        {
            var c = _config.Current;
            _syncingLogConfig = true;
            try
            {
                EnableDebugLog = c.EnableDebugLog;
                EnablePacketLog = c.EnablePacketLog;
                IsLogEnabled = c.IsLogEnabled;

                IsLogMaskEnabled = c.LogMaskEnabled;
                MaskOpacity = c.LogMaskOpacity;
                MaskTextOpacity = c.LogMaskTextOpacity;
                MaskLogInfo = c.LogMaskLogInfo;
                MaskLogWarn = c.LogMaskLogWarn;
                MaskLogError = c.LogMaskLogError;
                MaskLogDebug = c.LogMaskLogDebug;
                MaskLogPacket = c.LogMaskLogPacket;
                MaskLogCapture = c.LogMaskLogCapture;
                MaskPositionIndex = Math.Clamp(c.LogMaskPosition, 0, 1);

                HotkeyHintMaskIndex = c.HotkeyHintMaskEnabled ? 0 : 1;
                HotkeyHintRowCount = c.HotkeyHintRowCount;
                HotkeyHintScrollSpeed = c.HotkeyHintScrollSpeed;
            }
            finally
            {
                _syncingLogConfig = false;
            }

            MaskBtnText = c.LogMaskEnabled ? "关闭日志遮罩" : "打开日志遮罩";
            OnPropertyChanged(nameof(MaskOpacityPercentText));
            OnPropertyChanged(nameof(MaskTextOpacityPercentText));
            OnPropertyChanged(nameof(MaskLogAll));

            _log.IsEnabled = c.IsLogEnabled;
            _log.VerboseEnabled = c.EnableDebugLog || Debugger.IsAttached;
            _log.PacketEnabled = c.EnablePacketLog;
            LogPalette.UpdateFromConfig(c);

            _maskMoveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _maskMoveTimer.Tick += OnMaskMoveTimerTick;

            _logOverlay.RefreshFromConfig();
        }

        private void DisposeLogOverlay()
        {
            if (_maskMoveTimer != null)
            {
                _maskMoveTimer.Stop();
                _maskMoveTimer.Tick -= OnMaskMoveTimerTick;
                _maskMoveTimer = null;
            }
            _logOverlay.SetMoveMode(false);
        }

        partial void OnEnableDebugLogChanged(bool value)
        {
            if (_isInitializing || _syncingLogConfig) return;
            var c = _config.Current;
            c.EnableDebugLog = value;
            c.IsDeveloperMode = value;
            _config.Save();
            _log.VerboseEnabled = value || Debugger.IsAttached;
            _log.LogInfo($"[设置] DEBUG 日志：{(value ? "开启" : "关闭")}");
        }

        partial void OnEnablePacketLogChanged(bool value)
        {
            if (_isInitializing || _syncingLogConfig) return;
            _config.Current.EnablePacketLog = value;
            _config.Save();
            _log.PacketEnabled = value;
            _log.LogInfo($"[设置] 抓包日志（Packet Capture）：{(value ? "开启" : "关闭")}");
        }

        partial void OnIsLogEnabledChanged(bool value)
        {
            if (_isInitializing || _syncingLogConfig) return;
            _log.IsEnabled = value;
            _config.Current.IsLogEnabled = value;
            _config.Save();
            _log.LogInfo($"[设置] 日志总开关：{(value ? "开启" : "关闭")}");
        }

        // ───────────── 日志遮罩开关与样式 ─────────────

        [RelayCommand]
        private void ToggleMask()
        {
            IsLogMaskEnabled = !IsLogMaskEnabled;
        }

        partial void OnIsLogMaskEnabledChanged(bool value)
        {
            UpdateMaskButtonText();
            if (_isInitializing || _syncingLogConfig) return;
            _config.Current.LogMaskEnabled = value;
            _config.Save();
            _logOverlay.RefreshFromConfig();
            LogStatusText = value ? "日志遮罩已开启" : "日志遮罩已关闭";
            _log.LogInfo($"[日志遮罩] {(value ? "已开启（绑定游戏窗口后自动显示）" : "已关闭")}");
        }

        private void UpdateMaskButtonText()
        {
            MaskBtnText = IsLogMaskEnabled ? "关闭日志遮罩" : "打开日志遮罩";
        }

        partial void OnMaskOpacityChanged(double value)
        {
            double normalized = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.3;
            if (Math.Abs(normalized - value) > 0.0001)
            {
                _syncingLogConfig = true;
                try { MaskOpacity = normalized; }
                finally { _syncingLogConfig = false; }
            }
            OnPropertyChanged(nameof(MaskOpacityPercentText));
            if (_isInitializing || _syncingLogConfig) return;
            _config.Current.LogMaskOpacity = normalized;
            _config.Save();
            _logOverlay.RefreshFromConfig();
        }

        partial void OnMaskTextOpacityChanged(double value)
        {
            double normalized = double.IsFinite(value) ? Math.Clamp(value, 0.1, 1.0) : 1.0;
            if (Math.Abs(normalized - value) > 0.0001)
            {
                _syncingLogConfig = true;
                try { MaskTextOpacity = normalized; }
                finally { _syncingLogConfig = false; }
            }
            OnPropertyChanged(nameof(MaskTextOpacityPercentText));
            if (_isInitializing || _syncingLogConfig) return;
            _config.Current.LogMaskTextOpacity = normalized;
            _config.Save();
            _logOverlay.RefreshFromConfig();
        }

        partial void OnMaskLogInfoChanged(bool value) => SaveMaskLevel(c => c.LogMaskLogInfo = value);
        partial void OnMaskLogWarnChanged(bool value) => SaveMaskLevel(c => c.LogMaskLogWarn = value);
        partial void OnMaskLogErrorChanged(bool value) => SaveMaskLevel(c => c.LogMaskLogError = value);
        partial void OnMaskLogDebugChanged(bool value) => SaveMaskLevel(c => c.LogMaskLogDebug = value);
        partial void OnMaskLogPacketChanged(bool value) => SaveMaskLevel(c => c.LogMaskLogPacket = value);
        partial void OnMaskLogCaptureChanged(bool value) => SaveMaskLevel(c => c.LogMaskLogCapture = value);

        private void SaveMaskLevel(Action<AppConfig> apply)
        {
            if (_isInitializing || _syncingLogConfig) return;
            apply(_config.Current);
            _config.Save();
            _logOverlay.RefreshFromConfig();
            OnPropertyChanged(nameof(MaskLogAll));
        }

        partial void OnMaskPositionIndexChanged(int value)
        {
            if (_isInitializing || _syncingLogConfig) return;
            if (value < 0 || value > 1) return;
            var c = _config.Current;
            c.LogMaskPosition = value;
            // 切换显示位置后清除 ALT 拖动保存的自定义位置，立即回到所选预设位置
            c.LogMaskCustomX = null;
            c.LogMaskCustomY = null;
            _config.Save();
            _logOverlay.RefreshFromConfig();
            _log.LogInfo($"[日志遮罩] 显示位置已切换为{GetMaskPositionName(value)}");
        }

        private static string GetMaskPositionName(int value) => value switch
        {
            0 => "左侧",
            _ => "右侧"
        };

        // ───────────── ALT 移动日志位置（3 分钟自动取消） ─────────────

        partial void OnMaskMoveModeChanged(bool value)
        {
            if (_isInitializing || _syncingLogConfig) return;

            if (value)
            {
                _maskMoveDeadlineUtc = DateTime.UtcNow.AddSeconds(MaskMoveTimeoutSeconds);
                MaskMoveRemainingText = "剩余 3:00";
                _maskMoveTimer?.Start();
                _logOverlay.SetMoveMode(true);
                _log.LogInfo("[日志遮罩] 已开启 ALT 移动模式：按住 ALT + 鼠标左键拖动日志位置（3 分钟后自动取消）");
            }
            else
            {
                _maskMoveTimer?.Stop();
                MaskMoveRemainingText = string.Empty;
                _logOverlay.SetMoveMode(false);
                if (!_maskMoveAutoCanceling)
                    _log.LogInfo("[日志遮罩] 已关闭 ALT 移动模式，遮罩恢复点击穿透");
            }
        }

        private void OnMaskMoveTimerTick(object? sender, EventArgs e)
        {
            var remaining = _maskMoveDeadlineUtc - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                _maskMoveAutoCanceling = true;
                try
                {
                    MaskMoveMode = false;
                }
                finally
                {
                    _maskMoveAutoCanceling = false;
                }
                _log.LogInfo($"[日志遮罩] ALT 移动模式已满 {MaskMoveTimeoutSeconds / 60} 分钟，自动取消勾选并恢复点击穿透");
                return;
            }

            int totalSeconds = (int)Math.Ceiling(remaining.TotalSeconds);
            MaskMoveRemainingText = $"剩余 {totalSeconds / 60}:{totalSeconds % 60:00}";
        }

        // ───────────── 快捷键遮罩提示设置 ─────────────

        partial void OnHotkeyHintMaskIndexChanged(int value)
        {
            if (_isInitializing || _syncingLogConfig) return;
            if (value < 0 || value > 1) return;
            bool enabled = value == 0;
            _config.Current.HotkeyHintMaskEnabled = enabled;
            _config.Save();
            _logOverlay.RefreshFromConfig();
            _log.LogInfo($"[日志遮罩] 快捷键遮罩提示：{(enabled ? "启用" : "禁用")}");
        }

        partial void OnHotkeyHintRowCountChanged(int value)
        {
            if (_isInitializing || _syncingLogConfig) return;
            int normalized = Math.Clamp(value, 1, 20);
            if (normalized != value)
            {
                _syncingLogConfig = true;
                try { HotkeyHintRowCount = normalized; }
                finally { _syncingLogConfig = false; }
            }
            _config.Current.HotkeyHintRowCount = normalized;
            _config.Save();
            _logOverlay.RefreshFromConfig();
        }

        partial void OnHotkeyHintScrollSpeedChanged(int value)
        {
            if (_isInitializing || _syncingLogConfig) return;
            int normalized = Math.Clamp(value, 5, 40);
            if (normalized != value)
            {
                _syncingLogConfig = true;
                try { HotkeyHintScrollSpeed = normalized; }
                finally { _syncingLogConfig = false; }
            }
            _config.Current.HotkeyHintScrollSpeed = normalized;
            _config.Save();
            _logOverlay.RefreshFromConfig();
        }

        /// <summary>日志窗口里的「开发者模式」会直接改 config，关闭窗口后回同步本页开关，避免界面显示旧值。</summary>
        private void SyncLogSwitchesFromConfig()
        {
            var c = _config.Current;
            _syncingLogConfig = true;
            try
            {
                EnableDebugLog = c.EnableDebugLog;
                EnablePacketLog = c.EnablePacketLog;
                IsLogEnabled = c.IsLogEnabled;
            }
            finally
            {
                _syncingLogConfig = false;
            }
            _log.IsEnabled = c.IsLogEnabled;
            _log.VerboseEnabled = c.EnableDebugLog || Debugger.IsAttached;
            _log.PacketEnabled = c.EnablePacketLog;
        }

        private void OnLogColorChanged()
        {
            LogPalette.UpdateFromConfig(_config.Current);
            _config.Save();
            OnPropertyChanged(nameof(Config));
        }

        [RelayCommand]
        private void ResetLogColors()
        {
            LogPalette.ResetToDefault(_config.Current);
            OnLogColorChanged();
            _log.LogInfo("[日志] 日志颜色已恢复默认");
        }

        [RelayCommand]
        private void OpenLogWindow()
        {
            if (!_isLogWindowOpen)
            {
                _isLogWindowOpen = true;
                LogWindowBtnText = "关闭日志";
                _windows.ShowLogWindow(() =>
                {
                    _isLogWindowOpen = false;
                    LogWindowBtnText = "打开日志";
                    SyncLogSwitchesFromConfig();
                });
                LogStatusText = "已打开日志窗口";
            }
            else
            {
                _windows.CloseLogWindow();
                _isLogWindowOpen = false;
                LogWindowBtnText = "打开日志";
                LogStatusText = "已关闭日志窗口";
            }
        }

        [RelayCommand]
        private void OpenLogDirectory()
        {
            try
            {
                Directory.CreateDirectory(_logDir);
                Process.Start(new ProcessStartInfo("explorer.exe", _logDir) { UseShellExecute = true });
                LogStatusText = $"已打开日志目录：{_logDir}";
            }
            catch (Exception ex)
            {
                LogStatusText = $"打开日志目录失败：{ex.Message}";
                _log.LogWarning($"[LOG] 打开日志目录失败：{ex.Message}");
            }
        }

        /// <summary>清空确认弹窗正文：写清删除范围、清空后的后果，以及为什么需要谨慎。</summary>
        private const string ClearLogFilesWarning =
            "你确定清空日志文件吗？\n\n" +
            "将删除 Logs 目录下全部 Log_*.txt 日志文件（含今天正在写入的这一份），删除后不可恢复。\n\n" +
            "清空以后会怎么样：\n" +
            "· 历史运行记录、报错堆栈、抓包与诊断信息全部丢失；报障时「一键复制日志」也就没有可追溯的内容了。\n" +
            "· 内存中还没来得及落盘的日志会一并丢弃。\n" +
            "· 正在运行的任务、快捷键和日志遮罩都不受影响，程序不会重启；日志窗口当前显示的内容也会保留。\n" +
            "· 新日志会从一份空文件重新开始写，因此清空后只保留这次操作之后的记录。\n\n" +
            "理由：日志文件是排查异常和向开发者报障的唯一现场证据，删掉就找不回来了。" +
            "若只是想腾磁盘空间，建议用「打开日志目录」手动删旧文件；正在排查问题时，请先复制日志再清空。";

        [RelayCommand]
        private void ClearLogFiles()
        {
            int count = 0;
            try { count = Directory.Exists(_logDir) ? Directory.GetFiles(_logDir, "Log_*.txt").Length : 0; }
            catch { }   // 目录读不到也照样弹确认，真正删除时再报错

            string message = (count > 0 ? $"当前共有 {count} 个日志文件。\n\n" : "") + ClearLogFilesWarning;
            if (!_dialog.Confirm("清空日志文件", message)) return;

            try
            {
                _log.Flush();
                int deleted = _log.ClearLogFiles();
                // 清空后留一条记录：既能确认操作已发生，也标出日志从何时重新开始
                _log.Log($"[日志] 已清空 {deleted} 个日志文件，日志从空文件重新开始记录");
                LogStatusText = $"已清空 {deleted} 个日志文件";
                _dialog.ShowInfo("清空日志文件",
                    deleted > 0
                        ? $"已清空 {deleted} 个日志文件。\n\n新日志会从空文件重新开始记录，日志窗口当前显示的内容不受影响。"
                        : "日志目录里没有可清空的日志文件。");
            }
            catch (Exception ex)
            {
                _log.LogError($"[日志] 清空日志文件失败：{ex.Message}");
                _dialog.ShowError("清空日志文件失败",
                    $"有文件无法删除，可能正被其他程序占用：\n\n{ex.Message}");
            }
        }

        [RelayCommand]
        private void PickColor(string colorPropertyName)
        {
            string currentHex;
            try { currentHex = GetColorPropertyValue(colorPropertyName); }
            catch { currentHex = "#FFFFFF"; }

            // 取色对话框在服务里弹出；VM 只拿到结果，取消时不改任何配置
            string? hex = _dialog.PickColor(currentHex);
            if (hex == null) return;

            SetColorPropertyValue(colorPropertyName, hex);
            OnLogColorChanged();
        }

        private string GetColorPropertyValue(string propName)
        {
            var prop = _config.Current.GetType().GetProperty(propName);
            return prop?.GetValue(_config.Current)?.ToString() ?? "#FFFFFF";
        }

        private void SetColorPropertyValue(string propName, string hex)
        {
            var prop = _config.Current.GetType().GetProperty(propName);
            prop?.SetValue(_config.Current, hex);
        }
    }
}