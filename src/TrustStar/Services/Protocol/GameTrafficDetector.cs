using System;
using PacketDotNet;

namespace TrustStar.Services.Protocol
{
    /// <summary>
    /// 识别抓包原始包是否携带《星痕共鸣》游戏协议特征，供多网卡自动选择时判断哪张网卡真正承载游戏流量。
    /// 同时提供链路层到 IPv4 TCP 载荷的轻量解析，探测阶段不依赖完整协议处理器。
    /// </summary>
    public static class GameTrafficDetector
    {
        /// <summary>场景服 Notify 头的 serviceUuid 0x63335342；任意 TCP 分段里都能直接看到。</summary>
        internal static readonly byte[] SceneServiceSignature = { 0x00, 0x00, 0x00, 0x00, 0x63, 0x33, 0x53, 0x42 };

        /// <summary>社交/聊天/队伍辅助连接的 Notify 压缩帧头 serviceUuid。</summary>
        internal static readonly byte[][] AuxServiceSignatures =
        {
            new byte[] { 0x00, 0x00, 0x00, 0x00, 0x25, 0x4c, 0x89, 0xa3 },
            new byte[] { 0x00, 0x00, 0x00, 0x00, 0x09, 0xd4, 0xa7, 0x68 },
            new byte[] { 0x00, 0x00, 0x00, 0x00, 0x39, 0x9f, 0xca, 0x69 }
        };

        private const int MaxFrameSize = 0x0FFFFF;
        private static readonly byte[] LoginReturnHead = { 0x00, 0x00, 0x00, 0x62, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01 };
        private static readonly byte[] ZstdMagic = { 0x28, 0xB5, 0x2F, 0xFD };

        /// <summary>从一个原始以太网/回环/Raw IP 数据包中提取 IPv4 TCP 载荷信息。</summary>
        public static bool TryExtractTcpPayload(byte[]? data, LinkLayers linkLayerType, out TcpPayloadSegment segment)
        {
            segment = default;
            if (data == null || data.Length < 4) return false;

            int linkOffset = RawLinkOffset(linkLayerType);
            if (linkOffset < 0) return false;
            int ipOffset = ParseLinkToIp(data, linkOffset);
            if (ipOffset < 0 || ipOffset + 20 > data.Length) return false;
            if ((data[ipOffset] >> 4) != 4) return false;

            int ihl = (data[ipOffset] & 0x0F) * 4;
            if (ihl < 20 || ipOffset + ihl > data.Length) return false;
            if (data[ipOffset + 9] != 6) return false; // 只关心 TCP

            int totalLen = (data[ipOffset + 2] << 8) | data[ipOffset + 3];
            int ipEnd = Math.Min(ipOffset + (totalLen > 0 ? totalLen : data.Length - ipOffset), data.Length);
            int l4 = ipOffset + ihl;
            if (l4 + 20 > ipEnd) return false;

            int srcPort = (data[l4] << 8) | data[l4 + 1];
            int dstPort = (data[l4 + 2] << 8) | data[l4 + 3];
            long seq = ((uint)data[l4 + 4] << 24) | ((uint)data[l4 + 5] << 16)
                       | ((uint)data[l4 + 6] << 8) | data[l4 + 7];
            int tcpHdr = ((data[l4 + 12] >> 4) & 0x0F) * 4;
            if (tcpHdr < 20 || l4 + tcpHdr > ipEnd) return false;

            int payloadLen = ipEnd - l4 - tcpHdr;
            if (payloadLen <= 0) return false;

            string flowKey = $"{data[ipOffset + 12]}.{data[ipOffset + 13]}.{data[ipOffset + 14]}.{data[ipOffset + 15]}:{srcPort}"
                              + $"->{data[ipOffset + 16]}.{data[ipOffset + 17]}.{data[ipOffset + 18]}.{data[ipOffset + 19]}:{dstPort}";
            segment = new TcpPayloadSegment(flowKey, seq, data.AsSpan(l4 + tcpHdr, payloadLen).ToArray());
            return true;
        }

        /// <summary>判断原始数据包是否包含游戏协议特征。</summary>
        public static bool ContainsGameTraffic(byte[]? data, LinkLayers linkLayerType)
        {
            return TryExtractTcpPayload(data, linkLayerType, out var segment)
                   && ContainsGameTrafficPayload(segment.Payload);
        }

        /// <summary>判断 TCP 载荷中是否包含场景服或社交/队伍辅助服的已知协议签名。</summary>
        public static bool ContainsGameTrafficPayload(ReadOnlySpan<byte> payload)
        {
            if (payload.Length < SceneServiceSignature.Length) return false;
            if (payload.IndexOf(SceneServiceSignature) >= 0) return true;
            if (payload.IndexOf(LoginReturnHead) >= 0) return true;

            foreach (byte[] signature in AuxServiceSignatures)
            {
                if (ContainsAuxNotifySignature(payload, signature)) return true;
            }
            return ContainsCompressedGameFrame(payload);
        }

