using System.Buffers.Binary;

namespace TrustStar.Services.Protocol
{
    /// <summary>0x17 / 0x18 副本流程解码结果。</summary>
    public sealed class DungeonFlowDecodeResult
    {
        public bool Success { get; init; }
        public long SceneId { get; init; }
        /// <summary>1=准备，2=读秒，3=开场；没有 FlowInfo 或没有 phase 字段时为 null。</summary>
        public int? Phase { get; init; }
        public long? ReadySeconds { get; init; }
        public long? PlaySeconds { get; init; }
        /// <summary>是否带有 phase 字段的 FlowInfo（0x18 大多数容器增量与副本流程无关）。</summary>
        public bool HasFlow { get; init; }
        public string Error { get; init; } = string.Empty;
    }

    /// <summary>
    /// 场景服副本流程通知解码（0x17 SyncDungeon 全量 / 0x18 SyncDungeonDirtyData 增量）。
    /// 只读取 SceneUuid 与 FlowInfo，其余字段按长度跳过；所有长度、字段数、重复字段、容器标记都做校验。
    /// 纯静态实现，不依赖抓包环境，方便用真实抓包样本做单元测试。
    /// </summary>
    public static class DungeonFlowDecoder
    {
        public const int MaxPayloadBytes = 1 << 20;
        public const int MaxFields = 4096;
        public const int PhasePrepare = 1;
        public const int PhaseReady = 2;
        public const int PhasePlay = 3;

        private const int WireVarint = 0;
        private const int WireFixed64 = 1;
        private const int WireLengthDelimited = 2;
        private const int WireFixed32 = 5;
        private static readonly byte[] DirtyMarker = { 0xEF, 0xBE, 0xAD, 0xDE };

        private readonly struct ProtoValue
        {
            public readonly int WireType;
            public readonly ulong Varint;
            public readonly int Start;
            public readonly int Length;

            public ProtoValue(int wireType, ulong varint, int start, int length)
            {
                WireType = wireType;
                Varint = varint;
                Start = start;
                Length = length;
            }
        }

        /// <summary>解码 0x17 SyncDungeon 全量：外层 field1 → {field1 scene(varint), field2 FlowInfo}。</summary>
        public static bool TryDecodeFullSync(byte[]? payload, out DungeonFlowDecodeResult result)
        {
            result = Fail("未解码");
            if (!ValidatePayload(payload, out string payloadError))
            {
                result = Fail(payloadError);
                return false;
            }

            var outerSchema = new Dictionary<int, int> { { 1, WireLengthDelimited } };
            if (!TryReadFields(payload!, 0, payload!.Length, outerSchema, out var outer, out string error))
            {
                result = Fail(error);
                return false;
            }
            if (!outer.TryGetValue(1, out var dataField))
            {
                result = Fail("缺少全量数据字段");
                return false;
            }

            byte[] data = Slice(payload!, dataField);
            var dataSchema = new Dictionary<int, int> { { 1, WireVarint }, { 2, WireLengthDelimited } };
            if (!TryReadFields(data, 0, data.Length, dataSchema, out var root, out error))
            {
                result = Fail(error);
                return false;
            }
            if (!root.TryGetValue(1, out var sceneField))
            {
                result = Fail("缺少副本场景 ID");
                return false;
            }
            if (!TryToSceneId(sceneField.Varint, out long sceneId))
            {
                result = Fail("副本场景 ID 越界");
                return false;
            }

            int? phase = null;
            long? readySeconds = null;
            long? playSeconds = null;
            bool hasFlow = false;
            if (root.TryGetValue(2, out var flowField))
            {
                hasFlow = true;
                byte[] flowData = Slice(data, flowField);
                var flowSchema = new Dictionary<int, int> { { 1, WireVarint }, { 3, WireVarint }, { 4, WireVarint } };
                if (!TryReadFields(flowData, 0, flowData.Length, flowSchema, out var flow, out error))
                {
                    result = Fail("FlowInfo " + error);
                    return false;
                }
                if (flow.TryGetValue(1, out var phaseField))
                {
                    if (phaseField.Varint > int.MaxValue)
                    {
                        result = Fail("FlowInfo phase 越界");
                        return false;
                    }
                    phase = (int)phaseField.Varint;
                }
                if (flow.TryGetValue(3, out var readyField))
                {
                    if (readyField.Varint > long.MaxValue)
                    {
                        result = Fail("FlowInfo ready_s 越界");
                        return false;
                    }
                    readySeconds = (long)readyField.Varint;
                }
                if (flow.TryGetValue(4, out var playField))
                {
                    if (playField.Varint > long.MaxValue)
                    {
                        result = Fail("FlowInfo play_s 越界");
                        return false;
                    }
                    playSeconds = (long)playField.Varint;
                }
            }

            result = new DungeonFlowDecodeResult
            {
                Success = true,
                SceneId = sceneId,
                Phase = phase,
                ReadySeconds = readySeconds,
                PlaySeconds = playSeconds,
                HasFlow = hasFlow && phase.HasValue
            };
            return true;
        }

