using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using TrustStar.Models;
using TrustStar.Models.Hotkey;
using TrustStar.Services.Interfaces;
using TrustStar.ViewModels;
using TrustStar.ViewModels.DungeonMonitor;
using TrustStar.Views.Pages;

namespace TrustStar.Services.Implementations
{
    /// <summary>
    /// 快捷键统筹：维护功能树、恢复/保存绑定与工作模式、分发按键并管理全局模式注册。
    /// 监听模式只旁听不拦截；全局模式通过 RegisterHotKey 截获按键，录入时临时注销。
    /// </summary>
    public sealed partial class HotkeyCoordinatorService : IDisposable
    {
        private readonly IHotKeyService _hotKeyService;
        private readonly IConfigService _configService;
        private readonly IWindowService _windows;
        private readonly ILogService _log;
        // 动作涉及多个页面 VM，按需解析避免启动时构造出整棵页面依赖图。
        private readonly IServiceProvider _services;
        private bool _isInitializing = true;
        private bool _disposed;

        /// <summary>快捷键配置树，供设置页直接展示与改键。</summary>
        public ObservableCollection<HotKeySettingModel> HotKeys { get; } = new();

        /// <summary>任意快捷键绑定发生增删改（改键 / 导入 / 清空）后触发，供快捷键遮罩提示刷新。</summary>
        public event Action? HotKeysChanged;

        private AppConfig Config => _configService.Current;

        public HotkeyCoordinatorService(
            IHotKeyService hotKeyService,
            IConfigService configService,
            IWindowService windows,
            ILogService log,
            IServiceProvider services)
        {
            _hotKeyService = hotKeyService;
            _configService = configService;
            _windows = windows;
            _log = log;
            _services = services;

            if (Config.HotKeySettings == null) Config.HotKeySettings = new();

            BuildTree();
            foreach (var model in GetAllFunctionItems(HotKeys))
                RestoreOne(model);
            AssignLevels(HotKeys, 0);
            SubscribeModels();
            _isInitializing = false;

            _hotKeyService.OnKeyPressed += OnGlobalKeyPressed;
            HotKeyCaptureGate.Started += OnCaptureStarted;
            HotKeyCaptureGate.Ended += OnCaptureEnded;
            _hotKeyService.StartListening();
            ReRegisterAllGlobalHotKeys();

            int bound = 0, global = 0, monitor = 0;
            foreach (var model in GetAllFunctionItems(HotKeys))
            {
                if (model.HotKey.IsEmpty) continue;
                bound++;
                if (model.HotKeyType == HotKeyTypeEnum.GlobalRegister) global++;
                else if (model.HotKeyType == HotKeyTypeEnum.KeyboardMonitor) monitor++;
            }
            _log.LogInfo($"[快捷键] 全局键盘监听已启动；快捷键 {bound} 条（全局模式 {global} 条，监听模式 {monitor} 条）");
        }

        private void SubscribeModels()
        {
            foreach (var model in GetAllFunctionItems(HotKeys))
            {
                model.PropertyChanged += OnModelPropertyChanged;
            }
        }

        private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_isInitializing) return;
            if (sender is not HotKeySettingModel model) return;

            if (e.PropertyName == nameof(HotKeySettingModel.HotKeyType))
            {
                if (model.HotKeyType == HotKeyTypeEnum.GlobalRegister && !model.AllowGlobal)
                {
                    model.HotKeyType = HotKeyTypeEnum.KeyboardMonitor;
                    return;
                }
                PersistOne(model);
                _configService.Save();
                RegisterModel(model);
                _log.LogInfo($"[快捷键] {model.FunctionName} 已切换为「{model.HotKeyType.ToDisplayName()}」");
                RaiseHotKeysChanged();
                return;
            }

            if (e.PropertyName != nameof(HotKeySettingModel.HotKey)) return;

