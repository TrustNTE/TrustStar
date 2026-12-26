namespace StarTrustDPS.Models.Hotkey
{
    /// <summary>快捷键在 config.json 中的持久化条目，Key 为 Win32 虚拟键码。</summary>
    public sealed class HotKeyConfigItem
    {
        public string Id { get; set; } = string.Empty;
        public int Key { get; set; }
        public int Modifiers { get; set; }

        /// <summary>工作模式：GlobalRegister（全局模式）或 KeyboardMonitor（监听模式，默认）。</summary>
        public string HotKeyType { get; set; } = nameof(HotKeyTypeEnum.KeyboardMonitor);
    }
}