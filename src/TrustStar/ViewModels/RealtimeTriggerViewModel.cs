using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TrustStar.Models;
using TrustStar.Services;
using TrustStar.Services.Interfaces;

namespace TrustStar.ViewModels
{
    /// <summary>
    /// 「实时触发」标签页 ViewModel：
    /// 保存自动剧情 / 不稳定空间开关和随机副本池勾选；刷新抓包与当前玩家状态。
    /// 不稳定空间副本池从 Assets\Data\RealtimeTriggers\unstable_dungeons.json 读取，场景 ID 即副本 ID。
    /// </summary>
    public sealed partial class RealtimeTriggerViewModel : ObservableObject, IDisposable
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly IConfigService _config;
        private readonly IDpsEngine _engine;
        private readonly IRealtimeTriggerService _trigger;
        private readonly IDungeonOpeningService _opening;
        private readonly IDialogService _dialog;
        private readonly ILogService _log;
        private bool _loading;
        private bool _revertingToggle;
        private bool _disposed;

        public ObservableCollection<RealtimeTriggerDungeonOption> Dungeons { get; } = new();

        [ObservableProperty] private bool _autoStoryEnabled = true;
        [ObservableProperty] private bool _unstableSpaceEnabled = true;
        [ObservableProperty] private string _statusText = "未抓包";
        [ObservableProperty] private string _unstableSubtitleText = "已勾选 0 / 0 个副本";
        [ObservableProperty] private string _toggleSelectAllText = "一键全选";

        // ───────────── 自动 C 本 ─────────────
        public IReadOnlyList<DungeonOpeningKeyOption> DungeonOpeningKeyOptions => DungeonOpeningKeyCatalog.All;
        [ObservableProperty] private bool _dungeonOpeningEnabled;
        [ObservableProperty] private DungeonOpeningKeyOption _selectedDungeonOpeningKey = DungeonOpeningKeyCatalog.All[0];
        [ObservableProperty] private int _dungeonOpeningFirstDelayMs;
        [ObservableProperty] private string _dungeonOpeningStatusText = "未启用";
        [ObservableProperty] private string _dungeonOpeningInterfaceCheckText = string.Empty;
        [ObservableProperty] private bool _isCheckingGameInterface;

        public RealtimeTriggerViewModel(IConfigService config, IDpsEngine engine, IRealtimeTriggerService trigger,
            IDungeonOpeningService opening, IDialogService dialog, ILogService log)
        {
            _config = config;
            _engine = engine;
            _trigger = trigger;
            _opening = opening;
            _dialog = dialog;
            _log = log;

            _loading = true;
            try
            {
                AutoStoryEnabled = config.Current.RealtimeAutoStoryEnabled;
                UnstableSpaceEnabled = config.Current.RealtimeUnstableSpaceEnabled;
                LoadDungeons(config.Current.RealtimeUnstableDungeonIds);
                if (config.Current.RealtimeUnstableSpaceEnabled && !HasEnoughUnstableDungeons())
                {
                    config.Current.RealtimeUnstableSpaceEnabled = false;
                    config.Save();
                    UnstableSpaceEnabled = false;
                }
                UpdateUnstableSubtitle();
                DungeonOpeningEnabled = config.Current.RealtimeDungeonOpeningEnabled;
                SelectedDungeonOpeningKey = FindKeyOption(config.Current.RealtimeDungeonOpeningKey);
                DungeonOpeningFirstDelayMs = DungeonOpeningKeyCatalog.NormalizeFirstDelay(config.Current.RealtimeDungeonOpeningFirstDelayMs);
                DungeonOpeningStatusText = opening.StatusText;
            }
            finally
            {
                _loading = false;
            }

            UpdateStatusText();
            _config.Changed += OnConfigChanged;
            _engine.StateChanged += OnEngineStateChanged;
            _trigger.StatusChanged += OnTriggerStatusChanged;
            _opening.StatusChanged += OnOpeningStatusChanged;
        }

        partial void OnAutoStoryEnabledChanged(bool value)
        {
            if (_loading || _revertingToggle) return;
            if (value && !EngineGuard.EnsureReady())
            {
                // 截图引擎没启动：弹引导窗并撤销开关，避免功能看似开启却无法匹配画面
                _revertingToggle = true;
                try { AutoStoryEnabled = false; } finally { _revertingToggle = false; }
                return;
            }
            _config.Current.RealtimeAutoStoryEnabled = value;
            _config.Save();
        }

        partial void OnUnstableSpaceEnabledChanged(bool value)
        {
            if (_loading || _revertingToggle) return;
            if (value)
            {
                // 筛选器至少需要勾选 2 个副本，数量不足时撤销开关并用项目统一弹窗提示。
                if (!HasEnoughUnstableDungeons())
                {
                    _revertingToggle = true;
                    try { UnstableSpaceEnabled = false; } finally { _revertingToggle = false; }
                    _dialog.ShowInfo("不稳定空间筛选器", UnstableSpaceFilterPolicy.TooFewDungeonsMessage);
                    return;
                }

                // 截图引擎没启动：弹引导窗并撤销开关，避免功能看似开启却无法匹配画面
                if (!EngineGuard.EnsureReady())
                {
                    _revertingToggle = true;
                    try { UnstableSpaceEnabled = false; } finally { _revertingToggle = false; }
                    return;
                }
            }
            _config.Current.RealtimeUnstableSpaceEnabled = value;
            _config.Save();
        }

