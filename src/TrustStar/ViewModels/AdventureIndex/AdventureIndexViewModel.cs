using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustStar.ViewModels.AdventureIndex
{
    /// <summary>「冒险索引」页面 ViewModel：聚合五个玩法模块卡片并汇总顶部状态。</summary>
    public sealed partial class AdventureIndexViewModel : ObservableObject, IDisposable
    {
        private readonly List<AdventureModuleViewModelBase> _modules;
        private bool _disposed;

        [ObservableProperty] private string _statusText = "未启动";

        public UnstableSpaceViewModel UnstableSpace { get; }
        public AutoFishingViewModel AutoFishing { get; }
        public QuestTrackingViewModel QuestTracking { get; }
        public AutoGatherViewModel AutoGather { get; }
        public BossHuntViewModel BossHunt { get; }

        public AdventureIndexViewModel(
            UnstableSpaceViewModel unstableSpace,
            AutoFishingViewModel autoFishing,
            QuestTrackingViewModel questTracking,
            AutoGatherViewModel autoGather,
            BossHuntViewModel bossHunt)
        {
            ArgumentNullException.ThrowIfNull(unstableSpace);
            ArgumentNullException.ThrowIfNull(autoFishing);
            ArgumentNullException.ThrowIfNull(questTracking);
            ArgumentNullException.ThrowIfNull(autoGather);
            ArgumentNullException.ThrowIfNull(bossHunt);

            UnstableSpace = unstableSpace;
            AutoFishing = autoFishing;
            QuestTracking = questTracking;
            AutoGather = autoGather;
            BossHunt = bossHunt;
            _modules = new List<AdventureModuleViewModelBase> { unstableSpace, autoFishing, questTracking, autoGather, bossHunt };

            foreach (var module in _modules)
                module.StateChanged += OnModuleStateChanged;

            UpdateStatusText();
        }

        private void OnModuleStateChanged(object? sender, EventArgs e) => UpdateStatusText();

        private void UpdateStatusText()
        {
            if (_disposed) return;

            int running = _modules.Count(m => m.IsRunning);
            bool busy = _modules.Any(m => m.IsBusy);
            StatusText = busy ? "启动中" : running > 0 ? $"{running} / {_modules.Count} 已启动" : "未启动";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var module in _modules)
                module.StateChanged -= OnModuleStateChanged;
        }
    }
}
