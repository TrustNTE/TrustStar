using System.Text;
using StarTrustDPS.Models;
using StarTrustDPS.Services.Implementations;
using StarTrustDPS.Services.Interfaces;
using ZstdSharp;
using static StarTrustDPS.Services.Protocol.GameProto;

namespace StarTrustDPS.Services.Protocol
{
    /// <summary>
    /// 星痕共鸣数据帧解码器（对照 StarResonanceDPS algo/packet.js）：
    /// 处理 4 字节大端长度前缀的帧、Notify / FrameDown、zstd 解压，以及伤害/治疗/实体/容器数据分发。
    /// </summary>
    public sealed class PacketProcessor
    {
        private const long ServiceUuid = 0x0000000063335342L;
        private const long SocialServiceUuid = 0x00000000254c89a3L;
        private const long ChatServiceUuid = 0x0000000009d4a768L;
        private const int MethodSocialNotify = 1;
        private const int MethodChatNotify = 1;
        private const int MsgNotify = 2;
        private const int MsgReturn = 3;
        private const int MsgFrameDown = 6;

        private const int MethodSyncNearEntities = 0x06;
        private const int MethodShowMessage = 0x08;
        private const int MethodSyncContainerData = 0x15;
        private const int MethodSyncContainerDirtyData = 0x16;
        private const int MethodSyncNearDeltaInfo = 0x2d;
        private const int MethodSyncToMeDeltaInfo = 0x2e;

        private readonly DpsStatistics _stats;
        private readonly ILogService _log;
        private long _currentUserUuid;

        public long CurrentUserUid => _currentUserUuid != 0 ? _currentUserUuid >> 16 : 0;

        /// <summary>场景服 0x08 文本消息推送（软弹弹问答出题/公布答案等）。在抓包线程触发。</summary>
        public event Action<ShowMessageEvent>? ShowMessageReceived;

        /// <summary>0x2e SyncToMeDeltaInfo 中自身实体的世界坐标（attr 52 / 53）。在抓包线程触发。</summary>
        public event Action<SelfWorldPose>? SelfPoseUpdated;

        public PacketProcessor(DpsStatistics stats, ILogService log)
        {
            _stats = stats;
            _log = log;
        }

        private static bool IsUuidPlayer(long uuid) => (uuid & 0xFFFF) == 640;

        public void Reset()
        {
            _currentUserUuid = 0;
            _stats.CurrentPlayerUid = null;
        }

        public void ProcessPacket(byte[] packets)
        {
            try { ProcessPacketCore(packets, 0); }
            catch (Exception ex) { _log.LogDebug($"[PROTO] 解析失败：{ex.Message}"); }
        }

        private void ProcessPacketCore(byte[] buf, int depth)
        {
            if (depth > 4) return;
            int offset = 0;
            while (offset + 4 <= buf.Length)
            {
                uint packetSize = ReadUInt32BE(buf, offset);
                if (packetSize < 6 || packetSize > (uint)(buf.Length - offset))
                {
                    _log.LogDebug($"[PROTO] 无效包长度 {packetSize}，剩余 {buf.Length - offset}");
                    return;
                }

                int frameEnd = offset + (int)packetSize;
                int cursor = offset + 4;
                ushort packetType = ReadUInt16BE(buf, cursor);
                cursor += 2;
                bool isZstd = (packetType & 0x8000) != 0;
                int msgType = packetType & 0x7fff;

                switch (msgType)
                {
                    case MsgNotify:
                        ProcessNotify(buf, cursor, frameEnd, isZstd);
                        break;
                    case MsgFrameDown:
                        cursor += 4; // serverSequenceId
                        if (cursor < frameEnd)
                        {
                            var nested = buf.AsSpan(cursor, frameEnd - cursor).ToArray();
                            if (isZstd)
                            {
                                var decompressed = TryDecompress(nested);
                                if (decompressed == null) break;
                                nested = decompressed;
                            }
                            ProcessPacketCore(nested, depth + 1);
                        }
                        break;
                    case MsgReturn:
                        break;
                    default:
                        _log.LogDebug($"[PROTO] 忽略消息类型 {msgType}");
                        break;
                }
                offset = frameEnd;
            }
        }

