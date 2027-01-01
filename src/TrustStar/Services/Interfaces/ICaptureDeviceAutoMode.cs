namespace TrustStar.Services.Interfaces
{
    /// <summary>
    /// 抓包网卡的自动识别模式：开启后由抓包引擎在后台探测承载游戏协议流量的网卡并自动切换。
    /// 手动选择的网卡仍会作为首选网卡和自动识别关闭后的恢复目标。
    /// </summary>
    public interface ICaptureDeviceAutoMode
    {
        /// <summary>是否启用自动识别抓包网卡；抓包运行中切换会立即生效。</summary>
        bool AutoSelectDevice { get; set; }

        /// <summary>当前实际抓包的网卡名称（Npcap 设备名）。</summary>
        string? ActiveDeviceName { get; }

        /// <summary>当前实际抓包的网卡显示名称。</summary>
        string? ActiveDeviceDescription { get; }

        /// <summary>当前实际抓包网卡发生变化时触发，可能在后台线程触发，订阅方自行切 UI 线程。</summary>
        event Action? ActiveDeviceChanged;
    }
}
