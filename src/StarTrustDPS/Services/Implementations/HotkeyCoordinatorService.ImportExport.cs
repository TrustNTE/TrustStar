using System.IO;
using System.Text.Json;
using System.Windows.Input;
using StarTrustDPS.Models.Hotkey;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 快捷键导入 / 导出 / 重置。备份目录：程序目录\UserData\HotKeys\，
    /// 文件格式与 config.json 的 HotKeySettings 同构，导入采用整表替换语义。
    /// </summary>
    public sealed partial class HotkeyCoordinatorService
    {
        public const string HotKeysDirName = "HotKeys";

        public static string HotKeysDirectory => Path.Combine(AppContext.BaseDirectory, "UserData", HotKeysDirName);

        private static readonly JsonSerializerOptions BackupJsonOptions = new() { WriteIndented = true };

        /// <summary>默认导出路径：HotKeys0.json ~ HotKeys999.json 取第一个未占用编号。</summary>
        public string NextDefaultExportPath()
        {
            string dir = HotKeysDirectory;
            Directory.CreateDirectory(dir);
            for (int n = 0; n <= 999; n++)
            {
                string candidate = Path.Combine(dir, $"HotKeys{n}.json");
                if (!File.Exists(candidate)) return candidate;
            }
            return Path.Combine(dir, $"HotKeys_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        }

        public string ExportHotKeys(string? path = null)
        {
            path ??= NextDefaultExportPath();
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.WriteAllText(path, JsonSerializer.Serialize(Config.HotKeySettings, BackupJsonOptions));
            _log.LogInfo($"[快捷键] 已导出 {Config.HotKeySettings.Count} 条绑定 → {path}");
            return path;
        }

        /// <summary>从 JSON 导入：先清空现有全部绑定，再按文件逐条恢复；未知 ID 与非法键跳过。</summary>
        public (int applied, int skipped) ImportHotKeys(string path)
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, HotKeyConfigItem>>(File.ReadAllText(path))
                       ?? new Dictionary<string, HotKeyConfigItem>();
            var byId = GetAllFunctionItems(HotKeys).ToDictionary(m => m.ConfigPropertyName);
            int applied = 0, skipped = 0;

            _isInitializing = true;
            try
            {
                foreach (var model in GetAllFunctionItems(HotKeys))
                {
                    model.HotKey = HotKey.None;
                    model.HotKeyType = HotKeyTypeEnum.KeyboardMonitor;
                }
                Config.HotKeySettings.Clear();

                foreach (var (id, item) in data)
                {
                    if (item is null || !byId.TryGetValue(id, out var model))
                    {
                        skipped++;
                        continue;
                    }

                    var key = KeyInterop.KeyFromVirtualKey(item.Key);
                    if (key is Key.None or Key.System or Key.Tab or Key.ImeProcessed or Key.DeadCharProcessed)
                    {
                        skipped++;
                        continue;
                    }

                    var type = ParseHotKeyType(item.HotKeyType);
                    if (type == HotKeyTypeEnum.GlobalRegister && !model.AllowGlobal) type = HotKeyTypeEnum.KeyboardMonitor;
                    model.HotKeyType = type;
                    model.HotKey = new HotKey { Key = key, Modifiers = (ModifierKeys)item.Modifiers };
                    PersistOne(model);
                    applied++;
                }
            }
            finally
            {
                _isInitializing = false;
            }

            _configService.Save();
            ReRegisterAllGlobalHotKeys();
            _log.LogInfo($"[快捷键] 导入完成：应用 {applied} 条，跳过 {skipped} 条 ← {path}");
            RaiseHotKeysChanged();
            return (applied, skipped);
        }

        /// <summary>清空全部绑定并写回配置，返回清空的条数。</summary>
        public int ClearAllHotKeys()
        {
            int cleared = 0;
            _isInitializing = true;
            try
            {
                foreach (var model in GetAllFunctionItems(HotKeys))
                {
                    if (model.HotKey.IsEmpty && model.HotKeyType == HotKeyTypeEnum.KeyboardMonitor) continue;
                    if (!model.HotKey.IsEmpty) cleared++;
                    model.HotKey = HotKey.None;
                    model.HotKeyType = HotKeyTypeEnum.KeyboardMonitor;
                }
                Config.HotKeySettings.Clear();
            }
            finally
            {
                _isInitializing = false;
            }

            _configService.Save();
            ReRegisterAllGlobalHotKeys();
            _log.LogInfo($"[快捷键] 已清空全部绑定（{cleared} 条）");
            RaiseHotKeysChanged();
            return cleared;
        }
    }
}