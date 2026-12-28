using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TrustStar.Helpers.Input;
using TrustStar.Models.Automation.Macro;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation.Macro
{
    /// <summary>键鼠宏回放器：按录制相对时间逐条重放事件，窗口尺寸变化时按比例缩放坐标。</summary>
    public class MacroPlayer
    {
        private CancellationTokenSource? _cts;
        private readonly IPositionService? _positionService;
        private readonly ILogService? _log;

        public MacroPlayer(IPositionService? positionService = null, ILogService? logService = null)
        {
            _positionService = positionService;
            _log = logService;
        }

        public bool IsPlaying { get; private set; }

        /// <summary>
        /// 回放宏。externalToken 取消时立即停止并释放所有按键；已有回放在进行时抛出异常。
        /// </summary>
        public async Task PlayAsync(MacroFile macro, IntPtr targetHwnd, int gameWidth, int gameHeight,
            CancellationToken externalToken = default)
        {
            if (IsPlaying) throw new InvalidOperationException("宏正在回放中，请先停止当前回放");
            if (macro == null) throw new ArgumentNullException(nameof(macro));
            if (macro.Info == null || macro.Info.Width <= 0 || macro.Info.Height <= 0)
                throw new InvalidOperationException("宏文件缺少有效的画面尺寸信息，无法按窗口缩放回放");
            if (gameWidth <= 0 || gameHeight <= 0)
                throw new InvalidOperationException("当前游戏窗口尺寸无效，无法回放宏");

            // 位置门控必须在任何输入注入之前判定
            var gate = PositionGate.CheckStart(macro, _positionService);
            if (!gate.Allowed)
                throw new InvalidOperationException(gate.Message);
            if (gate.Verdict == GateVerdict.Skipped)
                _log?.LogDebug($"[回放门控] {gate.Message}");
            else
                _log?.LogDebug($"[回放门控] {gate.Message}");

            IsPlaying = true;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = _cts.Token;

            double scaleX = (double)gameWidth / macro.Info.Width;
            double scaleY = (double)gameHeight / macro.Info.Height;

            var gateMode = macro.Info?.PositionGate ?? PositionGateMode.Off;
            var gateRadius = macro.Info?.PositionGateRadiusCm ?? 300;
            var gateEvery = Math.Max(1, macro.Info?.PositionGateCheckEvery ?? 20);

            await Task.Run(async () =>
            {
                Win32Input.timeBeginPeriod(1);
                var sw = Stopwatch.StartNew();
                try
                {
                    // 预扫描：相对移动（MouseMoveBy）之后发生的点击处于游戏视角时代，
                    // 其坐标为光标贴边值，不做点击前的绝对校准，避免拉动镜头。
                    var skipAbsCalib = new HashSet<int>();
                    var skipEvents = new HashSet<int>();
                    int lastMoveBy = -1, lastMoveTo = -1;
                    for (int i = 0; i < macro.MacroEvents.Count; i++)
                    {
                        var ev = macro.MacroEvents[i];
                        if (ev.Type == MacroEventType.MouseMoveTo)
                        {
                            lastMoveTo = i;
                            // 紧跟 MoveTo 的相对增量是通道切换残留，整条跳过
                            if (i + 1 < macro.MacroEvents.Count
                                && macro.MacroEvents[i + 1].Type == MacroEventType.MouseMoveBy
                                && macro.MacroEvents[i + 1].Time - ev.Time <= 50)
                                skipEvents.Add(i);
                        }
                        else if (ev.Type == MacroEventType.MouseMoveBy) lastMoveBy = i;
                        else if (ev.Type is MacroEventType.MouseDown or MacroEventType.MouseUp)
                        {
                            if (lastMoveBy > lastMoveTo) skipAbsCalib.Add(i);
                        }
                    }

                    int posEventCount = 0;
                    for (int evIdx = 0; evIdx < macro.MacroEvents.Count; evIdx++)
                    {
                        if (skipEvents.Contains(evIdx)) continue;
                        var e = macro.MacroEvents[evIdx];
                        if (token.IsCancellationRequested) break;
                        long targetTime = e.Time;

                        while (sw.ElapsedMilliseconds < targetTime)
                        {
                            long remain = targetTime - sw.ElapsedMilliseconds;
                            if (remain > 15) await Task.Delay(1, token);
                            else if (remain > 1) Thread.Sleep(1);
                            else Thread.SpinWait(50);
                        }

                        if (token.IsCancellationRequested) break;

                        // 位置门控全程：每隔 N 个带坐标事件比对一次，漂移超 2 倍容差则中止
                        if (gateMode == PositionGateMode.Continuous && e.Position != null)
                        {
                            if (++posEventCount % gateEvery == 0 && _positionService is { IsRunning: true })
                            {
                                var now = _positionService.Latest;
                                if (now != null)
                                {
                                    double d = PositionGate.DistanceCm(now, e.Position);
                                    if (d > gateRadius * 2)
                                    {
                                        _log?.LogWarning("[回放门控] 位置漂移超过容差，已中止回放并释放按键");
                                        _log?.LogDebug($"[回放门控] 位置漂移 {d:F0}cm，超过容差 {gateRadius * 2:F0}cm，中止回放并释放按键");
                                        _cts!.Cancel();
                                        break;
                                    }
                                }
                            }
                        }

                        ExecuteEvent(e, scaleX, scaleY, targetHwnd, absCalib: !skipAbsCalib.Contains(evIdx));
                    }
                    token.ThrowIfCancellationRequested();
                }
                finally
                {
                    Win32Input.timeEndPeriod(1);
                    IsPlaying = false;
                    _cts?.Dispose();
                    _cts = null;
                    ReleaseAllKeys(macro);
                }
            }, token);
        }

        private void ExecuteEvent(MacroEvent e, double scaleX, double scaleY, IntPtr hwnd, bool absCalib = true)
        {
            switch (e.Type)
            {
                case MacroEventType.KeyDown:
                    if (e.KeyCode.HasValue) Win32Input.KeyDown(e.KeyCode.Value);
                    break;
                case MacroEventType.KeyUp:
                    if (e.KeyCode.HasValue) Win32Input.KeyUp(e.KeyCode.Value);
                    break;
                case MacroEventType.MouseDown:
                    if (absCalib) MoveCursorTo(e, scaleX, scaleY, hwnd);
                    if (e.MouseButton != null) Win32Input.MouseClick(e.MouseButton, true);
                    break;
                case MacroEventType.MouseUp:
                    if (absCalib) MoveCursorTo(e, scaleX, scaleY, hwnd);
                    if (e.MouseButton != null) Win32Input.MouseClick(e.MouseButton, false);
                    break;
                case MacroEventType.MouseWheel:
                    if (e.MouseY.HasValue) Win32Input.MouseWheel(e.MouseY.Value);
                    break;
                case MacroEventType.MouseMoveTo:
                    if (e.MouseX.HasValue && e.MouseY.HasValue)
                    {
                        int targetX = (int)(e.MouseX.Value * scaleX);
                        int targetY = (int)(e.MouseY.Value * scaleY);
                        var pt = new Win32Input.POINT { X = targetX, Y = targetY };
                        Win32Input.ClientToScreen(hwnd, ref pt);
                        Win32Input.MouseMoveAbsolute(pt.X, pt.Y);
                    }
                    break;
                case MacroEventType.MouseMoveBy:
                    if (e.MouseX.HasValue && e.MouseY.HasValue)
                        Win32Input.MouseMoveRelative(e.MouseX.Value, e.MouseY.Value);
                    break;
            }
        }

        private static void MoveCursorTo(MacroEvent e, double scaleX, double scaleY, IntPtr hwnd)
        {
            if (!e.MouseX.HasValue || !e.MouseY.HasValue) return;
            var pt = new Win32Input.POINT
            {
                X = (int)(e.MouseX.Value * scaleX),
                Y = (int)(e.MouseY.Value * scaleY)
            };
            Win32Input.ClientToScreen(hwnd, ref pt);
            Win32Input.MouseMoveAbsolute(pt.X, pt.Y);
        }

        public void Stop()
        {
            var cts = _cts;
            try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        }

        private void ReleaseAllKeys(MacroFile macro)
        {
            var keys = macro.MacroEvents.Where(x => x.Type == MacroEventType.KeyDown).Select(x => x.KeyCode).Distinct();
            var btns = macro.MacroEvents.Where(x => x.Type == MacroEventType.MouseDown).Select(x => x.MouseButton).Distinct();
            foreach (var k in keys) if (k.HasValue) Win32Input.KeyUp(k.Value);
            foreach (var b in btns) if (b != null) Win32Input.MouseClick(b, false);
        }
    }
}