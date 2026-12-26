using System;
using System.Runtime.InteropServices;

namespace StarTrustDPS.Helpers.Input
{
    /// <summary>把虚拟键码转换为包含扫描码的窗口消息 lParam，保证只吃窗口消息的引擎也能识别按键。</summary>
    public static class QwertyKeyMapper
    {
        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint uCode, uint uMapType);

        private const uint MAPVK_VK_TO_VSC = 0;

        public static uint GetScanCode(int virtualKey) => MapVirtualKey((uint)virtualKey, MAPVK_VK_TO_VSC);

        public static IntPtr BuildKeyLParam(int virtualKey, bool isKeyUp)
        {
            uint scanCode = GetScanCode(virtualKey);
            uint lParam = 1u | (scanCode << 16);
            if (isKeyUp) lParam |= 0xC0000000;

            // 方向键、Home/End/PageUp/PageDown 使用扩展键标志
            if (virtualKey is 0x25 or 0x26 or 0x27 or 0x28 or 0x21 or 0x22 or 0x23 or 0x24)
                lParam |= 0x01000000;

            return (IntPtr)lParam;
        }
    }
}