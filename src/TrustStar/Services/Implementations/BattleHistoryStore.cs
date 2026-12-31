using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TrustStar.Models;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 战斗历史本地存储：无状态 JSON 文件读写，加载时按保存时间倒序并裁剪到上限，
    /// 新增记录时插到最前、超出上限移除最旧记录，通过临时文件替换避免写到一半损坏原文件。
    /// </summary>
    public sealed class BattleHistoryStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        private readonly string _filePath;
        private readonly ILogService? _log;

        public BattleHistoryStore(string filePath, ILogService? log = null)
        {
            _filePath = filePath;
            _log = log;
        }

        public List<BattleHistoryRecord> Load(int maxRecords)
        {
            int limit = Math.Max(1, maxRecords);
            try
            {
                if (!File.Exists(_filePath)) return new List<BattleHistoryRecord>();
                string json = File.ReadAllText(_filePath, Encoding.UTF8);
                var records = JsonSerializer.Deserialize<List<BattleHistoryRecord>>(json, JsonOptions);
                if (records == null) return new List<BattleHistoryRecord>();
                return records
                    .Where(r => r != null && r.Snapshot != null && r.Snapshot.Players != null)
                    .OrderByDescending(r => r.SavedAt)
                    .Take(limit)
                    .ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                _log?.LogWarning($"[战斗历史] 读取历史文件失败，将从空记录开始：{ex.Message}");
                return new List<BattleHistoryRecord>();
            }
        }

        /// <summary>把新记录插到最前并裁剪到上限，随后尝试落盘；无论落盘是否成功都返回最新内存列表。</summary>
        public List<BattleHistoryRecord> Add(IReadOnlyList<BattleHistoryRecord> existing, BattleHistoryRecord record, int maxRecords)
        {
            int limit = Math.Max(1, maxRecords);
            var list = new List<BattleHistoryRecord>(Math.Min(existing.Count + 1, limit) + 1) { record };
            foreach (var item in existing)
            {
                if (item == null) continue;
                list.Add(item);
                if (list.Count >= limit) break;
            }
            if (list.Count > limit)
                list.RemoveRange(limit, list.Count - limit);

            Save(list);
            return list;
        }

        public void Save(IReadOnlyList<BattleHistoryRecord> records)
        {
            try
            {
                string? directory = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                string json = JsonSerializer.Serialize(records, JsonOptions);
                string tempPath = _filePath + ".tmp";
                File.WriteAllText(tempPath, json, Encoding.UTF8);
                File.Move(tempPath, _filePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                _log?.LogWarning($"[战斗历史] 保存历史文件失败：{ex.Message}");
            }
        }
    }
}
