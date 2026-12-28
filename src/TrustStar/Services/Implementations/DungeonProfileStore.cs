using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using TrustStar.Models.DungeonMonitor;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 副本监控方案仓库：按副本归类，每个副本一个文件夹
    /// Assets\Data\DungeonMonitor\Dungeons\<副本名>\profile.json，同目录 voice\ 下放该副本自己的语音素材。
    /// 启动时扫描 Dungeons 下全部副本文件夹（以后新增副本只要新建一个文件夹，会自动出现在「副本监控」页的副本列表里）。
    /// 目录不存在时回退读旧版平铺文件，再不行回退内置「千魂归息之所」最小方案，保证功能可用。
    /// </summary>
    public static class DungeonProfileStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private static readonly object VoiceDirGate = new();
        private static readonly Dictionary<string, string> VoiceDirectories = new(StringComparer.OrdinalIgnoreCase);

        public static string DataDirectory =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "Data", "DungeonMonitor");

        /// <summary>副本根目录：每个子文件夹是一个副本（文件夹里放 profile.json 和 voice\）。</summary>
        public static string DungeonsDirectory => Path.Combine(DataDirectory, "Dungeons");

        /// <summary>旧版平铺方案文件路径，只做兼容读取；新副本一律放 Dungeons 目录。</summary>
        public static string LegacyProfileFilePath => Path.Combine(DataDirectory, "dungeon_profiles.json");

        public static IReadOnlyList<DungeonProfile> LoadAll(ILogService? log = null)
        {
            var profiles = LoadFromDungeonFolders(log);
            if (profiles.Count > 0) return profiles;

            var legacy = LoadFromLegacyFile(log);
            if (legacy.Count > 0) return legacy;

            log?.LogWarning("[DUNGEON] 未找到副本方案，使用内置兜底方案");
            log?.LogDebug($"[DUNGEON] 副本方案目录：{DungeonsDirectory}");
            var fallback = BuildFallbackProfile();
            RememberVoiceDirectory(fallback.Id, Path.Combine(DataDirectory, "voice"));
            return new[] { fallback };
        }

        /// <summary>取某副本自己的语音素材目录（Dungeons\<副本名>\voice）；没登记过返回 null。</summary>
        public static string? GetVoiceDirectory(string? profileId)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return null;
            lock (VoiceDirGate)
            {
                return VoiceDirectories.TryGetValue(profileId, out var dir) ? dir : null;
            }
        }

        /// <summary>在副本自己的 voice 目录下按素材名查找音频文件（wav/mp3/m4a/wma）；找不到返回 null。</summary>
        public static string? FindVoiceClip(string? profileId, string? clipKey)
        {
            if (string.IsNullOrWhiteSpace(clipKey)) return null;
            string? dir = GetVoiceDirectory(profileId);
            if (string.IsNullOrWhiteSpace(dir)) return null;
            string key = Path.GetFileName(clipKey.Trim());
            foreach (string ext in new[] { ".wav", ".mp3", ".m4a", ".wma" })
            {
                string path = Path.Combine(dir, key + ext);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        /// <summary>按 Id 选择方案；找不到时回到第一个方案。</summary>
        public static DungeonProfile SelectOrDefault(IReadOnlyList<DungeonProfile> profiles, string? profileId)
        {
            if (profiles.Count == 0) return BuildFallbackProfile();
            if (!string.IsNullOrWhiteSpace(profileId))
            {
                foreach (var p in profiles)
                {
                    if (string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)) return p;
                }
            }
            return profiles[0];
        }

        private static List<DungeonProfile> LoadFromDungeonFolders(ILogService? log)
        {
            var result = new List<DungeonProfile>();
            try
            {
                if (!Directory.Exists(DungeonsDirectory)) return result;
                var dirs = Directory.GetDirectories(DungeonsDirectory);
                // 中文副本名按拼音排序，列表里更好找（不依赖文件系统枚举顺序）
                Array.Sort(dirs, StringComparer.Create(new CultureInfo("zh-CN"), false));
                foreach (var dir in dirs)
                {
                    string file = Path.Combine(dir, "profile.json");
                    if (!File.Exists(file)) continue;
                    try
                    {
                        var profile = JsonSerializer.Deserialize<DungeonProfile>(File.ReadAllText(file), JsonOptions);
                        if (profile == null) continue;
                        Normalize(profile, Path.GetFileName(dir));
                        RememberVoiceDirectory(profile.Id, Path.Combine(dir, "voice"));
                        result.Add(profile);
                    }
                    catch (Exception ex)
                    {
                        log?.LogWarning($"[DUNGEON] 读取副本方案 {file} 失败，已跳过：{ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                log?.LogWarning($"[DUNGEON] 扫描副本方案目录失败：{ex.Message}");
            }
            return result;
        }

        private static List<DungeonProfile> LoadFromLegacyFile(ILogService? log)
        {
            try
            {
                string path = LegacyProfileFilePath;
                if (!File.Exists(path)) return new List<DungeonProfile>();
                var file = JsonSerializer.Deserialize<DungeonProfileFile>(File.ReadAllText(path), JsonOptions);
                if (file?.Profiles is not { Count: > 0 }) return new List<DungeonProfile>();
                foreach (var profile in file.Profiles)
                {
                    Normalize(profile, null);
                    RememberVoiceDirectory(profile.Id, Path.Combine(DataDirectory, "voice"));
                }
                return file.Profiles;
            }
            catch (Exception ex)
            {
                log?.LogWarning($"[DUNGEON] 读取旧版副本方案文件失败：{ex.Message}");
                return new List<DungeonProfile>();
            }
        }

        private static void RememberVoiceDirectory(string profileId, string voiceDirectory)
        {
            if (string.IsNullOrWhiteSpace(profileId)) return;
            lock (VoiceDirGate)
            {
                VoiceDirectories[profileId] = voiceDirectory;
            }
        }

        private static void Normalize(DungeonProfile profile, string? folderName)
        {
            profile.Id ??= string.Empty;
            profile.DungeonName ??= string.Empty;
            profile.Name ??= string.Empty;
            profile.BossName ??= string.Empty;
            profile.Description ??= string.Empty;
            profile.Skills ??= new List<DungeonSkillRule>();
            profile.AlertBuffs ??= new List<DungeonAlertBuffRule>();
            profile.BossPhases ??= new List<DungeonBossPhaseRule>();
            foreach (var phase in profile.BossPhases)
            {
                if (phase == null) continue;
                phase.BossName ??= string.Empty;
                phase.SkillIds ??= new List<int>();
                phase.SkillIdPrefixes ??= new List<string>();
            }
            if (string.IsNullOrWhiteSpace(profile.DungeonName))
            {
                // 没写 DungeonName 时优先用副本文件夹名（Dungeons\<副本名>），再退到 Name 里 " · " 前面那段
                if (!string.IsNullOrWhiteSpace(folderName))
                {
                    profile.DungeonName = folderName;
                }
                else
                {
                    int split = profile.Name.IndexOf(" · ", StringComparison.Ordinal);
                    profile.DungeonName = split > 0 ? profile.Name[..split] : profile.Name;
                }
            }
            if (string.IsNullOrWhiteSpace(profile.GenericWarnClip)) profile.GenericWarnClip = "skill_generic";
            if (string.IsNullOrWhiteSpace(profile.TeamAlertClip)) profile.TeamAlertClip = "team_alert";
        }

        private static DungeonProfile BuildFallbackProfile()
        {
            return new DungeonProfile
            {
                Id = "qianhun_rest",
                DungeonName = "千魂归息之所",
                Name = "千魂归息之所 · 三阶段全技能（内置兜底）",
                BossName = "双生执仪者/荒魂幽影/祖灵审判",
                Description = "Dungeons 目录缺失时的内置最小方案。",
                BossPhases = new List<DungeonBossPhaseRule>
                {
                    new() { BossName = "双生执仪者", SkillIdPrefixes = new List<string> { "66004", "66005" } },
                    new() { BossName = "荒魂幽影", SkillIdPrefixes = new List<string> { "40500", "40511" } },
                    new() { BossName = "祖灵审判", SkillIdPrefixes = new List<string> { "17009" } }
                },
                Skills = new List<DungeonSkillRule>
                {
                    new() { SkillId = 6600406, Name = "震慑斩波", Severity = EnemySkillSeverity.Warning, TargetKind = "target", TargetHint = "当前T", Advice = "朝当前坦克方向发射刀波，坦克注意减伤", VoiceClip = "skill_6600406" },
                    new() { SkillId = 6600408, Name = "蛮血威压", Severity = EnemySkillSeverity.Deadly, TargetKind = "all", TargetHint = "全团 5 人", Advice = "全团持续掉血 19 秒，治疗/减伤注意", VoiceClip = "skill_6600408" },
                    new() { SkillId = 6600411, Name = "狂风", Severity = EnemySkillSeverity.Warning, TargetKind = "named", TargetHint = "点名治疗（排火）", Advice = "被点名的治疗远离人群排火", VoiceClip = "skill_6600411" }
                },
                AlertBuffs = new List<DungeonAlertBuffRule>
                {
                    new() { BuffId = 885031, Name = "蛮血威压", Severity = EnemySkillSeverity.Deadly },
                    new() { BuffId = 881408, Name = "震慑眩晕", Severity = EnemySkillSeverity.Warning }
                }
            };
        }
    }
}