        partial void OnDungeonOpeningEnabledChanged(bool value)
        {
            if (_loading || _revertingToggle) return;
            if (value && !EngineGuard.EnsureReady())
            {
                // 截图引擎没启动：弹引导窗并撤销开关（功能入口只由截图引擎判定）
                _revertingToggle = true;
                try { DungeonOpeningEnabled = false; } finally { _revertingToggle = false; }
                return;
            }
            _config.Current.RealtimeDungeonOpeningEnabled = value;
            _config.Save();
        }

        partial void OnSelectedDungeonOpeningKeyChanged(DungeonOpeningKeyOption value)
        {
            if (_loading) return;
            if (value == null) return;
            string label = DungeonOpeningKeyCatalog.NormalizeKey(value.Label);
            _config.Current.RealtimeDungeonOpeningKey = label;
            _config.Save();
        }

        partial void OnDungeonOpeningFirstDelayMsChanged(int value)
        {
            if (_loading) return;
            int normalized = DungeonOpeningKeyCatalog.NormalizeFirstDelay(value);
            if (normalized != value)
            {
                _loading = true;
                try { DungeonOpeningFirstDelayMs = normalized; } finally { _loading = false; }
            }
            _config.Current.RealtimeDungeonOpeningFirstDelayMs = normalized;
            _config.Save();
        }

        /// <summary>「回游戏检查界面」：只识别画面判断当前界面，不发送任何按键或点击。</summary>
        [RelayCommand]
        private async Task CheckGameInterfaceAsync()
        {
            if (IsCheckingGameInterface) return;
            if (!EngineGuard.EnsureReady()) return;
            IsCheckingGameInterface = true;
            try
            {
                DungeonOpeningInterfaceCheckText = "正在识别画面…";
                DungeonOpeningInterfaceCheckText = await Task.Run(() => _opening.CheckGameInterface());
            }
            catch (Exception ex)
            {
                _log.LogError($"[自动C本] 回游戏检查界面失败：{ex.GetType().Name}: {ex.Message}");
                _log.LogDebug($"[自动C本] 回游戏检查界面失败堆栈：{ex}");
                DungeonOpeningInterfaceCheckText = "检查失败，请查看日志";
            }
            finally
            {
                IsCheckingGameInterface = false;
            }
        }

        private static DungeonOpeningKeyOption FindKeyOption(string? label)
        {
            string normalized = DungeonOpeningKeyCatalog.NormalizeKey(label);
            foreach (var option in DungeonOpeningKeyCatalog.All)
            {
                if (option.Label == normalized) return option;
            }
            return DungeonOpeningKeyCatalog.All[0];
        }

        /// <summary>同一个按钮在「一键全选 / 一键取消」之间切换：全部勾选时显示一键取消，否则显示一键全选。</summary>
        [RelayCommand]
        private void ToggleSelectAll()
        {
            bool shouldSelect = !(Dungeons.Count > 0 && Dungeons.All(d => d.IsSelected));
            SetAllDungeons(shouldSelect);
        }

        private void SetAllDungeons(bool selected)
        {
            _loading = true;
            try
            {
                foreach (var dungeon in Dungeons)
                    dungeon.IsSelected = selected;
            }
            finally
            {
                _loading = false;
            }
            PersistDungeonSelection();
        }

        private void LoadDungeons(string? selectedIdsText)
        {
            var selected = ParseIds(selectedIdsText);
            foreach (var option in LoadDungeonCatalog())
            {
                option.IsSelected = selected.Contains(option.SceneId);
                option.PropertyChanged += OnDungeonPropertyChanged;
                Dungeons.Add(option);
            }
        }

