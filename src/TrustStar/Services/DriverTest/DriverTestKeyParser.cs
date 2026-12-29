using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Input;

namespace TrustStar.Services.DriverTest
{
    /// <summary>
    /// 把测试卡片里输入的自定义按键文本解析为 Windows 虚拟键码。
    /// 支持单个字母/数字、F1~F12、常见键名（中英文）、以及 0x 开头的虚拟键码。
    /// </summary>
    public static class DriverTestKeyParser
    {
        private static readonly Dictionary<string, (ushort Vk, string Name)> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["空格"] = (0x20, "Space"),
            ["space"] = (0x20, "Space"),
            ["回车"] = (0x0D, "Enter"),
            ["enter"] = (0x0D, "Enter"),
            ["return"] = (0x0D, "Enter"),
            ["esc"] = (0x1B, "Esc"),
            ["escape"] = (0x1B, "Esc"),
            ["退出"] = (0x1B, "Esc"),
            ["tab"] = (0x09, "Tab"),
            ["制表"] = (0x09, "Tab"),
            ["退格"] = (0x08, "Backspace"),
            ["backspace"] = (0x08, "Backspace"),
            ["删除"] = (0x2E, "Delete"),
            ["delete"] = (0x2E, "Delete"),
            ["del"] = (0x2E, "Delete"),
            ["插入"] = (0x2D, "Insert"),
            ["insert"] = (0x2D, "Insert"),
            ["ins"] = (0x2D, "Insert"),
            ["home"] = (0x24, "Home"),
            ["end"] = (0x23, "End"),
            ["pageup"] = (0x21, "PageUp"),
            ["pgup"] = (0x21, "PageUp"),
            ["pagedown"] = (0x22, "PageDown"),
            ["pgdn"] = (0x22, "PageDown"),
            ["上"] = (0x26, "Up"),
            ["up"] = (0x26, "Up"),
            ["下"] = (0x28, "Down"),
            ["down"] = (0x28, "Down"),
            ["左"] = (0x25, "Left"),
            ["left"] = (0x25, "Left"),
            ["右"] = (0x27, "Right"),
            ["right"] = (0x27, "Right"),
            ["ctrl"] = (0x11, "Ctrl"),
            ["control"] = (0x11, "Ctrl"),
            ["shift"] = (0x10, "Shift"),
            ["alt"] = (0x12, "Alt"),
        };

        public static bool TryParse(string? text, out ushort virtualKey, out string displayName, out string error)
        {
            virtualKey = 0;
            displayName = string.Empty;
            error = string.Empty;

            string input = (text ?? string.Empty).Trim();
            if (input.Length == 0)
            {
                error = "请先填写自定义按键（例如 F、E、Space、Enter、1、F1）";
                return false;
            }

            if (Aliases.TryGetValue(input, out var alias))
            {
                virtualKey = alias.Vk;
                displayName = alias.Name;
                return true;
            }

            if (input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && ushort.TryParse(input.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort hexVk)
                && hexVk > 0 && hexVk <= 0xFF)
            {
                virtualKey = hexVk;
                displayName = $"0x{hexVk:X2}";
                return true;
            }

            // 单字符字母/数字：Windows 虚拟键码就是大写 ASCII 码
            if (input.Length == 1)
            {
                char c = char.ToUpperInvariant(input[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                {
                    virtualKey = c;
                    displayName = c.ToString();
                    return true;
                }
            }

            // F1~F12 及 WPF Key 枚举同名键（Space/Up/Down/...）
            if (Enum.TryParse<Key>(input, ignoreCase: true, out Key key) && key != Key.None)
            {
                int vk = KeyInterop.VirtualKeyFromKey(key);
                if (vk > 0 && vk <= 0xFF)
                {
                    virtualKey = (ushort)vk;
                    displayName = key.ToString();
                    return true;
                }
            }

            error = $"无法识别的按键“{input}”，支持字母/数字、F1~F12、Space/Enter/Esc/Tab/方向键或 0x 虚拟键码";
            return false;
        }
    }
}