using Gma.System.MouseKeyHook;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using TrustStar.Helpers.Input;
using TrustStar.Models.Automation.Macro;
using TrustStar.Services.Interfaces;
using TrustStar.Services.MainInterface;

namespace TrustStar.Services.Automation.Macro
{
    public interface IMacroSession : IDisposable
    {
        long CurrentDuration { get; }
        int EventCount { get; }
        MacroFile GetMergedMacro(MacroInfo info);
    }

    /// <summary>
    /// 键鼠 + 定位录制会话：全局钩子记录键鼠事件，原始增量通道记录手部移动；
    /// 每 50ms 用主界面判断区分「游戏视角（主界面，记相对增量）」与「UI 面板（记绝对坐标）」。
    /// </summary>
    public class MacroSession : IMacroSession
    {
        private readonly IKeyboardMouseEvents _hook;
        private readonly Stopwatch _stopwatch = new();
        private readonly List<MacroEvent> _rawEvents = new();
        private readonly IntPtr _targetHwnd;
        private readonly HashSet<int> _pressedKeys = new();
        private readonly HashSet<string> _pressedMouseButtons = new();
        private readonly int _targetProcessId = Environment.ProcessId;
        private readonly IPositionService? _positionService;
        private readonly HashSet<int> _suppressedKeys = new();

        private RawMouseRecorder? _raw;
        private volatile bool _rawEverReceived;

        private readonly AutomationService? _automation;
        private readonly IMainInterfaceService? _mainInterface;
        private System.Threading.Timer? _sceneProbeTimer;
        private volatile bool _isInMainUi;
        private const int SceneProbeIntervalMs = 50;

        private readonly object _sync = new();
        private long _lastSampleMs = long.MinValue / 2;
        private const int MoveSampleIntervalMs = 100;
        private const long MoveRecordMinIntervalMs = 16;
        private long _lastMoveRecordMs = long.MinValue / 2;

        public long CurrentDuration => _stopwatch.ElapsedMilliseconds;
        public int EventCount => _rawEvents.Count;

        public MacroSession(IntPtr targetHwnd, IPositionService? positionService = null,
            IReadOnlyCollection<int>? suppressedKeys = null,
            AutomationService? automationService = null,
            IMainInterfaceService? mainInterface = null)
        {
            _targetHwnd = targetHwnd;
            _positionService = positionService;
            if (suppressedKeys is not null)
                foreach (var vk in suppressedKeys)
                    _suppressedKeys.Add(vk);
            _hook = Hook.GlobalEvents();
            _hook.KeyDown += OnKeyDown;
            _hook.KeyUp += OnKeyUp;
            _hook.MouseDown += OnMouseDown;
            _hook.MouseUp += OnMouseUp;
            _hook.MouseMove += OnMouseMove;
            _hook.MouseWheel += OnMouseWheel;
            _stopwatch.Restart();
            _raw = new RawMouseRecorder();
            _raw.Delta += OnRawDelta;

            // 场景判断依赖齐全才启动；缺依赖时 _isInMainUi 恒 false，全程记绝对坐标
            _automation = automationService;
            _mainInterface = mainInterface;
            if (_automation is not null && _mainInterface is not null)
            {
                _sceneProbeTimer = new System.Threading.Timer(ProbeScene, null, 0, SceneProbeIntervalMs);
            }
        }

