using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Google.Protobuf;
using TrustStar.Models.AdventureIndex;

namespace TrustStar.Services.Protocol
{
    /// <summary>
    /// 任务协议解码：
    /// - 0x4c 任务步骤切换（questId / 旧 stepId / 新 stepId）
    /// - 0x4b 新任务加入、0x4e 任务完成（questId）
    /// - 0x15 SyncContainerData 内层 field8 任务容器（已接任务 + 当前 stepId；数据量大，调用方必须放到后台线程）
    /// - 0x16 SyncContainerDirtyData 全量任务脏容器（仅识别完整列表形态，增量形态不猜）
    /// </summary>
    public static class QuestProtoDecoder
    {
        private const int TaskContainerFieldNumber = 8;

        public static bool TryDecodeQuestStepChanged(byte[] payload, out QuestStepChangedEvent evt)
        {
            evt = new QuestStepChangedEvent();
            try
            {
                byte[]? inner = ReadOuterField1(payload);
                if (inner == null) return false;

                int questId = 0, oldStepId = 0, newStepId = 0;
                var input = new CodedInputStream(inner);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                    {
                        switch (field)
                        {
                            case 1: questId = input.ReadInt32(); break;
                            case 2: oldStepId = input.ReadInt32(); break;
                            case 4: newStepId = input.ReadInt32(); break;
                            default: input.SkipLastField(); break;
                        }
                    }
                    else input.SkipLastField();
                }

                if (questId <= 0 || newStepId <= 0) return false;
                evt = new QuestStepChangedEvent { QuestId = questId, OldStepId = oldStepId, NewStepId = newStepId };
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool TryDecodeQuestAccepted(byte[] payload, out QuestAcceptedEvent evt)
        {
            evt = new QuestAcceptedEvent();
            if (!TryDecodeInnerQuestId(payload, out int questId)) return false;
            evt = new QuestAcceptedEvent { QuestId = questId };
            return true;
        }

        public static bool TryDecodeQuestCompleted(byte[] payload, out QuestCompletedEvent evt)
        {
            evt = new QuestCompletedEvent();
            if (!TryDecodeInnerQuestId(payload, out int questId)) return false;
            evt = new QuestCompletedEvent { QuestId = questId };
            return true;
        }

        private static bool TryDecodeInnerQuestId(byte[] payload, out int questId)
        {
            questId = 0;
            try
            {
                byte[]? inner = ReadOuterField1(payload);
                if (inner == null) return false;
                var input = new CodedInputStream(inner);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wireType = WireFormat.GetTagWireType(tag);
                    if (field == 1)
                    {
                        if (wireType == WireFormat.WireType.Varint)
                        {
                            questId = input.ReadInt32();
                            return questId > 0;
                        }
                        if (wireType == WireFormat.WireType.LengthDelimited)
                        {
                            // 0x4b 实际形态：外层 f1 → 内层 f1(bytes=varint questId)，没有内层字段 tag
                            byte[] raw = input.ReadBytes().ToByteArray();
                            if (raw.Length == 0) return false;
                            questId = new CodedInputStream(raw).ReadInt32();
                            return questId > 0;
                        }
                    }
                    input.SkipLastField();
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 解析 0x15 SyncContainerData：外层 field1 → CharSerialize → field8 任务容器 → 每条 field1 的 {questId, stepId, status, targetType}。
        /// 返回 false 表示未找到任务容器或解码失败；返回 true 且列表为空表示服务端当前没有已接任务。
        /// </summary>
        public static bool TryDecodeSyncTaskEntries(byte[] payload, out IReadOnlyList<QuestTaskEntry> entries)
        {
            entries = Array.Empty<QuestTaskEntry>();
            try
            {
                byte[]? charSerialize = ReadOuterField1(payload);
                if (charSerialize == null) return false;

                byte[]? container = null;
                var input = new CodedInputStream(charSerialize);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == TaskContainerFieldNumber
                        && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    {
                        container = input.ReadBytes().ToByteArray();
                        break;
                    }
                    input.SkipLastField();
                }
                if (container == null) return false;
                entries = ParseTaskContainer(container);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static List<QuestTaskEntry> ParseTaskContainer(byte[] container)
        {
            var result = new List<QuestTaskEntry>();
            if (container.Length == 0) return result;

            var input = new CodedInputStream(container);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                if (WireFormat.GetTagFieldNumber(tag) == 1
                    && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ParseTaskEntry(input.ReadBytes().ToByteArray());
                    if (entry != null) result.Add(entry);
                }
                else input.SkipLastField();
            }
            return result;
        }

        private static QuestTaskEntry? ParseTaskEntry(byte[] data)
        {
            try
            {
                int questId = 0, stepId = 0, status = 0, targetType = 0;
                byte[]? detail = null;
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                        questId = input.ReadInt32();
                    else if (field == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        detail = input.ReadBytes().ToByteArray();
                    else input.SkipLastField();
                }
                if (detail == null) return questId > 0 ? new QuestTaskEntry { QuestId = questId } : null;

                var detailInput = new CodedInputStream(detail);
                while ((tag = detailInput.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                    {
                        int innerQuestId = detailInput.ReadInt32();
                        if (innerQuestId > 0) questId = innerQuestId;
                    }
                    else if (field == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                        stepId = detailInput.ReadInt32();
                    else if (field == 3 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                        status = detailInput.ReadInt32();
                    else if (field == 9 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        targetType = ParseGoalTargetType(detailInput.ReadBytes().ToByteArray());
                    else detailInput.SkipLastField();
                }

                if (questId <= 0) return null;
                return new QuestTaskEntry { QuestId = questId, StepId = stepId, Status = status, TargetType = targetType };
            }
            catch
            {
                return null;
            }
        }

        private static int ParseGoalTargetType(byte[] data)
        {
            try
            {
                int targetType = 0;
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                        targetType = input.ReadInt32();
                    else input.SkipLastField();
                }
                return targetType;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// 解析 0x16 SyncContainerDirtyData 的全量任务脏容器：field8 内「count + 每个任务子对象」。
        /// 只接受结构完整的全量快照；步骤切换等增量脏包结构不同，返回 false（步骤变化以 0x4c/0x15 为准）。
        /// </summary>
        public static bool TryDecodeDirtyTaskQuestIds(byte[] payload, out IReadOnlyList<int> questIds)
        {
            questIds = Array.Empty<int>();
            byte[]? buffer = GameProto.DecodeSyncContainerDirtyBuffer(payload);
            if (buffer == null) return false;
            return TryParseDirtyFullTaskSnapshot(buffer, out questIds);
        }

        /// <summary>解析 0x16 全量任务脏容器 buffer（小端 int32 序列）；供单测与解码入口共用。</summary>
        public static bool TryParseDirtyFullTaskSnapshot(byte[] buffer, out IReadOnlyList<int> questIds)
        {
            questIds = Array.Empty<int>();
            try
            {
                if (buffer.Length < 44 || buffer.Length % 4 != 0) return false;
                int n = buffer.Length / 4;
                int I(int index) => BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(index * 4, 4));

                // 头部：-2, len, 8, -2, len, 1, 0, 0, count
                if (I(0) != -2 || I(2) != TaskContainerFieldNumber || I(3) != -2
                    || I(5) != 1 || I(6) != 0 || I(7) != 0) return false;
                int count = I(8);
                if (count <= 0 || count > 500) return false;

                var ids = new List<int>(count);
                int p = 9;
                for (int i = 0; i < count; i++)
                {
                    if (p + 2 >= n) return false;
                    int questId = I(p);
                    if (questId <= 0 || I(p + 1) != -2) return false;
                    int objectLen = I(p + 2);
                    if (objectLen <= 0 || objectLen % 4 != 0) return false;
                    // 子对象布局：-2, 48(字节数), 12 个负载 int32, -3；p 指向 questId，-2 在 p+1
                    int closeIndex = p + 3 + objectLen / 4;
                    if (closeIndex >= n || I(closeIndex) != -3) return false;
                    ids.Add(questId);
                    p = closeIndex + 1;
                }
                // 尾部应为内层容器结束 -3 与外层结束 -3
                if (p + 1 != n - 1 || I(p) != -3 || I(p + 1) != -3) return false;
                questIds = ids;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static byte[]? ReadOuterField1(byte[] payload)
        {
            if (payload == null || payload.Length == 0) return null;
            var input = new CodedInputStream(payload);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                if (WireFormat.GetTagFieldNumber(tag) == 1
                    && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                {
                    return input.ReadBytes().ToByteArray();
                }
                input.SkipLastField();
            }
            return null;
        }
    }
}
