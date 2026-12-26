namespace StarTrustDPS.Models.Hotkey
{
    /// <summary>快捷键工作模式：全局模式（RegisterHotKey 拦截）或监听模式（键盘钩子旁听）。</summary>
    public enum HotKeyTypeEnum
    {
        None,
        GlobalRegister,
        KeyboardMonitor
    }

    public static class HotKeyTypeExtensions
    {
        public static string ToDisplayName(this HotKeyTypeEnum type) => type switch
        {
            HotKeyTypeEnum.GlobalRegister => "全局模式",
            HotKeyTypeEnum.KeyboardMonitor => "监听模式",
            _ => "未设置"
        };
    }
}