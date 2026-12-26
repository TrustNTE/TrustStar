using Microsoft.Win32;
using System.IO;

namespace StarTrustDPS.Helpers
{
    /// <summary>
    /// 从注册表探测 WeGame 安装路径（不写死安装目录）。
    /// 依次查：卸载信息（DisplayName 精确等于 WeGame）→ wegame:// 协议注册 → Tencent\WeGame 键。
    /// 所有候选都必须指向真实存在的 wegame.exe，避免把「伊莫WeGame版」之类的游戏项误判为 WeGame 本体。
    /// </summary>
    public static class RegistryHelper
    {
        private static readonly RegistryView[] Views = { RegistryView.Registry64, RegistryView.Registry32 };
        private static readonly RegistryHive[] Hives = { RegistryHive.LocalMachine, RegistryHive.CurrentUser };

        /// <summary>从注册表查找 wegame.exe 的完整路径；找不到返回 null。</summary>
        public static string? FindWeGamePath()
        {
            string? fromUninstall = FindFromUninstallEntries();
            if (fromUninstall != null) return fromUninstall;

            string? fromProtocol = FindFromProtocolRegistration();
            if (fromProtocol != null) return fromProtocol;

            return FindFromTencentKey();
        }

        // 1) 「程序和功能」卸载项：本机实测 DisplayIcon = C:\...\wegame.exe，UninstallString 指向同目录
        private static string? FindFromUninstallEntries()
        {
            foreach (var hive in Hives)
            {
                foreach (var view in Views)
                {
                    try
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                        if (uninstall == null) continue;

                        foreach (var subName in uninstall.GetSubKeyNames())
                        {
                            using var sub = uninstall.OpenSubKey(subName);
                            if (sub == null) continue;

                            string displayName = (sub.GetValue("DisplayName") as string ?? string.Empty).Trim();
                            // 精确匹配 WeGame 本体，不能只 Contains("wegame")（会把各游戏的 WeGame 版算进来）
                            if (!string.Equals(displayName, "WeGame", StringComparison.OrdinalIgnoreCase)) continue;

                            string? exe = ResolveWeGameFromUninstallEntry(sub);
                            if (exe != null) return exe;
                        }
                    }
                    catch
                    {
                        // 注册表项不可读时继续尝试下一个位置
                    }
                }
            }
            return null;
        }

        private static string? ResolveWeGameFromUninstallEntry(RegistryKey sub)
        {
            // DisplayIcon：如 C:\...\wegame.exe 或 "C:\...\wegame.exe",0
            string? exe = ExtractExePath(sub.GetValue("DisplayIcon") as string);
            if (IsWeGameExe(exe)) return exe;

            // InstallLocation：目录 + wegame.exe（部分机器 / 旧版本才有该值）
            exe = CandidateFromDir((sub.GetValue("InstallLocation") as string)?.Trim().Trim('"'));
            if (IsWeGameExe(exe)) return exe;

            // UninstallString：同目录下找 wegame.exe
            string? uninstallExe = ExtractExePath(sub.GetValue("UninstallString") as string);
            if (!string.IsNullOrWhiteSpace(uninstallExe))
            {
                exe = CandidateFromDir(Path.GetDirectoryName(uninstallExe));
                if (IsWeGameExe(exe)) return exe;
            }
            return null;
        }

        // 2) wegame:// 协议注册：shell\open\command = "C:\...\wegame.exe" "%1"，DefaultIcon 也指向 wegame.exe
        private static string? FindFromProtocolRegistration()
        {
            string[] valuePaths =
            {
                @"SOFTWARE\Classes\wegame\shell\open\command",
                @"SOFTWARE\Classes\wegame\DefaultIcon"
            };

            foreach (var hive in Hives)
            {
                foreach (var view in Views)
                {
                    try
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                        foreach (var valuePath in valuePaths)
                        {
                            using var key = baseKey.OpenSubKey(valuePath);
                            string? exe = ExtractExePath(key?.GetValue(null) as string);
                            if (IsWeGameExe(exe)) return exe;
                        }
                    }
                    catch
                    {
                        // 忽略并继续
                    }
                }
            }
            return null;
        }

        // 3) 旧版 / 绿色版可能写在 Tencent\WeGame 键下（值可能是目录或完整 exe 路径）
        private static string? FindFromTencentKey()
        {
            foreach (var hive in Hives)
            {
                foreach (var view in Views)
                {
                    try
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                        using var key = baseKey.OpenSubKey(@"SOFTWARE\Tencent\WeGame");
                        if (key == null) continue;

                        foreach (var valueName in key.GetValueNames())
                        {
                            string? raw = key.GetValue(valueName) as string;
                            string? exe = ExtractExePath(raw) ?? CandidateFromDir(raw);
                            if (IsWeGameExe(exe)) return exe;
                        }
                    }
                    catch
                    {
                        // 忽略并继续
                    }
                }
            }
            return null;
        }

        /// <summary>从命令行 / 图标路径中取出 exe 路径：去掉引号、参数和 ",0" 图标序号。</summary>
        private static string? ExtractExePath(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();

            if (s.StartsWith('"'))
            {
                int end = s.IndexOf('"', 1);
                if (end > 1) s = s.Substring(1, end - 1);
            }
            else
            {
                int exeIdx = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                if (exeIdx >= 0) s = s.Substring(0, exeIdx + 4);
            }

            int comma = s.LastIndexOf(',');
            if (comma > 0 && int.TryParse(s.AsSpan(comma + 1).Trim(), out _))
                s = s.Substring(0, comma);

            s = s.Trim().Trim('"');
            return s.Length > 0 ? s : null;
        }

        private static string? CandidateFromDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            string candidate = Path.Combine(dir.Trim().Trim('"'), GameConstants.WeGameExe);
            return File.Exists(candidate) ? candidate : null;
        }

        private static bool IsWeGameExe(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                return File.Exists(path) &&
                       string.Equals(Path.GetFileName(path), GameConstants.WeGameExe, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}