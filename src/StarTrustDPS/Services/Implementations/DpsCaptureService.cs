using System.Net;
using System.Net.Sockets;
using SharpPcap;
using SharpPcap.LibPcap;
using StarTrustDPS.Services.Interfaces;
using StarTrustDPS.Services.Protocol;

namespace StarTrustDPS.Services.Implementations
{
    /// <summary>
    /// 抓包 + TCP 流重组 + 协议解码 + 统计快照。对照 StarResonanceDPS main.js 的抓包流程，
    /// 链路层/IP 分片解析沿用 TrustNTE PacketCaptureHub 的成熟算法。
    /// </summary>
    public sealed class DpsCaptureService : IDpsEngine, IDisposable
    {
        private readonly ILogService _log;
        private readonly DpsStatistics _stats;
        private readonly PacketProcessor _processor;

        private LibPcapLiveDevice? _device;
        private System.Threading.Timer? _statsTimer;
        private System.Threading.Timer? _cleanupTimer;
        private volatile bool _isCapturing;
        private volatile int _dummySeconds = 180;

        // TCP 流重组状态（对照 main.js _data / tcp_next_seq / tcp_cache / current_server）
        private readonly object _tcpLock = new();
        private string _currentServer = string.Empty;
        private long _tcpNextSeq = -1;
        private long _tcpLastTimeMs;
        private byte[] _stream = Array.Empty<byte>();
        private int _streamLength;
        private readonly Dictionary<long, byte[]> _tcpCache = new();

        // 社交资料连接（service 0x254c89a3 / method 1）：与场景服可能不同端口和方向，单独重组
        private static readonly byte[] SocialServiceSignature = { 0x00, 0x00, 0x00, 0x00, 0x25, 0x4c, 0x89, 0xa3 };
        private string _socialServer = string.Empty;
        private long _socialNextSeq = -1;
        private long _socialLastTimeMs;
        private byte[] _socialStream = Array.Empty<byte>();
        private int _socialStreamLength;
        private readonly Dictionary<long, byte[]> _socialCache = new();

        // IP 分片重组
        private readonly object _fragLock = new();
        private readonly Dictionary<string, IpFrag> _ipFrags = new();

        
        public event Action<Models.DpsSnapshot>? StatsUpdated;
        public event Action? StateChanged;
        public event Action<Models.ShowMessageEvent>? ShowMessageReceived;
        public event Action<Models.SelfWorldPose>? SelfPoseUpdated;

        public bool IsCapturing => _isCapturing;
        public string? CurrentPlayerUid => _processor.CurrentUserUid != 0 ? _processor.CurrentUserUid.ToString() : null;

        public int DummyTimerSeconds
        {
            get => _dummySeconds;
            set
            {
                _dummySeconds = value;
                _stats.DummyTimerSeconds = value;
            }
        }

        public DpsCaptureService(ILogService log, ICatalogService catalog, IConfigService config, IPlayerInfoCacheService playerCache)
        {
            _log = log;
            _stats = new DpsStatistics(catalog, log, playerCache) { DummyTimerSeconds = config.Current.DummyTimerSeconds };
            _dummySeconds = config.Current.DummyTimerSeconds;
            _processor = new PacketProcessor(_stats, log);
            // 软弹弹问答等功能复用同一条抓包链路：处理器收到 0x08 / 0x2e 后原样转发
            _processor.ShowMessageReceived += message => ShowMessageReceived?.Invoke(message);
            _processor.SelfPoseUpdated += pose => SelfPoseUpdated?.Invoke(pose);
        }

        public IReadOnlyList<CaptureDeviceInfo> GetDevices()
        {
            var result = new List<CaptureDeviceInfo>();
            try
            {
                foreach (var dev in LibPcapLiveDeviceList.Instance)
                {
                    result.Add(new CaptureDeviceInfo
                    {
                        Name = dev.Name,
                        Description = string.IsNullOrWhiteSpace(dev.Description) ? dev.Name : dev.Description
                    });
                }
            }
            catch (Exception ex)
            {
                _log.LogError($"[DPS] 枚举网卡失败（检查 Npcap 是否安装 / 是否管理员运行）：{ex.Message}");
            }
            return result;
        }

