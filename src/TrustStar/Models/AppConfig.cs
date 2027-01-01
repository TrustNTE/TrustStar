namespace TrustStar.Models
{
    /// <summary>主程序配置，持久化到程序目录 config.json。</summary>
    public sealed class AppConfig
    {
        /// <summary>上次选择的抓包网卡名称（Npcap 设备名）。</summary>
        public string? SelectedDeviceName { get; set; }

        /// <summary>自动识别承载游戏流量的抓包网卡：开启后自动在物理网卡、梯子虚拟网卡与系统代理回环之间切换。</summary>
        public bool AutoSelectCaptureDevice { get; set; }

        /// <summary>“不再提示”忽略到的版本：远端版本不高于该版本时，启动自动检查不再弹窗。</summary>
        public string? NotShowNewVersionNoticeEndVersion { get; set; }

        /// <summary>打桩模式开关：默认关闭，必须手动开启；开启后从出现第一条伤害开始打桩倒计时。</summary>
        public bool DummyTimerEnabled { get; set; }

        /// <summary>打桩计时时长（秒），默认 3 分钟；打桩模式开启后从出现第一条伤害开始计时。</summary>
        public int DummyTimerSeconds { get; set; } = 180;

        /// <summary>战斗历史默认保留份数：保存满后自动覆盖最旧一份。</summary>
        public const int DefaultBattleHistoryMaxCount = 5;
        public int BattleHistoryMaxCount { get; set; } = DefaultBattleHistoryMaxCount;

        // ───────────── 设置页外观（移植自 TrustSP）─────────────

        /// <summary>软件主题外观：浅色 / 深色 / 跟随系统（默认深色，与旧版一致）。</summary>
        public string AppTheme { get; set; } = "深色";

        /// <summary>软件界面字体 ID：system / builtin.misans / file.文件名。</summary>
        public string UiFontId { get; set; } = "builtin.misans";

        /// <summary>日志 - DEBUG 级别总闸。</summary>
        public bool EnableDebugLog { get; set; }

        /// <summary>日志 - 抓包日志总闸（PKT 通道：全部游戏协议报文摘要，默认开）。</summary>
        public bool EnablePacketLog { get; set; } = true;

        // ───────────── 日志（完整复刻自 TrustSP）─────────────

        /// <summary>日志总开关（默认开）。</summary>
        public bool IsLogEnabled { get; set; } = true;

        /// <summary>开发者模式（日志窗口右上角开关；开启后输出 DEBUG 级日志）。</summary>
        public bool IsDeveloperMode { get; set; }

        /// <summary>退出时最小化到系统托盘：开启后点击主窗口关闭按钮只隐藏到托盘，进程继续运行。</summary>
        public bool ExitToTray { get; set; }

        /// <summary>日志默认文本颜色。</summary>
        public string LogColorDefault { get; set; } = "#00FFFF";
        /// <summary>日志错误/异常颜色。</summary>
        public string LogColorError { get; set; } = "#FF5252";
        /// <summary>日志守护/监管颜色。</summary>
        public string LogColorGuard { get; set; } = "#FFA940";
        /// <summary>高频日志颜色。</summary>
        public string LogColorHighFreq { get; set; } = "#7A828E";
        /// <summary>鼠标点击日志颜色。</summary>
        public string LogColorMouse { get; set; } = "#FF00FF";
        /// <summary>键盘按键日志颜色。</summary>
        public string LogColorKeyboard { get; set; } = "#00FF00";
        /// <summary>调试诊断（DEBUG）日志颜色。</summary>
        public string LogColorDebug { get; set; } = "#8A8F98";

        // ───────────── 游戏内日志遮罩 ─────────────

        /// <summary>是否显示游戏内日志遮罩（默认开启，绑定游戏窗口后自动显示）。</summary>
        public bool LogMaskEnabled { get; set; } = true;

        /// <summary>日志遮罩背景透明度（0 完全透明 ~ 1 不透明，默认 0.3 即 30%）。</summary>
        public double LogMaskOpacity { get; set; } = 0.3;

        /// <summary>日志遮罩文字透明度（0.1 ~ 1，默认 1 即 100%）。</summary>
        public double LogMaskTextOpacity { get; set; } = 1.0;

        /// <summary>日志遮罩显示内容：勾哪些级别显示哪些级别（默认只显示 INFO）。</summary>
        public bool LogMaskLogInfo { get; set; } = true;
        public bool LogMaskLogWarn { get; set; }
        public bool LogMaskLogError { get; set; }
        public bool LogMaskLogDebug { get; set; }
        public bool LogMaskLogPacket { get; set; }
        public bool LogMaskLogCapture { get; set; }

        /// <summary>日志遮罩显示位置：0=游戏内左侧（距客户区左 43、上 475） 1=游戏内右侧（距客户区右 40、上 485），默认左侧。</summary>
        public int LogMaskPosition { get; set; }

        /// <summary>旧版日志遮罩（相对游戏客户区四角定位）配置迁移标记：false 时加载会把位置/拖动偏移重置为新版默认值并置 true。</summary>
        public bool LogMaskScreenPosition { get; set; }

        /// <summary>日志遮罩已切换为跟随游戏客户区的相对坐标定位；旧版屏幕绝对坐标拖动值会在加载时清掉并回到预设位置。</summary>
        public bool LogMaskAnchoredToGame { get; set; }

        /// <summary>日志遮罩 ALT 拖动后的自定义位置 X（相对游戏客户区左上角的偏移，DIP）；null = 按显示位置预设。</summary>
        public double? LogMaskCustomX { get; set; }

        /// <summary>日志遮罩 ALT 拖动后的自定义位置 Y（相对游戏客户区左上角的偏移，DIP）；null = 按显示位置预设。</summary>
        public double? LogMaskCustomY { get; set; }

        /// <summary>快捷键遮罩提示：在游戏内日志遮罩旁显示一层当前已绑定的快捷键。</summary>
        public bool HotkeyHintMaskEnabled { get; set; } = true;

        /// <summary>快捷键提示可视行数（超过后循环滚动）。</summary>
        public int HotkeyHintRowCount { get; set; } = 4;

        /// <summary>快捷键提示滚动速度（像素/秒）。</summary>
        public int HotkeyHintScrollSpeed { get; set; } = 20;

        /// <summary>“只看自己”模式：伤害排行只展示当前玩家。</summary>
        public bool SelfOnlyMode { get; set; }

        // ───────────── DPS 统计设置 ─────────────

        /// <summary>自动刷新：超过该秒数没有新的伤害/治疗来源就自动清空并重新统计；默认 30 秒，0 表示关闭。</summary>
        public int DpsIdleResetSeconds { get; set; } = 30;

        /// <summary>换场景自动清空：切换地图/副本/分线（识别到新的场景服）时清空战斗统计并重新计算，默认开启。</summary>
        public bool DpsResetOnSceneChange { get; set; } = true;

        /// <summary>伤害数字使用中文单位（万/亿）：开启后排行与时间曲线显示中文单位，关闭时使用 M/K 紧凑单位。</summary>
        public bool UseChineseDamageUnits { get; set; }

        // ───────────── 伤害排行显示设置 ─────────────

        /// <summary>伤害排行窗口背景透明度：0 完全透明，1 完全不透明，默认 1。</summary>
        public double RankingBackgroundOpacity { get; set; } = 1.0;

        /// <summary>伤害排行玩家数据透明度：0.1 ~ 1.0，默认 1；只影响玩家行/进度条/空状态/底部提示。</summary>
        public double RankingDataOpacity { get; set; } = 1.0;

        /// <summary>伤害排行是否显示玩家姓名列。</summary>
        public bool RankingShowName { get; set; } = true;

        /// <summary>伤害排行是否显示 UID 列。</summary>
        public bool RankingShowUid { get; set; } = true;

        /// <summary>伤害排行是否显示职业列。</summary>
        public bool RankingShowProfession { get; set; } = true;

        /// <summary>伤害排行是否显示流派列。</summary>
        public bool RankingShowSchool { get; set; } = true;

        /// <summary>伤害排行是否显示意志列（携带/本局释放的意志图标）。</summary>
        public bool RankingShowWill { get; set; } = true;

        /// <summary>伤害排行是否显示赛季等级列。</summary>
        public bool RankingShowSeasonLevel { get; set; } = true;

        /// <summary>伤害排行是否显示巡游强度列。</summary>
        public bool RankingShowSeasonStrength { get; set; } = true;

        /// <summary>伤害排行是否显示能力评分列。</summary>
        public bool RankingShowFightPoint { get; set; } = true;

        /// <summary>伤害排行是否显示总伤害列。</summary>
        public bool RankingShowTotalDamage { get; set; } = true;

        /// <summary>伤害排行是否显示秒伤列。</summary>
        public bool RankingShowDps { get; set; } = true;

        // 伤害排行各列宽度权重：直接决定列宽和相邻列之间的视觉间隔（星号列按权重分配可用宽度）
        public const double RankingColumnWeightMin = 0.2;
        public const double RankingColumnWeightMax = 3.0;
        public const double DefaultRankingColIndexWeight = 0.45;
        public const double DefaultRankingColNameWeight = 1.5;
        public const double DefaultRankingColUidWeight = 0.75;
        public const double DefaultRankingColProfessionWeight = 0.82;
        public const double DefaultRankingColSchoolWeight = 1.1;
        public const double DefaultRankingColWillWeight = 0.78;
        public const double DefaultRankingColSeasonLevelWeight = 0.85;
        public const double DefaultRankingColSeasonStrengthWeight = 0.85;
        public const double DefaultRankingColFightPointWeight = 0.85;
        public const double DefaultRankingColTotalDamageWeight = 1.35;
        public const double DefaultRankingColDpsWeight = 0.55;

        /// <summary>序号列宽度权重（默认 0.45）。</summary>
        public double RankingColIndexWeight { get; set; } = DefaultRankingColIndexWeight;

        /// <summary>玩家姓名列宽度权重（默认 1.50）。</summary>
        public double RankingColNameWeight { get; set; } = DefaultRankingColNameWeight;

        /// <summary>UID 列宽度权重（默认 0.75）。</summary>
        public double RankingColUidWeight { get; set; } = DefaultRankingColUidWeight;

        /// <summary>职业列宽度权重（默认 0.82）。</summary>
        public double RankingColProfessionWeight { get; set; } = DefaultRankingColProfessionWeight;

        /// <summary>流派列宽度权重（默认 1.10）。</summary>
        public double RankingColSchoolWeight { get; set; } = DefaultRankingColSchoolWeight;

        /// <summary>意志列宽度权重（默认 0.78）。</summary>
        public double RankingColWillWeight { get; set; } = DefaultRankingColWillWeight;

        /// <summary>赛季等级列宽度权重（默认 0.85）。</summary>
        public double RankingColSeasonLevelWeight { get; set; } = DefaultRankingColSeasonLevelWeight;

        /// <summary>巡游强度列宽度权重（默认 0.85）。</summary>
        public double RankingColSeasonStrengthWeight { get; set; } = DefaultRankingColSeasonStrengthWeight;

        /// <summary>能力评分列宽度权重（默认 0.85）。</summary>
        public double RankingColFightPointWeight { get; set; } = DefaultRankingColFightPointWeight;

        /// <summary>总伤害列宽度权重（默认 1.35）。</summary>
        public double RankingColTotalDamageWeight { get; set; } = DefaultRankingColTotalDamageWeight;

        /// <summary>秒伤列宽度权重（默认 0.55）。</summary>
        public double RankingColDpsWeight { get; set; } = DefaultRankingColDpsWeight;

        /// <summary>截图引擎（带编号显示名，默认 ① WGC；见 ScreenCapturer.EngineDisplayNames）。</summary>
        public string CaptureMode { get; set; } = "① WGC";

        /// <summary>抓帧间隔（毫秒），默认 50；支持运行中实时修改，最低 10。</summary>
        public int CaptureIntervalMs { get; set; } = 50;

        /// <summary>键鼠驱动方式：默认物理键鼠；星痕共鸣不支持通用键鼠 / 后台键鼠。</summary>
        public string MouseDriveType { get; set; } = "物理键鼠";

        /// <summary>画中画：截图引擎运行时游戏切到后台，在桌面置顶显示游戏画面。</summary>
        public bool PipEnabled { get; set; }

        /// <summary>画中画显示角落：0=左下 1=右下 2=左上 3=右上。</summary>
        public int PipPosition { get; set; } = 1;

        /// <summary>启动截图器时是否同时启用网卡抓包（Npcap），与 TrustSP 的「同时启用抓包工具」一致；默认启用。</summary>
        public bool StartCaptureWithEngine { get; set; } = true;

        /// <summary>启动程序时是否自动启动截图引擎；默认关闭，需要在设置页手动开启。</summary>
        public bool AutoStartCaptureOnProgramStart { get; set; } = false;

        // ───────────── 同时启动星痕共鸣 ─────────────

        /// <summary>WeGame 可执行文件路径（wegame.exe）；留空时自动从注册表探测。</summary>
        public string GamePath { get; set; } = string.Empty;

        /// <summary>启动时，如果《星痕共鸣》未运行，则自动通过 WeGame 打开星痕共鸣页。</summary>
        public bool StartGameTogether { get; set; } = true;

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

        // ───────────── 副本监控（队友列表 + 敌人技能倒计时 两套局部遮罩）─────────────

        /// <summary>在游戏窗口上叠加「副本监控」两套局部遮罩（队友列表区 + 敌人技能倒计时区）。</summary>
        public bool DungeonMonitorOverlayEnabled { get; set; } = true;

        /// <summary>副本监控语音播报（豆包音色素材，缺失时系统 TTS 兜底）。</summary>
        public bool DungeonMonitorVoiceEnabled { get; set; } = true;

        /// <summary>豆包音色素材缺失时，是否用系统 TTS 朗读兜底文本（新副本还没做语音素材时有用）。</summary>
        public bool DungeonMonitorVoiceTtsFallback { get; set; } = true;

        /// <summary>当前使用的副本方案 Id（Assets\Data\DungeonMonitor\Dungeons\&lt;副本名&gt;\profile.json 里的 Id）。</summary>
        public string DungeonMonitorProfileId { get; set; } = "qianhun_rest";

        /// <summary>队友列表遮罩：玩家名字默认颜色（无告警时），默认白色。</summary>
        public string DungeonMonitorPlayerNameColor { get; set; } = "#FFFFFF";

        /// <summary>队友列表遮罩：有告警（被点名 / 中关注 Buff）时玩家名字颜色，默认红色。</summary>
        public string DungeonMonitorAlertNameColor { get; set; } = "#FF5252";

        /// <summary>队友列表遮罩自定义位置 X（相对游戏客户区左上角，DIP）；null = 默认贴客户区右边。</summary>
        public double? DungeonMonitorTeamOverlayX { get; set; }

        /// <summary>队友列表遮罩自定义位置 Y（相对游戏客户区左上角，DIP）；null = 默认顶部偏移。</summary>
        public double? DungeonMonitorTeamOverlayY { get; set; }

        /// <summary>敌人技能倒计时遮罩自定义位置 X（相对游戏客户区左上角，DIP）；null = 默认贴客户区右边。</summary>
        public double? DungeonMonitorEnemyOverlayX { get; set; }

        /// <summary>敌人技能倒计时遮罩自定义位置 Y（相对游戏客户区左上角，DIP）；null = 默认顶部偏移。</summary>
        public double? DungeonMonitorEnemyOverlayY { get; set; }

        // ───────────── 战斗监控台 · 游戏内遮罩模式 ─────────────

        /// <summary>战斗监控台顶部「游戏内遮罩」总开关（默认关闭，避免启动后突然出现遮罩）。</summary>
        public bool BattleMonitorOverlayEnabled { get; set; }

        /// <summary>遮罩：人物属性（勾选的人物属性 + 透明度设置）。</summary>
        public bool BattleMonitorAttributeOverlayEnabled { get; set; } = true;

        /// <summary>遮罩：增幅意志（实时抓包 Buff + 倒计时进度条 + 内置 CD）。</summary>
        public bool BattleMonitorWillOverlayEnabled { get; set; } = true;

        /// <summary>遮罩：队友意志监控（队友增益意志 / 哥布林欺诈师危险标记）。</summary>
        public bool BattleMonitorTeamOverlayEnabled { get; set; } = true;

        /// <summary>遮罩触发意志时语音播报阶数（0~5 阶，阶数来自抓包；未知不猜）。</summary>
        public bool BattleMonitorVoiceEnabled { get; set; } = true;

        /// <summary>人物属性遮罩透明度（0.2~1.0，默认 0.85）。</summary>
        public double BattleMonitorAttributeOverlayOpacity { get; set; } = 0.85;

        /// <summary>三个战斗遮罩卡片的背景不透明度（0~1，默认 0.2，即 20% 背景透明度）。</summary>
        public double BattleMonitorOverlayBackgroundOpacity { get; set; } = 0.2;

        /// <summary>队友意志监控勾选的意志 ID 列表（逗号分隔）；null = 默认全选，空字符串 = 全部未选。</summary>
        public string? BattleMonitorTeamWillSelectedIds { get; set; }

        public double? BattleMonitorAttributeOverlayX { get; set; }
        public double? BattleMonitorAttributeOverlayY { get; set; }
        public double? BattleMonitorWillOverlayX { get; set; }
        public double? BattleMonitorWillOverlayY { get; set; }
        public double? BattleMonitorTeamOverlayX { get; set; }
        public double? BattleMonitorTeamOverlayY { get; set; }

        /// <summary>遮罩：技能CD（实时抓包中技能冷却标记 Buff 的剩余时间）。</summary>
        public bool BattleMonitorSkillCooldownOverlayEnabled { get; set; } = true;

        /// <summary>遮罩：天赋CD（实时抓包中天赋冷却标记 Buff 的剩余时间）。</summary>
        public bool BattleMonitorTalentCooldownOverlayEnabled { get; set; } = true;

        /// <summary>遮罩：赛季天赋CD（实时抓包中赛季刻痕冷却标记 Buff 的剩余时间）。</summary>
        public bool BattleMonitorSeasonCooldownOverlayEnabled { get; set; } = true;

        /// <summary>遮罩：S5 赛季刻痕（只显示 0x15 角色配置中当前携带的刻痕；层数 / 触发 / 掉层 / 冷却倒计时来自实时抓包）。</summary>
        public bool BattleMonitorSeasonMarkOverlayEnabled { get; set; } = true;

        /// <summary>遮罩：关键触发监控（8 项关键效果是否触发 / 倒计时，全部来自实时抓包）。</summary>
        public bool BattleMonitorKeyTriggerOverlayEnabled { get; set; } = true;

        /// <summary>关键触发监控中未勾选（隐藏）的 BuffID 列表（逗号分隔）；null 或空 = 默认全部显示。</summary>
        public string? BattleMonitorKeyTriggerHiddenBuffIds { get; set; }

        /// <summary>关键触发监控中「负面 Debuff 自动同步」开关：按抓包实时识别，不写死具体 Debuff 名称。</summary>
        public bool BattleMonitorKeyTriggerNegativeEnabled { get; set; } = true;

        /// <summary>冷却监控中取消勾选的 BuffID 列表（逗号分隔）；null 或空 = 全部默认勾选。</summary>
        public string? BattleMonitorCooldownHiddenBuffIds { get; set; }

        /// <summary>遮罩文字/整体缩放倍率（0.8~1.5），默认 1.0；由顶部「遮罩文字大小」滑块调节。</summary>
        public double BattleMonitorOverlayTextScale { get; set; } = 1.0;

        public double? BattleMonitorCooldownOverlayX { get; set; }
        public double? BattleMonitorCooldownOverlayY { get; set; }

        public double? BattleMonitorSeasonMarkOverlayX { get; set; }
        public double? BattleMonitorSeasonMarkOverlayY { get; set; }

        public double? BattleMonitorKeyTriggerOverlayX { get; set; }
        public double? BattleMonitorKeyTriggerOverlayY { get; set; }

        // ───────────── 冒险索引 · 任务追踪 ─────────────

        /// <summary>任务追踪设置：主界面按住 V 键追踪时长、主界面轮询间隔。</summary>
        public TrustStar.Models.AdventureIndex.QuestTrackingConfig QuestTracking { get; set; } = new();

        // ───────────── 冒险索引 · 不稳定空间 ─────────────

        /// <summary>不稳定空间设置：赛季商店购买（开关 / 每 N 次通关购买 / 商品序号 / 限购优先）。</summary>
        public TrustStar.Models.AdventureIndex.UnstableSpaceConfig UnstableSpace { get; set; } = new();

        // ───────────── 实时触发（自动剧情 + 不稳定空间）─────────────

        /// <summary>自动剧情：识别到 but_pass.bmp 时按 ESC 跳过对话。</summary>
        public bool RealtimeAutoStoryEnabled { get; set; } = true;

        /// <summary>不稳定空间实时触发总开关。</summary>
        public bool RealtimeUnstableSpaceEnabled { get; set; } = true;

        /// <summary>允许进入的不稳定空间副本场景 ID，逗号分隔；数据来自 Assets\Data\RealtimeTriggers\unstable_dungeons.json。</summary>
        public string RealtimeUnstableDungeonIds { get; set; } = "6024,6225,6424,6519,6529,6548,6568,6595,6618";

        /// <summary>不稳定空间入口触发区中心 X（世界坐标水平面，由坐标.pcapng 标定）。</summary>
        public double RealtimeEntranceCenterX { get; set; } = -17.055;

        /// <summary>不稳定空间入口触发区中心 Z（世界坐标水平面）。</summary>
        public double RealtimeEntranceCenterZ { get; set; } = 123.301;

        /// <summary>不稳定空间入口触发半径（XZ 平面，覆盖抓包全部 110 个可触发点并留余量）。</summary>
        public double RealtimeEntranceRadius { get; set; } = 3.5;

        /// <summary>自动 C 本：通过抓包获取副本读秒与开场通知，开场瞬间自动按人物面板键打开/关闭人物页（默认关闭，避免升级后自动按键）。</summary>
        public bool RealtimeDungeonOpeningEnabled { get; set; } = false;

        /// <summary>自动 C 本人物面板键：A–Z、0–9、F1–F12 共 48 个单键，默认 C；脚本不会修改游戏键位。</summary>
        public string RealtimeDungeonOpeningKey { get; set; } = DungeonOpeningKeyCatalog.DefaultKey;

        /// <summary>自动 C 本首按延迟（毫秒，0–400，默认 0）；修改后从下次读秒生效。</summary>
        public int RealtimeDungeonOpeningFirstDelayMs { get; set; } = 0;

        public const string RealtimeNotForegroundPause = "暂停等待";
        public const string RealtimeNotForegroundActivate = "临时置顶";

        /// <summary>
        /// 按键/点击需要执行但游戏窗口不在前台时的处理方式（所有自动化统一读取，见 IForegroundInputGuard）：
        /// 暂停等待（等回到前台再执行）或临时置顶（临时置顶执行后立即释放置顶，不归还焦点）。默认临时置顶；
        /// 旧版本配置值（「暂停并等待」「自动切回游戏并继续」）加载时一律升级为默认「临时置顶」。
        /// </summary>
        public string RealtimeNotForegroundAction { get; set; } = RealtimeNotForegroundActivate;

        /// <summary>
        /// 物理点击按下到抬起的保持毫秒数（默认 20ms）：部分游戏对过短按下间隔响应不稳定，可在配置中调大。
        /// </summary>
        public int ClickHoldMs { get; set; } = 20;

        // ───────────── 游星岛 · 异次元惩戒 ─────────────

        public const string YiciyuanModeAutoAttack = "自动攻击";
        public const string YiciyuanModeSilentAfk = "静默挂机";

        /// <summary>异次元惩戒开放时间开始（北京时间 HH:mm，默认 10:00）。</summary>
        public string YiciyuanOpenStart { get; set; } = "10:00";

        /// <summary>异次元惩戒开放时间结束（北京时间 HH:mm，默认 24:00 = 到当天结束）。</summary>
        public string YiciyuanOpenEnd { get; set; } = "24:00";

        /// <summary>异次元惩戒运行模式：自动攻击（默认）/ 静默挂机。</summary>
        public string YiciyuanRunMode { get; set; } = YiciyuanModeAutoAttack;

        public const string YiciyuanFarmModeWeekly = "1 刷周长模式";
        public const string YiciyuanFarmModeExp = "2 刷经验模式";

        /// <summary>异次元惩戒执行模式：1 刷周长模式（默认）/ 2 刷经验模式；两种模式各自记自己的执行次数。</summary>
        public string YiciyuanFarmMode { get; set; } = YiciyuanFarmModeWeekly;

        /// <summary>刷周长模式执行次数（默认 12 次；打完这么多轮自动停止）。</summary>
        public int YiciyuanWeeklyRunCount { get; set; } = 12;

        /// <summary>刷经验模式执行次数（默认 0 = 无限循环）。</summary>
        public int YiciyuanExpRunCount { get; set; } = 0;

        /// <summary>在游戏窗口内显示异次元惩戒状态遮罩（活动名 / 当前执行策略 / 当前执行进度），默认开启。</summary>
        public bool YiciyuanOverlayEnabled { get; set; } = true;

        /// <summary>异次元惩戒状态遮罩自定义位置 X（相对游戏客户区左上角，DIP）；null = 默认贴客户区右边。</summary>
        public double? YiciyuanOverlayX { get; set; }

        /// <summary>异次元惩戒状态遮罩自定义位置 Y（相对游戏客户区左上角，DIP）；null = 默认顶部偏移。</summary>
        public double? YiciyuanOverlayY { get; set; }

        // ───────────── 桌面分身 ─────────────

        /// <summary>桌面分身窗口设置：位置、置顶、自适应、保持宽高比、音频等。</summary>
        public TrustStar.Models.ChildSession.ChildSessionConfig ChildSession { get; set; } = new();

        // ───────────── 工具箱 · 开发者工具（移植自 TrustNTE）─────────────

        /// <summary>开发者工具（取色器 / 截图器 / 图像编辑器）配置。</summary>
        public TrustStar.Models.Toolkit.DevToolsConfig DevTools { get; set; } = new();

        // ───────────── 自动化 · 录制回放 ─────────────

        /// <summary>上次选择的录制模式：MacroOnly（录制宏）/ PositionOnly（录制定位）/ MacroPosition（录制宏+定位）。</summary>
        public string RecordMode { get; set; } = "MacroOnly";

        // ───────────── 快捷键（键鼠监听模式）─────────────

        /// <summary>快捷键绑定表：键为功能稳定 ID，值为虚拟键码与修饰键；未绑定的功能不占条目。</summary>
        public Dictionary<string, TrustStar.Models.Hotkey.HotKeyConfigItem> HotKeySettings { get; set; } = new();
    }
}