        private void ProcessNotify(byte[] buf, int cursor, int frameEnd, bool isZstd)
        {
            if (cursor + 16 > frameEnd) return;
            ulong serviceUuid = ReadUInt64BE(buf, cursor);
            int methodId = (int)ReadUInt32BE(buf, cursor + 12);
            cursor += 16;

            if (serviceUuid != (ulong)ServiceUuid && serviceUuid != (ulong)SocialServiceUuid && serviceUuid != (ulong)ChatServiceUuid)
            {
                _log.LogDebug($"[PROTO] 跳过非目标服务 Notify：{serviceUuid:X}");
                return;
            }

            var payload = buf.AsSpan(cursor, frameEnd - cursor).ToArray();
            if (isZstd)
            {
                var decompressed = TryDecompress(payload);
                if (decompressed == null) return;
                payload = decompressed;
            }

            if (serviceUuid == (ulong)ChatServiceUuid)
            {
                if (methodId == MethodChatNotify) ProcessChatData(payload);
                return;
            }

            if (serviceUuid == (ulong)SocialServiceUuid)
            {
                if (methodId == MethodSocialNotify) ProcessSocialData(payload);
                return;
            }

            switch (methodId)
            {
                case MethodSyncNearEntities: ProcessSyncNearEntities(payload); break;
                case MethodShowMessage: ProcessShowMessage(payload); break;
                case MethodSyncContainerData: ProcessSyncContainerData(payload); break;
                case MethodSyncContainerDirtyData: ProcessSyncContainerDirtyData(payload); break;
                case MethodSyncNearDeltaInfo: ProcessSyncNearDeltaInfo(payload); break;
                case MethodSyncToMeDeltaInfo: ProcessSyncToMeDeltaInfo(payload); break;
                default: _log.LogDebug($"[PROTO] 跳过 Notify methodId={methodId}"); break;
            }
        }

        private void ProcessShowMessage(byte[] payload)
        {
            var message = DecodeShowMessage(payload);
            if (message == null) return;
            try { ShowMessageReceived?.Invoke(message); }
            catch (Exception ex) { _log.LogDebug($"[PROTO] ShowMessage 事件处理异常：{ex.Message}"); }
        }

        private void ProcessSyncNearDeltaInfo(byte[] payload)
        {
            var deltas = DecodeSyncNearDeltaInfo(payload);
            foreach (var delta in deltas) ProcessAoiSyncDelta(delta);
        }

        private void ProcessSyncToMeDeltaInfo(byte[] payload)
        {
            var info = DecodeSyncToMeDeltaInfo(payload);
            if (info.Uuid != 0 && info.Uuid != _currentUserUuid)
            {
                _currentUserUuid = info.Uuid;
                string uid = (_currentUserUuid >> 16).ToString();
                _stats.CurrentPlayerUid = uid;
                _log.LogInfo($"[DPS] 识别当前玩家 UID：{uid}");
            }
            if (info.BaseDelta != null)
            {
                ProcessAoiSyncDelta(info.BaseDelta);
                ExtractSelfPose(info.BaseDelta);
            }
        }

        /// <summary>
        /// 0x2e 里的 BaseDelta 就是自身实体：attr 52 = 世界坐标 (x,y,z)，attr 53 = 朝向前方点。
        /// 服务端只在移动时下发（静止不发包），所以最后一条坐标即当前位置。
        /// </summary>
        private void ExtractSelfPose(AoiSyncDelta delta)
        {
            var attrs = delta.Attrs;
            if (attrs == null || attrs.Attrs.Count == 0) return;

            Attr? positionAttr = null;
            Attr? forwardAttr = null;
            foreach (var attr in attrs.Attrs)
            {
                if (attr.Id == AttrPosition) positionAttr = attr;
                else if (attr.Id == AttrForwardPoint) forwardAttr = attr;
            }
            if (positionAttr == null || !TryDecodeAttrFloat3(positionAttr.RawData, out float x, out float y, out float z))
                return;

            float fx = 0f, fy = 0f, fz = 0f;
            bool hasForward = forwardAttr != null &&
                              TryDecodeAttrFloat3(forwardAttr.RawData, out fx, out fy, out fz);

            var pose = new SelfWorldPose(x, y, z, hasForward, fx, fy, fz);
            try { SelfPoseUpdated?.Invoke(pose); }
            catch (Exception ex) { _log.LogDebug($"[PROTO] SelfPose 事件处理异常：{ex.Message}"); }
        }