        public void Start(string deviceName)
        {
            if (_isCapturing) Stop();
            try
            {
                var dev = LibPcapLiveDeviceList.Instance.FirstOrDefault(d => d.Name == deviceName)
                          ?? LibPcapLiveDeviceList.Instance.FirstOrDefault();
                if (dev == null) throw new InvalidOperationException("未找到可用网卡（Npcap 未安装？）");

                _device = dev;
                dev.Open(new DeviceConfiguration { Immediate = true, ReadTimeout = 100 });
                dev.Filter = "ip and tcp";
                dev.OnPacketArrival += OnPacketArrival;
                dev.StartCapture();

                ClearTcpState();
                _isCapturing = true;
                _statsTimer = new System.Threading.Timer(_ => PublishSnapshot(), null, 0, 250);
                _cleanupTimer = new System.Threading.Timer(_ => TcpCleanup(), null, 5000, 5000);

                _log.LogInfo($"[DPS] 抓包已启动：{dev.Description}");
                StateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                _log.LogError($"[DPS] 启动抓包失败：{ex.Message}");
                Stop();
                throw;
            }
        }

        public void Stop()
        {
            bool wasCapturing = _isCapturing;
            _isCapturing = false;

            try { _statsTimer?.Dispose(); } catch { }
            try { _cleanupTimer?.Dispose(); } catch { }
            _statsTimer = null;
            _cleanupTimer = null;

            if (_device != null)
            {
                try
                {
                    _device.OnPacketArrival -= OnPacketArrival;
                    if (_device.Opened) _device.StopCapture();
                    _device.Close();
                }
                catch { }
                _device = null;
            }

            ClearTcpState();
            if (wasCapturing)
            {
                _log.LogInfo("[DPS] 抓包已停止");
                StateChanged?.Invoke();
            }
        }

        public void Clear()
        {
            ClearTcpState();
            _processor.Reset();
            _stats.Clear();
            PublishSnapshot();
        }

        /// <summary>
        /// 刷新统计：只清空战斗统计并立即广播空快照，不重置 TCP 流重组、当前场景服或当前玩家 UID，
        /// 因此抓包过程中点击刷新后，后续伤害包仍能继续解析并重新累计。
        /// </summary>
        public Models.DpsSnapshot ResetStats()
        {
            _stats.ResetCombatData();
            var snapshot = _stats.BuildSnapshot(_isCapturing);
            PublishSnapshot(snapshot);
            return snapshot;
        }

        public Models.DpsSnapshot GetSnapshot() => _stats.BuildSnapshot(_isCapturing);

        private void PublishSnapshot()
        {
            try { StatsUpdated?.Invoke(_stats.BuildSnapshot(_isCapturing)); }
            catch { }
        }

        private void PublishSnapshot(Models.DpsSnapshot snapshot)
        {
            try { StatsUpdated?.Invoke(snapshot); }
            catch { }
        }

        private void TcpCleanup()
        {
            long now = Environment.TickCount64;
            lock (_tcpLock)
            {
                if (_tcpLastTimeMs != 0 && now - _tcpLastTimeMs > 10_000) ClearSceneTcpStateLocked();
                if (_socialLastTimeMs != 0 && now - _socialLastTimeMs > 10_000) ClearSocialTcpStateLocked();
            }
        }

        private void ClearTcpState()
        {
            lock (_tcpLock) ClearTcpStateLocked();
        }

        private void ClearTcpStateLocked()
        {
            ClearSceneTcpStateLocked();
            ClearSocialTcpStateLocked();
        }