        private static IReadOnlyList<RealtimeTriggerDungeonOption> LoadDungeonCatalog()
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", "RealtimeTriggers", "unstable_dungeons.json");
                if (File.Exists(path))
                {
                    var rows = JsonSerializer.Deserialize<List<RealtimeTriggerDungeonOption>>(File.ReadAllText(path), JsonOptions);
                    if (rows is { Count: > 0 })
                        return rows;
                }
            }
            catch
            {
                // 数据文件损坏时使用内置随机池兜底，避免整个页面打不开。
            }

            return new[]
            {
                new RealtimeTriggerDungeonOption { SceneId = 6024, Name = "卡尼曼试炼" },
                new RealtimeTriggerDungeonOption { SceneId = 6225, Name = "衰败深处" },
                new RealtimeTriggerDungeonOption { SceneId = 6424, Name = "无音之都" },
                new RealtimeTriggerDungeonOption { SceneId = 6519, Name = "诅咒的煌墓" },
                new RealtimeTriggerDungeonOption { SceneId = 6529, Name = "机化处理所" },
                new RealtimeTriggerDungeonOption { SceneId = 6548, Name = "隐雾猎场" },
                new RealtimeTriggerDungeonOption { SceneId = 6568, Name = "环海石礁" },
                new RealtimeTriggerDungeonOption { SceneId = 6595, Name = "镜中的审判" },
                new RealtimeTriggerDungeonOption { SceneId = 6618, Name = "荒芜之庭" }
            };
        }

        private static HashSet<int> ParseIds(string? text)
        {
            var ids = new HashSet<int>();
            if (string.IsNullOrWhiteSpace(text)) return ids;
            foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (int.TryParse(part, out int id)) ids.Add(id);
            }
            return ids;
        }

        private void OnDungeonPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (!string.Equals(e.PropertyName, nameof(RealtimeTriggerDungeonOption.IsSelected), StringComparison.Ordinal))
                return;
            if (_loading) return;
            PersistDungeonSelection();
        }

        private void PersistDungeonSelection()
        {
            UpdateUnstableSubtitle();
            _config.Current.RealtimeUnstableDungeonIds = string.Join(",", Dungeons.Where(d => d.IsSelected).Select(d => d.SceneId));

            // 已经开启筛选器时，取消勾选到不足 2 个副本会自动关闭开关，避免带着无效副本池继续筛选。
            if (UnstableSpaceEnabled && !HasEnoughUnstableDungeons())
            {
                _revertingToggle = true;
                try { UnstableSpaceEnabled = false; } finally { _revertingToggle = false; }
                _config.Current.RealtimeUnstableSpaceEnabled = false;
            }

            _config.Save();
        }

        private bool HasEnoughUnstableDungeons() =>
            UnstableSpaceFilterPolicy.HasEnoughDungeons(Dungeons.Count(d => d.IsSelected));

        private void UpdateUnstableSubtitle()
        {
            int selected = Dungeons.Count(d => d.IsSelected);
            UnstableSubtitleText = $"已勾选 {selected} / {Dungeons.Count} 个副本";
            ToggleSelectAllText = Dungeons.Count > 0 && selected == Dungeons.Count ? "一键取消" : "一键全选";
        }

        private void OnEngineStateChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) UpdateStatusText();
            else dispatcher.BeginInvoke(UpdateStatusText);
        }

        /// <summary>截图引擎停止时服务会关闭自动剧情/不稳定空间开关，这里同步界面开关状态。</summary>
        private void OnConfigChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) SyncTogglesFromConfig();
            else dispatcher.BeginInvoke(SyncTogglesFromConfig);
        }

        private void SyncTogglesFromConfig()
        {
            if (_disposed) return;
            var cfg = _config.Current;
            bool autoStory = cfg.RealtimeAutoStoryEnabled;
            bool unstable = cfg.RealtimeUnstableSpaceEnabled;
            bool opening = cfg.RealtimeDungeonOpeningEnabled;
            string key = DungeonOpeningKeyCatalog.NormalizeKey(cfg.RealtimeDungeonOpeningKey);
            int delay = DungeonOpeningKeyCatalog.NormalizeFirstDelay(cfg.RealtimeDungeonOpeningFirstDelayMs);
            if (AutoStoryEnabled == autoStory && UnstableSpaceEnabled == unstable && DungeonOpeningEnabled == opening
                && string.Equals(SelectedDungeonOpeningKey?.Label, key, StringComparison.Ordinal)
                && DungeonOpeningFirstDelayMs == delay)
                return;

            _loading = true;
            try
            {
                AutoStoryEnabled = autoStory;
                UnstableSpaceEnabled = unstable;
                DungeonOpeningEnabled = opening;
                SelectedDungeonOpeningKey = FindKeyOption(key);
                DungeonOpeningFirstDelayMs = delay;
            }
            finally
            {
                _loading = false;
            }
        }

        private void OnTriggerStatusChanged() => OnEngineStateChanged();

        private void OnOpeningStatusChanged()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            if (dispatcher.CheckAccess()) UpdateDungeonOpeningStatusText();
            else dispatcher.BeginInvoke(UpdateDungeonOpeningStatusText);
        }

        private void UpdateDungeonOpeningStatusText()
        {
            if (_disposed) return;
            DungeonOpeningStatusText = _opening.StatusText;
        }

        private void UpdateStatusText()
        {
            string baseText;
            if (!_engine.IsCapturing)
            {
                baseText = "未抓包";
            }
            else
            {
                // 玩家 ID 是运行时随机分配的，只从抓包数据读取，不能写死。
                string uid = _engine.CurrentPlayerUid ?? string.Empty;
                baseText = string.IsNullOrWhiteSpace(uid)
                    ? "抓包中 · 等待识别当前玩家"
                    : $"抓包中 · 当前玩家 {uid}";
            }

            string runtime = _trigger.StatusText;
            StatusText = string.IsNullOrWhiteSpace(runtime) ? baseText : $"{baseText} · {runtime}";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _config.Changed -= OnConfigChanged;
            _engine.StateChanged -= OnEngineStateChanged;
            _trigger.StatusChanged -= OnTriggerStatusChanged;
            _opening.StatusChanged -= OnOpeningStatusChanged;
            foreach (var option in Dungeons)
                option.PropertyChanged -= OnDungeonPropertyChanged;
        }
    }
}