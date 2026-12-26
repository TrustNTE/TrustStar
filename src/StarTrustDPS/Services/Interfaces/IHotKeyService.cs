using StarTrustDPS.Models.Hotkey;

namespace StarTrustDPS.Services.Interfaces
{
    /// <summary>快捷键消息通道：键盘钩子旁听（监听模式）+ RegisterHotKey 系统热键（全局模式）。</summary>
    public interface IHotKeyService : IDisposable
    {
        void StartListening();
        void StopListening();

        /// <summary>监听到一次按键按下（长按产生的自动重复已去重）。</summary>
        event Action<HotKey>? OnKeyPressed;

        /// <summary>注册一个全局模式系统热键；失败（被其他程序占用/无效）返回 false。</summary>
        bool RegisterHotKey(string id, HotKey hotKey, Action action);

        /// <summary>注销指定 ID 的全局模式系统热键；未注册时忽略。</summary>
        void UnregisterHotKey(string id);
    }
}