        private void ClearSceneTcpStateLocked()
        {
            _currentServer = string.Empty;
            _tcpNextSeq = -1;
            _tcpLastTimeMs = 0;
            _streamLength = 0;
            _tcpCache.Clear();
        }

        private void ClearSocialTcpStateLocked()
        {
            _socialServer = string.Empty;
            _socialNextSeq = -1;
            _socialLastTimeMs = 0;
            _socialStreamLength = 0;
            _socialCache.Clear();
        }

        // ══════════ 抓包回调 ══════════

        private void OnPacketArrival(object sender, PacketCapture e)
        {
            if (!_isCapturing) return;
            try
            {
                var packet = e.GetPacket();
                var data = packet.Data;
                int link = RawLinkOffset(packet.LinkLayerType);
                if (link < 0) return;
                int ipOffset = ParseLinkToIp(data, link);
                if (ipOffset < 0) return;

                if ((data[ipOffset] >> 4) == 4)
                {
                    if (IsFragmented(data, ipOffset))
                    {
                        var full = TryDefragment(data, ipOffset);
                        if (full == null) return;
                        data = full;
                        ipOffset = 0;
                    }
                    HandleIPv4(data, ipOffset);
                }
            }
            catch (Exception ex)
            {
                _log.LogTrace($"[DPS-TRACE] 包处理异常：{ex.GetType().Name}: {ex.Message}");
            }
        }

        private void HandleIPv4(byte[] data, int ipOffset)
        {
            if (data.Length < ipOffset + 20) return;
            if ((data[ipOffset] >> 4) != 4) return;
            int ihl = (data[ipOffset] & 0x0F) * 4;
            if (ihl < 20 || data.Length < ipOffset + ihl) return;
            if (data[ipOffset + 9] != 6) return; // 只要 TCP

            int totalLen = (data[ipOffset + 2] << 8) | data[ipOffset + 3];
            int ipEnd = Math.Min(ipOffset + (totalLen > 0 ? totalLen : data.Length - ipOffset), data.Length);
            int l4 = ipOffset + ihl;
            if (l4 + 20 > ipEnd) return;

            var srcIp = new IPAddress(new[] { data[ipOffset + 12], data[ipOffset + 13], data[ipOffset + 14], data[ipOffset + 15] });
            var dstIp = new IPAddress(new[] { data[ipOffset + 16], data[ipOffset + 17], data[ipOffset + 18], data[ipOffset + 19] });
            int srcPort = (data[l4] << 8) | data[l4 + 1];
            int dstPort = (data[l4 + 2] << 8) | data[l4 + 3];
            long seq = ((uint)data[l4 + 4] << 24) | ((uint)data[l4 + 5] << 16) | ((uint)data[l4 + 6] << 8) | data[l4 + 7];
            int tcpHdr = ((data[l4 + 12] >> 4) & 0x0F) * 4;
            if (tcpHdr < 20 || l4 + tcpHdr > ipEnd) return;

            int payloadLen = ipEnd - l4 - tcpHdr;
            if (payloadLen <= 0) return;
            var buf = new byte[payloadLen];
            Buffer.BlockCopy(data, l4 + tcpHdr, buf, 0, payloadLen);

            HandleTcpSegment(srcIp + ":" + srcPort, dstPort, seq, buf);
        }

