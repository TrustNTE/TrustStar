namespace StarTrustDPS.Helpers
{
    public static class VersionHelper
    {
        /// <summary>逐段比较版本号，remote 比 local 新返回 true。</summary>
        public static bool IsNewVersion(string? remoteVersion, string? localVersion)
        {
            if (string.IsNullOrWhiteSpace(remoteVersion)) return false;
            if (string.IsNullOrWhiteSpace(localVersion)) return true;
            try
            {
                string r = remoteVersion.Trim().TrimStart('v', 'V');
                string l = localVersion.Trim().TrimStart('v', 'V');
                int dashR = r.IndexOfAny(new[] { '-', '+' });
                if (dashR > 0) r = r[..dashR];
                int dashL = l.IndexOfAny(new[] { '-', '+' });
                if (dashL > 0) l = l[..dashL];

                var remoteParts = r.Split('.');
                var localParts = l.Split('.');
                int maxLen = Math.Max(remoteParts.Length, localParts.Length);
                for (int i = 0; i < maxLen; i++)
                {
                    int remoteNum = 0;
                    int localNum = 0;
                    if (i < remoteParts.Length) int.TryParse(remoteParts[i], out remoteNum);
                    if (i < localParts.Length) int.TryParse(localParts[i], out localNum);
                    if (remoteNum > localNum) return true;
                    if (remoteNum < localNum) return false;
                }
            }
            catch { }
            return false;
        }
    }
}