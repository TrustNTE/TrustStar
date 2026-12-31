using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using TrustStar.Services.Protocol;
using Xunit;

namespace TrustStar.Tests
{
    public sealed class DungeonFlowDecoderTests
    {
        // 2026-12-31 C本.pcapng 实机抓包（场景服 0x17 SyncDungeon 全量：scene=253, phase=1）
        private const string FullSyncHex = "0add0108fd011208080110b7f1d5d9061a00220e0a0c08bbc09303120508bbc093032a0032003a042202120042004a00524a0a0f0a0d50726f677265737353746174650a150a13436f756e74446f776e54696d657253746174650a0e0a0c44756e67656f6e4c6576656c0a100a0e497346696e6973685461726765745a0062006a00720210647a00820110220e52038a01005a006a007200aa01008a010222009201009a0100a20100aa0100b20100ba0100c20100ca0100d20100da0100e201020a00ea01020a00f2010e0a0a08df9302120410df93021200fa010408081001";
        // 读秒通知（0x18 容器增量 FlowInfo：phase=2, ready_s=1798666447）
        private const string DirtyReadyHex = "0a5a0a58feffffffefbeadde40000000efbeadde02000000efbeaddefeffffffefbeadde20000000efbeadde01000000efbeadde02000000efbeadde03000000efbeaddecf78356befbeaddefdffffffefbeaddefdffffffefbeadde";
        // 开场通知（0x18 容器增量 FlowInfo：phase=3, play_s=1798666452）
        private const string DirtyPlayHex = "0a5a0a58feffffffefbeadde40000000efbeadde02000000efbeaddefeffffffefbeadde20000000efbeadde01000000efbeadde03000000efbeadde04000000efbeadded478356befbeaddefdffffffefbeaddefdffffffefbeadde";
        // 与副本流程无关的容器增量（根字段 30 未知，跳过整段，没有 FlowInfo）
        private const string DirtyUnrelatedHex = "0abb010ab801feffffffefbeaddea0000000efbeadde1e000000efbeaddefeffffffefbeadde80000000efbeadde01000000efbeadde01000000efbeadde00000000efbeadde00000000efbeadde6c87c00000000000efbeaddefeffffffefbeadde3c000000efbeadde01000000efbeadde00000000efbeadde02000000efbeadde6c87c00000000000efbeadde03000000efbeaddeffffffffefbeadde00000000efbeaddefdffffffefbeaddefdffffffefbeaddefdffffffefbeadde";

        [Fact]
        public void DecodeFullSync_RealCapture_ParsesSceneAndPhase()
        {
            bool ok = DungeonFlowDecoder.TryDecodeFullSync(Convert.FromHexString(FullSyncHex), out var result);

            Assert.True(ok, result.Error);
            Assert.True(result.Success);
            Assert.Equal(253, result.SceneId);
            Assert.Equal(DungeonFlowDecoder.PhasePrepare, result.Phase);
            Assert.Null(result.ReadySeconds);
            Assert.Null(result.PlaySeconds);
            Assert.True(result.HasFlow);
        }

        [Fact]
        public void DecodeDirty_RealReadyCapture_ParsesReadySeconds()
        {
            bool ok = DungeonFlowDecoder.TryDecodeDirty(Convert.FromHexString(DirtyReadyHex), out var result);

            Assert.True(ok, result.Error);
            Assert.Equal(0, result.SceneId);
            Assert.Equal(DungeonFlowDecoder.PhaseReady, result.Phase);
            Assert.Equal(1798666447L, result.ReadySeconds);
            Assert.Null(result.PlaySeconds);
            Assert.True(result.HasFlow);
        }

        [Fact]
        public void DecodeDirty_RealPlayCapture_ParsesPlaySeconds()
        {
            bool ok = DungeonFlowDecoder.TryDecodeDirty(Convert.FromHexString(DirtyPlayHex), out var result);

            Assert.True(ok, result.Error);
            Assert.Equal(DungeonFlowDecoder.PhasePlay, result.Phase);
            Assert.Equal(1798666452L, result.PlaySeconds);
            Assert.Null(result.ReadySeconds);
            Assert.True(result.HasFlow);
        }