        /// <summary>
        /// 解码 0x18 SyncDungeonDirtyData 增量：
        /// 外层 field1 → field1 VData.Buffer（带可选 EF BE AD DE 校验标记的容器格式）。
        /// 没有 FlowInfo（或 flow 里没有 phase）时 HasFlow=false，属于正常情况。
        /// </summary>
        public static bool TryDecodeDirty(byte[]? payload, out DungeonFlowDecodeResult result)
        {
            result = Fail("未解码");
            if (!ValidatePayload(payload, out string payloadError))
            {
                result = Fail(payloadError);
                return false;
            }

            var outerSchema = new Dictionary<int, int> { { 1, WireLengthDelimited } };
            if (!TryReadFields(payload!, 0, payload!.Length, outerSchema, out var outer, out string error))
            {
                result = Fail(error);
                return false;
            }
            if (!outer.TryGetValue(1, out var dataField))
            {
                result = Fail("缺少增量数据字段");
                return false;
            }
            byte[] data = Slice(payload!, dataField);
            var dataSchema = new Dictionary<int, int> { { 1, WireLengthDelimited } };
            if (!TryReadFields(data, 0, data.Length, dataSchema, out var vdata, out error))
            {
                result = Fail(error);
                return false;
            }
            if (!vdata.TryGetValue(1, out var bufferField))
            {
                return FailResult(out result, "缺少 VData.Buffer 字段");
            }
            byte[] buffer = Slice(data, bufferField);
            if (buffer.Length == 0)
            {
                return FailResult(out result, "VData.Buffer 为空");
            }

            var reader = new DirtyContainerReader(buffer);
            if (!reader.TryReadRoot(out long? sceneId, out Dictionary<int, int>? flow, out error))
            {
                return FailResult(out result, error);
            }

            int? phase = null;
            long? readySeconds = null;
            long? playSeconds = null;
            bool hasFlow = false;
            if (flow != null)
            {
                if (flow.TryGetValue(1, out int p))
                {
                    phase = p;
                    hasFlow = true;
                }
                if (flow.TryGetValue(3, out int r)) readySeconds = r;
                if (flow.TryGetValue(4, out int s)) playSeconds = s;
            }

            result = new DungeonFlowDecodeResult
            {
                Success = true,
                SceneId = sceneId is > 0 ? sceneId.Value : 0,
                Phase = phase,
                ReadySeconds = readySeconds,
                PlaySeconds = playSeconds,
                HasFlow = hasFlow
            };
            return true;
        }

        private static bool FailResult(out DungeonFlowDecodeResult result, string error)
        {
            result = Fail(error);
            return false;
        }

        private static DungeonFlowDecodeResult Fail(string error) => new()
        {
            Success = false,
            Error = error
        };

        private static bool ValidatePayload(byte[]? payload, out string error)
        {
            if (payload == null || payload.Length == 0)
            {
                error = "副本消息为空";
                return false;
            }
            if (payload.Length > MaxPayloadBytes)
            {
                error = "副本消息长度超限";
                return false;
            }
            error = string.Empty;
            return true;
        }

        private static byte[] Slice(byte[] data, ProtoValue field) => data.AsSpan(field.Start, field.Length).ToArray();

        private static bool TryToSceneId(ulong raw, out long sceneId)
        {
            sceneId = 0;
            if (raw == 0 || raw > int.MaxValue) return false;
            sceneId = (long)raw;
            return true;
        }

