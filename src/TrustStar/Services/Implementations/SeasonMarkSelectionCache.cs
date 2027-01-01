using System.IO;
using System.Text.Json;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 最近一次 0x15 抓包识别出的赛季刻痕配置缓存。
    /// 用途：先开游戏再启动工具时会错过登录阶段下发的 0x15，重启后先用上次抓到的
    /// 刻痕与点亮词条回填遮罩，等新的 0x15 到达后自动覆盖，不写死任何职业/路线。
    /// </summary>
    public sealed class SeasonMarkSelectionCacheData
    {
        public long CharId { get; init; }
        public int CoreId { get; init; }
        public int[] SelectedEntryIds { get; init; } = Array.Empty<int>();
        /// <summary>路线尚未由 0x15 同步时，按实测抓包叠到的最高层数记录的可达上限（如战意 12 层），路线同步后以路线解析为准。</summary>
        public int ObservedStackCeiling { get; init; }
        public DateTimeOffset UpdatedAt { get; init; }
    }

    public static class SeasonMarkSelectionCache
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
        };
        private static readonly object Gate = new();

        private static string FilePath => Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "UserData", "BattleMonitor", "SeasonMarkSelection.json");

        public static SeasonMarkSelectionCacheData? Load(ILogService? log = null)
        {
            try
            {
                lock (Gate)
                {
                    if (!File.Exists(FilePath)) return null;
                    var data = JsonSerializer.Deserialize<SeasonMarkSelectionCacheData>(
                        File.ReadAllText(FilePath), JsonOptions);
                    if (data == null || data.CoreId <= 0) return null;
                    return data;
                }
            }
            catch (Exception ex)
            {
                log?.LogDebug($"[BATTLE-OVERLAY] 读取赛季刻痕配置缓存失败：{ex.Message}");
                return null;
            }
        }

        public static void Save(SeasonMarkSelectionCacheData data, ILogService? log = null)
        {
            if (data == null || data.CoreId <= 0) return;
            try
            {
                lock (Gate)
                {
                    string? dir = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllText(FilePath, JsonSerializer.Serialize(data, JsonOptions));
                }
            }
            catch (Exception ex)
            {
                log?.LogDebug($"[BATTLE-OVERLAY] 保存赛季刻痕配置缓存失败：{ex.Message}");
            }
        }
    }
}