        /// <summary>每 50ms 取一帧并判断是否在主界面；主界面只记相对增量，UI 面板只记绝对坐标。</summary>
        private void ProbeScene(object? state)
        {
            if (_automation is null || _mainInterface is null) return;
            Mat? frame = null;
            try
            {
                frame = _automation.GetLatestFrame();
                if (frame is null || frame.Empty()) return;
                _isInMainUi = _mainInterface.IsMainInterface(frame);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[宏录制] 场景识别异常: {ex.Message}");
            }
            finally
            {
                frame?.Dispose();
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        private bool IsSelfForeground()
        {
            IntPtr fore = GetForegroundWindow();
            GetWindowThreadProcessId(fore, out uint pid);
            return pid == _targetProcessId;
        }

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (IsSelfForeground() || _pressedKeys.Contains(e.KeyValue)) return;
            if (_suppressedKeys.Contains(e.KeyValue)) return;
            _pressedKeys.Add(e.KeyValue);
            Record(MacroEventType.KeyDown, keyCode: e.KeyValue);
        }

        private void OnKeyUp(object? sender, KeyEventArgs e)
        {
            if (IsSelfForeground()) return;
            if (_suppressedKeys.Contains(e.KeyValue)) return;
            // 孤儿 KeyUp（按下发生在录制开始之前）丢弃，避免回放发出孤立抬起
            if (!_pressedKeys.Remove(e.KeyValue)) return;
            Record(MacroEventType.KeyUp, keyCode: e.KeyValue);
        }

        private void OnMouseDown(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            string btn = e.Button.ToString();
            if (_pressedMouseButtons.Contains(btn)) return;
            _pressedMouseButtons.Add(btn);

            var pt = new Win32Input.POINT { X = Cursor.Position.X, Y = Cursor.Position.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            Record(MacroEventType.MouseDown, mx: pt.X, my: pt.Y, button: btn);
        }

        private void OnMouseUp(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            string btn = e.Button.ToString();
            if (!_pressedMouseButtons.Remove(btn)) return;
            var pt = new Win32Input.POINT { X = Cursor.Position.X, Y = Cursor.Position.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            Record(MacroEventType.MouseUp, mx: pt.X, my: pt.Y, button: btn);
        }

        private void OnMouseMove(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            // 主界面且 raw 增量已到达时让位；UI 面板或 raw 无数据时记绝对坐标
            if (_isInMainUi && _rawEverReceived) return;
            long now = _stopwatch.ElapsedMilliseconds;
            if (now - _lastMoveRecordMs < MoveRecordMinIntervalMs) return;
            _lastMoveRecordMs = now;
            var pt = new Win32Input.POINT { X = e.X, Y = e.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            Record(MacroEventType.MouseMoveTo, mx: pt.X, my: pt.Y);
        }

        private void OnRawDelta(int dx, int dy)
        {
            if (IsSelfForeground()) return;
            if (!_isInMainUi) return;
            _rawEverReceived = true;
            lock (_sync)
                _rawEvents.Add(new MacroEvent
                {
                    Type = MacroEventType.MouseMoveBy,
                    Time = _stopwatch.ElapsedMilliseconds,
                    MouseX = dx, MouseY = dy
                });
        }

        private void OnMouseWheel(object? sender, MouseEventArgs e)
        {
            if (IsSelfForeground()) return;
            Record(MacroEventType.MouseWheel, my: e.Delta);
        }

        private void Record(MacroEventType type, int? keyCode = null, int? mx = null, int? my = null, string? button = null)
        {
            lock (_sync)
                _rawEvents.Add(new MacroEvent
                {
                    Type = type,
                    Time = _stopwatch.ElapsedMilliseconds,
                    KeyCode = keyCode,
                    MouseX = mx,
                    MouseY = my,
                    MouseButton = button,
                    Position = CapturePosition(type)
                });
        }

        /// <summary>取当前坐标快照；抓包未运行或无定位时为 null。鼠标移动按 100ms 节流挂点。</summary>
        private PositionSnapshot? CapturePosition(MacroEventType type)
        {
            if (_positionService is not { IsRunning: true }) return null;
            var latest = _positionService.Latest;
            if (latest == null) return null;
            long now = _stopwatch.ElapsedMilliseconds;
            if (type == MacroEventType.MouseMoveTo && now - _lastSampleMs < MoveSampleIntervalMs)
                return null;
            _lastSampleMs = now;
            return PositionSnapshot.From(latest);
        }

        public MacroFile GetMergedMacro(MacroInfo info)
        {
            lock (_sync)
            {
                CleanupTail();
                var result = new MacroFile { Info = info, SchemaVersion = 1 };
                result.MacroEvents = _rawEvents;
                return result;
            }
        }

        /// <summary>
        /// 保存前清理事件尾部（幂等）：
        /// 1) 丢弃末尾按下后直到停止也未松开的 KeyDown（例如停止热键自身）；
        /// 2) 为其余仍按住的键/鼠标键补合成抬起事件，使宏自包含。
        /// </summary>
        private void CleanupTail()
        {
            while (_rawEvents.Count > 0)
            {
                var last = _rawEvents[^1];
                if (last.Type == MacroEventType.KeyDown && last.KeyCode is int kc && _pressedKeys.Contains(kc))
                {
                    _pressedKeys.Remove(kc);
                    _rawEvents.RemoveAt(_rawEvents.Count - 1);
                }
                else break;
            }
            foreach (var kc in _pressedKeys)
                _rawEvents.Add(new MacroEvent { Type = MacroEventType.KeyUp, Time = _stopwatch.ElapsedMilliseconds, KeyCode = kc });
            _pressedKeys.Clear();
            var pt = new Win32Input.POINT { X = Cursor.Position.X, Y = Cursor.Position.Y };
            Win32Input.ScreenToClient(_targetHwnd, ref pt);
            foreach (var btn in _pressedMouseButtons)
                _rawEvents.Add(new MacroEvent { Type = MacroEventType.MouseUp, Time = _stopwatch.ElapsedMilliseconds, MouseX = pt.X, MouseY = pt.Y, MouseButton = btn });
            _pressedMouseButtons.Clear();
        }

        public void Dispose()
        {
            _stopwatch.Stop();
            _sceneProbeTimer?.Dispose();
            _sceneProbeTimer = null;
            _hook.KeyDown -= OnKeyDown;
            _hook.KeyUp -= OnKeyUp;
            _hook.MouseDown -= OnMouseDown;
            _hook.MouseUp -= OnMouseUp;
            _hook.MouseMove -= OnMouseMove;
            _hook.MouseWheel -= OnMouseWheel;
            _hook.Dispose();
            _raw?.Dispose();
        }
    }
}