using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using TrustStar.Models;
using TrustStar.Models.BattleMonitor;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Implementations
{
    public sealed class CatalogService : ICatalogService
    {
        private static readonly string[] AvatarExtensions = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

        // 部分流派在客户端有独立 HUD 图标，其余流派沿用职业统一图标
        private static readonly Dictionary<string, string> SchoolIconOverrides = new(StringComparer.Ordinal)
        {
            ["协奏流"] = "profession_horizontal_08_Sprite.png",
            ["狂音流"] = "profession_horizontal_08_Sprite_1.png",
            ["愈合流"] = "profession_horizontal_hud04_Sprite.png",
            ["惩击流"] = "profession_horizontal_hud04_Sprite_1.png",
            ["惩戒流"] = "profession_horizontal_hud04_Sprite_1.png",
        };

        private readonly Dictionary<int, string> _skillNames = new();
        private readonly Dictionary<int, string> _buffNames = new();
        private readonly Dictionary<int, BuffInfoData> _buffInfo = new();
        private readonly List<BuffInfoData> _watchBuffs = new();
        private readonly Dictionary<int, WillBuffRule> _willBuffRules = new();
        private readonly List<WillBuffRule> _willBuffRuleList = new();
        private readonly Dictionary<int, CooldownBuffRule> _cooldownBuffRules = new();
        private readonly List<CooldownBuffRule> _cooldownBuffRuleList = new();
        private readonly List<KeyTriggerInfo> _keyTriggerList = new();
        private readonly Dictionary<int, string> _skillDescriptions = new();
        /// <summary>伤害事件经常上报技能效果 ID（如 120401、250101），这里映射回所属技能 ID 才能查到名字。</summary>
        private readonly Dictionary<int, int> _skillEffectToSkill = new();
        private readonly Dictionary<int, (string Name, string Icon)> _professions = new();
        private readonly Dictionary<string, string> _playerIdNames = new();
        private readonly Dictionary<int, SchoolStageInfo> _stages = new();
        private readonly Dictionary<int, string> _schoolNames = new();
        private readonly Dictionary<int, int> _schoolProfessions = new();
        private readonly Dictionary<int, int[]> _buffSchools = new();
        private readonly Dictionary<int, List<SchoolTalentInfo>> _schoolTalents = new();
        private readonly List<SeasonTalentInfo> _seasonTalents = new();
        private readonly Dictionary<int, SeasonTalentEntryInfo> _seasonEntries = new();
        private readonly List<SeasonMarkMonitorInfo> _seasonMarkMonitors = new();
        private readonly Dictionary<int, WillSkillInfo> _willSkills = new();
        private readonly Dictionary<int, string> _willIconPaths = new();
        private readonly Dictionary<int, TalentNodeInfo> _talentNodes = new();
        private readonly Dictionary<int, HeartTemplateInfo> _heartTemplates = new();
        private readonly Dictionary<int, string> _heartLines = new();
        private readonly Dictionary<string, string> _heartLineOverrides = new(StringComparer.Ordinal);
        private readonly Dictionary<int, string> _heartSeasons = new();
        private readonly string _dataDir;
        private readonly string _avatarDir;
        private readonly string _professionIconDir;
        private readonly string _talentIconDir;
        private readonly string _seasonTalentIconDir;

        public CatalogService(ILogService log)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _dataDir = Path.Combine(baseDir, "Assets", "Data");
            _avatarDir = Path.Combine(baseDir, "Assets", "Avatars");
            _professionIconDir = Path.Combine(baseDir, "Assets", "Profession");
            _talentIconDir = Path.Combine(baseDir, "Assets", "Icons", "Talent");
            _seasonTalentIconDir = Path.Combine(baseDir, "Assets", "Icons", "SeasonTalent");

            LoadSkills(log);
            LoadSkillEffects(log);
            LoadBuffNames(log);
            LoadBuffTable(log);
            LoadBuffWatchlist(log);
            LoadProfessions(log);
            LoadPlayerIdNames();
            LoadSchools(log);
            LoadSeasonTalents(log);
            LoadSeasonMarkMonitors(log);
            LoadCharacterLoadout(log);
            LoadBattleWillBuffRules(log);
            LoadBattleCooldownBuffRules(log);
            LoadKeyTriggerRules(log);

            log.LogDebug($"[CATALOG] 技能名 {_skillNames.Count} 条、技能效果关联 {_skillEffectToSkill.Count} 条、Buff名 {_buffNames.Count} 条、Buff全量 {_buffInfo.Count} 条、重点监控 {_watchBuffs.Count} 条、意志遮罩规则 {_willBuffRules.Count} 条、冷却监控规则 {_cooldownBuffRules.Count} 条、关键触发监控 {_keyTriggerList.Count} 条、职业 {_professions.Count} 个、玩家ID名 {_playerIdNames.Count} 条、流派 {_schoolNames.Count} 个、阶段 {_stages.Count} 个、天赋 Buff 归属 {_buffSchools.Count} 条、赛季刻痕 {_seasonTalents.Count} 个、赛季刻痕监控 {_seasonMarkMonitors.Count} 个、意志 {_willSkills.Count} 条、意志图标 {_willIconPaths.Count} 个、天赋节点 {_talentNodes.Count} 条、心相仪模板 {_heartTemplates.Count} 个");
        }

        public string GetSkillName(int skillId)
        {
            if (_skillNames.TryGetValue(skillId, out var name) && !string.IsNullOrWhiteSpace(name))
                return name;
            // 伤害事件的 OwnerId 既可能是技能ID，也可能是技能效果ID：效果表里关联回所属技能再查名字
            if (_skillEffectToSkill.TryGetValue(skillId, out int relatedSkillId) && relatedSkillId != skillId
                && _skillNames.TryGetValue(relatedSkillId, out var relatedName) && !string.IsNullOrWhiteSpace(relatedName))
                return relatedName;
            // 部分伤害事件（持续伤害、被动触发）上报的是 BuffID 而非技能ID，用 Buff 映射表兜底
            if (_buffNames.TryGetValue(skillId, out var buffName) && !string.IsNullOrWhiteSpace(buffName))
                return buffName + "（Buff）";
            return $"技能 {skillId}";
        }

        public string GetSkillDescription(int skillId)
            => _skillDescriptions.TryGetValue(skillId, out var d) ? d : string.Empty;

        public string? GetProfessionName(int professionId)
            => _professions.TryGetValue(professionId, out var p) && !string.IsNullOrWhiteSpace(p.Name) ? p.Name : null;

        public string? GetProfessionIcon(int professionId)
        {
            if (_professions.TryGetValue(professionId, out var p) && !string.IsNullOrWhiteSpace(p.Icon))
            {
                string baseName = p.Icon;
                int slash = baseName.LastIndexOf('/');
                if (slash >= 0) baseName = baseName[(slash + 1)..];
                string path = Path.Combine(_professionIconDir, baseName + "_Sprite.png");
                if (File.Exists(path)) return path;
            }

            // profession_horizontal_04 没有单独导出，森语者/灵魂乐手用其流派默认图标兜底
            string? fallbackName = professionId switch
            {
                5 => "profession_horizontal_hud04_Sprite.png",
                13 => "profession_horizontal_08_Sprite.png",
                _ => null
            };
            if (fallbackName != null)
            {
                string fallback = Path.Combine(_professionIconDir, fallbackName);
                if (File.Exists(fallback)) return fallback;
            }

            string defaultPath = Path.Combine(_professionIconDir, "profession_horizontal_01_Sprite.png");
            return File.Exists(defaultPath) ? defaultPath : null;
        }

        public string? GetSchoolIcon(int schoolId, int professionId)
        {
            if (_schoolNames.TryGetValue(schoolId, out var schoolName)
                && SchoolIconOverrides.TryGetValue(schoolName, out var fileName))
            {
                string path = Path.Combine(_professionIconDir, fileName);
                if (File.Exists(path)) return path;
            }
            return GetProfessionIcon(professionId);
        }

        public string? GetAvatarPath(string uid)
        {
            if (string.IsNullOrWhiteSpace(uid) || !Directory.Exists(_avatarDir)) return null;
            foreach (var ext in AvatarExtensions)
            {
                string path = Path.Combine(_avatarDir, uid + ext);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        public string? GetPlayerIdName(string id)
            => _playerIdNames.TryGetValue(id, out var name) ? name : null;

        public SchoolStageInfo? ResolveStage(int stageCfgId)
            => _stages.TryGetValue(stageCfgId, out var s) ? s : null;

        public IReadOnlyList<int> GetSchoolsByBuff(int buffId)
            => _buffSchools.TryGetValue(buffId, out var arr) ? arr : Array.Empty<int>();

        public string? GetSchoolName(int schoolId)
            => _schoolNames.TryGetValue(schoolId, out var n) ? n : null;

        public int GetSchoolProfessionId(int schoolId)
            => _schoolProfessions.TryGetValue(schoolId, out var id) ? id : 0;

        public IReadOnlyList<SchoolTalentInfo> GetSchoolTalents(int schoolId)
            => _schoolTalents.TryGetValue(schoolId, out var list) ? list : Array.Empty<SchoolTalentInfo>();

        public string? GetTalentIconPath(string iconFileName)
        {
            if (string.IsNullOrWhiteSpace(iconFileName)) return null;
            string path = Path.Combine(_talentIconDir, iconFileName);
            return File.Exists(path) ? path : null;
        }

        public BuffInfoData? GetBuffInfo(int buffId)
            => _buffInfo.TryGetValue(buffId, out var info) ? info : null;

        public IReadOnlyList<BuffInfoData> GetWatchBuffs() => _watchBuffs;

        public IReadOnlyList<WillBuffRule> GetWillBuffRules() => _willBuffRuleList;

        public WillBuffRule? GetWillBuffRule(int buffId)
            => _willBuffRules.TryGetValue(buffId, out var rule) ? rule : null;

        public IReadOnlyList<CooldownBuffRule> GetCooldownBuffRules() => _cooldownBuffRuleList;

        public CooldownBuffRule? GetCooldownBuffRule(int buffId)
            => _cooldownBuffRules.TryGetValue(buffId, out var rule) ? rule : null;

        public IReadOnlyList<KeyTriggerInfo> GetKeyTriggers() => _keyTriggerList;

        public int BuffTableCount => _buffInfo.Count;

        public IReadOnlyList<SeasonTalentInfo> GetSeasonTalents() => _seasonTalents;

        public SeasonTalentEntryInfo? GetSeasonTalentEntry(int entryId)
            => _seasonEntries.TryGetValue(entryId, out var entry) ? entry : null;

        public IReadOnlyList<SeasonMarkMonitorInfo> GetSeasonMarkMonitors() => _seasonMarkMonitors;

        public WillSkillInfo? GetWillSkill(int skillId)
            => _willSkills.TryGetValue(skillId, out var info) ? info : null;

        public string? GetWillIconPath(int skillId)
            => _willIconPaths.TryGetValue(skillId, out var path) ? path : null;

        public TalentNodeInfo? GetTalentNode(int nodeId)
            => _talentNodes.TryGetValue(nodeId, out var info) ? info : null;

        public HeartTemplateInfo? GetHeartTemplate(int templateId)
            => _heartTemplates.TryGetValue(templateId, out var info) ? info : null;

        public string? GetHeartLineName(int seasonId, int lineId)
        {
            if (_heartLineOverrides.TryGetValue($"{seasonId}:{lineId}", out var overrideName))
                return overrideName;
            return _heartLines.TryGetValue(lineId, out var name) ? name : null;
        }

        public string? GetSeasonName(int seasonId)
            => _heartSeasons.TryGetValue(seasonId, out var name) ? name : null;

        private void LoadBuffTable(ILogService log)
        {
            string path = Path.Combine(_dataDir, "buff_table.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少 Buff 全量表，相关 Buff 名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }

            try
            {
                using var reader = new StreamReader(path, System.Text.Encoding.UTF8);
                string? headerLine = reader.ReadLine();
                if (headerLine == null) return;
                var headers = SplitCsvLine(headerLine.TrimStart('\uFEFF'));
                int Col(string name) => Array.IndexOf(headers, name);

                int idCol = Col("BuffID");
                int tagsCol = Col("标签");
                int designCol = Col("设计名/注释");
                int displayCol = Col("显示名(中)");
                int descCol = Col("描述(中)");
                int iconCol = Col("图标");
                int durationCol = Col("持续时间(描述)");
                int cooldownCol = Col("冷却时间(描述)");
                if (idCol < 0) return;

                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string[] parts = SplitCsvLine(line);
                    if (parts.Length <= idCol || !int.TryParse(parts[idCol].Trim(), out int id)) continue;

                    string Get(int idx) => idx >= 0 && idx < parts.Length ? parts[idx].Trim() : string.Empty;
                    string display = Get(displayCol);
                    string design = Get(designCol);
                    string fallback = _buffNames.TryGetValue(id, out var mapped) ? mapped : string.Empty;
                    string name = FirstNonEmpty(display, design, fallback, $"Buff {id}");

                    _buffInfo[id] = new BuffInfoData
                    {
                        BuffId = id,
                        Name = name,
                        DesignName = design,
                        Description = Get(descCol),
                        Tags = Get(tagsCol),
                        Icon = Get(iconCol),
                        DurationText = Get(durationCol),
                        CooldownText = Get(cooldownCol),
                    };
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 buff_table.csv 失败：{ex.Message}");
            }
        }

        private void LoadBuffWatchlist(ILogService log)
        {
            string path = Path.Combine(_dataDir, "buff_watchlist.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少 Buff 重点清单，重点监控 Buff 无法识别");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }

            try
            {
                bool header = true;
                foreach (string line in File.ReadLines(path))
                {
                    if (header) { header = false; continue; }
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string[] parts = SplitCsvLine(line);
                    if (parts.Length < 5 || !int.TryParse(parts[1].Trim(), out int id)) continue;
                    string category = parts[2].Trim();
                    string owner = parts[3].Trim();
                    string note = parts[4].Trim();

                    _buffInfo.TryGetValue(id, out var info);
                    string name = FirstNonEmpty(info?.Name ?? string.Empty, note, owner, $"Buff {id}");
                    var merged = new BuffInfoData
                    {
                        BuffId = id,
                        Name = name,
                        DesignName = info?.DesignName ?? string.Empty,
                        Description = FirstNonEmpty(info?.Description ?? string.Empty, note),
                        Tags = info?.Tags ?? string.Empty,
                        Icon = info?.Icon ?? string.Empty,
                        DurationText = info?.DurationText ?? string.Empty,
                        CooldownText = info?.CooldownText ?? string.Empty,
                        IsWatch = true,
                        WatchCategory = category,
                        WatchOwner = owner,
                        WatchNote = note,
                    };
                    _buffInfo[id] = merged;
                    _watchBuffs.Add(merged);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 buff_watchlist.csv 失败：{ex.Message}");
            }
        }

        private void LoadBattleWillBuffRules(ILogService log)
        {
            string path = Path.Combine(_dataDir, "BattleMonitor", "will_buffs.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少战斗监控台意志遮罩规则表，意志遮罩只能依赖重点监控清单");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }

            try
            {
                string[]? headers = null;
                foreach (string line in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (headers == null)
                    {
                        headers = SplitCsvLine(line.TrimStart('\uFEFF'));
                        continue;
                    }
                    string[] parts = SplitCsvLine(line);
                    if (parts.Length < 2) continue;
                    int Col(string name)
                    {
                        string trimmed = name.Trim();
                        for (int i = 0; i < headers.Length; i++)
                            if (string.Equals(headers[i].Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) return i;
                        return -1;
                    }

                    int buffIdCol = Col("BuffID");
                    if (buffIdCol < 0 || buffIdCol >= parts.Length) continue;
                    if (!int.TryParse(parts[buffIdCol].Trim(), out int buffId) || buffId <= 0) continue;

                    string Get(string name)
                    {
                        int idx = Col(name);
                        return idx >= 0 && idx < parts.Length ? parts[idx].Trim() : string.Empty;
                    }
                    bool Flag(string name)
                    {
                        string value = Get(name);
                        return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
                    }
                    int.TryParse(Get("WillID"), out int willId);
                    double.TryParse(Get("DurationSeconds"), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double duration);

                    var rule = new WillBuffRule
                    {
                        BuffId = buffId,
                        WillId = willId,
                        WillName = Get("WillName"),
                        SkillName = Get("SkillName"),
                        BuffName = FirstNonEmpty(Get("BuffName"), Get("WillName"), $"Buff {buffId}"),
                        Role = FirstNonEmpty(Get("Role"), "自身增益"),
                        DurationSeconds = duration > 0 ? duration : 0,
                        AllyBenefit = Flag("AllyBenefit"),
                        IsDanger = Flag("IsDanger"),
                        AlertText = Get("AlertText"),
                        Note = Get("Note"),
                    };
                    _willBuffRules[buffId] = rule;
                    _willBuffRuleList.Add(rule);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 BattleMonitor/will_buffs.csv 失败：{ex.Message}");
            }
        }

        private void LoadBattleCooldownBuffRules(ILogService log)
        {
            string path = Path.Combine(_dataDir, "BattleMonitor", "cooldown_rules.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少战斗监控台冷却监控规则表，技能/天赋/赛季CD 无法分类");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }

            try
            {
                string[]? headers = null;
                foreach (string line in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (headers == null)
                    {
                        headers = SplitCsvLine(line.TrimStart('\uFEFF'));
                        continue;
                    }
                    string[] parts = SplitCsvLine(line);
                    int Col(string name)
                    {
                        string trimmed = name.Trim();
                        for (int i = 0; i < headers.Length; i++)
                            if (string.Equals(headers[i].Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) return i;
                        return -1;
                    }
                    string Get(string name)
                    {
                        int idx = Col(name);
                        return idx >= 0 && idx < parts.Length ? parts[idx].Trim() : string.Empty;
                    }

                    if (!int.TryParse(Get("BuffID"), out int buffId) || buffId <= 0) continue;
                    CooldownBuffCategory category = Get("Category") switch
                    {
                        "天赋" => CooldownBuffCategory.Talent,
                        "赛季" => CooldownBuffCategory.Season,
                        _ => CooldownBuffCategory.Skill,
                    };
                    string name = Get("Name");
                    string sourceName = Get("SourceName");
                    var rule = new CooldownBuffRule
                    {
                        BuffId = buffId,
                        Category = category,
                        Name = name,
                        SourceName = sourceName,
                        RawDesignName = Get("RawDesignName"),
                    };
                    _cooldownBuffRules[buffId] = rule;
                    _cooldownBuffRuleList.Add(rule);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 BattleMonitor/cooldown_rules.csv 失败：{ex.Message}");
            }
        }

        /// <summary>读取关键触发监控静态映射：BuffID → 名称 / 分类 / 表内时长；运行状态由抓包实时驱动。</summary>
        private void LoadKeyTriggerRules(ILogService log)
        {
            string path = Path.Combine(_dataDir, "BattleMonitor", "key_triggers.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少战斗监控台关键触发映射表，关键触发监控无法显示");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }

            try
            {
                string[]? headers = null;
                int sortOrder = 0;
                foreach (string line in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (headers == null)
                    {
                        headers = SplitCsvLine(line.TrimStart('\uFEFF'));
                        continue;
                    }
                    string[] parts = SplitCsvLine(line);
                    int Col(string name)
                    {
                        string trimmed = name.Trim();
                        for (int i = 0; i < headers.Length; i++)
                            if (string.Equals(headers[i].Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) return i;
                        return -1;
                    }
                    string Get(string name)
                    {
                        int idx = Col(name);
                        return idx >= 0 && idx < parts.Length ? parts[idx].Trim() : string.Empty;
                    }

                    if (!int.TryParse(Get("BuffId"), out int buffId) || buffId <= 0) continue;
                    double.TryParse(Get("DurationSeconds"), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double duration);
                    _keyTriggerList.Add(new KeyTriggerInfo
                    {
                        BuffId = buffId,
                        Name = Get("Name"),
                        Category = Get("Category"),
                        DurationSeconds = duration > 0 ? duration : 0,
                        Note = Get("Note"),
                        SortOrder = ++sortOrder,
                    });
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 BattleMonitor/key_triggers.csv 失败：{ex.Message}");
            }
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (string v in values)
                if (!string.IsNullOrWhiteSpace(v)) return v;
            return string.Empty;
        }

        private void LoadSkills(ILogService log)
        {
            // 先读旧版占位数据，再读完整解包表 skills.csv（后者覆盖前者）
            string path = Path.Combine(_dataDir, "skills.json");
            if (File.Exists(path))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (int.TryParse(prop.Name, out int id) && prop.Value.ValueKind == JsonValueKind.String)
                                _skillNames[id] = prop.Value.GetString() ?? string.Empty;
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.LogWarning($"[CATALOG] 读取 skills.json 失败：{ex.Message}");
                }
            }

            string csvPath = Path.Combine(_dataDir, "skills.csv");
            if (!File.Exists(csvPath))
            {
                log.LogWarning("[CATALOG] 缺少技能表，技能名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{csvPath}");
                return;
            }
            try
            {
                bool header = true;
                foreach (string line in File.ReadLines(csvPath))
                {
                    if (header) { header = false; continue; }
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string[] parts = SplitCsvLine(line);
                    if (parts.Length < 2 || !int.TryParse(parts[0], out int id)) continue;
                    // 客户端只有 1086 个技能有本地化技能名，其余用内名/动作名兜底，避免大量技能只显示 ID
                    string displayName = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                    if (string.IsNullOrWhiteSpace(displayName) && parts.Length > 2) displayName = parts[2].Trim();
                    if (!string.IsNullOrWhiteSpace(displayName)) _skillNames[id] = displayName;
                    if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3])) _skillDescriptions[id] = parts[3].Trim();
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 skills.csv 失败：{ex.Message}");
            }
        }

        private void LoadSkillEffects(ILogService log)
        {
            string path = Path.Combine(_dataDir, "skill_effects.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少技能效果关联表，技能效果无法关联");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }
            try
            {
                bool header = true;
                foreach (string line in File.ReadLines(path))
                {
                    if (header) { header = false; continue; }
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string[] parts = SplitCsvLine(line);
                    if (parts.Length < 2 || !int.TryParse(parts[0], out int effectId) || !int.TryParse(parts[1], out int skillId)) continue;
                    if (effectId > 0 && skillId > 0) _skillEffectToSkill[effectId] = skillId;
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 skill_effects.csv 失败：{ex.Message}");
            }
        }

        private void LoadBuffNames(ILogService log)
        {
            string path = Path.Combine(_dataDir, "buffs.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少 Buff 映射表，Buff 名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }
            try
            {
                bool header = true;
                foreach (string line in File.ReadLines(path))
                {
                    if (header) { header = false; continue; }
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    string[] parts = SplitCsvLine(line);
                    if (parts.Length < 2 || !int.TryParse(parts[0], out int id)) continue;
                    if (!string.IsNullOrWhiteSpace(parts[1])) _buffNames[id] = parts[1].Trim();
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 buffs.csv 失败：{ex.Message}");
            }
        }

        private void LoadProfessions(ILogService log)
        {
            string path = Path.Combine(_dataDir, "professions.json");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少职业映射表，职业名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!int.TryParse(prop.Name, out int id) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                    string name = prop.Value.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                    string icon = prop.Value.TryGetProperty("icon", out var i) ? i.GetString() ?? string.Empty : string.Empty;
                    _professions[id] = (name, icon);
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 professions.json 失败：{ex.Message}");
            }
        }

        private void LoadPlayerIdNames()
        {
            string path = Path.Combine(_dataDir, "玩家ID名字.csv");
            if (!File.Exists(path)) return;
            try
            {
                foreach (string line in File.ReadLines(path).Skip(1))
                {
                    string[] parts = line.Split(',');
                    if (parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[0]))
                        _playerIdNames[parts[0].Trim()] = parts[1].Trim();
                }
            }
            catch { }
        }

        private void LoadSchools(ILogService log)
        {
            string path = Path.Combine(_dataDir, "schools.json");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少流派表，流派名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;

                if (root.TryGetProperty("schools", out var schools) && schools.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in schools.EnumerateObject())
                    {
                        if (int.TryParse(prop.Name, out int id) && prop.Value.TryGetProperty("name", out var n))
                        {
                            _schoolNames[id] = n.GetString() ?? string.Empty;
                            if (prop.Value.TryGetProperty("professionId", out var pid) && pid.TryGetInt32(out int professionId))
                                _schoolProfessions[id] = professionId;
                        }
                    }
                }

                if (root.TryGetProperty("stages", out var stages) && stages.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in stages.EnumerateObject())
                    {
                        if (!int.TryParse(prop.Name, out int stageId)) continue;
                        var v = prop.Value;
                        _stages[stageId] = new SchoolStageInfo
                        {
                            SchoolId = v.TryGetProperty("schoolId", out var sid) ? sid.GetInt32() : 0,
                            Name = v.TryGetProperty("name", out var nm) ? nm.GetString() ?? string.Empty : string.Empty,
                            IsFirstStage = v.TryGetProperty("isFirstStage", out var f) && f.GetBoolean()
                        };
                    }
                }

                if (root.TryGetProperty("buffSchools", out var buffs) && buffs.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in buffs.EnumerateObject())
                    {
                        if (!int.TryParse(prop.Name, out int buffId) || prop.Value.ValueKind != JsonValueKind.Array) continue;
                        var ids = prop.Value.EnumerateArray().Select(x => x.GetInt32()).ToArray();
                        if (ids.Length > 0) _buffSchools[buffId] = ids;
                    }
                }

                if (root.TryGetProperty("schoolTalents", out var talents) && talents.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in talents.EnumerateObject())
                    {
                        if (!int.TryParse(prop.Name, out int schoolId) || prop.Value.ValueKind != JsonValueKind.Array) continue;
                        var list = new List<SchoolTalentInfo>();
                        foreach (var t in prop.Value.EnumerateArray())
                        {
                            string iconFile = t.TryGetProperty("icon", out var ic) ? ic.GetString() ?? string.Empty : string.Empty;
                            list.Add(new SchoolTalentInfo
                            {
                                TalentId = t.TryGetProperty("id", out var tid) ? tid.GetInt32() : 0,
                                Name = t.TryGetProperty("name", out var tn) ? tn.GetString() ?? string.Empty : string.Empty,
                                Description = t.TryGetProperty("desc", out var td) ? td.GetString() ?? string.Empty : string.Empty,
                                Effect = t.TryGetProperty("effect", out var te) ? te.GetString() ?? string.Empty : string.Empty,
                                TargetName = t.TryGetProperty("targetName", out var tt) ? tt.GetString() ?? string.Empty : string.Empty,
                                IconPath = GetTalentIconPath(iconFile),
                            });
                        }
                        _schoolTalents[schoolId] = list;
                    }
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 schools.json 失败：{ex.Message}");
            }
        }

        private void LoadSeasonTalents(ILogService log)
        {
            string path = Path.Combine(_dataDir, "SeasonTalent", "season_talents.json");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少赛季刻痕表，赛季因子监控数据无法显示");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (!doc.RootElement.TryGetProperty("factors", out var factors) || factors.ValueKind != JsonValueKind.Array)
                    return;

                var list = new List<SeasonTalentInfo>();
                foreach (var f in factors.EnumerateArray())
                {
                    string iconFile = f.TryGetProperty("icon", out var ic) ? ic.GetString() ?? string.Empty : string.Empty;
                    var entries = new List<SeasonTalentEntryInfo>();
                    if (f.TryGetProperty("entries", out var es) && es.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var e in es.EnumerateArray())
                        {
                            string entryIcon = e.TryGetProperty("icon", out var eic) ? eic.GetString() ?? string.Empty : string.Empty;
                            var entryInfo = new SeasonTalentEntryInfo
                            {
                                EntryId = e.TryGetProperty("id", out var eid) && eid.TryGetInt32(out int id) ? id : 0,
                                Name = e.TryGetProperty("name", out var en) ? en.GetString() ?? string.Empty : string.Empty,
                                Category = e.TryGetProperty("category", out var ec) ? ec.GetString() ?? string.Empty : string.Empty,
                                Description = e.TryGetProperty("description", out var ed) ? ed.GetString() ?? string.Empty : string.Empty,
                                IconPath = GetSeasonTalentIconPath(entryIcon),
                                BuffId = e.TryGetProperty("buffId", out var eb) && eb.TryGetInt32(out int buffId) ? buffId : 0,
                                Note = e.TryGetProperty("note", out var enote) ? enote.GetString() ?? string.Empty : string.Empty,
                            };
                            entries.Add(entryInfo);
                            if (entryInfo.EntryId > 0) _seasonEntries[entryInfo.EntryId] = entryInfo;
                        }
                    }

                    list.Add(new SeasonTalentInfo
                    {
                        CoreId = f.TryGetProperty("coreId", out var cid) && cid.TryGetInt32(out int coreId) ? coreId : 0,
                        Name = f.TryGetProperty("name", out var nm) ? nm.GetString() ?? string.Empty : string.Empty,
                        IconPath = GetSeasonTalentIconPath(iconFile),
                        CoreDescription = f.TryGetProperty("coreDescription", out var cd) ? cd.GetString() ?? string.Empty : string.Empty,
                        Entries = entries,
                    });
                }
                _seasonTalents.AddRange(list);
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 season_talents.json 失败：{ex.Message}");
            }
        }

        /// <summary>
        /// 读取赛季刻痕遮罩追踪映射：season_mark_monitors.csv（8 个刻痕的层数/触发/冷却分支与表内时长）。
        /// 名称与图标来自 season_talents.json，运行状态仍由实时抓包驱动。
        /// </summary>
        private void LoadSeasonMarkMonitors(ILogService log)
        {
            string path = Path.Combine(_dataDir, "SeasonTalent", "season_mark_monitors.csv");
            if (!File.Exists(path))
            {
                log.LogWarning("[CATALOG] 缺少赛季刻痕监控映射表 season_mark_monitors.csv，赛季刻痕遮罩无法显示");
                log.LogDebug($"[CATALOG] 缺失文件：{path}");
                return;
            }
            try
            {
                var tracksByCore = new Dictionary<int, List<SeasonMarkTrackInfo>>();
                var coreOrder = new List<int>();
                string[] lines = File.ReadAllLines(path);
                for (int i = 1; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0) continue;
                    string[] cols = SplitCsvLine(line);
                    if (cols.Length < 7) continue;
                    if (!int.TryParse(cols[0].Trim(), out int coreId) || coreId <= 0) continue;
                    if (!int.TryParse(cols[1].Trim(), out int buffId) || buffId <= 0) continue;
                    string label = cols[2].Trim();
                    if (label.Length == 0) continue;
                    if (!TryParseSeasonMarkTrackKind(cols[3].Trim(), out SeasonMarkTrackKind kind)) continue;
                    int.TryParse(cols[4].Trim(), out int maxStacks);
                    if (!double.TryParse(cols[5].Trim(), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out double duration) || duration < 0)
                        duration = 0;
                    int.TryParse(cols[6].Trim(), out int sortOrder);

                    if (!tracksByCore.TryGetValue(coreId, out var tracks))
                    {
                        tracks = new List<SeasonMarkTrackInfo>();
                        tracksByCore[coreId] = tracks;
                        coreOrder.Add(coreId);
                    }
                    tracks.Add(new SeasonMarkTrackInfo
                    {
                        BuffId = buffId,
                        Label = label,
                        Kind = kind,
                        MaxStacks = Math.Max(0, maxStacks),
                        DurationSeconds = duration,
                        SortOrder = sortOrder,
                    });
                }

                foreach (int coreId in coreOrder)
                {
                    SeasonTalentInfo? talent = _seasonTalents.FirstOrDefault(t => t.CoreId == coreId);
                    _seasonMarkMonitors.Add(new SeasonMarkMonitorInfo
                    {
                        CoreId = coreId,
                        Name = talent?.Name ?? $"刻痕 {coreId}",
                        IconPath = talent?.IconPath,
                        Tracks = tracksByCore[coreId].OrderBy(t => t.SortOrder).ToArray(),
                    });
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 season_mark_monitors.csv 失败：{ex.Message}");
            }
        }

        private static bool TryParseSeasonMarkTrackKind(string text, out SeasonMarkTrackKind kind)
        {
            switch (text)
            {
                case "Cooldown": kind = SeasonMarkTrackKind.Cooldown; return true;
                case "Stack": kind = SeasonMarkTrackKind.Stack; return true;
                case "Trigger": kind = SeasonMarkTrackKind.Trigger; return true;
                case "Presence": kind = SeasonMarkTrackKind.Presence; return true;
                default: kind = default; return false;
            }
        }

        /// <summary>
        /// 加载 0x15 角色配置抓包的名称映射：意志全量 wills.json、天赋节点 talent_nodes.json、
        /// 心相仪模板 heart_templates.json（均由解包表导出，随 Assets/Data 输出）。
        /// </summary>
        private void LoadCharacterLoadout(ILogService log)
        {
            string folder = Path.Combine(_dataDir, "CharacterLoadout");

            string willsPath = Path.Combine(folder, "wills.json");
            if (!File.Exists(willsPath))
            {
                log.LogWarning("[CATALOG] 缺少意志映射表，技能监控的意志名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{willsPath}");
            }
            else
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(willsPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (!int.TryParse(prop.Name, out int skillId) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                            var v = prop.Value;
                            _willSkills[skillId] = new WillSkillInfo
                            {
                                SkillId = skillId,
                                Name = ReadJsonString(v, "name"),
                                ShortSkillName = ReadJsonString(v, "shortSkillName"),
                                Type = ReadJsonString(v, "type"),
                                StarMax = ReadJsonInt(v, "starMax"),
                                Rarity = ReadJsonInt(v, "rarity"),
                                Season = ReadJsonInt(v, "season"),
                                CooldownSeconds = ReadJsonInt(v, "cooldown"),
                                ChargeCount = ReadJsonInt(v, "charge"),
                                Description = ReadJsonString(v, "desc"),
                            };
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.LogWarning($"[CATALOG] 读取 wills.json 失败：{ex.Message}");
                }
            }

            LoadWillIcons(folder, log);

            string talentPath = Path.Combine(folder, "talent_nodes.json");
            if (!File.Exists(talentPath))
            {
                log.LogWarning("[CATALOG] 缺少天赋节点映射表，技能监控的天赋名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{talentPath}");
            }
            else
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(talentPath));
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (!int.TryParse(prop.Name, out int nodeId) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                            var v = prop.Value;
                            string name = ReadJsonString(v, "name");
                            _talentNodes[nodeId] = new TalentNodeInfo
                            {
                                NodeId = nodeId,
                                Name = string.IsNullOrWhiteSpace(name) ? $"天赋 {nodeId}" : name,
                                Description = ReadJsonString(v, "desc"),
                            };
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.LogWarning($"[CATALOG] 读取 talent_nodes.json 失败：{ex.Message}");
                }
            }

            string heartPath = Path.Combine(folder, "heart_templates.json");
            if (!File.Exists(heartPath))
            {
                log.LogWarning("[CATALOG] 缺少心相仪模板映射表，巡游心相仪名称无法解析");
                log.LogDebug($"[CATALOG] 缺失文件：{heartPath}");
                return;
            }
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(heartPath));
                var root = doc.RootElement;
                if (root.TryGetProperty("lines", out var lines) && lines.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in lines.EnumerateObject())
                        if (int.TryParse(prop.Name, out int lineId) && prop.Value.ValueKind == JsonValueKind.String)
                            _heartLines[lineId] = prop.Value.GetString() ?? string.Empty;
                }
                if (root.TryGetProperty("lineOverrides", out var overrides) && overrides.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in overrides.EnumerateObject())
                        if (prop.Value.ValueKind == JsonValueKind.String)
                            _heartLineOverrides[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
                if (root.TryGetProperty("seasons", out var seasons) && seasons.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in seasons.EnumerateObject())
                        if (int.TryParse(prop.Name, out int seasonId) && prop.Value.ValueKind == JsonValueKind.String)
                            _heartSeasons[seasonId] = prop.Value.GetString() ?? string.Empty;
                }
                if (root.TryGetProperty("templates", out var templates) && templates.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in templates.EnumerateObject())
                    {
                        if (!int.TryParse(prop.Name, out int templateId) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                        var v = prop.Value;
                        _heartTemplates[templateId] = new HeartTemplateInfo
                        {
                            TemplateId = templateId,
                            Name = ReadJsonString(v, "name"),
                            SeasonId = ReadJsonInt(v, "season"),
                            LineId = ReadJsonInt(v, "line"),
                            CoreId = ReadJsonInt(v, "coreId"),
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                log.LogWarning($"[CATALOG] 读取 heart_templates.json 失败：{ex.Message}");
            }
        }

        /// <summary>加载意志图标映射（will_icons.json）：优先用战斗幻想道具图标，缺文件时回退技能预览图。</summary>
        private void LoadWillIcons(string folder, ILogService log)
        {
            string iconsPath = Path.Combine(folder, "will_icons.json");
            if (!File.Exists(iconsPath)) return;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(iconsPath));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!int.TryParse(prop.Name, out int skillId) || prop.Value.ValueKind != JsonValueKind.Object) continue;
                    string? path = ResolveWillIconFile(baseDir, ReadJsonString(prop.Value, "productIcon"))
                        ?? ResolveWillIconFile(baseDir, ReadJsonString(prop.Value, "skillPreview"));
                    if (path != null) _willIconPaths[skillId] = path;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                log.LogWarning($"[CATALOG] 读取 will_icons.json 失败：{ex.Message}");
            }
        }

        private static string? ResolveWillIconFile(string baseDir, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return null;
            string fullPath = Path.Combine(baseDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(fullPath) ? fullPath : null;
        }

        private static string ReadJsonString(JsonElement obj, string name)
            => obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;

        private static int ReadJsonInt(JsonElement obj, string name)
            => obj.TryGetProperty(name, out var value) && value.TryGetInt32(out int result) ? result : 0;

        private string? GetSeasonTalentIconPath(string iconFileName)
        {
            if (string.IsNullOrWhiteSpace(iconFileName)) return null;
            string path = Path.Combine(_seasonTalentIconDir, iconFileName);
            return File.Exists(path) ? path : null;
        }

        private static string[] SplitCsvLine(string line)
        {
            var result = new List<string>();
            var current = new System.Text.StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                    else inQuotes = !inQuotes;
                }
                else if (c == ',' && !inQuotes) { result.Add(current.ToString()); current.Clear(); }
                else current.Append(c);
            }
            result.Add(current.ToString());
            return result.ToArray();
        }
    }
}