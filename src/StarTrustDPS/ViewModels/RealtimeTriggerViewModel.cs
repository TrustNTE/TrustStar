using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models;
using StarTrustDPS.Services;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels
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
        private bool _loading;
        private bool _revertingToggle;
        private bool _disposed;

        public ObservableCollection<RealtimeTriggerDungeonOption> Dungeons { get; } = new();

        [ObservableProperty] private bool _autoStoryEnabled = true;
        [ObservableProperty] private bool _unstableSpaceEnabled = true;
        [ObservableProperty] private string _statusText = "未抓包";
        [ObservableProperty] private string _unstableSubtitleText = "已勾选 0 / 0 个副本";
        [ObservableProperty] private string _toggleSelectAllText = "一键全选";

        public RealtimeTriggerViewModel(IConfigService config, IDpsEngine engine, IRealtimeTriggerService trigger)
        {
            _config = config;
            _engine = engine;
            _trigger = trigger;

            _loading = true;
            try
            {
                AutoStoryEnabled = config.Current.RealtimeAutoStoryEnabled;
                UnstableSpaceEnabled = config.Current.RealtimeUnstableSpaceEnabled;
                LoadDungeons(config.Current.RealtimeUnstableDungeonIds);
                UpdateUnstableSubtitle();
            }
            finally
            {
                _loading = false;
            }

            UpdateStatusText();
            _config.Changed += OnConfigChanged;
            _engine.StateChanged += OnEngineStateChanged;
            _trigger.StatusChanged += OnTriggerStatusChanged;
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
            if (value && !EngineGuard.EnsureReady())
            {
                // 截图引擎没启动：弹引导窗并撤销开关，避免功能看似开启却无法匹配画面
                _revertingToggle = true;
                try { UnstableSpaceEnabled = false; } finally { _revertingToggle = false; }
                return;
            }
            _config.Current.RealtimeUnstableSpaceEnabled = value;
            _config.Save();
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
            _config.Save();
        }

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
            if (AutoStoryEnabled == autoStory && UnstableSpaceEnabled == unstable) return;

            _loading = true;
            try
            {
                AutoStoryEnabled = autoStory;
                UnstableSpaceEnabled = unstable;
            }
            finally
            {
                _loading = false;
            }
        }

        private void OnTriggerStatusChanged() => OnEngineStateChanged();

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
            foreach (var option in Dungeons)
                option.PropertyChanged -= OnDungeonPropertyChanged;
        }
    }
}