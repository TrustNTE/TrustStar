using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows.Threading;
using TrustStar.Models;
using TrustStar.Models.Automation.Macro;
using TrustStar.Services;
using TrustStar.Services.Automation;
using TrustStar.Services.Automation.Macro;
using TrustStar.Services.Implementations;
using TrustStar.Services.Interfaces;
using TrustStar.Services.MainInterface;

namespace TrustStar.ViewModels.Automation
{
    /// <summary>宏列表行（只读展示，无需通知）。</summary>
    public sealed class MacroFileRow
    {
        public string FileName { get; }
        public string DisplayName { get; }
        public string ModifiedText { get; }
        public string SizeText { get; }
        public string StepsText { get; }

        /// <summary>类型标签：宏 / 定位 / 合并。</summary>
        public string TypeLabel { get; }
        /// <summary>定位轨迹点数（无轨迹为 0）。</summary>
        public int PositionSampleCount { get; }
        /// <summary>是否含定位轨迹（CSV 导出按钮启用条件）。</summary>
        public bool HasPositionData => PositionSampleCount > 0;
        /// <summary>纯定位文件不可回放。</summary>
        public bool CanPlay { get; }
        /// <summary>回放按钮禁用原因（ToolTip）。</summary>
        public string PlayDisabledReason => CanPlay ? "回放" : "该文件不含键鼠事件，无法回放";

        public MacroFileRow(string fileName, string modifiedText, string sizeText, string stepsText,
            string typeLabel, int positionSampleCount, bool canPlay)
        {
            FileName = fileName;
            DisplayName = Path.GetFileNameWithoutExtension(fileName);
            ModifiedText = modifiedText;
            SizeText = sizeText;
            StepsText = stepsText;
            TypeLabel = typeLabel;
            PositionSampleCount = positionSampleCount;
            CanPlay = canPlay;
        }
    }

    /// <summary>录制回放页：键鼠宏录制 / 定位轨迹录制、宏文件管理、宏回放与位置门控。</summary>
    public partial class RecordPageViewModel : ObservableObject, IDisposable, TaskRuntimeRegistry.ITaskRuntime
    {
        private readonly AutomationService _automationService;
        private readonly IDialogService _dialogService;
        private readonly IFileDialogService _fileDialogService;
        private readonly IWindowService _windowService;
        private readonly MacroPlayer _macroPlayer;
        private readonly ILogService _log;
        private readonly TaskLaneCoordinator _laneCoordinator;
        private readonly IPositionService? _positionService;
        private readonly IPlayerHeadingService? _headingService;
        private readonly HotkeyCoordinatorService? _hotkeyCoordinator;
        private readonly IMainInterfaceService? _mainInterfaceService;
        private readonly IConfigService _configService;
        private readonly AppConfig _config;
        private readonly DispatcherTimer _timer;

        private IMacroSession? _currentSession;
        private PositionTrackRecorder? _trackRecorder;
        private bool _headingWasRunning;
        private readonly DispatcherTimer _headingUiTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
        private Task? _playTask;

        public string TaskName => "键鼠宏回放";

        private static readonly JsonSerializerOptions MacroJsonOpts = new()
        {
            Converters = { new JsonStringEnumConverter() }
        };