        private void HandleTcpSegment(string srcKey, int dstPort, long seq, byte[] buf)
        {
            lock (_tcpLock)
            {
                if (_currentServer != srcKey)
                {
                    TryDetectServer(srcKey, seq, buf);
                }
                if (_socialServer != srcKey)
                {
                    TryDetectSocialServer(srcKey, seq, buf);
                }

                if (_currentServer == srcKey)
                {
                    if (_tcpNextSeq < 0)
                    {
                        _tcpNextSeq = seq;
                    }

                    if (seq >= _tcpNextSeq)
                    {
                        if (seq == _tcpNextSeq)
                        {
                            AppendStream(buf, 0, buf.Length);
                            _tcpNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                            _tcpLastTimeMs = Environment.TickCount64;
                        }
                        else
                        {
                            _tcpCache[seq] = buf;
                        }
                    }
                    else if (seq + buf.Length > _tcpNextSeq)
                    {
                        int skip = (int)(_tcpNextSeq - seq);
                        AppendStream(buf, skip, buf.Length - skip);
                        _tcpNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                        _tcpLastTimeMs = Environment.TickCount64;
                    }

                    // 按序拼接乱序缓存
                    while (_tcpCache.TryGetValue(_tcpNextSeq, out var cached))
                    {
                        _tcpCache.Remove(_tcpNextSeq);
                        AppendStream(cached, 0, cached.Length);
                        _tcpNextSeq = (_tcpNextSeq + cached.Length) & 0xFFFFFFFFL;
                        _tcpLastTimeMs = Environment.TickCount64;
                    }

                    // 按 4 字节大端长度前缀切帧
                    int consumed = 0;
                    while (_streamLength - consumed >= 4)
                    {
                        uint packetSize = ((uint)_stream[consumed] << 24) | ((uint)_stream[consumed + 1] << 16)
                                          | ((uint)_stream[consumed + 2] << 8) | _stream[consumed + 3];
                        if (packetSize > 0x0FFFFF || packetSize < 4)
                        {
                            _log.LogError($"[DPS] 无效包大小 {packetSize}，重置 TCP 状态");
                            ClearTcpStateLocked();
                            return;
                        }
                        if (_streamLength - consumed < packetSize) break;

                        var frame = new byte[packetSize];
                        Buffer.BlockCopy(_stream, consumed, frame, 0, (int)packetSize);
                        consumed += (int)packetSize;
                        _processor.ProcessPacket(frame);

                        if (_processor.CurrentUserUid != 0)
                            MaybePublishUid(_processor.CurrentUserUid);

                        // 打桩/统计在锁外不可重入，这里直接返回；剩余数据留在流里等下次拼接
                        if (!_isCapturing) break;
                    }
                    if (consumed > 0)
                    {
                        int remain = _streamLength - consumed;
                        if (remain > 0) Buffer.BlockCopy(_stream, consumed, _stream, 0, remain);
                        _streamLength = remain;
                    }
                }
                else if (_socialServer == srcKey)
                {
                    HandleSocialSegmentLocked(seq, buf);
                }
            }
        }

        private long _lastPublishedUid;

        private void MaybePublishUid(long uid)
        {
            if (uid == _lastPublishedUid) return;
            _lastPublishedUid = uid;
            _log.LogInfo($"[DPS] 当前玩家 UID 更新：{uid}");
            StateChanged?.Invoke();
        }

        /// <summary>识别社交资料连接：Notify 压缩帧头后面直接带 service 0x254c89a3。</summary>
        private void TryDetectSocialServer(string srcKey, long seq, byte[] buf)
        {
            try
            {
                int idx = buf.AsSpan().IndexOf(SocialServiceSignature);
                if (idx < 6) return; // service 前是 4 字节长度 + 2 字节帧类型
                int start = idx - 6;
                if (start + 6 > buf.Length) return;
                ushort frameType = (ushort)((buf[start + 4] << 8) | buf[start + 5]);
                uint frameSize = ((uint)buf[start] << 24) | ((uint)buf[start + 1] << 16) | ((uint)buf[start + 2] << 8) | buf[start + 3];
                // 只识别服务端下发 Notify 帧，避免把客户端上行 Call 绑定成资料流
                if ((frameType & 0x7fff) != 2 || frameSize < 6 || frameSize > 0x0FFFFF) return;
                _socialServer = srcKey;
                _socialNextSeq = (seq + start) & 0xFFFFFFFFL;
                _socialLastTimeMs = Environment.TickCount64;
                _socialStreamLength = 0;
                _socialCache.Clear();
                _log.LogInfo($"[DPS] 识别社交资料服务器地址：{srcKey}");
            }
            catch { }
        }

