using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using TrustStar.Models;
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
        private readonly string _dataDir;
        private readonly string _avatarDir;
        private readonly string _professionIconDir;
        private readonly string _talentIconDir;

        public CatalogService(ILogService log)
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            _dataDir = Path.Combine(baseDir, "Assets", "Data");
            _avatarDir = Path.Combine(baseDir, "Assets", "Avatars");
            _professionIconDir = Path.Combine(baseDir, "Assets", "Profession");
            _talentIconDir = Path.Combine(baseDir, "Assets", "Icons", "Talent");

            LoadSkills(log);
            LoadSkillEffects(log);
            LoadBuffNames(log);
            LoadBuffTable(log);
            LoadBuffWatchlist(log);
            LoadProfessions(log);
            LoadPlayerIdNames();
            LoadSchools(log);

            log.LogDebug($"[CATALOG] 技能名 {_skillNames.Count} 条、技能效果关联 {_skillEffectToSkill.Count} 条、Buff名 {_buffNames.Count} 条、Buff全量 {_buffInfo.Count} 条、重点监控 {_watchBuffs.Count} 条、职业 {_professions.Count} 个、玩家ID名 {_playerIdNames.Count} 条、流派 {_schoolNames.Count} 个、阶段 {_stages.Count} 个、天赋 Buff 归属 {_buffSchools.Count} 条");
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

        public int BuffTableCount => _buffInfo.Count;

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