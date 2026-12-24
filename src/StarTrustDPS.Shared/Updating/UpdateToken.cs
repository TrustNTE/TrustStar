using System.Security.Cryptography;
using System.Text.Json;

namespace StarTrustDPS.Shared.Updating
{
    /// <summary>
    /// 更新清单令牌：HMAC-SHA256 签名 + 过期时间 + 域名白名单。
    /// 主程序与更新器共用同一份实现与密钥；令牌同时携带主程序与更新器两个更新通道（U/S 为主程序，UU/US 为更新器）。
    /// </summary>
    public static class UpdateToken
    {
        // 发布前替换本密钥即可轮换主程序 ↔ 更新器的签名。
        internal const string SharedKeyHex = "b6f1d3c9a7424e5f8c2b7d1a9e604f3b2c8a5d7e9f1b3c4d6e8a0b2c4d6e8f10";
        private static readonly byte[] Key = Convert.FromHexString(SharedKeyHex);

        private static readonly string[] AllowedHosts =
        {
            "github.com", "raw.githubusercontent.com", "objects.githubusercontent.com",
            "release-assets.githubusercontent.com", "mirrorchyan.com", "api.mirrorchyan.com",
            "localhost", "127.0.0.1"
        };

        private static readonly string[] AllowedSuffixes =
        {
            ".githubusercontent.com", ".mirrorchyan.com", ".myqcloud.com", ".tencentcos.cn"
        };

        public sealed class Payload
        {
            /// <summary>主程序版本。</summary>
            public string V { get; set; } = string.Empty;
            /// <summary>主程序安装包地址。</summary>
            public string U { get; set; } = string.Empty;
            /// <summary>主程序安装包 SHA256。</summary>
            public string S { get; set; } = string.Empty;
            /// <summary>令牌过期时间（Unix 秒）。</summary>
            public long E { get; set; }
            /// <summary>更新器版本（空 = 本次不要求更新更新器）。</summary>
            public string? UV { get; set; }
            /// <summary>更新器可执行文件地址。</summary>
            public string? UU { get; set; }
            /// <summary>更新器可执行文件 SHA256。</summary>
            public string? US { get; set; }
        }

        public static string Create(string version, string url, string sha256, TimeSpan lifetime,
            string? updaterVersion = null, string? updaterUrl = null, string? updaterSha256 = null)
        {
            ValidateDownloadUrl(url);
            if (!IsValidSha256(sha256))
                throw new ArgumentException("缺少有效的 SHA256 校验值。");

            var payload = new Payload
            {
                V = version ?? string.Empty,
                U = url,
                S = sha256.ToLowerInvariant(),
                E = DateTimeOffset.UtcNow.Add(lifetime).ToUnixTimeSeconds()
            };

            if (!string.IsNullOrWhiteSpace(updaterUrl))
            {
                ValidateDownloadUrl(updaterUrl);
                if (!IsValidSha256(updaterSha256))
                    throw new ArgumentException("更新器更新缺少有效的 SHA256 校验值。");
                payload.UV = updaterVersion ?? string.Empty;
                payload.UU = updaterUrl;
                payload.US = updaterSha256!.ToLowerInvariant();
            }

            byte[] data = JsonSerializer.SerializeToUtf8Bytes(payload);
            byte[] mac = HMACSHA256.HashData(Key, data);
            return Base64Url(data) + "." + Base64Url(mac);
        }

        public static bool TryParse(string? token, out Payload payload, out string error)
        {
            payload = new Payload();
            error = string.Empty;
            try
            {
                if (string.IsNullOrWhiteSpace(token))
                {
                    error = "缺少更新清单令牌，请从主程序启动更新。";
                    return false;
                }

                string[] parts = token.Split('.');
                if (parts.Length != 2)
                {
                    error = "更新清单令牌格式错误。";
                    return false;
                }

                byte[] data = FromBase64Url(parts[0]);
                byte[] mac = FromBase64Url(parts[1]);
                byte[] expected = HMACSHA256.HashData(Key, data);
                if (!CryptographicOperations.FixedTimeEquals(mac, expected))
                {
                    error = "更新清单签名校验失败，已中止更新。";
                    return false;
                }

                var parsed = JsonSerializer.Deserialize<Payload>(data);
                if (parsed == null)
                {
                    error = "更新清单为空。";
                    return false;
                }
                if (parsed.E <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                {
                    error = "更新清单已过期，请重新检查更新。";
                    return false;
                }
                if (!IsValidSha256(parsed.S))
                {
                    error = "更新清单中的 SHA256 非法。";
                    return false;
                }
                if (!IsAllowedUrl(parsed.U))
                {
                    error = "更新清单中的下载地址不合法。";
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(parsed.UU))
                {
                    if (!IsAllowedUrl(parsed.UU) || !IsValidSha256(parsed.US))
                    {
                        error = "更新清单中的更新器下载地址不合法。";
                        return false;
                    }
                }

                payload = parsed;
                return true;
            }
            catch (Exception ex)
            {
                error = "解析更新清单失败：" + ex.Message;
                return false;
            }
        }

        public static bool IsValidSha256(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length != 64) return false;
            foreach (char c in value)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        public static bool IsAllowedUrl(string? url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
            if (!IsAllowedHost(uri.Host)) return false;
            // 线上强制 HTTPS；本机回环地址允许 HTTP，便于本地联调更新流程。
            if (uri.Scheme == Uri.UriSchemeHttps) return true;
            return uri.Scheme == Uri.UriSchemeHttp &&
                   (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));
        }

        private static void ValidateDownloadUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                throw new ArgumentException("更新地址不是有效的绝对 URL。");
            if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
                throw new ArgumentException("更新地址必须使用 HTTPS。");
            if (!IsAllowedHost(uri.Host))
                throw new ArgumentException("更新地址主机不在白名单内。");
        }

        private static bool IsAllowedHost(string host)
        {
            foreach (var h in AllowedHosts)
                if (string.Equals(host, h, StringComparison.OrdinalIgnoreCase)) return true;
            foreach (var s in AllowedSuffixes)
                if (host.EndsWith(s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] FromBase64Url(string text)
        {
            string s = text.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
            }
            return Convert.FromBase64String(s);
        }
    }
}