        /// <summary>递归判断单个顶层/嵌套帧是否包含场景或辅助服 Notify（支持 FrameDown 的 Zstd 压缩）。</summary>
        public static bool FrameContainsGameNotify(byte[]? frame, int depth = 0)
        {
            if (frame == null || depth > 4 || frame.Length < 6) return false;
            uint size = ((uint)frame[0] << 24) | ((uint)frame[1] << 16) | ((uint)frame[2] << 8) | frame[3];
            if (size < 6 || size > frame.Length) return false;
            int type = (frame[4] << 8) | frame[5];
            int msgType = type & 0x7fff;

            if (msgType == 2)
            {
                if (size < 22) return false;
                if (frame.AsSpan(6, SceneServiceSignature.Length).SequenceEqual(SceneServiceSignature))
                {
                    uint method = ((uint)frame[18] << 24) | ((uint)frame[19] << 16)
                                  | ((uint)frame[20] << 8) | frame[21];
                    if (method > 0 && method <= 0x2000) return true;
                }
                foreach (byte[] signature in AuxServiceSignatures)
                {
                    if (frame.AsSpan(6, signature.Length).SequenceEqual(signature)) return true;
                }
                return false;
            }

            if (msgType == 3 && size == 0x62 && IsLoginReturnFrame(frame)) return true;
            if (msgType != 6 || size <= 10) return false;

            byte[] nested = frame.AsSpan(10, (int)size - 10).ToArray();
            if ((type & 0x8000) != 0)
            {
                byte[]? decompressed = TryZstdDecompress(nested);
                if (decompressed == null) return false;
                nested = decompressed;
            }

            int offset = 0;
            while (offset + 6 <= nested.Length)
            {
                uint subSize = ((uint)nested[offset] << 24) | ((uint)nested[offset + 1] << 16)
                               | ((uint)nested[offset + 2] << 8) | nested[offset + 3];
                if (subSize < 6 || subSize > nested.Length - offset) break;
                byte[] subFrame = nested.AsSpan(offset, (int)subSize).ToArray();
                if (FrameContainsGameNotify(subFrame, depth + 1)) return true;
                offset += (int)subSize;
            }
            return false;
        }

        private static bool ContainsCompressedGameFrame(ReadOnlySpan<byte> payload)
        {
            int searchOffset = 0;
            while (searchOffset + ZstdMagic.Length <= payload.Length)
            {
                int relative = payload.Slice(searchOffset).IndexOf(ZstdMagic);
                if (relative < 0) return false;
                int magicIndex = searchOffset + relative;
                if (magicIndex >= 10)
                {
                    int start = magicIndex - 10;
                    uint frameSize = ((uint)payload[start] << 24) | ((uint)payload[start + 1] << 16)
                                     | ((uint)payload[start + 2] << 8) | payload[start + 3];
                    int type = (payload[start + 4] << 8) | payload[start + 5];
                    if ((type & 0x7fff) == 6 && (type & 0x8000) != 0 &&
                        frameSize > 10 && frameSize <= MaxFrameSize && start + frameSize <= payload.Length)
                    {
                        byte[] frame = payload.Slice(start, (int)frameSize).ToArray();
                        if (FrameContainsGameNotify(frame)) return true;
                    }
                }
                searchOffset = magicIndex + 1;
            }
            return false;
        }

        private static bool IsLoginReturnFrame(byte[] frame)
        {
            if (frame.Length != 0x62) return false;
            bool head = frame[0] == 0x00 && frame[1] == 0x00 && frame[2] == 0x00 && frame[3] == 0x62
                        && frame[4] == 0x00 && frame[5] == 0x03
                        && frame[6] == 0x00 && frame[7] == 0x00 && frame[8] == 0x00 && frame[9] == 0x01;
            bool mid = frame[14] == 0x00 && frame[15] == 0x00 && frame[16] == 0x00 && frame[17] == 0x00
                       && frame[18] == 0x0a && frame[19] == 0x4e;
            return head && mid;
        }

        private static byte[]? TryZstdDecompress(byte[] data)
        {
            try
            {
                using var decompressor = new ZstdSharp.Decompressor();
                return decompressor.Unwrap(data).ToArray();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool ContainsAuxNotifySignature(ReadOnlySpan<byte> payload, ReadOnlySpan<byte> signature)
        {
            int searchOffset = 0;
            while (searchOffset + signature.Length <= payload.Length)
            {
                int relative = payload.Slice(searchOffset).IndexOf(signature);
                if (relative < 0) return false;
                int index = searchOffset + relative;
                if (index >= 6)
                {
                    int start = index - 6;
                    ushort frameType = (ushort)((payload[start + 4] << 8) | payload[start + 5]);
                    uint frameSize = ((uint)payload[start] << 24) | ((uint)payload[start + 1] << 16)
                                     | ((uint)payload[start + 2] << 8) | payload[start + 3];
                    if ((frameType & 0x7fff) == 2 && frameSize >= 6 && frameSize <= MaxFrameSize)
                        return true;
                }
                searchOffset = index + 1;
            }
            return false;
        }

        private static int RawLinkOffset(LinkLayers linkLayerType) => (int)linkLayerType switch
        {
            1 => 14,
            0 => 4,
            114 => 4,
            101 => 0,
            12 => 0,
            113 => 16,
            276 => 20,
            _ => -1
        };

        private static int ParseLinkToIp(byte[] data, int linkOffset)
        {
            if (linkOffset != 14) return linkOffset;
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
    }

    /// <summary>轻量解析出的 IPv4 TCP 载荷片段。</summary>
    public readonly record struct TcpPayloadSegment(string FlowKey, long Sequence, byte[] Payload);
}
