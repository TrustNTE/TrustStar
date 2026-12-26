using System;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace StarTrustDPS.Models.Hotkey
{
    /// <summary>
    /// 快捷键树节点：目录节点只用于分组展示，功能节点持有绑定、工作模式与触发动作。
    /// UI 直接绑定同一棵树，改键或切换模式时由协调器订阅 PropertyChanged 完成落盘、注册与分发。
    /// </summary>
    public sealed partial class HotKeySettingModel : ObservableObject
    {
        /// <summary>功能名称（目录节点为分组名）。</summary>
        public string FunctionName { get; init; } = string.Empty;

        /// <summary>配置字典中的稳定 ID，也是导入/导出与跨版本保持绑定的依据。</summary>
        public string ConfigPropertyName { get; init; } = string.Empty;

        public bool IsDirectory { get; init; }

        public bool IsFunction => !IsDirectory;

        /// <summary>是否允许使用全局模式（占用系统热键）。</summary>
        public bool AllowGlobal { get; init; } = true;

        /// <summary>树层级（根为 0），UI 据此换算左侧缩进。</summary>
        public int Level { get; set; }

        public ObservableCollection<HotKeySettingModel> Children { get; } = new();

        [ObservableProperty] private HotKey _hotKey = HotKey.None;
        [ObservableProperty] private HotKeyTypeEnum _hotKeyType = HotKeyTypeEnum.KeyboardMonitor;

        partial void OnHotKeyTypeChanged(HotKeyTypeEnum value)
        {
            OnPropertyChanged(nameof(HotKeyTypeName));
        }

        public string HotKeyTypeName => IsDirectory ? string.Empty : HotKeyType.ToDisplayName();

        public string TypeToolTip => !AllowGlobal
            ? "该功能仅支持监听模式"
            : "点击切换工作模式：监听模式 ⇄ 全局模式";

        /// <summary>按下绑定键时执行的动作。</summary>
        public Action? OnKeyDownAction { get; set; }

        public string DisplayName => FunctionName;

        public HotKeySettingModel(string functionName)
        {
            FunctionName = functionName;
            IsDirectory = true;
        }

        public HotKeySettingModel(string functionName, string configPropertyName, Action? onKeyDown = null)
        {
            FunctionName = functionName;
            ConfigPropertyName = configPropertyName;
            IsDirectory = false;
            OnKeyDownAction = onKeyDown;
        }
    }
}