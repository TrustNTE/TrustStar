namespace StarTrustDPS.Models
{
    /// <summary>主程序配置，持久化到程序目录 config.json。</summary>
    public sealed class AppConfig
    {
        /// <summary>上次选择的抓包网卡名称（Npcap 设备名）。</summary>
        public string? SelectedDeviceName { get; set; }

        /// <summary>默认更新清单 notice.json 地址（TrustStar 仓库 main 分支）。</summary>
        public const string DefaultUpdateFeedUrl = "https://raw.githubusercontent.com/TrustNTE/TrustStar/main/notice.json";

        /// <summary>更新清单 notice.json 地址。</summary>
        public string UpdateFeedUrl { get; set; } = DefaultUpdateFeedUrl;

        /// <summary>启动后自动检查更新。</summary>
        public bool AutoCheckUpdate { get; set; } = true;

        /// <summary>“跳过版本”：该主程序版本不再提示更新。</summary>
        public string? SkippedVersion { get; set; }

        /// <summary>打桩计时时长（秒），默认 3 分钟；从出现第一条伤害开始计时。</summary>
        public int DummyTimerSeconds { get; set; } = 180;

        /// <summary>日志 - DEBUG 级别总闸。</summary>
        public bool EnableDebugLog { get; set; }

        /// <summary>日志 - TRACE 级别总闸（原始报文摘要，默认关）。</summary>
        public bool EnableTraceLog { get; set; }

        /// <summary>“只看自己”模式：排行榜与统计只展示当前玩家。</summary>
        public bool SelfOnlyMode { get; set; }

        /// <summary>截图引擎（带编号显示名，默认 ① WGC；见 ScreenCapturer.EngineDisplayNames）。</summary>
        public string CaptureMode { get; set; } = "① WGC";

        /// <summary>抓帧间隔（毫秒），默认 50；支持运行中实时修改，最低 10。</summary>
        public int CaptureIntervalMs { get; set; } = 50;

        /// <summary>截图引擎卡片是否展开。</summary>
        public bool CaptureCardExpanded { get; set; } = true;

        /// <summary>画中画：截图引擎运行时游戏切到后台，在桌面置顶显示游戏画面。</summary>
        public bool PipEnabled { get; set; }

        /// <summary>画中画显示角落：0=左下 1=右下 2=左上 3=右上。</summary>
        public int PipPosition { get; set; } = 1;

        // ───────────── 软弹弹问答时间 ─────────────

        /// <summary>在游戏窗口内显示题目/答案遮罩（出题自动显示，公布答案展示结束后自动隐藏）。</summary>
        public bool SoftballQuizOverlayEnabled { get; set; } = true;

        /// <summary>遮罩卡片在游戏客户区内的停靠位置：TopLeft/TopCenter/TopRight/Center/BottomLeft/BottomCenter/BottomRight（默认正中）。</summary>
        public string SoftballQuizOverlayAnchor { get; set; } = "Center";

        /// <summary>玩家站到 A/B 作答区时语音播报「正确 / 错误」。</summary>
        public bool SoftballQuizVoiceEnabled { get; set; } = true;

        /// <summary>未提供 correct/wrong 语音文件时，用 Windows 系统 TTS 兜底朗读。</summary>
        public bool SoftballQuizVoiceTtsFallback { get; set; } = true;

        /// <summary>A 作答区中心 X（世界坐标，默认值由抓包样本反推，可在页面按实测校准）。</summary>
        public double SoftballQuizZoneACenterX { get; set; } = 212.6;

        /// <summary>A 作答区中心 Z。</summary>
        public double SoftballQuizZoneACenterZ { get; set; } = 216.5;

        /// <summary>B 作答区中心 X。</summary>
        public double SoftballQuizZoneBCenterX { get; set; } = 221.4;

        /// <summary>B 作答区中心 Z。</summary>
        public double SoftballQuizZoneBCenterZ { get; set; } = 215.8;

        /// <summary>作答区判定半径（米）。</summary>
        public double SoftballQuizZoneRadius { get; set; } = 3.0;

        /// <summary>站区稳定时间（毫秒），过滤路过/边界抖动，避免误播报。</summary>
        public int SoftballQuizHoldMs { get; set; } = 350;
    }
}