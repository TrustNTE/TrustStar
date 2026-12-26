using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using Gma.System.MouseKeyHook;
using StarTrustDPS.Models.Hotkey;
using StarTrustDPS.Services.Interfaces;
using WF = System.Windows.Forms;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 快捷键底层服务：监听模式用全局低级键盘钩子只旁听不吞键；全局模式用隐藏消息窗口注册系统热键。
    /// </summary>
    public sealed class HotKeyService : IHotKeyService
    {
        private const int WmHotKey = 0x0312;
        private const int HwndMessage = -3;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private IKeyboardMouseEvents? _globalHook;
        private readonly HashSet<int> _downKeys = new();

        private HwndSource? _messageSource;
        private bool _messageSourceFailed;
        private int _nextHotKeyId = 1;
        private readonly Dictionary<int, Action> _hotKeyActions = new();
        private readonly Dictionary<string, int> _hotKeyIds = new();

        public event Action<HotKey>? OnKeyPressed;

        public void StartListening()
        {
            if (_globalHook != null) return;
            _globalHook = Hook.GlobalEvents();
            _globalHook.KeyDown += OnHookKeyDown;
            _globalHook.KeyUp += OnHookKeyUp;
        }

        public void StopListening()
        {
            if (_globalHook == null) return;
            _globalHook.KeyDown -= OnHookKeyDown;
            _globalHook.KeyUp -= OnHookKeyUp;
            _globalHook.Dispose();
            _globalHook = null;
            _downKeys.Clear();
        }

        private void OnHookKeyDown(object? sender, WF.KeyEventArgs e)
        {
            // 长按会持续产生 KeyDown：只在首次按下时分发，松手后的下一次按下才再次触发。
            if (!_downKeys.Add(e.KeyValue)) return;

            var hk = new HotKey
            {
                Key = KeyInterop.KeyFromVirtualKey(e.KeyValue),
                Modifiers = ToWpfModifiers(e.Modifiers)
            };
            if (!hk.IsEmpty) OnKeyPressed?.Invoke(hk);
        }

        private void OnHookKeyUp(object? sender, WF.KeyEventArgs e) => _downKeys.Remove(e.KeyValue);

        private static ModifierKeys ToWpfModifiers(WF.Keys keys)
        {
            var m = ModifierKeys.None;
            if ((keys & WF.Keys.Control) != 0) m |= ModifierKeys.Control;
            if ((keys & WF.Keys.Shift) != 0) m |= ModifierKeys.Shift;
            if ((keys & WF.Keys.Alt) != 0) m |= ModifierKeys.Alt;
            if ((keys & WF.Keys.LWin) != 0 || (keys & WF.Keys.RWin) != 0) m |= ModifierKeys.Windows;
            return m;
        }

        // ───────────── 全局模式：RegisterHotKey ─────────────

        public bool RegisterHotKey(string id, HotKey hotKey, Action action)
        {
            if (string.IsNullOrEmpty(id) || hotKey.IsEmpty) return false;
            EnsureMessageSource();
            if (_messageSource == null) return false;

            UnregisterHotKey(id);

            int hkId = _nextHotKeyId++;
            if (_nextHotKeyId > 0xBFFF) _nextHotKeyId = 1;
            while (_hotKeyActions.ContainsKey(hkId)) hkId = _nextHotKeyId++;

            uint modifiers = (uint)(hotKey.Modifiers & (ModifierKeys.Alt | ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Windows));
            uint vk = (uint)KeyInterop.VirtualKeyFromKey(hotKey.Key);
            if (!RegisterHotKey(_messageSource.Handle, hkId, modifiers, vk)) return false;

            _hotKeyIds[id] = hkId;
            _hotKeyActions[hkId] = action;
            return true;
        }

        public void UnregisterHotKey(string id)
        {
            if (string.IsNullOrEmpty(id) || !_hotKeyIds.Remove(id, out int hkId)) return;
            _hotKeyActions.Remove(hkId);
            if (_messageSource != null) UnregisterHotKey(_messageSource.Handle, hkId);
        }

        private void EnsureMessageSource()
        {
            if (_messageSource != null || _messageSourceFailed) return;
            try
            {
                var parameters = new HwndSourceParameters("StarTrustDPS.HotKeyMessageWindow")
                {
                    Width = 0,
                    Height = 0,
                    WindowStyle = 0,
                    ParentWindow = (IntPtr)HwndMessage
                };
                _messageSource = new HwndSource(parameters);
                _messageSource.AddHook(WndProc);
            }
            catch (Exception ex)
            {
                _messageSourceFailed = true;
                System.Diagnostics.Debug.WriteLine($"[快捷键] 初始化全局热键消息窗口失败：{ex.Message}");
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmHotKey)
            {
                int id = wParam.ToInt32();
                if (_hotKeyActions.TryGetValue(id, out var action))
                {
                    handled = true;
                    try { action(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[快捷键] 全局热键回调异常：{ex.Message}"); }
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            foreach (string id in _hotKeyIds.Keys.ToList())
                UnregisterHotKey(id);
            _hotKeyActions.Clear();
            if (_messageSource != null)
            {
                _messageSource.RemoveHook(WndProc);
                _messageSource.Dispose();
                _messageSource = null;
            }
            StopListening();
        }
    }
}