            PersistOne(model);
            _configService.Save();
            RegisterModel(model);
            _log.LogInfo(model.HotKey.IsEmpty
                ? $"[快捷键] {model.FunctionName} 已清空绑定"
                : $"[快捷键] {model.FunctionName} → {model.HotKey}");
            RaiseHotKeysChanged();
        }

        private void RaiseHotKeysChanged()
        {
            try { HotKeysChanged?.Invoke(); }
            catch (Exception ex) { _log.LogDebug($"[快捷键] HotKeysChanged 处理异常：{ex.Message}"); }
        }

        private static HotKeyTypeEnum ParseHotKeyType(string? value)
        {
            if (Enum.TryParse<HotKeyTypeEnum>(value, true, out var type) && Enum.IsDefined(type))
                return type == HotKeyTypeEnum.GlobalRegister ? HotKeyTypeEnum.GlobalRegister : HotKeyTypeEnum.KeyboardMonitor;
            return HotKeyTypeEnum.KeyboardMonitor;
        }

        private void RestoreOne(HotKeySettingModel model)
        {
            if (!Config.HotKeySettings.TryGetValue(model.ConfigPropertyName, out var item))
                return;
            if (item is null || item.Key == 0)
            {
                Config.HotKeySettings.Remove(model.ConfigPropertyName);
                return;
            }

            var key = KeyInterop.KeyFromVirtualKey(item.Key);
            // 历史脏数据（修饰键单按、IME 中间态等）不恢复，并从配置中剔除。
            if (key is Key.None or Key.System or Key.Tab or Key.ImeProcessed or Key.DeadCharProcessed)
            {
                Config.HotKeySettings.Remove(model.ConfigPropertyName);
                return;
            }

            HotKeyTypeEnum type = ParseHotKeyType(item.HotKeyType);
            if (type == HotKeyTypeEnum.GlobalRegister && !model.AllowGlobal) type = HotKeyTypeEnum.KeyboardMonitor;
            model.HotKeyType = type;
            model.HotKey = new HotKey { Key = key, Modifiers = (ModifierKeys)item.Modifiers };
        }

        private void OnGlobalKeyPressed(HotKey pressed)
        {
            if (HotKeyCaptureGate.IsCapturing) return;

            foreach (var model in GetAllFunctionItems(HotKeys))
            {
                if (model.HotKey.IsEmpty) continue;
                // 全局模式由系统热键接管，这里只负责监听模式，避免同一个键被重复触发。
                if (model.HotKeyType != HotKeyTypeEnum.KeyboardMonitor) continue;
                if (model.HotKey.Key != pressed.Key || model.HotKey.Modifiers != pressed.Modifiers) continue;

                DispatchModelAction(model);
                break;
            }
        }

        private void DispatchModelAction(HotKeySettingModel model)
        {
            RunOnUi(() =>
            {
                if (_disposed || HotKeyCaptureGate.IsCapturing) return;
                try
                {
                    model.OnKeyDownAction?.Invoke();
                }
                catch (Exception ex)
                {
                    _log.LogError($"[快捷键] 执行「{model.FunctionName}」失败：{ex.Message}");
                }
            });
        }

        private void RegisterModel(HotKeySettingModel model)
        {
            _hotKeyService.UnregisterHotKey(model.ConfigPropertyName);
            if (model.IsDirectory || model.HotKey.IsEmpty || model.HotKeyType != HotKeyTypeEnum.GlobalRegister) return;

            bool ok = _hotKeyService.RegisterHotKey(
                model.ConfigPropertyName,
                model.HotKey,
                () => DispatchModelAction(model));
            if (!ok)
            {
                _log.LogWarning($"[快捷键] 全局模式注册失败（按键可能已被其他程序占用）：{model.FunctionName} {model.HotKey}");
            }
        }

        private void ReRegisterAllGlobalHotKeys()
        {
            foreach (var model in GetAllFunctionItems(HotKeys))
                RegisterModel(model);
        }

        private void OnCaptureStarted()
        {
            RunOnUi(() =>
            {
                if (_disposed) return;
                foreach (var model in GetAllFunctionItems(HotKeys))
                    _hotKeyService.UnregisterHotKey(model.ConfigPropertyName);
            });
        }

        private void OnCaptureEnded()
        {
            RunOnUi(() =>
            {
                if (_disposed || HotKeyCaptureGate.IsCapturing) return;
                ReRegisterAllGlobalHotKeys();
            });
        }

        /// <summary>当前是否存在任意全局模式快捷键，用于顶部「一键全局 / 一键监听」按钮切换文案。</summary>
        public bool HasAnyGlobalHotKeys()
        {
            foreach (var model in GetAllFunctionItems(HotKeys))
            {
                if (model.HotKeyType == HotKeyTypeEnum.GlobalRegister) return true;
            }
            return false;
        }

        /// <summary>把全部功能批量切换到指定模式，写回配置并重建全局热键注册。</summary>
        public void SetAllHotKeyTypes(HotKeyTypeEnum targetType)
        {
            if (HotKeyCaptureGate.IsCapturing) return;

            int changed = 0;
            _isInitializing = true;
            try
            {
                foreach (var model in GetAllFunctionItems(HotKeys))
                {
                    if (model.HotKeyType == targetType) continue;
                    if (targetType == HotKeyTypeEnum.GlobalRegister && !model.AllowGlobal) continue;
                    model.HotKeyType = targetType;
                    changed++;
                }
                foreach (var model in GetAllFunctionItems(HotKeys))
                    PersistOne(model);
            }
            finally
            {
                _isInitializing = false;
            }

            _configService.Save();
            ReRegisterAllGlobalHotKeys();
            _log.LogInfo($"[快捷键] 全部快捷键已切换为「{targetType.ToDisplayName()}」（变更 {changed} 条）");
            RaiseHotKeysChanged();
        }

        private static void RunOnUi(Action action)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) action();
            else dispatcher.BeginInvoke(action);
        }

        private static void AssignLevels(IEnumerable<HotKeySettingModel> nodes, int level)
        {
            foreach (var node in nodes)
            {
                node.Level = level;
                AssignLevels(node.Children, level + 1);
            }
        }

        public static List<HotKeySettingModel> GetAllFunctionItems(IEnumerable<HotKeySettingModel> nodes)
        {
            var list = new List<HotKeySettingModel>();
            Walk(nodes, list);
            return list;
        }

        private static void Walk(IEnumerable<HotKeySettingModel> nodes, List<HotKeySettingModel> list)
        {
            foreach (var node in nodes)
            {
                if (!node.IsDirectory) list.Add(node);
                else Walk(node.Children, list);
            }
        }

        /// <summary>
        /// 供游戏内快捷键提示遮罩使用：只收集已绑定的功能；
        /// 根目录下的功能只显示功能名，更深层的功能前面带上直接父级名。
        /// </summary>
        public static List<HotkeyHintEntry> BuildHintEntries(IEnumerable<HotKeySettingModel> roots)
        {
            var list = new List<HotkeyHintEntry>();
            WalkForHint(roots, null, isRootLevel: true, list);
            return list;
        }

        private static void WalkForHint(IEnumerable<HotKeySettingModel> nodes, string? parentName, bool isRootLevel, List<HotkeyHintEntry> result)
        {
            foreach (var node in nodes)
            {
                if (node.IsDirectory)
                {
                    WalkForHint(node.Children, isRootLevel ? null : node.FunctionName, isRootLevel: false, result);
                    continue;
                }

                if (node.HotKey.IsEmpty) continue;
                string name = string.IsNullOrEmpty(parentName)
                    ? node.FunctionName
                    : $"{parentName} · {node.FunctionName}";
                result.Add(new HotkeyHintEntry(name, node.HotKey.ToString()));
            }
        }

        private void PersistOne(HotKeySettingModel model)
        {
            if (model.HotKey.IsEmpty)
            {
                Config.HotKeySettings.Remove(model.ConfigPropertyName);
                return;
            }

            Config.HotKeySettings[model.ConfigPropertyName] = new HotKeyConfigItem
            {
                Id = model.ConfigPropertyName,
                Key = KeyInterop.VirtualKeyFromKey(model.HotKey.Key),
                Modifiers = (int)model.HotKey.Modifiers,
                HotKeyType = model.HotKeyType == HotKeyTypeEnum.GlobalRegister
                    ? nameof(HotKeyTypeEnum.GlobalRegister)
                    : nameof(HotKeyTypeEnum.KeyboardMonitor)
            };
        }

        private T LazyGet<T>() where T : class => _services.GetRequiredService<T>();

        /// <summary>返回指定功能项当前绑定的虚拟键码集合（供录制时过滤热键自身）。</summary>
        public IReadOnlyCollection<int> GetBoundKeyCodes(params string[] ids)
        {
            var idSet = new HashSet<string>(ids);
            var result = new HashSet<int>();
            foreach (var model in GetAllFunctionItems(HotKeys))
            {
                if (model.HotKey.IsEmpty || !idSet.Contains(model.ConfigPropertyName)) continue;
                if (model.HotKey.Key != Key.None) result.Add(KeyInterop.VirtualKeyFromKey(model.HotKey.Key));
            }
            return result;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _hotKeyService.OnKeyPressed -= OnGlobalKeyPressed;
            HotKeyCaptureGate.Started -= OnCaptureStarted;
            HotKeyCaptureGate.Ended -= OnCaptureEnded;
            foreach (var model in GetAllFunctionItems(HotKeys))
            {
                _hotKeyService.UnregisterHotKey(model.ConfigPropertyName);
                model.PropertyChanged -= OnModelPropertyChanged;
            }
            _hotKeyService.StopListening();
        }
    }
}