        private static bool TryReadFields(
            byte[] data,
            int start,
            int end,
            IReadOnlyDictionary<int, int> schema,
            out Dictionary<int, ProtoValue> fields,
            out string error)
        {
            fields = new Dictionary<int, ProtoValue>();
            error = string.Empty;
            int pos = start;
            int count = 0;
            while (pos < end)
            {
                if (++count > MaxFields)
                {
                    error = "副本字段过多";
                    return false;
                }
                if (!TryReadVarint(data, ref pos, end, out ulong tag))
                {
                    error = "标签截断";
                    return false;
                }
                int fieldNumber = (int)(tag >> 3);
                int wireType = (int)(tag & 0x07);
                if (fieldNumber <= 0)
                {
                    error = "字段号无效";
                    return false;
                }

                if (schema.TryGetValue(fieldNumber, out int expectedWire))
                {
                    if (wireType != expectedWire)
                    {
                        error = $"字段 {fieldNumber} 类型错误";
                        return false;
                    }
                    if (fields.ContainsKey(fieldNumber))
                    {
                        error = $"字段 {fieldNumber} 重复";
                        return false;
                    }
                    if (wireType == WireVarint)
                    {
                        if (!TryReadVarint(data, ref pos, end, out ulong value))
                        {
                            error = $"字段 {fieldNumber} 数值截断";
                            return false;
                        }
                        fields[fieldNumber] = new ProtoValue(WireVarint, value, 0, 0);
                    }
                    else if (wireType == WireLengthDelimited)
                    {
                        if (!TryReadLength(data, ref pos, end, out int length))
                        {
                            error = $"字段 {fieldNumber} 长度无效";
                            return false;
                        }
                        fields[fieldNumber] = new ProtoValue(WireLengthDelimited, 0, pos, length);
                        pos += length;
                    }
                    else
                    {
                        error = $"字段 {fieldNumber} 不支持的线类型";
                        return false;
                    }
                }
                else
                {
                    if (!TrySkipField(data, ref pos, end, wireType))
                    {
                        error = $"未知字段 {fieldNumber} 无法跳过";
                        return false;
                    }
                }
            }
            return true;
        }

        private static bool TryReadVarint(byte[] data, ref int pos, int end, out ulong value)
        {
            value = 0;
            int shift = 0;
            for (int i = 0; i < 10; i++)
            {
                if (pos >= end) return false;
                byte b = data[pos++];
                if (i == 9 && b > 0x01) return false;
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return true;
                shift += 7;
            }
            return false;
        }

        private static bool TryReadLength(byte[] data, ref int pos, int end, out int length)
        {
            length = 0;
            if (!TryReadVarint(data, ref pos, end, out ulong raw)) return false;
            if (raw > (ulong)(end - pos)) return false;
            length = (int)raw;
            return true;
        }

