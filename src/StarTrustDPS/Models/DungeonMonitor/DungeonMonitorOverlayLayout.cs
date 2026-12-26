namespace StarTrustDPS.Models.DungeonMonitor
{
    /// <summary>
    /// 副本监控两套遮罩区域（队友列表区 / 敌人技能倒计时区）的默认布局与自适应规则。
    /// 位置为相对游戏客户区左上角的 DIP 偏移；默认都贴在客户区右边，用户按住 ALT 拖动后改为自定义偏移。
    /// </summary>
    public static class DungeonMonitorOverlayLayout
    {
        /// <summary>敌人技能倒计时区默认顶部偏移（贴右边）。</summary>
        public const double EnemyDefaultTopDip = 96;

        /// <summary>队友列表区默认顶部偏移（贴右边，排在敌人技能区下方）。</summary>
        public const double TeamDefaultTopDip = 300;

        /// <summary>敌人技能倒计时区宽度（DIP）。</summary>
        public const double EnemyPanelWidthDip = 300;

        /// <summary>队友列表每列的固定宽度（DIP）。</summary>
        public const double TeamColumnWidthDip = 148;

        /// <summary>队友列表卡片左右内边距合计（DIP）。</summary>
        public const double TeamCardPaddingDip = 20;

        /// <summary>队友列表最大列数。</summary>
        public const int TeamMaxColumns = 3;

        /// <summary>按队友人数计算列数：≤12 人 1 列，≤26 人 2 列，其余 3 列，保证 1~50 人时遮罩区域随人数自适应且不越出屏幕。</summary>
        public static int ComputeTeamColumns(int playerCount)
        {
            if (playerCount <= 12) return 1;
            if (playerCount <= 26) return 2;
            return TeamMaxColumns;
        }

        /// <summary>队友列表卡片总宽度（DIP）。</summary>
        public static double ComputeTeamPanelWidthDip(int playerCount)
        {
            return ComputeTeamColumns(playerCount) * TeamColumnWidthDip + TeamCardPaddingDip;
        }
    }
}