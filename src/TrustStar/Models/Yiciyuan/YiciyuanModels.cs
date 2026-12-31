namespace TrustStar.Models.Yiciyuan
{
    /// <summary>
    /// 异次元惩戒自动化运行阶段。
    /// 主流程：等开放时间（默认北京时间 10:00–24:00）→ 判位（是否在 NPC 咪夏附近）→ 不在附近就统一导航
    /// （ESC → 前往嘉年华 → 切换到异次元 → 异次元活动界面 → 立即前往 → 导航）→ 等 F 交互 → 按 F 报名
    /// → 等 0x05 进场 → 走到木桩 → 等开局 → 战斗 → 等结束/0x05 出场 → 150s 冷却 → 重新判位循环。
    /// </summary>
    public enum YiciyuanState
    {
        /// <summary>未启动。</summary>
        Stopped,

        /// <summary>不在开放时间（默认北京时间 10:00–24:00），等待窗口开启。</summary>
        WaitingOpenWindow,

        /// <summary>判位：在 NPC 咪夏附近 → 等 F 交互；不在附近 → 统一导航去 NPC。</summary>
        DecidingBranch,

        /// <summary>不在 NPC 附近：ESC → 前往嘉年华 → 异次元 → 立即前往 → 导航，等自动寻路到 NPC 咪夏。</summary>
        NavigatingToNpc,

        /// <summary>已在 NPC 附近，等 F 交互（NPC 旁一圈内即可交互，不需要提示模板）。</summary>
        WaitingInteract,

        /// <summary>已按 F，等进场读秒 / 进场传送 / 报名失败提示。</summary>
        Registering,

        /// <summary>已读到读秒（1004452），等 0x05(295) 进场传送落地。</summary>
        WaitingTeleportIn,

        /// <summary>已进场落地，WASD 走到木桩旁（按自身坐标闭环）。</summary>
        MovingToDummy,

        /// <summary>已到木桩旁，等 1004453「开始」。</summary>
        WaitingGameStart,

        /// <summary>战斗中：技能 1/2 冷却好就放、否则左键普攻；静默挂机模式不发送任何输入。</summary>
        Fighting,

        /// <summary>已结束（1004454），等 0x05(298) 出场传送。</summary>
        WaitingGameEnd,

        /// <summary>报名冷却：从报名成功起 150 秒，同时 WASD 走回 NPC 咪夏身边。</summary>
        Cooldown,

        /// <summary>流程中止（缺模板 / 导航超时 / WASD 走位超时等），等待用户处理后重新启动。</summary>
        Faulted,
    }

    /// <summary>判位结果：只按到 NPC 咪夏的距离分「在附近 / 不在附近」，不再区分游星岛或别的地图。</summary>
    public enum YiciyuanBranch
    {
        Unknown,

        /// <summary>在 NPC 咪夏附近 → 直接等 F 报名。</summary>
        InNpcRange,

        /// <summary>不在 NPC 咪夏附近 → 走统一活动导航（ESC → 前往嘉年华 → 异次元 → 立即前往 → 导航）。</summary>
        NotNearNpc,
    }

    /// <summary>异次元惩戒自动化运行模式。</summary>
    public enum YiciyuanRunMode
    {
        /// <summary>1 自动攻击：完整流程 + 战斗中技能 1/2 冷却好就放、否则左键普攻。</summary>
        AutoAttack,

        /// <summary>2 静默挂机：完整流程，但战斗阶段不发送任何按键 / 点击（只挂进场时长）。</summary>
        SilentAfk,
    }

    /// <summary>世界坐标（米，与 0x2e attr 52 / 0x05 传送落点同一口径）。</summary>
    public readonly record struct WorldPoint(float X, float Y, float Z)
    {
        /// <summary>水平面（XZ）距离，忽略高度差。</summary>
        public double DistanceXZ(WorldPoint other)
        {
            double dx = X - other.X;
            double dz = Z - other.Z;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        public double DistanceXZ(float x, float z)
        {
            double dx = X - x;
            double dz = Z - z;
            return Math.Sqrt(dx * dx + dz * dz);
        }
    }

    /// <summary>
    /// 异次元惩戒的全部事实常量：解包数据（NpcTable / InteractBtnTable / 任务文案）+ 抓包实测（0x05 / 0x08 / 0x3006）。
    /// 抓包文件：D:\星痕共鸣\TrustStar\UDP\异次元惩戒.pcapng；解包资料：《异次元惩戒_完整解包资料.md》。
    /// </summary>
    public static class YiciyuanFacts
    {
        // ───────────── 场景 / NPC / 实体 ─────────────

        /// <summary>游星岛场景基础 ID（scene_catalog.json：{id:11,name:'游星岛'}）。</summary>
        public const int YouxingdaoSceneId = 11;

        /// <summary>NPC 咪夏：NpcTable 5005006。</summary>
        public const int NpcMixiaEntityId = 5005006;

        /// <summary>交互按钮：InteractBtnTable 500106「报名【异次元惩戒】」（0x51 f2=500106 抓包实测）。</summary>
        public const int InteractButtonId = 500106;

        /// <summary>木桩实体 UUID（0x2D 受击目标 / 0x3006 技能目标 f9）。</summary>
        public const long DummyUuid = 19071040;

        /// <summary>报名冷却 Buff：681702（150 秒，每位玩家独立计算；两份抓包都没下发过该 buff）。</summary>
        public const int CooldownBuffId = 681702;

        /// <summary>
        /// 报名冷却时长：150 秒。解包文案「每位冒险者报名成功 150 秒后可再次报名」→ 从「报名成功」时刻起算
        /// （抓到 1004452 读秒 / 0x05 进场即成功），不是从被传送出场起算。
        /// </summary>
        public const long RegisterCooldownMs = 150_000;

        // ───────────── 关键坐标（解包 + 抓包 0x05 落点）─────────────

        /// <summary>NPC 咪夏坐标（NpcTable 5005006）：(365.97, 60.15, 108.79)。</summary>
        public static readonly WorldPoint NpcMixiaPos = new(365.97f, 60.15f, 108.79f);

        /// <summary>木桩刷新点：(376.75, 60.21, 115.16)。</summary>
        public static readonly WorldPoint DummyPos = new(376.75f, 60.21f, 115.16f);

        /// <summary>活动内落点（0x05 进场 295 抓包实测）：(372.81, 60.21, 112.77)。</summary>
        public static readonly WorldPoint TeleportInPos = new(372.81f, 60.21f, 112.77f);

        /// <summary>结束后传送落点（0x05 出场 298 抓包实测）：(366.80, 60.15, 103.40)，在咪夏南侧约 5.45m。</summary>
        public static readonly WorldPoint TeleportOutPos = new(366.80f, 60.15f, 103.40f);

        // ───────────── 0x05 传送类型 ─────────────

        /// <summary>0x05 传送类型：295 = 异次元惩戒进场。</summary>
        public const int TeleportTypeEnter = 295;

        /// <summary>0x05 传送类型：298 = 异次元惩戒出场。</summary>
        public const int TeleportTypeExit = 298;

        // ───────────── 技能 ─────────────

        /// <summary>临时技能 5250 = 脚踢。</summary>
        public const int SkillKickId = 5250;

        /// <summary>临时技能 5251 = 拳打。</summary>
        public const int SkillPunchId = 5251;

        // ───────────── 0x08 ShowMessage 消息 ID ─────────────

        /// <summary>1004452：服务端每秒推送「异次元惩戒 N 秒后开始」（args[0] = 剩余秒数，抓包 9→1）。</summary>
        public const string MsgCountdown = "1004452";

        /// <summary>1004453：活动开始（抓包 13.01s）。</summary>
        public const string MsgStart = "1004453";

        /// <summary>1004454：活动结束（抓包 72.01s）。</summary>
        public const string MsgEnd = "1004454";

        /// <summary>1004604：结算 / 即将传送出场（抓包 82.12s）。</summary>
        public const string MsgSettle = "1004604";

        /// <summary>1004455：入口道具提示「脚踢充能加快」（同一活动内可重复触发）。</summary>
        public const string MsgExtraKickCharge = "1004455";

        /// <summary>1004457：入口道具提示「必掉大游星」。</summary>
        public const string MsgExtraBigStarDrop = "1004457";

        /// <summary>7621：「当前活动无法报名，请稍后在等待阶段报名。」——不在等待阶段，不是冷却。</summary>
        public const string MsgNotInWaitStage = "7621";

        /// <summary>16003013：报名冷却中提示（真正冷却提示；本包 0 命中）。</summary>
        public const string MsgRegisterCooldown = "16003013";

        // ───────────── 按 F 三条件的抓包判据（两份完整流程抓包实测） ─────────────

        /// <summary>
        /// 活动附近玩家统计半径（米）：以 NPC 咪夏为中心 30m 内，或处于场地内（距木桩 ≤ FieldOccupyRadiusMeters）的其他玩家都计入。
        /// </summary>
        public const double ActivityNearbyRadiusMeters = 30.0;

        // ───────────── 单轮奖励（按截图固定值估算，抓包确认前仅用于报告统计）─────────────

        /// <summary>单轮完成奖励：远星巡游共鸣印记 ×5。</summary>
        public const long RewardResonanceMarkPerRun = 5;

        /// <summary>单轮完成奖励：游星纪念章 ×6000。</summary>
        public const long RewardCommemorativeMedalPerRun = 6000;

        /// <summary>单轮完成奖励：远星巡游赛季经验 ×200000。</summary>
        public const long RewardSeasonExpPerRun = 200000;

        /// <summary>
        /// 判定「场地里有人」的水平距离（米）：其他玩家实体（0x06 快照 / 0x2d 增量 attr 52）最近坐标距木桩 ≤ 该值算占用。
        /// 实测：场地内打木桩的玩家距木桩 0.9–6.8m，出场被传送到出场落点后距木桩 15.4m；NPC 咪夏距木桩 12.5m。
        /// </summary>
        public const double FieldOccupyRadiusMeters = 8.0;

        /// <summary>
        /// 场地占用判定的「玩家存活」超时（毫秒）：其他玩家在场时每 0.1–1 秒就有 0x2d 增量，
        /// 超过该时间一条增量都没有就当他已经不在场景里，不再算占用。
        /// </summary>
        public const long FieldPlayerStaleMs = 30_000;

        /// <summary>木桩（UUID 19071040）attr 11 = 9：活动结束阶段（结束到出场约 10 秒，1004454 结束）。</summary>
        public const int DummyStateEndStage = 9;

        /// <summary>木桩 attr 11 = 12：出场阶段（约 1 秒后 attr 11 / 720–723 清空，场地空出）。</summary>
        public const int DummyStateExitStage = 12;

        // ───────────── 距离阈值（TODO：待用户确认数值）─────────────

        /// <summary>判定「在 NPC 附近 / 可交互」的水平距离阈值（米）。</summary>
        public const double NpcArriveRadiusMeters = 2.5;

        /// <summary>WASD 主动走向 NPC 时的收步半径（米）：比交互判定 2.5m 更紧，避免停在交互边缘。</summary>
        public const double NpcWalkStopRadiusMeters = 1.8;

        /// <summary>判定「已到木桩旁」的水平距离阈值（米）。</summary>
        public const double DummyArriveRadiusMeters = 2.0;

        // ───────────── 键位 ─────────────

        /// <summary>交互 / 报名键：F。</summary>
        public const ushort VkF = 0x46;

        /// <summary>打开活动入口面板的按键：ESC（不在 NPC 附近时先按 ESC 再走活动导航）。</summary>
        public const ushort EscKeyVirtualKey = 0x1B;

        /// <summary>WASD 走位按键：W 前进。</summary>
        public const ushort WalkForwardKeyVirtualKey = 0x57;

        /// <summary>WASD 走位按键：A 左。</summary>
        public const ushort WalkLeftKeyVirtualKey = 0x41;

        /// <summary>WASD 走位按键：S 后退。</summary>
        public const ushort WalkBackKeyVirtualKey = 0x53;

        /// <summary>WASD 走位按键：D 右。</summary>
        public const ushort WalkRightKeyVirtualKey = 0x44;

        /// <summary>TODO(待确认)：技能 1（5250 脚踢）按键，暂按 '1'。</summary>
        public const ushort KickKeyVirtualKey = 0x31;

        /// <summary>TODO(待确认)：技能 2（5251 拳打）按键，暂按 '2'。</summary>
        public const ushort PunchKeyVirtualKey = 0x32;

        // ───────────── 攻击节奏（抓包 0x3006 实测）─────────────

        /// <summary>5250 实测最短施放间隔 1.59s（12 次施放），先按 1.6s 当作冷却。</summary>
        public const int KickIntervalMs = 1600;

        /// <summary>5251 实测连发间隔约 0.1s / 发（324 次），按 120ms 连点。</summary>
        public const int PunchIntervalMs = 120;

        /// <summary>左键普攻兜底间隔（技能 1/2 都在冷却时点）。</summary>
        public const int LeftClickIntervalMs = 120;

        /// <summary>左键普攻点击位置：1080P 逻辑坐标（TODO：待确认点屏幕中心是否可触发普攻）。</summary>
        public const double AttackClickLogicalX = 960;

        public const double AttackClickLogicalY = 540;
    }

    /// <summary>自动化只读快照（服务写、UI 读）。</summary>
    public sealed class YiciyuanSnapshot
    {
        public bool IsRunning { get; init; }
        public YiciyuanState State { get; init; }
        public YiciyuanBranch Branch { get; init; }
        public YiciyuanRunMode Mode { get; init; }

        /// <summary>已完成轮数（从被传送出场算一轮结束）。</summary>
        public int Round { get; init; }

        /// <summary>本次启动的执行次数目标（0 = 无限循环；刷周长默认 12，刷经验默认 0）。</summary>
        public int TargetRounds { get; init; }

        /// <summary>本轮任务的执行模式文本（1 刷周长模式 / 2 刷经验模式）。</summary>
        public string FarmModeText { get; init; } = string.Empty;

        /// <summary>报名冷却剩余毫秒（仅 Cooldown 阶段有意义，其它阶段为 0）。</summary>
        public long CooldownRemainMs { get; init; }

        /// <summary>到 NPC 咪夏的当前水平距离（米，位置未知为 -1）。</summary>
        public double DistanceToNpc { get; init; } = -1;

        /// <summary>到木桩的当前水平距离（米，位置未知为 -1）。</summary>
        public double DistanceToDummy { get; init; } = -1;

        /// <summary>本场战斗已按技能 1（脚踢）次数。</summary>
        public int KickCasts { get; init; }

        /// <summary>本场战斗已按技能 2（拳打）次数。</summary>
        public int PunchCasts { get; init; }

        /// <summary>最近一条流程说明 / 错误原因。</summary>
        public string LastMessage { get; init; } = string.Empty;

        public string StateText => DescribeState(State);

        public string BranchText => Branch switch
        {
            YiciyuanBranch.InNpcRange => "在 NPC 附近",
            YiciyuanBranch.NotNearNpc => "不在 NPC 附近（去 NPC）",
            _ => "未判位",
        };

        public static string DescribeState(YiciyuanState state) => state switch
        {
            YiciyuanState.Stopped => "未启动",
            YiciyuanState.WaitingOpenWindow => "等待开放时间",
            YiciyuanState.DecidingBranch => "判位中",
            YiciyuanState.NavigatingToNpc => "地图导航去 NPC",
            YiciyuanState.WaitingInteract => "等 F 交互提示",
            YiciyuanState.Registering => "已按 F，等进场",
            YiciyuanState.WaitingTeleportIn => "等进场传送",
            YiciyuanState.MovingToDummy => "走向木桩",
            YiciyuanState.WaitingGameStart => "等活动开始",
            YiciyuanState.Fighting => "战斗中",
            YiciyuanState.WaitingGameEnd => "等结束/出场传送",
            YiciyuanState.Cooldown => "报名冷却中",
            YiciyuanState.Faulted => "已中止（需处理）",
            _ => state.ToString(),
        };
    }
}