        private static bool TrySkipField(byte[] data, ref int pos, int end, int wireType)
        {
            switch (wireType)
            {
                case WireVarint:
                    return TryReadVarint(data, ref pos, end, out _);
                case WireFixed64:
                    if (end - pos < 8) return false;
                    pos += 8;
                    return true;
                case WireLengthDelimited:
                    if (!TryReadLength(data, ref pos, end, out int length)) return false;
                    pos += length;
                    return true;
                case WireFixed32:
                    if (end - pos < 4) return false;
                    pos += 4;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// 0x18 容器增量读取器（移植自 饼盒 vendor_observatory/blob.py 的容器格式）：
        /// 可选 EF BE AD DE 校验标记；容器 = i32(-2) + size + 字段序列 + i32(-3)；
        /// 根字段 1 为 int64 场景 ID，字段 2 为 FlowInfo 容器（键 1..8，i32 值）。
        /// </summary>
        private struct DirtyContainerReader
        {
            private readonly byte[] _data;
            private readonly bool _tagged;
            private int _pos;

            public DirtyContainerReader(byte[] data)
            {
                _data = data;
                _pos = 0;
                _tagged = data.Length >= 8 && data[4] == DirtyMarker[0] && data[5] == DirtyMarker[1]
                          && data[6] == DirtyMarker[2] && data[7] == DirtyMarker[3];
            }

            public bool TryReadRoot(out long? sceneId, out Dictionary<int, int>? flow, out string error)
            {
                sceneId = null;
                flow = null;
                error = string.Empty;
                if (!TryReadI32(out int marker) || marker != -2)
                {
                    error = "增量容器起始标记无效";
                    return false;
                }
                if (!TryReadI32(out int size))
                {
                    error = "增量容器长度截断";
                    return false;
                }
                if (size == -3)
                {
                    // -2 后直接 -3 表示空容器
                    if (_pos != _data.Length)
                    {
                        error = "增量容器存在多余尾部";
                        return false;
                    }
                    return true;
                }
                if (size < 0) { error = "增量容器长度无效"; return false; }
                if ((long)_pos + size > _data.Length) { error = "增量容器长度越界"; return false; }
                int end = _pos + size;

                bool seenScene = false;
                bool seenFlow = false;
                while (_pos < end)
                {
                    if (!TryReadI32(out int fieldNumber)) { error = "增量字段号截断"; return false; }
                    if (fieldNumber < 1) { error = "增量字段号无效"; return false; }
                    if (fieldNumber == 1)
                    {
                        if (seenScene) { error = "增量字段 1 重复"; return false; }
                        seenScene = true;
                        if (!TryReadI64(out long scene) || scene < 0) { error = "增量场景 ID 无效"; return false; }
                        sceneId = scene;
                    }
                    else if (fieldNumber == 2)
                    {
                        if (seenFlow) { error = "增量字段 2 重复"; return false; }
                        seenFlow = true;
                        if (!TryReadFlowContainer(end, out flow, out error)) return false;
                    }
                    else
                    {
                        // 未知根字段：按容器声明长度整体跳过剩余内容
                        _pos = end;
                        break;
                    }
                }
                if (_pos != end) { error = "增量容器读取越界"; return false; }
                if (!TryReadI32(out int endMarker) || endMarker != -3) { error = "增量容器结束标记无效"; return false; }
                if (_pos != _data.Length) { error = "增量容器存在多余尾部"; return false; }
                return true;
            }

            private bool TryReadFlowContainer(int parentEnd, out Dictionary<int, int>? flow, out string error)
            {
                flow = null;
                error = string.Empty;
                if (!TryReadI32(out int marker) || marker != -2)
                {
                    error = "FlowInfo 容器起始标记无效";
                    return false;
                }
                if (!TryReadI32(out int size))
                {
                    error = "FlowInfo 容器长度截断";
                    return false;
                }
                if (size == -3)
                {
                    flow = new Dictionary<int, int>();
                    return true;
                }
                if (size < 0) { error = "FlowInfo 容器长度无效"; return false; }
                if ((long)_pos + size > parentEnd) { error = "FlowInfo 容器长度越界"; return false; }
                int end = _pos + size;
                var values = new Dictionary<int, int>(8);
                while (_pos < end)
                {
                    if (!TryReadI32(out int fieldNumber)) { error = "FlowInfo 字段号截断"; return false; }
                    if (fieldNumber < 1) { error = "FlowInfo 字段号无效"; return false; }
                    if (fieldNumber > 8)
                    {
                        // 未知 FlowInfo 字段：剩余内容整体跳过
                        _pos = end;
                        break;
                    }
                    if (values.ContainsKey(fieldNumber)) { error = $"FlowInfo 字段 {fieldNumber} 重复"; return false; }
                    if (!TryReadI32(out int value)) { error = $"FlowInfo 字段 {fieldNumber} 数值截断"; return false; }
                    values[fieldNumber] = value;
                }
                if (_pos != end) { error = "FlowInfo 容器读取越界"; return false; }
                if (!TryReadI32(out int endMarker) || endMarker != -3) { error = "FlowInfo 容器结束标记无效"; return false; }
                if (_pos > parentEnd) { error = "FlowInfo 容器超出根容器范围"; return false; }
                flow = values;
                return true;
            }

            private bool TryReadI32(out int value)
            {
                value = 0;
                if (_pos + 4 > _data.Length) return false;
                value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_pos, 4));
                _pos += 4;
                return !_tagged || TryConsumeMarker();
            }

            private bool TryReadI64(out long value)
            {
                value = 0;
                if (_pos + 8 > _data.Length) return false;
                value = BinaryPrimitives.ReadInt64LittleEndian(_data.AsSpan(_pos, 8));
                _pos += 8;
                return !_tagged || TryConsumeMarker();
            }

            private bool TryConsumeMarker()
            {
                if (_pos + 4 > _data.Length) return false;
                if (_data[_pos] != DirtyMarker[0] || _data[_pos + 1] != DirtyMarker[1]
                    || _data[_pos + 2] != DirtyMarker[2] || _data[_pos + 3] != DirtyMarker[3])
                {
                    return false;
                }
                _pos += 4;
                return true;
            }
        }
    }
}
