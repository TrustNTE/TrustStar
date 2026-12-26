namespace StarTrustDPS.Models.Hotkey
{
    /// <summary>游戏内快捷键提示遮罩的一行：功能名 + 快捷键文本。</summary>
    public sealed record HotkeyHintEntry(string Name, string Key);
}