        private void HandleSocialSegmentLocked(long seq, byte[] buf)
        {
            if (_socialNextSeq < 0) _socialNextSeq = seq;

            if (seq >= _socialNextSeq)
            {
                if (seq == _socialNextSeq)
                {
                    AppendSocialStream(buf, 0, buf.Length);
                    _socialNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                    _socialLastTimeMs = Environment.TickCount64;
                }
                else
                {
                    _socialCache[seq] = buf;
                }
            }
            else if (seq + buf.Length > _socialNextSeq)
            {
                int skip = (int)(_socialNextSeq - seq);
                AppendSocialStream(buf, skip, buf.Length - skip);
                _socialNextSeq = (seq + buf.Length) & 0xFFFFFFFFL;
                _socialLastTimeMs = Environment.TickCount64;
            }

            while (_socialCache.TryGetValue(_socialNextSeq, out var cached))
            {
                _socialCache.Remove(_socialNextSeq);
                AppendSocialStream(cached, 0, cached.Length);
                _socialNextSeq = (_socialNextSeq + cached.Length) & 0xFFFFFFFFL;
                _socialLastTimeMs = Environment.TickCount64;
            }

            int consumed = 0;
            while (_socialStreamLength - consumed >= 4)
            {
                uint packetSize = ((uint)_socialStream[consumed] << 24) | ((uint)_socialStream[consumed + 1] << 16)
                                  | ((uint)_socialStream[consumed + 2] << 8) | _socialStream[consumed + 3];
                if (packetSize > 0x0FFFFF || packetSize < 4)
                {
                    _log.LogWarning($"[DPS] 社交资料流无效包大小 {packetSize}，重置该连接状态");
                    ClearSocialTcpStateLocked();
                    return;
                }
                if (_socialStreamLength - consumed < packetSize) break;

                var frame = new byte[packetSize];
                Buffer.BlockCopy(_socialStream, consumed, frame, 0, (int)packetSize);
                consumed += (int)packetSize;
                _processor.ProcessPacket(frame);
            }
            if (consumed > 0)
            {
                int remain = _socialStreamLength - consumed;
                if (remain > 0) Buffer.BlockCopy(_socialStream, consumed, _socialStream, 0, remain);
                _socialStreamLength = remain;
            }
        }

        private void AppendSocialStream(byte[] src, int offset, int count)
        {
            if (count <= 0) return;
            int need = _socialStreamLength + count;
            if (need > _socialStream.Length)
            {
                int newCap = Math.Max(need, Math.Max(4096, _socialStream.Length * 2));
                var grown = new byte[newCap];
                if (_socialStreamLength > 0) Buffer.BlockCopy(_socialStream, 0, grown, 0, _socialStreamLength);
                _socialStream = grown;
            }
            Buffer.BlockCopy(src, offset, _socialStream, _socialStreamLength, count);
            _socialStreamLength += count;
        }

