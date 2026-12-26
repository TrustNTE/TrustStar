using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StarTrustDPS.Models.Hotkey;
using StarTrustDPS.Services.Implementations;
using StarTrustDPS.Services.Interfaces;

namespace StarTrustDPS.ViewModels.Hotkey
{
    /// <summary>
    /// 快捷键设置页 VM：树、监听、全局模式注册、落盘与分发由 HotkeyCoordinatorService 持有，
    /// 这里只负责界面命令（导入 / 导出 / 重置 / 切换模式 / 打开说明文档）。
    /// </summary>
    public sealed partial class HotKeySettingsPageViewModel : ObservableObject
    {
        private const string DocFileName = "hotkey-guide.md";

        private readonly HotkeyCoordinatorService _coordinator;
        private readonly IDialogService _dialog;
        private readonly IFileDialogService _fileDialog;
        private readonly IWindowService _windows;

        public ObservableCollection<HotKeySettingModel> HotKeys => _coordinator.HotKeys;

        public bool HasAnyGlobalHotKey => _coordinator.HasAnyGlobalHotKeys();
        public string ToggleAllTypeText => HasAnyGlobalHotKey ? "一键监听" : "一键全局";
        public string ToggleAllTypeToolTip => HasAnyGlobalHotKey
            ? "当前存在全局模式快捷键，点击将全部切换为监听模式（旁听不拦截）"
            : "当前全部为监听模式，点击将全部切换为全局模式（系统热键拦截）";

        public HotKeySettingsPageViewModel(
            HotkeyCoordinatorService coordinator,
            IDialogService dialog,
            IFileDialogService fileDialog,
            IWindowService windows)
        {
            _coordinator = coordinator;
            _dialog = dialog;
            _fileDialog = fileDialog;
            _windows = windows;
            _coordinator.HotKeysChanged += OnHotKeysChanged;
        }

        private void OnHotKeysChanged()
        {
            OnPropertyChanged(nameof(HasAnyGlobalHotKey));
            OnPropertyChanged(nameof(ToggleAllTypeText));
            OnPropertyChanged(nameof(ToggleAllTypeToolTip));
        }

        [RelayCommand]
        private void ToggleAllHotKeyType()
        {
            var target = _coordinator.HasAnyGlobalHotKeys()
                ? HotKeyTypeEnum.KeyboardMonitor
                : HotKeyTypeEnum.GlobalRegister;
            _coordinator.SetAllHotKeyTypes(target);
            OnHotKeysChanged();
        }

        [RelayCommand]
        private void SwitchHotKeyType(HotKeySettingModel? model)
        {
            if (model == null || model.IsDirectory || !model.AllowGlobal) return;
            model.HotKeyType = model.HotKeyType == HotKeyTypeEnum.GlobalRegister
                ? HotKeyTypeEnum.KeyboardMonitor
                : HotKeyTypeEnum.GlobalRegister;
        }

        [RelayCommand]
        private void ExportHotKeys()
        {
            try
            {
                string defaultPath = _coordinator.NextDefaultExportPath();
                string? chosen = _fileDialog.PickSaveFile(
                    "快捷键备份 (*.json)|*.json",
                    Path.GetFileName(defaultPath),
                    Path.GetDirectoryName(defaultPath),
                    "导出快捷键");
                if (string.IsNullOrEmpty(chosen)) return;

                _coordinator.ExportHotKeys(chosen);
                _dialog.ShowInfo("导出快捷键", $"已导出到：\n{chosen}");
            }
            catch (Exception ex)
            {
                _dialog.ShowError("导出快捷键", $"导出失败：{ex.Message}");
            }
        }

        [RelayCommand]
        private void ImportHotKeys()
        {
            try
            {
                Directory.CreateDirectory(HotkeyCoordinatorService.HotKeysDirectory);
                string? chosen = _fileDialog.PickOpenFile(
                    "快捷键备份 (*.json)|*.json",
                    "导入快捷键",
                    HotkeyCoordinatorService.HotKeysDirectory);
                if (string.IsNullOrEmpty(chosen)) return;

                bool ok = _dialog.Confirm("导入快捷键",
                    "导入将替换当前全部快捷键绑定与工作模式，是否继续？\n（建议先导出备份当前配置）");
                if (!ok) return;

                var (applied, skipped) = _coordinator.ImportHotKeys(chosen);
                _dialog.ShowInfo("导入快捷键",
                    $"导入完成：应用 {applied} 条" + (skipped > 0 ? $"，跳过 {skipped} 条（详见日志）" : ""));
            }
            catch (Exception ex)
            {
                _dialog.ShowError("导入快捷键", $"导入失败：{ex.Message}\n（所选文件可能不是快捷键备份）");
            }
        }

        [RelayCommand]
        private void ResetHotKeys()
        {
            try
            {
                bool ok = _dialog.Confirm("重置快捷键",
                    "确定清空全部快捷键绑定？\n此操作不可撤销，建议先导出备份。");
                if (!ok) return;

                int cleared = _coordinator.ClearAllHotKeys();
                _dialog.ShowInfo("重置快捷键", $"已清空 {cleared} 条绑定");
            }
            catch (Exception ex)
            {
                _dialog.ShowError("重置快捷键", $"重置失败：{ex.Message}");
            }
        }

        [RelayCommand]
        private void OpenHotkeyDoc()
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Docs", DocFileName);
                string content = File.Exists(path)
                    ? File.ReadAllText(path)
                    : "快捷键使用说明文档缺失，请检查 Assets\\Docs\\hotkey-guide.md。";
                _windows.ShowDocViewerDialog("快捷键使用指南", content);
            }
            catch (Exception ex)
            {
                _dialog.ShowError("打开文档", $"打开文档失败：{ex.Message}");
            }
        }
    }
}