        private void ProcessAoiSyncDelta(AoiSyncDelta delta)
        {
            if (delta.Uuid == 0) return;
            bool isTargetPlayer = IsUuidPlayer(delta.Uuid);
            long targetUid = delta.Uuid >> 16;

            // AOI 增量里的 Attrs 同样会携带 AttrName 等玩家属性，之前漏解析导致部分玩家一直显示「玩家 UID」
            if (isTargetPlayer) ApplyPlayerAttrs(targetUid, delta.Attrs);

            // 场景流 field10 = BuffEffectSync：AddTo 携带 BuffID，Remove 只有运行时 BuffUuid，由 DpsStatistics 按 Uuid 关联
            foreach (var buff in delta.Buffs)
            {
                long hostUuid = buff.HostUuid != 0 ? buff.HostUuid : delta.Uuid;
                if (!IsUuidPlayer(hostUuid)) continue;
                long hostUid = hostUuid >> 16;
                _stats.ApplyBuffEffect(hostUid, buff.Type, buff.BuffUuid, buff.BuffId);
                if (buff.BuffId > 0) _stats.AddBuffHint(hostUid, buff.BuffId);
            }

            var skillEffect = delta.SkillEffects;
            if (skillEffect == null) return;

            foreach (var dmg in skillEffect.Damages)
            {
                int skillId = dmg.OwnerId;
                if (skillId == 0) continue;

                long attackerUuid = dmg.TopSummonerId != 0 ? dmg.TopSummonerId : dmg.AttackerUuid;
                if (attackerUuid == 0) continue;
                bool isAttackerPlayer = IsUuidPlayer(attackerUuid);
                long attackerUid = attackerUuid >> 16;

                long damage = dmg.HasValue ? dmg.Value : (dmg.HasLuckyValue ? dmg.LuckyValue : 0);
                if (damage == 0) continue;

                bool isCrit = dmg.HasTypeFlag && (dmg.TypeFlag & 1) == 1;
                bool isHeal = dmg.Type == EDamageTypeHeal;
                bool isLucky = dmg.HasLuckyValue;
                long hpLessen = dmg.HpLessenValue;

                if (isTargetPlayer)
                {
                    if (isHeal)
                    {
                        if (isAttackerPlayer) _stats.AddHealing(attackerUid, skillId, damage, isCrit, isLucky);
                    }
                    else
                    {
                        _stats.AddTakenDamage(targetUid, damage);
                    }
                }
                else
                {
                    if (!isHeal && isAttackerPlayer)
                        _stats.AddDamage(attackerUid, skillId, damage, isCrit, isLucky, hpLessen);
                }

                _log.LogTrace($"[DPS-TRACE] src={attackerUid} tgt={targetUid} skill={skillId} {(isHeal ? "Heal" : "Damage")} value={damage} crit={isCrit} lucky={isLucky} hpLessen={hpLessen}");
            }
        }

        private void ProcessSyncNearEntities(byte[] payload)
        {
            foreach (var entity in DecodeSyncNearEntities(payload))
            {
                if (entity.EntType != EEntityTypeEntChar || entity.Uuid == 0) continue;
                long playerUid = entity.Uuid >> 16;
                ApplyPlayerAttrs(playerUid, entity.Attrs);
            }
        }

        /// <summary>把玩家属性集合（SyncNearEntities 与 AoiSyncDelta.Attrs 共用）写入统计层。</summary>
        private void ApplyPlayerAttrs(long playerUid, AttrCollection? attrs)
        {
            if (attrs == null) return;
            foreach (var attr in attrs.Attrs)
            {
                if (attr.Id == 0 || attr.RawData == null || attr.RawData.Length == 0) continue;
                switch (attr.Id)
                {
                    case AttrName:
                        var name = DecodeAttrString(attr.RawData);
                        if (!string.IsNullOrEmpty(name)) _stats.SetName(playerUid, name);
                        break;
                    case AttrProfessionId:
                        int professionId = DecodeAttrInt32(attr.RawData);
                        if (professionId != 0) _stats.SetProfession(playerUid, professionId);
                        break;
                    case AttrFightPoint:
                        int fightPoint = DecodeAttrInt32(attr.RawData);
                        if (fightPoint != 0) _stats.SetFightPoint(playerUid, fightPoint);
                        break;
                    case AttrSeasonStrength:
                        int seasonStrength = DecodeAttrInt32(attr.RawData);
                        if (seasonStrength != 0) _stats.SetSeasonStrength(playerUid, seasonStrength);
                        break;
                }
            }
        }

        private void ProcessSyncContainerData(byte[] payload)
        {
            var info = DecodeSyncContainerData(payload);
            if (info == null || info.CharId == 0) return;
            if (!string.IsNullOrEmpty(info.Name)) _stats.SetName(info.CharId, info.Name);
            if (info.HasFightPoint) _stats.SetFightPoint(info.CharId, info.FightPoint);
            if (info.HasStageCfgId) _stats.SetStageCfgId(info.CharId, info.StageCfgId);
        }