        [Fact]
        public void DecodeDirty_UnrelatedContainer_SucceedsWithoutFlow()
        {
            bool ok = DungeonFlowDecoder.TryDecodeDirty(Convert.FromHexString(DirtyUnrelatedHex), out var result);

            Assert.True(ok, result.Error);
            Assert.False(result.HasFlow);
            Assert.Null(result.Phase);
            Assert.Equal(0, result.SceneId);
        }

        [Fact]
        public void DecodeDirty_UntaggedContainer_ParsesSceneAndFlow()
        {
            byte[] flow = UntaggedContainer(new (int, int)[]
            {
                (1, 2),
                (3, 1798666447)
            });
            byte[] rootFields = Concat(
                I32(1), I64(253),
                I32(2), flow);
            byte[] root = Concat(I32(-2), I32(rootFields.Length), rootFields, I32(-3));
            byte[] data = FieldBytes(1, root);
            byte[] payload = FieldBytes(1, data);

            bool ok = DungeonFlowDecoder.TryDecodeDirty(payload, out var result);

            Assert.True(ok, result.Error);
            Assert.Equal(253, result.SceneId);
            Assert.Equal(2, result.Phase);
            Assert.Equal(1798666447, result.ReadySeconds);
            Assert.True(result.HasFlow);
        }

        [Fact]
        public void DecodeDirty_EmptyContainerMarker_ReturnsNoFlow()
        {
            byte[] buffer = Concat(I32(-2), I32(-3));
            byte[] payload = FieldBytes(1, FieldBytes(1, buffer));

            bool ok = DungeonFlowDecoder.TryDecodeDirty(payload, out var result);

            Assert.True(ok, result.Error);
            Assert.False(result.HasFlow);
            Assert.Equal(0, result.SceneId);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void DecodeFullSync_NullOrEmptyPayload_Fails(string? hex)
        {
            byte[]? payload = hex == null ? null : Convert.FromHexString(hex);

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(payload, out var result));
            Assert.False(result.Success);
            Assert.NotEmpty(result.Error);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void DecodeDirty_NullOrEmptyPayload_Fails(string? hex)
        {
            byte[]? payload = hex == null ? null : Convert.FromHexString(hex);

            Assert.False(DungeonFlowDecoder.TryDecodeDirty(payload, out var result));
            Assert.False(result.Success);
            Assert.NotEmpty(result.Error);
        }

        [Fact]
        public void DecodeFullSync_OversizedPayload_Fails()
        {
            byte[] payload = new byte[DungeonFlowDecoder.MaxPayloadBytes + 1];

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(payload, out var result));
            Assert.Contains("长度超限", result.Error);
        }

        [Fact]
        public void DecodeDirty_OversizedPayload_Fails()
        {
            byte[] payload = new byte[DungeonFlowDecoder.MaxPayloadBytes + 1];

            Assert.False(DungeonFlowDecoder.TryDecodeDirty(payload, out var result));
            Assert.Contains("长度超限", result.Error);
        }

        [Fact]
        public void DecodeFullSync_TruncatedPayload_Fails()
        {
            byte[] full = Convert.FromHexString(FullSyncHex);
            byte[] truncated = full.AsSpan(0, full.Length - 30).ToArray();

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(truncated, out var result));
            Assert.NotEmpty(result.Error);
        }

        [Fact]
        public void DecodeDirty_TruncatedContainer_Fails()
        {
            byte[] full = Convert.FromHexString(DirtyReadyHex);
            byte[] truncated = full.AsSpan(0, full.Length - 10).ToArray();

            Assert.False(DungeonFlowDecoder.TryDecodeDirty(truncated, out var result));
            Assert.NotEmpty(result.Error);
        }

        [Fact]
        public void DecodeDirty_CorruptedMarker_Fails()
        {
            byte[] full = Convert.FromHexString(DirtyReadyHex);
            // 第 2 个校验标记（容器第二个 i32 后面的 EF BE AD DE）破坏一个字节
            int markerIndex = 4 + 8 + 4 + 1;
            full[markerIndex] ^= 0xFF;

            Assert.False(DungeonFlowDecoder.TryDecodeDirty(full, out var result));
            Assert.NotEmpty(result.Error);
        }

