using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PacketDotNet;
using SharpPcap;
using SharpPcap.LibPcap;
using TrustStar.Services.Interfaces;
using TrustStar.Services.Protocol;

namespace TrustStar.Services.Capture
{
    /// <summary>探测阶段缓存的原始数据包，用于切换网卡后回放到抓包解析链路，避免漏掉首帧。</summary>
    public sealed class RawPacketSnapshot
    {
        public string FlowKey { get; init; } = string.Empty;
        public byte[] Data { get; init; } = Array.Empty<byte>();
        public LinkLayers LinkLayerType { get; init; }
    }

    /// <summary>单张网卡的探测结果。</summary>
    public sealed class CaptureDeviceProbeResult
    {
        public string DeviceName { get; init; } = string.Empty;
        public string DeviceDescription { get; init; } = string.Empty;
        public int GamePacketHits { get; init; }
        public int TcpPacketCount { get; init; }
        public int ParseErrors { get; init; }
        public IReadOnlyList<RawPacketSnapshot> BufferedPackets { get; init; } = Array.Empty<RawPacketSnapshot>();
    }

    /// <summary>从多张候选网卡的探测结果中选择承载游戏协议流量最多的一张。</summary>
    public static class CaptureDeviceProbeSelector
    {
        public static CaptureDeviceProbeResult? SelectBest(IReadOnlyList<CaptureDeviceProbeResult?>? results)
        {
            if (results == null || results.Count == 0) return null;

            CaptureDeviceProbeResult? best = null;
            for (int i = 0; i < results.Count; i++)
            {
                CaptureDeviceProbeResult? current = results[i];
                if (current == null || current.GamePacketHits <= 0 || string.IsNullOrWhiteSpace(current.DeviceName))
                    continue;
                if (best == null || current.GamePacketHits > best.GamePacketHits)
                    best = current;
            }
            return best;
        }
    }

    /// <summary>
    /// 同时短暂监听除当前抓包网卡之外的 Npcap 网卡，按游戏协议签名命中次数判断哪张网卡承载了真实游戏流量。
    /// 仅在后台线程运行，探测期间缓存命中连接的原始包供切换后回放。
    /// </summary>
    public static class CaptureDeviceProbe
    {
        private static readonly object DeviceListGate = new();

        /// <summary>
        /// 刷新并返回当前 Npcap 网卡快照。开启梯子后新出现的 TUN/虚拟网卡只有刷新列表后才会被枚举到。
        /// </summary>
        internal static LibPcapLiveDevice[] GetFreshDevices(ILogService? log)
        {
            lock (DeviceListGate)
            {
                try
                {
                    LibPcapLiveDeviceList.Instance.Refresh();
                }
                catch (Exception ex)
                {
                    log?.LogDebug($"[DPS] 刷新网卡列表失败，使用缓存列表：{ex.GetType().Name}: {ex.Message}");
                }
                return LibPcapLiveDeviceList.Instance.ToArray();
            }
        }

        public static async Task<IReadOnlyList<CaptureDeviceProbeResult>> ProbeDevicesAsync(
            string? excludeDeviceName,
            TimeSpan duration,
            CancellationToken cancellationToken,
            ILogService log)
        {
            ArgumentNullException.ThrowIfNull(log);
            if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(duration));
            cancellationToken.ThrowIfCancellationRequested();

            LibPcapLiveDevice[] devices;
            try
            {
                devices = GetFreshDevices(log);
            }
            catch (Exception ex)
            {
                log.LogDebug($"[DPS] 自动识别网卡枚举失败：{ex.GetType().Name}: {ex.Message}");
                return Array.Empty<CaptureDeviceProbeResult>();
            }

            var sessions = new List<ProbeSession>();
            try
            {
                foreach (LibPcapLiveDevice dev in devices)
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    if (!string.IsNullOrWhiteSpace(excludeDeviceName) &&
                        string.Equals(dev.Name, excludeDeviceName, StringComparison.Ordinal))
                        continue;
                    TryOpenProbeDevice(dev, sessions, log);
                }

                if (sessions.Count == 0)
                    return Array.Empty<CaptureDeviceProbeResult>();

