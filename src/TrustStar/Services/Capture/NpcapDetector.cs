using System;
using System.IO;

namespace TrustStar.Services.Capture
{
    /// <summary>检测 Npcap 抓包驱动是否已安装：以 SharpPcap 依赖的 wpcap.dll 是否存在为判据。</summary>
    public static class NpcapDetector
    {
        public const string DownloadUrl = "https://npcap.com/#download";

        public static bool IsInstalled() => IsInstalled(Environment.SystemDirectory);

        /// <summary>按指定系统目录检测 Npcap（System32\Npcap\wpcap.dll），便于单元测试覆盖。</summary>
        public static bool IsInstalled(string? systemDirectory)
        {
            if (string.IsNullOrWhiteSpace(systemDirectory)) return false;
            return File.Exists(Path.Combine(systemDirectory, "Npcap", "wpcap.dll"));
        }
    }
}