        [Fact]
        public void DecodeFullSync_DuplicateField_Fails()
        {
            byte[] data = Concat(FieldVarint(1, 253), FieldVarint(1, 253), FieldBytes(2, Array.Empty<byte>()));
            byte[] payload = FieldBytes(1, data);

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(payload, out var result));
            Assert.Contains("重复", result.Error);
        }

        [Fact]
        public void DecodeFullSync_WrongWireType_Fails()
        {
            byte[] data = FieldBytes(1, new byte[] { 0x01 });
            byte[] payload = FieldBytes(1, data);

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(payload, out var result));
            Assert.Contains("类型错误", result.Error);
        }

        [Fact]
        public void DecodeFullSync_MissingScene_Fails()
        {
            byte[] data = FieldBytes(2, FieldVarint(1, 1));
            byte[] payload = FieldBytes(1, data);

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(payload, out var result));
            Assert.Contains("场景", result.Error);
        }

        [Fact]
        public void DecodeFullSync_TrailingBytes_Fails()
        {
            byte[] full = Convert.FromHexString(FullSyncHex);
            byte[] trailing = Concat(full, new byte[] { 0x00 });

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(trailing, out var result));
            Assert.NotEmpty(result.Error);
        }

        [Fact]
        public void DecodeFullSync_FlowPhaseOverflow_Fails()
        {
            byte[] flow = FieldVarint(1, (ulong)int.MaxValue + 1);
            byte[] data = Concat(FieldVarint(1, 253), FieldBytes(2, flow));
            byte[] payload = FieldBytes(1, data);

            Assert.False(DungeonFlowDecoder.TryDecodeFullSync(payload, out var result));
            Assert.Contains("越界", result.Error);
        }

        [Fact]
        public void DecodeDirty_MissingVDataBuffer_Fails()
        {
            byte[] payload = FieldBytes(1, Array.Empty<byte>());

            Assert.False(DungeonFlowDecoder.TryDecodeDirty(payload, out var result));
            Assert.Contains("VData.Buffer", result.Error);
        }

        [Fact]
        public void DecodeDirty_DuplicateFlowField_Fails()
        {
            byte[] flowFields = Concat(I32(1), I32(2), I32(1), I32(3));
            byte[] flow = Concat(I32(-2), I32(flowFields.Length), flowFields, I32(-3));
            byte[] rootFields = Concat(I32(1), I64(253), I32(2), flow);
            byte[] root = Concat(I32(-2), I32(rootFields.Length), rootFields, I32(-3));
            byte[] payload = FieldBytes(1, FieldBytes(1, root));

            Assert.False(DungeonFlowDecoder.TryDecodeDirty(payload, out var result));
            Assert.Contains("重复", result.Error);
        }

        [Fact]
        public void DecodeDirty_TrailingBytes_Fails()
        {
            byte[] full = Convert.FromHexString(DirtyReadyHex);
            byte[] trailing = Concat(full, new byte[] { 0x01 });

            Assert.False(DungeonFlowDecoder.TryDecodeDirty(trailing, out var result));
            Assert.NotEmpty(result.Error);
        }

        private static byte[] FieldVarint(int fieldNumber, ulong value)
        {
            var bytes = new List<byte>();
            WriteVarint(bytes, ((ulong)fieldNumber << 3) | 0);
            WriteVarint(bytes, value);
            return bytes.ToArray();
        }

        private static byte[] FieldBytes(int fieldNumber, byte[] value)
        {
            var bytes = new List<byte>();
            WriteVarint(bytes, ((ulong)fieldNumber << 3) | 2);
            WriteVarint(bytes, (ulong)value.Length);
            bytes.AddRange(value);
            return bytes.ToArray();
        }

        private static void WriteVarint(List<byte> target, ulong value)
        {
            while (value >= 0x80)
            {
                target.Add((byte)((value & 0x7F) | 0x80));
                value >>= 7;
            }
            target.Add((byte)value);
        }

        private static byte[] I32(int value)
        {
            byte[] b = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(b, value);
            return b;
        }

        private static byte[] I64(long value)
        {
            byte[] b = new byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(b, value);
            return b;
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

        private static byte[] UntaggedContainer(IReadOnlyList<(int Field, int Value)> fields)
        {
            var body = new List<byte>();
            byte[] f = new byte[4];
            byte[] v = new byte[4];
            foreach (var (field, value) in fields)
            {
                BinaryPrimitives.WriteInt32LittleEndian(f, field);
                BinaryPrimitives.WriteInt32LittleEndian(v, value);
                body.AddRange(f);
                body.AddRange(v);
            }
            return Concat(I32(-2), I32(body.Count), body.ToArray(), I32(-3));
        }
    }
}