        /// <summary>从小包签名识别场景服务器，并尝试从 SyncToMeDeltaInfo 中解析当前玩家 UID。</summary>
        private void TryDetectServer(string srcKey, long seq, byte[] buf)
        {
            try
            {
                // 场景服务器识别：buf[4]==0 且子帧内含有 c3 53 42 签名
                if (buf.Length > 10 && buf[4] == 0)
                {
                    int off = 10;
                    while (off + 4 <= buf.Length)
                    {
                        uint len = ((uint)buf[off] << 24) | ((uint)buf[off + 1] << 16) | ((uint)buf[off + 2] << 8) | buf[off + 3];
                        if (len < 4 || off + len > buf.Length) break;
                        int dataLen = (int)len - 4;
                        int sub = off + 4;
                        bool sigOk = dataLen >= 11
                                     && buf[sub + 5] == 0x00 && buf[sub + 6] == 0x63 && buf[sub + 7] == 0x33
                                     && buf[sub + 8] == 0x53 && buf[sub + 9] == 0x42 && buf[sub + 10] == 0x00;
                        if (!sigOk) break;

                        if (_currentServer != srcKey)
                        {
                            _currentServer = srcKey;
                            // 识别到场景服务器的这个 TCP 段本身就可能是首包 SyncNearEntities（含全部玩家名字/职业/战力），
                            // 不能跳过，从当前 seq 开始正常拼流并解析。
                            _tcpNextSeq = seq;
                            _streamLength = 0;
                            _tcpCache.Clear();
                            _log.LogInfo($"[DPS] 识别场景服务器地址：{srcKey}");
                        }

                        // data1[17] == 0x2e 时为 SyncToMeDeltaInfo：解出当前玩家 UUID
                        if (dataLen > 18 && buf[sub + 17] == 0x2e)
                        {
                            var payload = new byte[dataLen - 18];
                            Buffer.BlockCopy(buf, sub + 18, payload, 0, payload.Length);
                            var info = GameProto.DecodeSyncToMeDeltaInfo(payload);
                            if (info.Uuid != 0)
                            {
                                long uid = info.Uuid >> 16;
                                if (uid != _lastPublishedUid) MaybePublishUid(uid);
                            }
                        }
                        off += (int)len;
                    }
                }

                // 登录返回包识别场景服务器（长度 0x62）
                if (_currentServer != srcKey && buf.Length == 0x62)
                {
                    bool head = buf[0] == 0x00 && buf[1] == 0x00 && buf[2] == 0x00 && buf[3] == 0x62
                                && buf[4] == 0x00 && buf[5] == 0x03
                                && buf[6] == 0x00 && buf[7] == 0x00 && buf[8] == 0x00 && buf[9] == 0x01;
                    bool mid = buf[14] == 0x00 && buf[15] == 0x00 && buf[16] == 0x00 && buf[17] == 0x00
                               && buf[18] == 0x0a && buf[19] == 0x4e;
                    if (head && mid)
                    {
                        _currentServer = srcKey;
                        _tcpNextSeq = seq + buf.Length;
                        _streamLength = 0;
                        _tcpCache.Clear();
                        _log.LogInfo($"[DPS] 通过登录返回包识别场景服务器地址：{srcKey}");
                    }
                }
            }
            catch { }
        }

        private void AppendStream(byte[] src, int offset, int count)
        {
            if (count <= 0) return;
            int need = _streamLength + count;
            if (need > _stream.Length)
            {
                int newCap = Math.Max(need, Math.Max(4096, _stream.Length * 2));
                var grown = new byte[newCap];
                if (_streamLength > 0) Buffer.BlockCopy(_stream, 0, grown, 0, _streamLength);
                _stream = grown;
            }
            Buffer.BlockCopy(src, offset, _stream, _streamLength, count);
            _streamLength += count;
        }

        // ══════════ 链路层 / IP 分片（TrustNTE PacketCaptureHub 同款） ══════════

        private static int RawLinkOffset(PacketDotNet.LinkLayers t) => (int)t switch
        {
            1 => 14, 0 => 4, 114 => 4, 101 => 0,
            12 => 0, 113 => 16, 276 => 20, _ => -1
        };

        private static int ParseLinkToIp(byte[] data, int link)
        {
            if (link == 14)
            {
                if (data.Length < 14) return -1;
                int etherType = (data[12] << 8) | data[13];
                int off = 14;
                while (etherType is 0x8100 or 0x88A8 or 0x9100)
                {
                    if (data.Length < off + 4) return -1;
                    etherType = (data[off + 2] << 8) | data[off + 3];
                    off += 4;
                }
                if (etherType is 0x0800 or 0x86DD) return off;
                if (etherType == 0x8864)
                {
                    if (data.Length < off + 8 || data[off + 1] != 0) return -1;
                    int pppProto = (data[off + 6] << 8) | data[off + 7];
                    return pppProto is 0x0021 or 0x0057 ? off + 8 : -1;
                }
                return -1;
            }
            return link;
        }

