using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace StarTrustDPS.Helpers
{
    /// <summary>设备唯一标识（CPU + MAC + 机器名 MD5），用于灰度发布分桶。</summary>
    public static class DeviceIdHelper
    {
        private static string? _cachedId;

        public static string GetDeviceId()
        {
            if (_cachedId != null) return _cachedId;

            string raw = GetCpuId() + GetMacAddress() + Environment.MachineName;
            var hash = MD5.HashData(Encoding.UTF8.GetBytes(raw));
            _cachedId = Convert.ToHexString(hash);
            return _cachedId;
        }

        private static string GetCpuId()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                return key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? "UnknownCPU";
            }
            catch { return "UnknownCPU"; }
        }

        private static string GetMacAddress()
        {
            try
            {
                var mac = string.Empty;
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus == OperationalStatus.Up)
                    {
                        mac += nic.GetPhysicalAddress().ToString();
                        break;
                    }
                }
                return string.IsNullOrEmpty(mac) ? "UnknownMAC" : mac;
            }
            catch { return "UnknownMAC"; }
        }
    }
}