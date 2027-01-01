using System;
using System.Collections.Generic;
using PacketDotNet;
using TrustStar.Services.Capture;
using TrustStar.Services.Protocol;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class CaptureDeviceAutoModeTests
    {
        private static readonly byte[] SceneSignature = { 0x00, 0x00, 0x00, 0x00, 0x63, 0x33, 0x53, 0x42 };
        private static readonly byte[] AuxSignature = { 0x00, 0x00, 0x00, 0x00, 0x25, 0x4c, 0x89, 0xa3 };

        [Fact]
        public void ContainsGameTrafficPayload_SceneSignature_ReturnsTrue()
        {
            byte[] payload = Concat(new byte[] { 0x10, 0x20, 0x30 }, SceneSignature, new byte[] { 0x01, 0x02 });
            Assert.True(GameTrafficDetector.ContainsGameTrafficPayload(payload));
        }

        [Fact]
        public void ContainsGameTrafficPayload_AuxNotifyWithValidHeader_ReturnsTrue()
        {
            byte[] payload = Concat(
                new byte[] { 0xAA, 0xBB, 0xCC, 0xDD },
                new byte[] { 0x00, 0x00, 0x00, 0x40, 0x00, 0x02 },
                AuxSignature,
                new byte[] { 0x01, 0x02, 0x03 });
            Assert.True(GameTrafficDetector.ContainsGameTrafficPayload(payload));
        }

        [Fact]
        public void ContainsGameTrafficPayload_LoginReturnHead_ReturnsTrue()
        {
            byte[] payload = Concat(
                new byte[] { 0x01, 0x02, 0x03 },
                new byte[] { 0x00, 0x00, 0x00, 0x62, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01 },
                new byte[32]);
            Assert.True(GameTrafficDetector.ContainsGameTrafficPayload(payload));
        }

        [Fact]
        public void ContainsGameTrafficPayload_CompressedFrameDown_ReturnsTrue()
        {
            byte[] sceneNotify = new byte[900];
            sceneNotify[2] = (byte)(sceneNotify.Length >> 8);
            sceneNotify[3] = (byte)sceneNotify.Length;
            sceneNotify[5] = 2;
            Buffer.BlockCopy(SceneSignature, 0, sceneNotify, 6, SceneSignature.Length);
            sceneNotify[21] = 1;
            for (int i = 22; i < sceneNotify.Length; i++)
                sceneNotify[i] = (byte)(i % 7);

            byte[] compressed;
            using (var compressor = new ZstdSharp.Compressor())
            {
                compressed = compressor.Wrap(sceneNotify).ToArray();
            }
            byte[] frameDown = new byte[10 + compressed.Length];
            int frameSize = frameDown.Length;
            frameDown[2] = (byte)(frameSize >> 8);
            frameDown[3] = (byte)frameSize;
            frameDown[4] = 0x80;
            frameDown[5] = 0x06;
            Buffer.BlockCopy(compressed, 0, frameDown, 10, compressed.Length);
            byte[] payload = Concat(new byte[] { 0xAA, 0xBB }, frameDown, new byte[] { 0xCC });

            Assert.True(GameTrafficDetector.FrameContainsGameNotify(frameDown));
            Assert.True(GameTrafficDetector.ContainsGameTrafficPayload(payload));
            Assert.False(GameTrafficDetector.FrameContainsGameNotify(frameDown.AsSpan(0, frameDown.Length - 5).ToArray()));
        }

        [Fact]
        public void ContainsGameTrafficPayload_AuxWithInvalidFrameTypeOrSize_ReturnsFalse()
        {
            byte[] invalidType = Concat(new byte[] { 0x00, 0x00, 0x00, 0x40, 0x00, 0x03 }, AuxSignature);
            byte[] invalidSize = Concat(new byte[] { 0x00, 0x00, 0x00, 0x02, 0x00, 0x02 }, AuxSignature);
            Assert.False(GameTrafficDetector.ContainsGameTrafficPayload(invalidType));
            Assert.False(GameTrafficDetector.ContainsGameTrafficPayload(invalidSize));
        }

        [Fact]
        public void ContainsGameTrafficPayload_TlsLikeOrEmptyPayload_ReturnsFalse()
        {
            Assert.False(GameTrafficDetector.ContainsGameTrafficPayload(ReadOnlySpan<byte>.Empty));
            Assert.False(GameTrafficDetector.ContainsGameTrafficPayload(new byte[] { 0x16, 0x03, 0x03, 0x00, 0x2f, 0x01, 0x00 }));
            Assert.False(GameTrafficDetector.ContainsGameTrafficPayload(new byte[] { 0x00, 0x00, 0x00 }));
        }

        [Fact]
        public void TryExtractTcpPayload_EthernetIpv4Tcp_ExtractsPayloadAndFlow()
        {
            byte[] payload = Concat(SceneSignature, new byte[] { 0x7F });
            byte[] packet = BuildIpv4Packet(payload, protocol: 6, srcPort: 12345, dstPort: 23456);

            bool ok = GameTrafficDetector.TryExtractTcpPayload(packet, LinkLayers.Ethernet, out TcpPayloadSegment segment);

            Assert.True(ok);
            Assert.Equal(payload, segment.Payload);
            Assert.Equal(0x01020304L, segment.Sequence);
            Assert.Contains("10.0.0.1:12345->10.0.0.2:23456", segment.FlowKey);
            Assert.True(GameTrafficDetector.ContainsGameTraffic(packet, LinkLayers.Ethernet));
        }

        [Fact]
        public void TryExtractTcpPayload_NonTcpTruncatedOrInvalidInput_ReturnsFalse()
        {
            byte[] udpPacket = BuildIpv4Packet(new byte[] { 1, 2, 3 }, protocol: 17, srcPort: 1, dstPort: 2);
            Assert.False(GameTrafficDetector.TryExtractTcpPayload(udpPacket, LinkLayers.Ethernet, out _));
            Assert.False(GameTrafficDetector.TryExtractTcpPayload(null, LinkLayers.Ethernet, out _));
            Assert.False(GameTrafficDetector.TryExtractTcpPayload(Array.Empty<byte>(), LinkLayers.Ethernet, out _));

            byte[] valid = BuildIpv4Packet(new byte[] { 1, 2, 3 }, protocol: 6, srcPort: 1, dstPort: 2);
            byte[] truncated = valid.AsSpan(0, 20).ToArray();
            Assert.False(GameTrafficDetector.TryExtractTcpPayload(truncated, LinkLayers.Ethernet, out _));
            Assert.False(GameTrafficDetector.TryExtractTcpPayload(valid, (LinkLayers)255, out _));
        }

        [Fact]
        public void ProbeSelector_SelectsHighestHitsAndHandlesEmptyInput()
        {
            Assert.Null(CaptureDeviceProbeSelector.SelectBest(null));
            Assert.Null(CaptureDeviceProbeSelector.SelectBest(Array.Empty<CaptureDeviceProbeResult?>()));
            Assert.Null(CaptureDeviceProbeSelector.SelectBest(new CaptureDeviceProbeResult?[]
            {
                null,
                new CaptureDeviceProbeResult { DeviceName = "a", GamePacketHits = 0 },
                new CaptureDeviceProbeResult { DeviceName = " ", GamePacketHits = 12 }
            }));

            var low = new CaptureDeviceProbeResult { DeviceName = "physical", GamePacketHits = 2 };
            var high = new CaptureDeviceProbeResult { DeviceName = "tun", GamePacketHits = 9 };
            Assert.Same(high, CaptureDeviceProbeSelector.SelectBest(new[] { low, high }));

            var tieFirst = new CaptureDeviceProbeResult { DeviceName = "first", GamePacketHits = 4 };
            var tieSecond = new CaptureDeviceProbeResult { DeviceName = "second", GamePacketHits = 4 };
            Assert.Same(tieFirst, CaptureDeviceProbeSelector.SelectBest(new[] { tieFirst, tieSecond }));
        }

        private static byte[] BuildIpv4Packet(byte[] payload, byte protocol, ushort srcPort, ushort dstPort)
        {
            int totalIpLength = 20 + 20 + payload.Length;
            byte[] packet = new byte[14 + totalIpLength];
            // Ethernet header：目的 MAC / 源 MAC / IPv4 类型
            packet[12] = 0x08;
            packet[13] = 0x00;
            int ip = 14;
            packet[ip] = 0x45;
            packet[ip + 2] = (byte)(totalIpLength >> 8);
            packet[ip + 3] = (byte)totalIpLength;
            packet[ip + 8] = 64;
            packet[ip + 9] = protocol;
            packet[ip + 12] = 10;
            packet[ip + 15] = 1;
            packet[ip + 16] = 10;
            packet[ip + 19] = 2;
            int tcp = ip + 20;
            packet[tcp] = (byte)(srcPort >> 8);
            packet[tcp + 1] = (byte)srcPort;
            packet[tcp + 2] = (byte)(dstPort >> 8);
            packet[tcp + 3] = (byte)dstPort;
            packet[tcp + 4] = 0x01;
            packet[tcp + 5] = 0x02;
            packet[tcp + 6] = 0x03;
            packet[tcp + 7] = 0x04;
            packet[tcp + 12] = 0x50;
            packet[tcp + 13] = 0x18;
            Buffer.BlockCopy(payload, 0, packet, tcp + 20, payload.Length);
            return packet;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            int total = 0;
            foreach (byte[] part in parts) total += part.Length;
            byte[] result = new byte[total];
            int offset = 0;
            foreach (byte[] part in parts)
            {
                Buffer.BlockCopy(part, 0, result, offset, part.Length);
                offset += part.Length;
            }
            return result;
        }
    }
}