        /// <summary>社交资料推送：一次补齐自己以及队伍列表里全部队友的名字、职业、流派阶段、巡游强度、能力评分。</summary>
        private void ProcessSocialData(byte[] payload)
        {
            var info = DecodeSocialData(payload);
            if (info == null) return;

            ApplySocialDataInfo(info);
            foreach (var member in info.TeamMembers)
            {
                if (member.CharId == info.CharId) continue;
                ApplySocialDataInfo(member);
            }
        }

        private void ApplySocialDataInfo(SocialDataInfo info)
        {
            if (info.CharId == 0) return;
            if (!string.IsNullOrEmpty(info.Name)) _stats.SetName(info.CharId, info.Name);
            if (info.ProfessionId != 0) _stats.SetProfession(info.CharId, info.ProfessionId);
            if (info.HasStageCfgId) _stats.SetStageCfgId(info.CharId, info.StageCfgId);
            if (info.HasFightPoint) _stats.SetFightPoint(info.CharId, info.FightPoint);
            if (info.HasSeasonStrength) _stats.SetSeasonStrength(info.CharId, info.SeasonStrength);
            _log.LogDebug($"[DPS] 社交资料：{info.Name ?? "?"}（UID {info.CharId}）职业={info.ProfessionId} 阶段={info.StageCfgId} 巡游强度={info.SeasonStrength} 能力评分={info.FightPoint}");
        }

        /// <summary>
        /// 正式服聊天服务：世界/场景频道发送者带 UID+名字，先记入资料表（0 伤害不会进排行榜），
        /// 这样开打前就能把名字抓到手，等该玩家造成伤害时直接显示名字而不是 UID。
        /// </summary>
        private void ProcessChatData(byte[] payload)
        {
            var sender = DecodeChatSenderInfo(payload);
            if (sender == null) return;
            _stats.SetName(sender.Uid, sender.Name);
        }

        private void ProcessSyncContainerDirtyData(byte[] payload)
        {
            if (_currentUserUuid == 0) return;
            var buffer = DecodeSyncContainerDirtyBuffer(payload);
            if (buffer == null || buffer.Length < 8) return;

            try
            {
                var reader = new BigEndianReader(buffer);
                if (!reader.StreamHasIdentifier()) return;

                int fieldIndex = reader.ReadInt32();
                reader.ReadInt32(); // skip
                long currentUid = _currentUserUuid >> 16;
                if (fieldIndex == 2)
                {
                    if (!reader.StreamHasIdentifier()) return;
                    fieldIndex = reader.ReadInt32();
                    reader.ReadInt32();
                    switch (fieldIndex)
                    {
                        case 5:
                            string name = reader.ReadStreamString();
                            if (!string.IsNullOrEmpty(name)) _stats.SetName(currentUid, name);
                            break;
                        case 35:
                            int fightPoint = reader.ReadInt32();
                            reader.ReadInt32();
                            _stats.SetFightPoint(currentUid, fightPoint);
                            break;
                    }
                }
            }
            catch { }
        }

        private static byte[]? TryDecompress(byte[] data)
        {
            try
            {
                using var decompressor = new Decompressor();
                return decompressor.Unwrap(data).ToArray();
            }
            catch
            {
                return null;
            }
        }

        private static uint ReadUInt32BE(byte[] b, int off) =>
            ((uint)b[off] << 24) | ((uint)b[off + 1] << 16) | ((uint)b[off + 2] << 8) | b[off + 3];

        private static ushort ReadUInt16BE(byte[] b, int off) => (ushort)((b[off] << 8) | b[off + 1]);

        private static ulong ReadUInt64BE(byte[] b, int off) =>
            ((ulong)ReadUInt32BE(b, off) << 32) | ReadUInt32BE(b, off + 4);

        private sealed class BigEndianReader
        {
            private readonly byte[] _buffer;
            private int _offset;

            public BigEndianReader(byte[] buffer) => _buffer = buffer;

            public int ReadInt32()
            {
                int v = (_buffer[_offset] << 24) | (_buffer[_offset + 1] << 16) | (_buffer[_offset + 2] << 8) | _buffer[_offset + 3];
                _offset += 4;
                return v;
            }

            public bool StreamHasIdentifier()
            {
                int a = ReadInt32();
                ReadInt32();
                if (a != unchecked((int)0xfffffffe)) return false;
                int b = ReadInt32();
                ReadInt32();
                if (b != unchecked((int)0xfffffffd)) return false;
                return true;
            }

            public string ReadStreamString()
            {
                int length = ReadInt32();
                ReadInt32();
                if (length <= 0 || _offset + length > _buffer.Length) return string.Empty;
                string s = Encoding.UTF8.GetString(_buffer, _offset, length);
                _offset += length;
                ReadInt32();
                return s;
            }
        }
    }
}