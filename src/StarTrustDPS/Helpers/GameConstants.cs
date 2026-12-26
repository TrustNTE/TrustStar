namespace StarTrustDPS.Helpers
{
    /// <summary>《星痕共鸣》与 WeGame 启动相关的常量。</summary>
    public static class GameConstants
    {
        /// <summary>游戏本体进程名（不带 .exe），与 GameWindowFinder 保持一致。</summary>
        public const string GameProcessName = "Star";

        /// <summary>WeGame 主程序文件名。</summary>
        public const string WeGameExe = "wegame.exe";

        /// <summary>WeGame 启动参数：跳过商店页，直接打开《星痕共鸣》启动页。</summary>
        public const string StartForArgument = "/StartFor=2001991";
    }
}