        private static string MacroDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data", "Macros");

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(CanEditMode))]
        private bool _isRecording;

        /// <summary>录制中设置区只读：模式 / 合并勾选在录制中锁定，防止切换导致保存按新模式落盘、已录轨迹丢失。</summary>
        public bool CanEditMode => !IsRecording;

        [ObservableProperty]
        private bool _isPlaying;

        [ObservableProperty]
        private string _statusText = "准备就绪";

        [ObservableProperty]
        private string _recordTime = "00:00:00";

        [ObservableProperty]
        private string _macroName = string.Empty;

        [ObservableProperty]
        private bool _autoSaveOnStop = true;

        [ObservableProperty]
        private bool _positionGateEnabled = true;

        [ObservableProperty]
        private bool _positionGateAvailable;

        [ObservableProperty]
        private string _positionGateRadiusText = "300";

        public string PositionGateHint
            => "未开启抓包，本次录制不含坐标（回放时不做位置校验）";

        /// <summary>录制模式下拉框选项。</summary>
        public string[] RecordModeOptions { get; } = { "录制宏", "录制定位", "录制宏+定位" };

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsMergeVisible))]
        private string _selectedRecordMode = "录制宏";

        [ObservableProperty]
        private bool _isMergePositionChecked;

        private RecordMode _activeRecordMode = RecordMode.MacroOnly;

        [ObservableProperty]
        private string _positionPointsText = string.Empty;

        /// <summary>录制中的实时玩家朝向显示（250ms 轮询 Latest）。</summary>
        [ObservableProperty]
        private string _headingLiveText = string.Empty;

        /// <summary>合并勾选框仅在「录制宏+定位」模式可见。</summary>
        public bool IsMergeVisible => SelectedRecordMode == "录制宏+定位";

        partial void OnSelectedRecordModeChanged(string value)
        {
            var mode = value switch
            {
                "录制定位" => RecordMode.PositionOnly,
                "录制宏+定位" => RecordMode.MacroPosition,
                _ => RecordMode.MacroOnly
            };
            _config.RecordMode = mode.ToString();
            _configService.Save();
            IsMergePositionChecked = false;
        }

        public ObservableCollection<MacroFileRow> MacroFiles { get; } = new();

        public RecordPageViewModel(
            AutomationService automationService,
            IDialogService dialogService,
            IFileDialogService fileDialogService,
            IWindowService windowService,
            MacroPlayer macroPlayer,
            ILogService log,
            TaskLaneCoordinator laneCoordinator,
            IConfigService configService,
            IMainInterfaceService mainInterfaceService,
            IPositionService? positionService = null,
            IPlayerHeadingService? headingService = null,
            HotkeyCoordinatorService? hotkeyCoordinator = null)
        {
            _automationService = automationService;
            _dialogService = dialogService;
            _fileDialogService = fileDialogService;
            _windowService = windowService;
            _macroPlayer = macroPlayer;
            _log = log;
            _laneCoordinator = laneCoordinator;
            _configService = configService;
            _config = configService.Current;
            _mainInterfaceService = mainInterfaceService;
            _positionService = positionService;
            _headingService = headingService;
            _hotkeyCoordinator = hotkeyCoordinator;
            _positionGateAvailable = positionService is { IsRunning: true };

            _selectedRecordMode = Enum.TryParse<RecordMode>(_config.RecordMode, out var saved) ? saved switch
            {
                RecordMode.PositionOnly => "录制定位",
                RecordMode.MacroPosition => "录制宏+定位",
                _ => "录制宏"
            } : "录制宏";

            _headingUiTimer.Tick += OnHeadingUiTick;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += (s, e) =>
            {
                if (IsRecording && _currentSession != null)
                {
                    var ts = TimeSpan.FromMilliseconds(_currentSession.CurrentDuration);
                    RecordTime = ts.ToString(@"hh\:mm\:ss");
                    var pts = _trackRecorder?.Count ?? 0;
                    PositionPointsText = pts > 0 ? $"定位点: {pts}" : string.Empty;
                    StatusText = $"正在录制... (事件数: {_currentSession.EventCount})";
                }
                else if (IsPlaying)
                {
                    StatusText = "正在回放...";
                }
            };

            RefreshMacros();
        }

        [RelayCommand]
        private void OpenDirectory()
        {
            Directory.CreateDirectory(MacroDir);
            Process.Start(new ProcessStartInfo { FileName = MacroDir, UseShellExecute = true });
        }

        /// <summary>打开宏录制使用指南（Assets\Docs\RecordUsageGuide.md）。</summary>
        [RelayCommand]
        private void OpenDoc()
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Docs", "RecordUsageGuide.md");
            var md = File.Exists(path) ? File.ReadAllText(path) : "# 文档缺失\r\n" + path;
            _windowService.ShowDocViewerDialog("宏录制使用指南", md);
        }

        [RelayCommand]
        private async Task ToggleRecordAsync()
        {
            if (!IsRecording)
            {
                if (!EngineGuard.EnsureReady()) return;

                if (_automationService.CurrentHwnd == IntPtr.Zero)
                {
                    await _dialogService.ShowInfoAsync("无法录制", "请先前往【启动】页面绑定游戏窗口！");
                    return;
                }

                try
                {
                    await _laneCoordinator.PreemptForUserTaskAsync();
                    _log.LogInfo("[录制页] 录制前清场完成");
                }
                catch (Exception ex)
                {
                    _log.LogWarning($"[录制页] 录制前清场失败（忽略继续）: {ex.Message}");
                }

                var mode = _activeRecordMode = Enum.TryParse<RecordMode>(_config.RecordMode, out var m) ? m : RecordMode.MacroOnly;
                var needPosition = mode != RecordMode.MacroOnly;
                if (needPosition)
                {
                    if (_positionService is null || !_positionService.IsRunning)
                    {
                        _log.LogWarning("[录制] 无法开始：抓包工具未运行");
                        await _dialogService.ShowInfoAsync("无法录制定位", "定位录制需要抓包，请先在【启动】页开启抓包工具后再试。");
                        return;
                    }
                    _positionService.Acquire("Recorder");
                    _trackRecorder = new PositionTrackRecorder(_positionService, _headingService);
                }

                _headingWasRunning = _headingService?.IsRunning == true;
                if (!_headingWasRunning) _headingService?.Start();
                _headingUiTimer.Start();

                PositionGateAvailable = _positionService is { IsRunning: true };
                var suppressed = _hotkeyCoordinator?.GetBoundKeyCodes("RecordStart", "RecordStop");
                _currentSession = new MacroSession(_automationService.CurrentHwnd, needPosition ? _positionService : null, suppressed,
                    _automationService, _mainInterfaceService);
                IsRecording = true;
                _timer.Start();
            }
            else
            {
                var session = _currentSession;
                var recMode = _activeRecordMode;
                var hasData = recMode == RecordMode.MacroOnly
                    ? session is { EventCount: > 0 }
                    : session != null;
                if (AutoSaveOnStop && hasData)
                {
                    IsRecording = false;
                    _timer.Stop();
                    StopHeadingUi();
                    StatusText = "正在自动保存…";
                    var track = _trackRecorder?.Snapshot() ?? new List<PositionTrackPoint>();
                    try
                    {
                        await SaveSessionAsync(session!, track, silent: true);
                    }
                    finally
                    {
                        _trackRecorder?.Dispose();
                        _trackRecorder = null;
                        _positionService?.Release("Recorder");
                        if (!_headingWasRunning) _headingService?.Stop();
                    }
                }
                else
                {
                    if (AutoSaveOnStop && !hasData)
                        _log.LogWarning("[录制页] 自动保存跳过：本次未录到任何事件");
                    StopRecording();
                    StatusText = "录制已停止，请点击保存";
                }
            }
        }

        /// <summary>录制中玩家朝向实时显示：250ms 轮询 Latest，2 秒未更新视为陈旧。</summary>
        private void OnHeadingUiTick(object? sender, EventArgs e)
        {
            var latest = _headingService?.Latest;
            if (latest is null)
            {
                HeadingLiveText = _headingService is { IsRunning: true } ? "玩家朝向等待数据…" : "玩家朝向未开启";
                return;
            }
            var ageSec = (DateTime.Now - latest.Timestamp).TotalSeconds;
            HeadingLiveText = ageSec <= 2.0
                ? $"玩家朝向 {latest.HeadingDegrees:F1}°"
                : $"玩家朝向 {latest.HeadingDegrees:F1}°（{ageSec:F0}s 未更新）";
        }

        private void StopHeadingUi()
        {
            _headingUiTimer.Stop();
            HeadingLiveText = string.Empty;
        }

        private void StopRecording()
        {
            IsRecording = false;
            _timer.Stop();
            StopHeadingUi();
            _currentSession?.Dispose();
            _trackRecorder?.Dispose();
            _positionService?.Release("Recorder");
            if (!_headingWasRunning) _headingService?.Stop();
        }

        [RelayCommand]
        private async Task SaveRecordAsync()
        {
            var track = _trackRecorder?.Snapshot() ?? new List<PositionTrackPoint>();
            if (IsRecording) StopRecording();
            _trackRecorder?.Dispose();
            _trackRecorder = null;

            var session = _currentSession;
            var recMode = _activeRecordMode;
            var hasData = recMode == RecordMode.MacroOnly
                ? session is { EventCount: > 0 }
                : session != null;
            if (session == null || !hasData)
            {
                await _dialogService.ShowInfoAsync("提示", "没有录制的数据。");
                return;
            }

            await SaveSessionAsync(session, track);
        }

        /// <summary>
        /// 保存会话为宏文件。名称框有值→用它（重名自动 -2、-3 递增）；留空→默认名。
        /// 按录制模式分：纯宏单文件 / 合并单文件（SchemaVersion 2）/ 宏与定位双文件 / 纯定位按小时切分。
        /// </summary>
        private async Task SaveSessionAsync(IMacroSession session, List<PositionTrackPoint> track, bool silent = false)
        {
            if (!_automationService.TryGetClientRegion(out var gx, out var gy, out var gw, out var gh, out var dpi))
            {
                StatusText = "保存失败：请先绑定游戏窗口";
                await _dialogService.ShowInfoAsync("无法保存", "请先绑定游戏窗口");
                return;
            }

            var info = new MacroInfo { X = gx, Y = gy, Width = gw, Height = gh, RecordDpi = dpi };
            var mergedMacro = session.GetMergedMacro(info);

            var hasPosition = mergedMacro.MacroEvents?.Any(e => e?.Position != null) == true;
            var radius = double.TryParse(PositionGateRadiusText, out var r) && r > 0 ? r : 300;
            var gateMode = PositionGateEnabled && hasPosition ? PositionGateMode.StartOnly : PositionGateMode.Off;
            if (PositionGateEnabled && !hasPosition)
                _log.LogWarning("[录制] 已勾选「回放前校验位置」，但本次录制未抓到任何位置数据，已按关闭保存");
            info.PositionGate = gateMode;
            info.PositionGateRadiusCm = radius;
            info.PositionGateCheckEvery = 20;

            var baseName = string.IsNullOrWhiteSpace(MacroName)
                ? $"Macro_{DateTime.Now:yyyyMMdd_HHmmss}"
                : SanitizeFileName(MacroName.Trim());

            Directory.CreateDirectory(MacroDir);
            var macroPath = UniqueMacroPath(baseName);
            var stem = Path.GetFileNameWithoutExtension(macroPath);
            var recMode = _activeRecordMode;

            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                Converters = { new JsonStringEnumConverter() }
            };

            if (recMode == RecordMode.MacroOnly)
            {
                info.RecordMode = RecordMode.MacroOnly;
                if (!await WriteOneAsync(macroPath, mergedMacro, jsonOptions)) return;
                await FinishSaveAsync(Path.GetFileName(macroPath), silent);
                return;
            }

            if (recMode == RecordMode.MacroPosition && IsMergePositionChecked)
            {
                info.RecordMode = RecordMode.MacroPosition;
                info.PositionSampleCount = track.Count;
                var merged = new MacroFile
                {
                    SchemaVersion = 2,
                    Info = info,
                    MacroEvents = mergedMacro.MacroEvents ?? new(),
                    PositionTrack = track
                };
                if (!await WriteOneAsync(macroPath, merged, jsonOptions)) return;
                await FinishSaveAsync(Path.GetFileName(macroPath), silent);
                return;
            }

            if (recMode == RecordMode.MacroPosition)
            {
                var macroFile = new MacroFile
                {
                    SchemaVersion = 2,
                    Info = BuildInfo(RecordMode.MacroPosition, track.Count, info),
                    MacroEvents = mergedMacro.MacroEvents ?? new(),
                    PositionTrack = new()
                };
                var posPath = Path.Combine(MacroDir, stem + ".定位.json");
                var posFile = new MacroFile
                {
                    SchemaVersion = 2,
                    Info = BuildInfo(RecordMode.PositionOnly, track.Count, info),
                    MacroEvents = new(),
                    PositionTrack = track
                };
                Exception? err = null;
                var done = "";
                try
                {
                    await WriteOneCoreAsync(macroPath, macroFile, jsonOptions);
                    done += $"宏已保存: {Path.GetFileName(macroPath)}";
                }
                catch (Exception ex)
                {
                    err = ex;
                    _log.LogWarning($"[录制] 宏保存失败: {ex.Message}");
                }
                try
                {
                    await WriteOneCoreAsync(posPath, posFile, jsonOptions);
                    done += (done.Length > 0 ? " / " : "") + $"定位已保存: {Path.GetFileName(posPath)}";
                }
                catch (Exception ex)
                {
                    err ??= ex;
                    _log.LogWarning($"[录制] 定位保存失败: {ex.Message}");
                }
                if (err is null)
                    _log.LogInfo($"[录制] {done}");
                else
                    _log.LogWarning($"[录制] {done}");
                if (err is not null)
                {
                    StatusText = "保存失败";
                    await _dialogService.ShowInfoAsync("保存失败", $"保存未全部完成（{done}）\n{err.Message}");
                    return;
                }
                await FinishSaveAsync(done, silent);
                return;
            }

            // 纯定位：按录制相对时间小时切分
            const int HourMs = 3_600_000;
            var parts = Math.Max(1, track.Count == 0 ? 1 : track[^1].TimeMs / HourMs + 1);
            var saved = new List<string>();
            try
            {
                for (var k = 0; k < parts; k++)
                {
                    var seg = track.Where(p => p.TimeMs / HourMs == k).ToList();
                    var name = parts == 1 ? stem + ".定位.json" : $"{stem}.定位_part{k + 1}.json";
                    var path = Path.Combine(MacroDir, name);
                    var mf = new MacroFile
                    {
                        SchemaVersion = 2,
                        Info = BuildInfo(RecordMode.PositionOnly, seg.Count, info),
                        MacroEvents = new(),
                        PositionTrack = seg
                    };
                    await WriteOneCoreAsync(path, mf, jsonOptions);
                    saved.Add(name);
                }
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 定位保存失败: {ex.Message}");
                StatusText = "保存失败";
                await _dialogService.ShowInfoAsync("保存失败", ex.Message);
                return;
            }
            await FinishSaveAsync(string.Join(" / ", saved), silent);
        }

        private static async Task WriteOneCoreAsync(string path, MacroFile mf, JsonSerializerOptions opts)
        {
            using var fs = File.Create(path);
            await JsonSerializer.SerializeAsync(fs, mf, opts);
        }

        private async Task<bool> WriteOneAsync(string path, MacroFile mf, JsonSerializerOptions opts)
        {
            try
            {
                await WriteOneCoreAsync(path, mf, opts);
                return true;
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 保存失败: {ex.Message}");
                StatusText = "保存失败";
                await _dialogService.ShowInfoAsync("保存失败", ex.Message);
                return false;
            }
        }

        private static MacroInfo BuildInfo(RecordMode mode, int sampleCount, MacroInfo src) => new()
        {
            X = src.X, Y = src.Y, Width = src.Width, Height = src.Height, RecordDpi = src.RecordDpi,
            PositionGate = src.PositionGate,
            PositionGateRadiusCm = src.PositionGateRadiusCm,
            PositionGateCheckEvery = src.PositionGateCheckEvery,
            RecordMode = mode,
            PositionSampleCount = sampleCount
        };

        private async Task FinishSaveAsync(string label, bool silent)
        {
            StatusText = $"已保存: {label}";
            if (!silent) await _dialogService.ShowInfoAsync("成功", "宏已保存！");
            _currentSession?.Dispose();
            _currentSession = null;
            RefreshMacros();
        }

        /// <summary>宏名自动编号：尾部 -数字 先剥掉，再找第一个空位（名称 → 名称-2 → 名称-3…）。</summary>
        private string UniqueMacroPath(string rawName)
        {
            var baseName = System.Text.RegularExpressions.Regex.Replace(rawName, @"-\d+$", "");
            if (string.IsNullOrEmpty(baseName)) baseName = "未命名宏";
            var p = Path.Combine(MacroDir, baseName + ".json");
            for (var n = 2; File.Exists(p); n++)
                p = Path.Combine(MacroDir, $"{baseName}-{n}.json");
            return p;
        }

        private static string SanitizeFileName(string name)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return name;
        }

        // ---------- 宏列表 ----------

        /// <summary>扫描宏目录生成列表（按修改时间倒序；解析失败的标「损坏」）。</summary>
        [RelayCommand]
        private void RefreshMacros()
        {
            MacroFiles.Clear();
            Directory.CreateDirectory(MacroDir);
            foreach (var f in Directory.GetFiles(MacroDir, "*.json").OrderByDescending(File.GetLastWriteTime))
            {
                var fi = new FileInfo(f);
                var meta = ReadMacroMeta(f);
                MacroFiles.Add(new MacroFileRow(
                    fi.Name,
                    fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm"),
                    fi.Length < 1024 ? $"{fi.Length} B" : $"{fi.Length / 1024.0:F1} KB",
                    meta.Steps < 0 ? "损坏" : $"{meta.Steps} 步",
                    meta.TypeLabel, meta.PositionSampleCount, meta.CanPlay));
            }
        }

        /// <summary>读宏文件的展示元信息：步数 / 类型 / 定位点数 / 是否可回放。</summary>
        private static (int Steps, string TypeLabel, int PositionSampleCount, bool CanPlay) ReadMacroMeta(string path)
        {
            try
            {
                var mf = JsonSerializer.Deserialize<MacroFile>(File.ReadAllText(path), MacroJsonOpts);
                if (mf is null) return (-1, "-", 0, false);
                var steps = mf.MacroEvents.Count;
                var pts = mf.PositionTrack?.Count ?? 0;
                if (steps == 0 && pts == 0) return (-1, "-", 0, false);
                var mode = mf.Info?.RecordMode ?? RecordMode.MacroOnly;
                var (type, canPlay) = mode switch
                {
                    RecordMode.PositionOnly => ("定位", false),
                    RecordMode.MacroPosition => (pts > 0 ? "合并" : "宏", true),
                    _ => ("宏", true)
                };
                if (mode == RecordMode.MacroOnly && pts > 0) (type, canPlay) = ("合并", true);
                return (steps, type, pts, canPlay);
            }
            catch { return (-1, "-", 0, false); }
        }

        [RelayCommand]
        private async Task ReplayMacroAsync(MacroFileRow? row)
        {
            if (row == null) return;
            if (!row.CanPlay) { await _dialogService.ShowInfoAsync("提示", row.PlayDisabledReason); return; }
            if (IsPlaying) { await _dialogService.ShowInfoAsync("提示", "正在回放中，请先停止。"); return; }
            if (!EngineGuard.EnsureReady()) return;
            await PlayFromFileAsync(Path.Combine(MacroDir, row.FileName));
        }

        /// <summary>用系统默认编辑器打开宏 JSON。</summary>
        [RelayCommand]
        private void EditMacro(MacroFileRow? row)
        {
            if (row == null) return;
            var path = Path.Combine(MacroDir, row.FileName);
            if (!File.Exists(path)) { RefreshMacros(); return; }
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 打开宏文件失败: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task RenameMacroAsync(MacroFileRow? row)
        {
            if (row == null || IsPlaying) return;
            var oldPath = Path.Combine(MacroDir, row.FileName);
            if (!File.Exists(oldPath)) { RefreshMacros(); return; }

            var newName = await _dialogService.ShowInputAsync("重命名宏", row.DisplayName);
            if (string.IsNullOrWhiteSpace(newName)) return;
            newName = SanitizeFileName(newName.Trim());

            var newPath = Path.Combine(MacroDir, newName + ".json");
            if (string.Equals(newPath, oldPath, StringComparison.OrdinalIgnoreCase)) return;
            if (File.Exists(newPath))
            {
                _log.LogWarning($"[录制页] 重命名失败：「{newName}」已存在");
                return;
            }
            try
            {
                File.Move(oldPath, newPath);
                _log.LogInfo($"[录制页] 已重命名: {row.FileName} → {newName}.json");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 重命名失败: {ex.Message}");
            }
            RefreshMacros();
        }

        [RelayCommand]
        private async Task DeleteMacroAsync(MacroFileRow? row)
        {
            if (row == null || IsPlaying) return;
            var path = Path.Combine(MacroDir, row.FileName);

            if (!await _dialogService.ShowConfirmAsync("删除宏",
                    $"确定删除宏「{row.DisplayName}」吗？此操作不可恢复。", confirmText: "删除"))
                return;

            try
            {
                File.Delete(path);
                _log.LogInfo($"[录制页] 已删除宏: {row.FileName}");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 删除失败: {ex.Message}");
            }
            RefreshMacros();
        }

        /// <summary>导出定位轨迹 CSV：列 = 录制时间ms, 抓包时间, X, Y, Z, Px, Py, Area, 朝向角, 朝向年龄ms, 置信度。</summary>
        [RelayCommand]
        private async Task ExportPositionCsvAsync(MacroFileRow? row)
        {
            if (row == null || !row.HasPositionData) return;
            var src = Path.Combine(MacroDir, row.FileName);
            if (!File.Exists(src)) { RefreshMacros(); return; }

            MacroFile mf;
            try
            {
                mf = JsonSerializer.Deserialize<MacroFile>(File.ReadAllText(src), MacroJsonOpts) ?? new MacroFile();
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 读取定位轨迹失败: {ex.Message}");
                return;
            }
            if (mf.PositionTrack == null || mf.PositionTrack.Count == 0) return;

            var target = _fileDialogService.PickSaveFile("CSV 文件 (*.csv)|*.csv",
                Path.GetFileNameWithoutExtension(row.FileName) + "_定位.csv", MacroDir);
            if (target == null) return;

            try
            {
                using var sw = new StreamWriter(target, false, System.Text.Encoding.UTF8);
                sw.WriteLine("录制时间ms,抓包时间,X,Y,Z,Px,Py,Area,朝向角,朝向年龄ms,置信度");
                foreach (var p in mf.PositionTrack)
                {
                    var s = p.Position;
                    var area = (s.AreaName ?? string.Empty).Replace(",", " ").Replace("\r", " ").Replace("\n", " ");
                    var deg = p.HeadingDeg.HasValue ? p.HeadingDeg.Value.ToString("F1") : string.Empty;
                    var age = p.HeadingAgeMs?.ToString() ?? string.Empty;
                    var conf = p.HeadingConf.HasValue ? p.HeadingConf.Value.ToString("F2") : string.Empty;
                    sw.WriteLine($"{p.TimeMs},{s.Timestamp:yyyy-MM-dd HH:mm:ss.fff},{s.X:F2},{s.Y:F2},{s.Z:F2},{s.MapPx:F2},{s.MapPy:F2},{area},{deg},{age},{conf}");
                }
                _log.LogInfo($"[录制页] 已导出定位轨迹 CSV: {target}");
                _log.LogDebug($"[录制页] 定位轨迹 CSV 数据点数量：{mf.PositionTrack.Count}");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 导出 CSV 失败: {ex.Message}");
                await _dialogService.ShowInfoAsync("导出失败", ex.Message);
            }
        }

        /// <summary>导入宏文件：把别处的宏复制进宏目录。</summary>
        [RelayCommand]
        private void ImportMacro()
        {
            var path = _fileDialogService.PickOpenFile("宏文件 (*.json)|*.json", initialDirectory: MacroDir);
            if (path == null) return;
            Directory.CreateDirectory(MacroDir);
            var fileName = Path.GetFileName(path);
            var target = Path.Combine(MacroDir, fileName);
            if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(path, target, overwrite: true); }
                catch (Exception ex)
                {
                    _log.LogError($"[录制页] 导入失败: {ex.Message}");
                    return;
                }
            }
            _log.LogInfo($"[录制页] 已导入宏: {fileName}");
            RefreshMacros();
        }

        // ---------- 回放 ----------

        /// <summary>选择宏文件回放；再次点击停止并释放所有按键。</summary>
        [RelayCommand]
        private async Task TogglePlayAsync()
        {
            if (IsPlaying)
            {
                _macroPlayer.Stop();
                StatusText = "回放已停止";
                return;
            }

            if (IsRecording)
            {
                await _dialogService.ShowInfoAsync("提示", "请先停止录制再回放宏。");
                return;
            }

            if (!EngineGuard.EnsureReady()) return;

            var path = _fileDialogService.PickOpenFile("宏文件 (*.json)|*.json", initialDirectory: MacroDir);
            if (path == null) return;

            await PlayFromFileAsync(path);
        }

        /// <summary>加载并回放指定宏文件（按钮选文件与列表回放共用一条路径）。</summary>
        private async Task PlayFromFileAsync(string path)
        {
            if (IsRecording)
            {
                await _dialogService.ShowInfoAsync("提示", "请先停止录制再回放宏。");
                return;
            }

            MacroFile macro;
            try
            {
                macro = JsonSerializer.Deserialize<MacroFile>(await File.ReadAllTextAsync(path), MacroJsonOpts)
                        ?? throw new InvalidOperationException("宏文件内容为空");
                if (macro.MacroEvents.Count == 0) throw new InvalidOperationException("宏文件没有事件");
                if (macro.Info.Width <= 0 || macro.Info.Height <= 0) throw new InvalidOperationException("宏文件缺少画面尺寸信息");
            }
            catch (Exception ex)
            {
                _log.LogError($"[录制页] 读取宏失败: {ex.Message}");
                await _dialogService.ShowInfoAsync("无法回放", $"读取宏文件失败：{ex.Message}");
                return;
            }

            var hwnd = _automationService.CurrentHwnd;
            if (hwnd == IntPtr.Zero || !_automationService.TryGetClientRegion(out _, out _, out var w, out var h, out _))
            {
                await _dialogService.ShowInfoAsync("无法回放", "请先绑定游戏窗口并开启截图引擎。");
                return;
            }

            try
            {
                await _laneCoordinator.PreemptForUserTaskAsync();
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[录制页] 启动前清场失败（忽略继续）: {ex.Message}");
            }

            _playTask = _macroPlayer.PlayAsync(macro, hwnd, w, h);
            IsPlaying = true;
            _timer.Start();
            StatusText = "正在回放...";

            TaskRuntimeRegistry.Register(this);
            try
            {
                await _playTask;
                StatusText = "回放完成";
            }
            catch (OperationCanceledException)
            {
                StatusText = "回放已停止";
            }
            catch (Exception ex)
            {
                StatusText = "回放失败";
                _log.LogError($"[录制页] 回放失败: {ex.Message}");
                await _dialogService.ShowInfoAsync("回放失败", ex.Message);
            }
            finally
            {
                TaskRuntimeRegistry.Unregister(this);
                _playTask = null;
                IsPlaying = false;
                _timer.Stop();
            }
        }

        /// <summary>供任务车道在启动其它任务时停止回放。</summary>
        public async Task StopAsync(TimeSpan timeout)
        {
            _macroPlayer.Stop();
            var task = _playTask;
            if (task != null)
                try { await task.WaitAsync(timeout); } catch { }
        }

        /// <summary>宏回放需要用户选择文件，不参与守护恢复。</summary>
        public bool TryStart() => false;

        public void Dispose()
        {
            _timer.Stop();
            if (IsPlaying) _macroPlayer.Stop();
            StopRecording();
        }
    }
}