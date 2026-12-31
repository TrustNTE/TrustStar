using System.Text.RegularExpressions;

namespace TrustStar.Models.PlayerState
{
    /// <summary>
    /// 玩家当前状态的只读快照：所在场景（大世界/副本等）、场景 ID、分线/频道、世界坐标以及时间。
    /// 由 IPlayerStateService 维护，其他模块可直接读取或订阅 StateChanged。
    /// </summary>
    public sealed record PlayerStateSnapshot
    {
        private static readonly Regex ChannelSuffixRegex = new(
            @"^(?<base>.+?)(?:\s*(?:第)?(?<channel>\d+)\s*(?:线|[xX]|频道|分线))$",
            RegexOptions.Compiled);

        public long PlayerUid { get; init; }

        /// <summary>场景表 ID（来自自身属性 AttrSceneBasicId=341，或按场景名反查场景表）。未知为 0。</summary>
        public int SceneId { get; init; }

        /// <summary>场景名称（场景表名称；场景表查不到时回退服务端下发的原始名称）。</summary>
        public string SceneName { get; init; } = "未知场景";

        /// <summary>服务端 AttrSceneName=340 原始内容（可能带分线后缀，例如「阿斯特里斯1线」）。</summary>
        public string? RawSceneName { get; init; }

        /// <summary>频道/分线号（AttrSceneChannel=343，或从原始场景名后缀解析）；未知为 0。</summary>
        public int Channel { get; init; }

        /// <summary>场景实例 UUID（AttrSceneUuid=342）。</summary>
        public long SceneUuid { get; init; }

        public SceneCategory Category { get; init; }

        /// <summary>是否已经从协议或场景名拿到场景信息。</summary>
        public bool HasSceneInfo { get; init; }

        public bool HasPosition { get; init; }
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }

        public bool HasForward { get; init; }
        public float ForwardX { get; init; }
        public float ForwardY { get; init; }
        public float ForwardZ { get; init; }

        /// <summary>骑乘状态（来自自身属性 11 / 600 / 603 / 604 / 605）；未骑乘时为步行。</summary>
        public PlayerRideState Ride { get; init; } = PlayerRideState.Walking;

        public DateTimeOffset UpdatedAt { get; init; }

        public bool IsRiding => Ride.IsRiding;
        public string RideStateText => Ride.DisplayText;

        public bool IsOverworld => Category == SceneCategory.Overworld;
        public bool IsInDungeon => Category == SceneCategory.Dungeon;

        public string CategoryText => Category switch
        {
            SceneCategory.Overworld => "大世界",
            SceneCategory.Dungeon => "副本",
            SceneCategory.Instance => "特殊场景",
            SceneCategory.Homeland => "家园",
            SceneCategory.Union => "协会场景",
            _ => "未知场景"
        };

        /// <summary>带分线的场景显示名，例如「阿斯特里斯1线」；未解析出场景时为「未知场景」。</summary>
        public string DisplayLocation
        {
            get
            {
                if (!HasSceneInfo) return "未知场景";
                string name = string.IsNullOrWhiteSpace(SceneName) ? "未知场景" : SceneName.Trim();
                if (Channel > 0 && !EndsWithChannelSuffix(name))
                    return $"{name}{Channel}线";
                return name;
            }
        }

        /// <summary>日志用的一行文本：阿斯特里斯1线 玩家当前坐标 X坐标216.3 Y坐标54.9 Z坐标200.1</summary>
        public string FormatLogLine()
        {
            string location = DisplayLocation;
            return HasPosition
                ? $"{location} 玩家当前坐标 X坐标{X:F1} Y坐标{Y:F1} Z坐标{Z:F1}"
                : $"{location} 玩家当前坐标 未知";
        }

        /// <summary>给 UI 或调用方看的完整摘要：大世界 · 阿斯特里斯1线（场景ID 8） · 坐标 X=... Y=... Z=...</summary>
        public string FormatSummary()
        {
            string position = HasPosition
                ? $"坐标 X={X:F2} Y={Y:F2} Z={Z:F2}"
                : "坐标未知";
            if (!HasSceneInfo) return $"场景未知 · {position}";
            string idPart = SceneId > 0 ? $"场景ID {SceneId}" : "场景ID 未知";
            return $"{CategoryText} · {DisplayLocation}（{idPart}） · {position}";
        }

        /// <summary>从「阿斯特里斯1线 / 阿斯特里斯1x」这类带分线后缀的原始场景名里取分线号；没有后缀返回 0。</summary>
        public static int TryParseChannelSuffix(string? rawSceneName)
        {
            if (string.IsNullOrWhiteSpace(rawSceneName)) return 0;
            var match = ChannelSuffixRegex.Match(rawSceneName.Trim());
            return match.Success && int.TryParse(match.Groups["channel"].Value, out int channel) ? channel : 0;
        }

        /// <summary>去掉场景名末尾的分线后缀，用于按名称反查场景表；没有后缀时原样返回。</summary>
        public static string StripChannelSuffix(string? rawSceneName)
        {
            if (string.IsNullOrWhiteSpace(rawSceneName)) return string.Empty;
            string trimmed = rawSceneName.Trim();
            var match = ChannelSuffixRegex.Match(trimmed);
            return match.Success ? match.Groups["base"].Value.Trim() : trimmed;
        }

        private static bool EndsWithChannelSuffix(string name)
        {
            var trimmed = name.TrimEnd();
            if (trimmed.Length < 2) return false;

            int suffixStart;
            if (trimmed.EndsWith("频道", StringComparison.Ordinal)) suffixStart = trimmed.Length - 2;
            else if (trimmed[^1] == '线' || trimmed[^1] is 'x' or 'X') suffixStart = trimmed.Length - 1;
            else return false;

            int digitEnd = suffixStart;
            while (suffixStart > 0 && char.IsDigit(trimmed[suffixStart - 1])) suffixStart--;
            return suffixStart < digitEnd;
        }
    }
}