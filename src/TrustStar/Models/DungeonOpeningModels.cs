namespace TrustStar.Models
{
    /// <summary>场景服副本流程通知类型：0x03 场景同步重置 / 0x17 副本全量 / 0x18 副本增量。</summary>
    public enum DungeonFlowKind
    {
        SceneReset = 0,
        FullSync = 1,
        Dirty = 2,
        /// <summary>抓包停止、清空或切换场景服连接时由抓包引擎主动通知。</summary>
        CaptureReset = 3
    }

    /// <summary>
    /// 场景服副本流程通知（只在抓包线程触发，订阅方不得阻塞）：
    /// 0x17 SyncDungeon 给场景与完整 FlowInfo；0x18 SyncDungeonDirtyData 给 FlowInfo 增量。
    /// Phase：1=准备/未读秒，2=读秒中（ReadySeconds），3=开场（PlaySeconds）。
    /// </summary>
    public sealed class DungeonFlowEvent
    {
        public DungeonFlowKind Kind { get; init; }
        public long SceneId { get; init; }
        public int? Phase { get; init; }
        public long? ReadySeconds { get; init; }
        public long? PlaySeconds { get; init; }
    }

    /// <summary>人物面板键选项（A–Z、0–9、F1–F12 共 48 个单键）。</summary>
    public sealed class DungeonOpeningKeyOption
    {
        public string Label { get; init; } = string.Empty;
        public ushort VirtualKey { get; init; }
        public override string ToString() => Label;
    }

    /// <summary>自动 C 本的人物面板键目录与取值范围（配置归一化、界面下拉框共用）。</summary>
    public static class DungeonOpeningKeyCatalog
    {
        public const string DefaultKey = "C";
        public const int MaxFirstDelayMs = 400;
        private static readonly IReadOnlyList<DungeonOpeningKeyOption> KeyOptions = BuildKeyOptions();
        private static readonly Dictionary<string, ushort> KeyMap = KeyOptions.ToDictionary(o => o.Label, o => o.VirtualKey, StringComparer.Ordinal);

        /// <summary>48 个单键，顺序为 A–Z、0–9、F1–F12。</summary>
        public static IReadOnlyList<DungeonOpeningKeyOption> All => KeyOptions;

        private static IReadOnlyList<DungeonOpeningKeyOption> BuildKeyOptions()
        {
            var list = new List<DungeonOpeningKeyOption>(48);
            for (char c = 'A'; c <= 'Z'; c++)
                list.Add(new DungeonOpeningKeyOption { Label = c.ToString(), VirtualKey = (ushort)c });
            for (char c = '0'; c <= '9'; c++)
                list.Add(new DungeonOpeningKeyOption { Label = c.ToString(), VirtualKey = (ushort)c });
            for (int i = 1; i <= 12; i++)
                list.Add(new DungeonOpeningKeyOption { Label = $"F{i}", VirtualKey = (ushort)(0x70 + i - 1) });
            return list;
        }

        /// <summary>按名称取虚拟键码；未知名称返回 false。</summary>
        public static bool TryGetVirtualKey(string? label, out ushort virtualKey)
        {
            virtualKey = 0;
            string normalized = label?.Trim().ToUpperInvariant() ?? string.Empty;
            return normalized.Length > 0 && KeyMap.TryGetValue(normalized, out virtualKey);
        }

        /// <summary>取虚拟键码；非法值回退到默认 C。</summary>
        public static ushort GetVirtualKey(string? label) => TryGetVirtualKey(label, out ushort vk)
            ? vk
            : KeyMap[DefaultKey];

        /// <summary>把虚拟键码转回 48 键显示名（找不到时返回十六进制键码）。</summary>
        public static string GetLabel(ushort virtualKey)
        {
            foreach (var option in KeyOptions)
            {
                if (option.VirtualKey == virtualKey) return option.Label;
            }
            return $"0x{virtualKey:X2}";
        }

        /// <summary>把配置里的按键名归一化为 48 键中的一个；非法/空值回退到默认 C。</summary>
        public static string NormalizeKey(string? label)
        {
            string normalized = label?.Trim().ToUpperInvariant() ?? string.Empty;
            return KeyMap.ContainsKey(normalized) ? normalized : DefaultKey;
        }

        /// <summary>首按延迟限制在 0–400ms（默认 0，负值归 0）。</summary>
        public static int NormalizeFirstDelay(int value) => Math.Clamp(value, 0, MaxFirstDelayMs);
    }
}