        private static bool IsFragmented(byte[] data, int ipOffset)
        {
            if (data.Length < ipOffset + 8) return false;
            int flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            return (flagsFrag & 0x3FFF) != 0;
        }

        private byte[]? TryDefragment(byte[] data, int ipOffset)
        {
            int ihl = (data[ipOffset] & 0x0F) * 4;
            int totalIp = (data[ipOffset + 2] << 8) | data[ipOffset + 3];
            int ipId = (data[ipOffset + 4] << 8) | data[ipOffset + 5];
            int flagsFrag = (data[ipOffset + 6] << 8) | data[ipOffset + 7];
            bool moreFrag = (flagsFrag & 0x2000) != 0;
            int fragOff = (flagsFrag & 0x1FFF) * 8;
            int proto = data[ipOffset + 9];
            string key = $"{data[ipOffset + 12]}.{data[ipOffset + 13]}.{data[ipOffset + 14]}.{data[ipOffset + 15]}|" +
                         $"{data[ipOffset + 16]}.{data[ipOffset + 17]}.{data[ipOffset + 18]}.{data[ipOffset + 19]}|{ipId}|{proto}";

            int copyLen = Math.Min(totalIp, data.Length) - ipOffset - ihl;
            if (copyLen <= 0) return null;
            var frag = new byte[copyLen];
            Array.Copy(data, ipOffset + ihl, frag, 0, copyLen);

            lock (_fragLock)
            {
                long now = Environment.TickCount64;
                if (_ipFrags.Count > 256)
                    foreach (var k in _ipFrags.Where(kv => now - kv.Value.FirstSeen > 15_000).Select(kv => kv.Key).ToList())
                        _ipFrags.Remove(k);

                if (!_ipFrags.TryGetValue(key, out var entry) || now - entry.FirstSeen > 15_000)
                {
                    entry = new IpFrag { FirstSeen = now };
                    _ipFrags[key] = entry;
                }
                if (entry.Parts.Count > 64) return null;

                if (fragOff == 0)
                {
                    entry.HeaderLen = ihl;
                    entry.Header = new byte[ihl];
                    Array.Copy(data, ipOffset, entry.Header, 0, ihl);
                }
                if (!moreFrag && fragOff > 0) entry.TotalLen = fragOff + frag.Length;
                if (!entry.Parts.Any(p => p.Off == fragOff)) entry.Parts.Add((fragOff, frag));
                if (entry.TotalLen < 0 || entry.Header == null) return null;

                entry.Parts.Sort((a, b) => a.Off.CompareTo(b.Off));
                int cursor = 0;
                foreach (var p in entry.Parts)
                {
                    if (p.Off > cursor) return null;
                    if (p.Off + p.Data.Length > cursor) cursor = p.Off + p.Data.Length;
                }
                if (cursor < entry.TotalLen) return null;

                var full = new byte[entry.TotalLen];
                Array.Copy(entry.Header, 0, full, 0, entry.HeaderLen);
                foreach (var p in entry.Parts)
                {
                    if (p.Off >= entry.TotalLen) continue;
                    Array.Copy(p.Data, 0, full, p.Off, Math.Min(p.Data.Length, entry.TotalLen - p.Off));
                }
                _ipFrags.Remove(key);
                return full;
            }
        }

        private sealed class IpFrag
        {
            public long FirstSeen;
            public int HeaderLen;
            public byte[]? Header;
            public int TotalLen = -1;
            public List<(int Off, byte[] Data)> Parts = new();
        }

        public void Dispose() => Stop();
    }
}