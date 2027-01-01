using System;
using System.Collections.Generic;
using TrustStar.Models.PlayerState;

namespace TrustStar.Services.Protocol
{
    /// <summary>
    /// 附近实体与自身战斗状态跟踪器（纯数据，不涉及线程/UI）：由 PacketProcessor 在抓包线程喂入 0x06 / 0x2D / 0x2E / 0x03 的属性集合。
    /// 只保留不稳定空间自动化需要的字段：实体配置 ID、坐标、动作状态（死亡）、战斗状态。
    /// </summary>
    public sealed class NearbyEntityTracker
    {
        private const int AttrEntityId = 0x0A;
        private const int AttrActorState = 11;
        private const int AttrPosition = 52;
        private const int AttrCombatState = 104;
        private const int MaxEntities = 2048;

        private sealed class EntityRecord
        {
            public long Uuid;
            public int EntType;
            public int AttrId;
            public bool HasPosition;
            public float X, Y, Z;
            public bool HasActorState;
            public int ActorState;
            public bool HasCombatState;
            public int CombatState;
        }

        private readonly object _gate = new();
        private readonly Dictionary<long, EntityRecord> _entities = new();

        private bool _hasSelfCombatState;
        private int _selfCombatState;
        private bool _hasSelfActorState;
        private int _selfActorState;

        public SelfCombatSnapshot SelfCombat
        {
            get
            {
                lock (_gate) return new SelfCombatSnapshot(_hasSelfCombatState, _selfCombatState, _hasSelfActorState, _selfActorState);
            }
        }

        /// <summary>实体出现（0x06 appear）或已知实体刷新属性。</summary>
        public void ApplyAppear(long uuid, int entType, GameProto.AttrCollection? attrs, bool isSelf)
        {
            if (uuid == 0) return;
            lock (_gate)
            {
                if (!_entities.TryGetValue(uuid, out var rec))
                {
                    if (_entities.Count >= MaxEntities) _entities.Clear();
                    rec = new EntityRecord { Uuid = uuid, EntType = entType };
                    _entities[uuid] = rec;
                }
                rec.EntType = entType;
                ApplyAttrsLocked(rec, attrs);
                if (isSelf && attrs != null) ApplySelfAttrsLocked(attrs);
            }
        }

        /// <summary>增量属性（0x2D 附近实体 / 0x2E 自身实体）：实体不在表里时按增量创建（携带坐标/配置 ID 也能被查询到）。</summary>
        public void ApplyDelta(long uuid, GameProto.AttrCollection? attrs, bool isSelf)
        {
            if (uuid == 0 || attrs == null || attrs.Attrs.Count == 0) return;
            lock (_gate)
            {
                if (!_entities.TryGetValue(uuid, out var rec))
                {
                    if (_entities.Count >= MaxEntities) _entities.Clear();
                    rec = new EntityRecord { Uuid = uuid, EntType = (int)((uuid >> 6) & 0xFF) };
                    _entities[uuid] = rec;
                }
                ApplyAttrsLocked(rec, attrs);
                if (isSelf) ApplySelfAttrsLocked(attrs);
            }
        }

        public void Remove(long uuid)
        {
            if (uuid == 0) return;
            lock (_gate) _entities.Remove(uuid);
        }

        /// <summary>清空全部实体与自身战斗状态（切场景 / 重连 / 抓包重置）。</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _entities.Clear();
                _hasSelfCombatState = false;
                _selfCombatState = 0;
                _hasSelfActorState = false;
                _selfActorState = 0;
            }
        }

        public List<NearbyEntitySnapshot> Snapshot()
        {
            lock (_gate)
            {
                var list = new List<NearbyEntitySnapshot>(_entities.Count);
                foreach (var rec in _entities.Values)
                {
                    list.Add(new NearbyEntitySnapshot
                    {
                        Uuid = rec.Uuid,
                        EntType = rec.EntType,
                        AttrId = rec.AttrId,
                        HasPosition = rec.HasPosition,
                        X = rec.X,
                        Y = rec.Y,
                        Z = rec.Z,
                        HasActorState = rec.HasActorState,
                        ActorState = rec.ActorState,
                        HasCombatState = rec.HasCombatState,
                        CombatState = rec.CombatState,
                    });
                }
                return list;
            }
        }

        /// <summary>标量属性 RawData 为空 / 缺失时按 0 解码（协议会省略默认值，属性归零时不会带 rawData）。</summary>
        private static int DecodeAttrInt(byte[]? raw)
            => raw == null || raw.Length == 0 ? 0 : GameProto.DecodeAttrInt32(raw);

        private void ApplySelfAttrsLocked(GameProto.AttrCollection attrs)
        {
            foreach (var attr in attrs.Attrs)
            {
                if (attr.Id == AttrCombatState)
                {
                    _selfCombatState = DecodeAttrInt(attr.RawData);
                    _hasSelfCombatState = true;
                }
                else if (attr.Id == AttrActorState)
                {
                    _selfActorState = DecodeAttrInt(attr.RawData);
                    _hasSelfActorState = true;
                }
            }
        }

        private static void ApplyAttrsLocked(EntityRecord rec, GameProto.AttrCollection? attrs)
        {
            if (attrs == null) return;
            foreach (var attr in attrs.Attrs)
            {
                switch (attr.Id)
                {
                    case AttrPosition:
                        if (GameProto.TryDecodeAttrFloat3(attr.RawData, out float x, out float y, out float z))
                        {
                            rec.HasPosition = true;
                            rec.X = x;
                            rec.Y = y;
                            rec.Z = z;
                        }
                        break;
                    case AttrEntityId:
                        rec.AttrId = DecodeAttrInt(attr.RawData);
                        break;
                    case AttrActorState:
                        rec.ActorState = DecodeAttrInt(attr.RawData);
                        rec.HasActorState = true;
                        break;
                    case AttrCombatState:
                        rec.CombatState = DecodeAttrInt(attr.RawData);
                        rec.HasCombatState = true;
                        break;
                }
            }
        }
    }
}
