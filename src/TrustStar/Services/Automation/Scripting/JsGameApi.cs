using System;
using System.Reflection;
using System.Threading;
using OpenCvSharp;
using TrustStar.Helpers.Input;
using TrustStar.Models.Input;
using TrustStar.Services.Interfaces;

namespace TrustStar.Services.Automation.Scripting
{
    /// <summary>
    /// JS↔游戏桥（宿主对象 automation）：脚本中通过 automation.xxx 调用键鼠输入。
    /// 坐标一律为 1080P 逻辑坐标，InputRouter 内部按当前客户区换算。
    /// </summary>
    public sealed class JsGameApi
    {
        private readonly IInputRouter _router;
        private readonly AutomationService _auto;
        private readonly ILogService _log;
        private int _switchIndex;
        private static readonly int[] SwitchKeys = { KeyCode.D1, KeyCode.D2, KeyCode.D3, KeyCode.D4 };
        private long _lastQCastTicks;

        public JsGameApi(IInputRouter router, AutomationService auto, ILogService log)
        { _router = router; _auto = auto; _log = log; }

        /// <summary>驱动提供者，默认跟随全局键鼠驱动设置。</summary>
        public Func<InputDriveType> DriveProvider = () => InputDriveType.Trick;
        public InputDriveType RouterDrive => _router.CurrentDrive;

        /// <summary>停止信号：引擎每次执行脚本时接线，长按等待据此提前抬起。</summary>
        public Func<bool> StopRequested = () => false;

        // 感知快照（脚本可读，默认值表示未扫描）
        public volatile bool HasEnemy;
        public int EnemyX, EnemyY, EnemyW, EnemyH;
        public string EnemySource = "";
        public double EnemyConf;
        public bool QReady, QInCd;
        public double QBright;

        /// <summary>最近一次 PressQ 时刻（UTC）。</summary>
        public DateTime LastQCastUtc => new DateTime(Volatile.Read(ref _lastQCastTicks), DateTimeKind.Utc);

        public void UpdateSnapshot(bool hasEnemy, Rect rect, string source, float conf,
                                   bool qReady, bool qInCd, double qBright)
        {
            HasEnemy = hasEnemy;
            EnemyX = rect.X; EnemyY = rect.Y; EnemyW = rect.Width; EnemyH = rect.Height;
            EnemySource = source ?? ""; EnemyConf = conf;
            QReady = qReady; QInCd = qInCd; QBright = qBright;
        }

        private IntPtr Hwnd => _auto.CurrentHwnd;
        private bool Ready
        {
            get
            {
                if (StopRequested()) return false;
                if (Hwnd == IntPtr.Zero) { _log.LogWarning("[JS] 游戏窗口未绑定，本次输入跳过"); return false; }
                return true;
            }
        }

        public void Press(string key, int holdMs = 50)
        { if (Ready) _router.KeyPressWith(DriveProvider(), Hwnd, Vk(key), holdMs); }

        /// <summary>按下 Q 并记录时刻，供连招判定 Q 动画遮挡期。</summary>
        public void PressQ()
        {
            if (!Ready) return;
            _router.KeyPressWith(DriveProvider(), Hwnd, KeyCode.Q, 50);
            Volatile.Write(ref _lastQCastTicks, DateTime.UtcNow.Ticks);
        }

        public void KeyDown(string key) { if (Ready) _router.KeyDown(Hwnd, Vk(key)); }
        public void KeyUp(string key) { if (Ready) _router.KeyUp(Hwnd, Vk(key)); }
        public void Click(int x, int y, bool left = true)
        { if (Ready) _router.ClickLogicalWith(DriveProvider(), Hwnd, x, y, left); }
        public void MiddleClick(int x, int y)
        { if (Ready) _router.MiddleClickLogicalWith(DriveProvider(), Hwnd, x, y); }

        /// <summary>对感知到的敌人中心点按鼠标中键锁定目标。</summary>
        public void LockTarget()
        {
            if (!Ready || !HasEnemy || EnemySource == "BOSS·LV") return;
            _router.MiddleClickLogicalWith(DriveProvider(), Hwnd, EnemyX + EnemyW / 2, EnemyY + EnemyH / 2);
        }

        /// <summary>中心点击（960, 540）。</summary>
        public void Attack() => Click(960, 540);

        /// <summary>按住鼠标左键 holdMs 毫秒（50~30000）后抬起；停止信号触发时立即抬起。</summary>
        public void AttackHold(int holdMs)
        {
            if (!Ready) return;
            holdMs = Math.Clamp(holdMs, 50, 30000);
            var drive = DriveProvider();
            _router.MouseDownWith(drive, Hwnd, 960, 540);
            try
            {
                long deadline = Environment.TickCount64 + holdMs;
                while (Environment.TickCount64 < deadline)
                {
                    if (StopRequested()) return;
                    Thread.Sleep(50);
                }
            }
            finally { _router.MouseUp(Hwnd); }
        }

        /// <summary>切换到下一个快捷栏位（D1~D4 轮转）。</summary>
        public void SwitchNext()
        {
            if (!Ready) return;
            _switchIndex = (_switchIndex + 1) % SwitchKeys.Length;
            _router.KeyPressWith(DriveProvider(), Hwnd, SwitchKeys[_switchIndex], 50);
        }

        /// <summary>切换到第 slot 位（1~4）。</summary>
        public void SwitchTo(int slot)
        {
            if (!Ready) return;
            _switchIndex = Math.Clamp(slot - 1, 0, 3);
            _router.KeyPressWith(DriveProvider(), Hwnd, SwitchKeys[_switchIndex], 50);
        }

        /// <summary>批量释放所有按住的键；脚本停止/超时时由引擎调用，防止卡键。</summary>
        public void ReleaseHeldKeys()
        {
            var h = Hwnd;
            if (h != IntPtr.Zero) _router.ReleaseAllHeldKeys(h);
        }

        /// <summary>协作式睡眠：分片等待并检查停止信号，停止时立即返回。</summary>
        public void Sleep(int ms)
        {
            ms = Math.Max(0, ms);
            long deadline = Environment.TickCount64 + ms;
            while (Environment.TickCount64 < deadline && !StopRequested())
                Thread.Sleep((int)Math.Min(50, Math.Min(int.MaxValue, deadline - Environment.TickCount64)));
        }
        public void Log(string msg) => _log.LogDebug($"[JS] {msg}");

        /// <summary>
        /// 按键名 → VK："Space" / "Q" / "D1"~"D4" / "Esc" / "Backspace"，
        /// 或单字符 A-Z、0-9。
        /// </summary>
        public static int Vk(string key)
        {
            var name = (key ?? "").Trim();
            if (name.Length == 0) throw new ArgumentException("空按键名");
            if (name.Equals("Space", StringComparison.OrdinalIgnoreCase)) return 0x20;
            var f = typeof(KeyCode).GetField(name, BindingFlags.Public | BindingFlags.Static | BindingFlags.IgnoreCase);
            if (f != null && f.GetValue(null) is int v) return v;
            if (name.Length == 1 && char.IsLetterOrDigit(name[0])) return char.ToUpper(name[0]);
            throw new ArgumentException($"未知按键名: {key}");
        }
    }
}