                await Task.Delay(duration, cancellationToken).ConfigureAwait(false);
                return sessions.Select(session => session.BuildResult()).ToList();
            }
            finally
            {
                foreach (ProbeSession session in sessions)
                    session.Close(log);
            }
        }

        private static void TryOpenProbeDevice(LibPcapLiveDevice dev, List<ProbeSession> sessions, ILogService log)
        {
            var session = new ProbeSession(dev.Name, SafeDescription(dev));
            PacketArrivalEventHandler? handler = null;
            try
            {
                dev.Open(new DeviceConfiguration { Immediate = true, ReadTimeout = 100 });
                dev.Filter = "ip and tcp";
                handler = (_, e) => session.HandlePacket(e);
                dev.OnPacketArrival += handler;
                dev.StartCapture();
                session.Attach(dev, handler);
                sessions.Add(session);
            }
            catch (Exception ex)
            {
                if (handler != null)
                {
                    try { dev.OnPacketArrival -= handler; }
                    catch (Exception unsubEx) { log.LogDebug($"[DPS] 自动识别网卡清理事件失败：{unsubEx.Message}"); }
                }
                try
                {
                    if (dev.Opened)
                    {
                        dev.StopCapture();
                        dev.Close();
                    }
                }
                catch (Exception closeEx)
                {
                    log.LogDebug($"[DPS] 自动识别网卡关闭失败：{closeEx.Message}");
                }
                log.LogDebug($"[DPS] 自动识别网卡探测打开失败：{SafeDescription(dev)}，{ex.GetType().Name}: {ex.Message}");
            }
        }

        private static string SafeDescription(LibPcapLiveDevice device)
        {
            try
            {
                return string.IsNullOrWhiteSpace(device.Description) ? device.Name : device.Description;
            }
            catch (Exception)
            {
                return device.Name ?? string.Empty;
            }
        }

        private sealed class ProbeSession
        {
            private const int MaxBufferedPackets = 1200;
            private const int MaxBufferedBytes = 4 * 1024 * 1024;

            private readonly object _sync = new();
            private readonly string _deviceName;
            private readonly string _deviceDescription;
            private readonly Queue<RawPacketSnapshot> _bufferedPackets = new();
            private readonly HashSet<string> _matchedFlows = new(StringComparer.Ordinal);
            private long _bufferedBytes;
            private int _gamePacketHits;
            private int _tcpPacketCount;
            private int _parseErrors;
            private LibPcapLiveDevice? _device;
            private PacketArrivalEventHandler? _handler;

            public ProbeSession(string deviceName, string deviceDescription)
            {
                _deviceName = deviceName;
                _deviceDescription = deviceDescription;
            }

            public void Attach(LibPcapLiveDevice device, PacketArrivalEventHandler handler)
            {
                _device = device;
                _handler = handler;
            }

            public void HandlePacket(PacketCapture capture)
            {
                try
                {
                    RawCapture packet = capture.GetPacket();
                    byte[] data = packet.Data;
                    if (!GameTrafficDetector.TryExtractTcpPayload(data, packet.LinkLayerType, out TcpPayloadSegment segment))
                        return;

                    Interlocked.Increment(ref _tcpPacketCount);
                    bool isGameTraffic = GameTrafficDetector.ContainsGameTrafficPayload(segment.Payload);
                    if (isGameTraffic)
                    {
                        Interlocked.Increment(ref _gamePacketHits);
                        lock (_sync) _matchedFlows.Add(segment.FlowKey);
                    }

                    lock (_sync)
                    {
                        var snapshot = new RawPacketSnapshot
                        {
                            FlowKey = segment.FlowKey,
                            Data = data.AsSpan().ToArray(),
                            LinkLayerType = packet.LinkLayerType
                        };
                        _bufferedPackets.Enqueue(snapshot);
                        _bufferedBytes += snapshot.Data.Length;
                        while ((_bufferedPackets.Count > MaxBufferedPackets || _bufferedBytes > MaxBufferedBytes)
                               && _bufferedPackets.Count > 0)
                        {
                            RawPacketSnapshot removed = _bufferedPackets.Dequeue();
                            _bufferedBytes -= removed.Data.Length;
                        }
                    }
                }
                catch (Exception)
                {
                    // 单个坏包不影响其它候选网卡的探测统计，计数用于整体探测失败时诊断
                    Interlocked.Increment(ref _parseErrors);
                }
            }

            public CaptureDeviceProbeResult BuildResult()
            {
                lock (_sync)
                {
                    List<RawPacketSnapshot> replay = _bufferedPackets
                        .Where(packet => _matchedFlows.Contains(packet.FlowKey))
                        .ToList();
                    return new CaptureDeviceProbeResult
                    {
                        DeviceName = _deviceName,
                        DeviceDescription = _deviceDescription,
                        GamePacketHits = Volatile.Read(ref _gamePacketHits),
                        TcpPacketCount = Volatile.Read(ref _tcpPacketCount),
                        ParseErrors = Volatile.Read(ref _parseErrors),
                        BufferedPackets = replay
                    };
                }
            }

            public void Close(ILogService log)
            {
                LibPcapLiveDevice? device = _device;
                PacketArrivalEventHandler? handler = _handler;
                _device = null;
                _handler = null;
                if (device == null) return;

                if (handler != null)
                {
                    try { device.OnPacketArrival -= handler; }
                    catch (Exception ex) { log.LogDebug($"[DPS] 自动识别网卡取消事件订阅失败：{ex.Message}"); }
                }
                try
                {
                    if (device.Opened) device.StopCapture();
                }
                catch (Exception ex)
                {
                    log.LogDebug($"[DPS] 自动识别网卡停止探测失败：{ex.Message}");
                }
                try
                {
                    if (device.Opened) device.Close();
                }
                catch (Exception ex)
                {
                    log.LogDebug($"[DPS] 自动识别网卡关闭探测失败：{ex.Message}");
                }
            }
        }
    }
}
