using TrustStar.Models.ModuleOptimizer;
using TrustStar.Services.Interfaces;
using TrustStar.Services.ModuleOptimizer;

namespace TrustStar.Services.Implementations
{
    public sealed class ModuleInventoryService : IModuleInventoryService
    {
        private readonly IDpsEngine _dpsEngine;
        private readonly ILogService _log;
        private readonly object _gate = new();
        private ModuleInventorySnapshot? _current;
        private string _statusText = "等待抓包读取模组数据";
        private long _lastEmptyModuleLogMs;

        public ModuleInventoryService(IDpsEngine dpsEngine, ILogService log)
        {
            _dpsEngine = dpsEngine;
            _log = log;
            _dpsEngine.SyncContainerDataReceived += OnSyncContainerData;
        }

        public ModuleInventorySnapshot? Current
        {
            get
            {
                lock (_gate) return _current;
            }
        }

        public string StatusText
        {
            get
            {
                lock (_gate) return _statusText;
            }
        }

        public event Action? InventoryChanged;

        private void OnSyncContainerData(byte[] payload)
        {
            var decoded = ModuleProtoDecoder.DecodeSyncContainerData(payload);
            if (!decoded.Success)
            {
                long now = Environment.TickCount64;
                if (now - _lastEmptyModuleLogMs >= 30_000)
                {
                    _lastEmptyModuleLogMs = now;
                    _log.LogWarning("[模组计算] 模组数据解析失败，已保留当前库存");
                    _log.LogDebug($"[模组计算] SyncContainerData 解析失败：{payload.Length} 字节，{decoded.Error}");
                }
                return;
            }

            if (decoded.Modules.Count == 0)
            {
                long now = Environment.TickCount64;
                if (now - _lastEmptyModuleLogMs >= 30_000)
                {
                    _lastEmptyModuleLogMs = now;
                    _log.LogWarning("[模组计算] 收到 SyncContainerData，但其中没有模组数据，已保留当前库存");
                    _log.LogDebug($"[模组计算] SyncContainerData 长度：{payload.Length} 字节");
                }
                return;
            }

            var snapshot = new ModuleInventorySnapshot
            {
                Modules = decoded.Modules,
                RawVData = decoded.VData,
                UpdatedAt = DateTime.Now,
                Source = "游戏抓包"
            };

            lock (_gate)
            {
                _current = snapshot;
                _statusText = $"已从抓包获取：{decoded.Modules.Count} 个模组（{DateTime.Now:HH:mm:ss}）";
            }

            _log.LogDebug($"[模组计算] 抓包解析到 {decoded.Modules.Count} 个模组");
            if (decoded.SkippedMissingModInfo > 0)
            {
                _log.LogWarning($"[模组计算] {decoded.SkippedMissingModInfo} 个模组缺少 ModInfo，已跳过");
            }
            RaiseInventoryChanged();
        }

        private void RaiseInventoryChanged()
        {
            try
            {
                InventoryChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.LogWarning($"[模组计算] 库存更新事件处理异常：{ex.Message}");
            }
        }
    }
}