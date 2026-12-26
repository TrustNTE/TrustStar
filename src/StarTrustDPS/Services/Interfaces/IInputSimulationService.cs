using StarTrustDPS.Models.Input;

namespace StarTrustDPS.Services.Interfaces
{
    public interface IInputSimulationService
    {
        /// <summary>当前选中的键鼠驱动方式，运行中切换后立即生效。</summary>
        InputDriveType CurrentDrive { get; }

        /// <summary>只有物理键鼠需要游戏窗口处于前台；通用键鼠和后台键鼠可后台执行。</summary>
        bool RequiresForeground { get; }

        /// <summary>物理键盘按键（系统级 SendInput，供依赖真实前台输入的旧流程使用）。</summary>
        void PressKey(ushort virtualKey);

        /// <summary>按当前选择的键鼠驱动向目标窗口发送一次按键。</summary>
        void PressKey(IntPtr hwnd, ushort virtualKey);

        /// <summary>屏幕绝对坐标物理点击（供 WeGame / 登录界面等非游戏窗口流程使用）。</summary>
        void ClickScreen(int screenX, int screenY);

        /// <summary>按当前选择的键鼠驱动点击目标窗口客户区内的指定像素坐标。</summary>
        void ClickWindow(IntPtr hwnd, int clientX, int clientY);
    }
}