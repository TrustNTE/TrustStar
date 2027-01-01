using Google.Protobuf;
using TrustStar.Models;
using TrustStar.Models.PlayerState;

namespace TrustStar.Services.Protocol
{
    /// <summary>
    /// 星痕共鸣游戏协议的消息模型与手工解码（字段号对照 StarResonanceDPS 的 blueprotobuf.js）。
    /// 只解 DPS 统计用到的字段，其余字段直接跳过。
    /// </summary>
    public static class GameProto
    {
        public const int EDamageTypeHeal = 2;
        public const int EEntityTypeEntChar = 10;

        public const int AttrName = 0x01;
        public const int AttrProfessionId = 0xdc;
        public const int AttrSeasonStrength = 0x2cb0;
        public const int AttrFightPoint = 0x272e;

        /// <summary>自身实体世界坐标（protobuf vec3：field1/2/3 = x/y/z float32，单位米）。</summary>
        public const int AttrPosition = 52;          // 0x34
        /// <summary>朝向前方 0.3~1.2m 的点（vec3，与 attr 52 同格式），用于推算朝向。</summary>
        public const int AttrForwardPoint = 53;      // 0x35

        // ───────────── 自身场景属性（SyncToMeDeltaInfo 的 BaseDelta） ─────────────
        /// <summary>attr 340：当前场景名（裸字符串：长度 varint + UTF-8）。</summary>
        public const int AttrSceneName = 340;
        /// <summary>attr 341：当前场景基础 ID（对应 SceneTable.id）。</summary>
        public const int AttrSceneBasicId = 341;
        /// <summary>attr 342：当前场景实例 UUID。</summary>
        public const int AttrSceneUuid = 342;
        /// <summary>attr 343：当前分线/频道号。</summary>
        public const int AttrSceneChannel = 343;

        // ───────────── Boss（非玩家实体）读条/目标属性 ─────────────
        /// <summary>attr 11：实体状态，2=读条中，0=空闲。</summary>
        public const int AttrEntityState = 11;
        /// <summary>attr 10：实体配置 ID（怪物 / NPC / 可交互物，如不稳定空间首领、镜审判怪物等）。</summary>
        public const int AttrEntityId = 0x0A;
        /// <summary>attr 104：战斗状态（非 0 = 战斗中），自身 / 附近实体都用它判断等待脱战。</summary>
        public const int AttrCombatState = 104;
        /// <summary>attr 100：当前正在施放的技能 ID（空闲为 0）。</summary>
        public const int AttrCastSkillId = 100;
        /// <summary>attr 101：连段/阶段序号。</summary>
        public const int AttrCastCombo = 101;
        /// <summary>attr 106：读条开始时间戳（毫秒）。</summary>
        public const int AttrCastBeginTimeMs = 106;
        /// <summary>attr 108：施放计数。</summary>
        public const int AttrCastCount = 108;
        /// <summary>attr 30 / 450 / 456：当前目标实体 UUID。</summary>
        public const int AttrTargetUuid = 30;
        public const int AttrTargetUuidEx1 = 450;
        public const int AttrTargetUuidEx2 = 456;
        /// <summary>attr 11310 / 11320：当前生命 / 生命上限。</summary>
        public const int AttrHp = 11310;
        public const int AttrMaxHp = 11320;

        public sealed class SyncDamageInfo
        {
            public bool HasValue;
            public long Value;
            public bool HasLuckyValue;
            public long LuckyValue;
            public long HpLessenValue;
            public long AttackerUuid;
            public long TopSummonerId;
            public int OwnerId;
            public int Type;
            public int TypeFlag;
            public bool IsCrit;
            public bool IsMiss;
            public bool IsDead;
            public bool HasTypeFlag;
        }

        public sealed class SkillEffect
        {
            public long Uuid;
            public readonly List<SyncDamageInfo> Damages = new();
            public long TotalDamage;
        }

        /// <summary>
        /// AoiSyncDelta field 10 → BuffEffectSync{2 repeated BuffEffect}（2026-12-28~29 实机抓包复核；2027-01-01 补充 Layer 刷新事件）。
        /// Type 为 BuffEvent（1=AddTo、2=Remove、3=Replace、4=Timer、5=StackLayer、6=Update；其中 Type=6 的 LogicEffectType 实测为 19，
        /// RawData 为 {1=当前层数/数值, 2=持续时间(可选), 3=时间戳}，与 AddTo(LogicEffectType=18) 的 RawData 结构不同）。
        /// 注意：AoiSyncDelta.field 11 是另一条无关消息（其 field 2 为 varint），不能按 BuffEffectSync 解析；
        /// 字段映射与改动前后原因见 DecodeAoiSyncDelta 的方法注释。
        /// </summary>
        public sealed class BuffEffectEntry
        {
            public int Type;
            public int BuffUuid;
            public long HostUuid;
            public long TriggerTime;
            /// <summary>AddTo 的 LogicEffect RawData 里携带的 BuffTable BuffID；Remove / Update 事件为 0 时由统计层按 BuffUuid 关联。</summary>
            public int BuffId;
            /// <summary>LogicEffect RawData field7 记录的释放者/来源实体 UUID（0 表示该事件未携带，用宿主兜底）。</summary>
            public long SourceUuid;
            /// <summary>BuffLogicEffectInfo field1：18=AddTo 初始化，19=层数/持续时间更新（Type=6），11 等其它效果只保留原始值。</summary>
            public int EffectType;
            /// <summary>Type=6 的 LogicEffect RawData field1：最新层数（绝对层数，不是增量）。</summary>
            public bool HasStackCount;
            public int StackCount;
            /// <summary>Buff 持续时间（毫秒）：AddTo 取 RawData field11，Update 取 RawData field2；0 表示事件未携带。</summary>
            public int DurationMs;
        }

        public sealed class AoiSyncDelta
        {
            public long Uuid;
            /// <summary>AOI 增量中携带的实体属性（含玩家名、职业、能力评分、巡游强度）。</summary>
            public AttrCollection? Attrs;
            public SkillEffect? SkillEffects;
            public readonly List<BuffEffectEntry> Buffs = new();
        }

        public sealed class SyncToMeDeltaInfo
        {
            public AoiSyncDelta? BaseDelta;
            public long Uuid;
        }

        /// <summary>
        /// 场景服 Notify method 0x03（场景全量同步，切图/回到大世界/场景重载时下发）：
        /// 旧格式顶层直接是 f1 场景属性集合（attr 340~343）+ f2 自身实体；
        /// 2026-12-30 起外层多包一层 f1，内层才是 f1 场景属性 + f2 自身实体（f1 uuid、f2 实体类型、f3 全量属性含 attr 52/53 坐标/朝向）+ f7/f8/f9。
        /// </summary>
        public sealed class SceneSyncInfo
        {
            public AttrCollection? SceneAttrs;
            public Entity? Self;
        }

        public sealed class Attr
        {
            public int Id;
            public byte[]? RawData;
        }

        public sealed class AttrCollection
        {
            public long Uuid;
            public readonly List<Attr> Attrs = new();
        }

        public sealed class Entity
        {
            public long Uuid;
            public int EntType;
            public AttrCollection? Attrs;
        }

        public sealed class SyncContainerDataInfo
        {
            public long CharId;
            public string? Name;
            public int FightPoint;
            public bool HasFightPoint;
            public int CurProfessionId;
            public int StageCfgId;
            public bool HasStageCfgId;
            /// <summary>0x15 解码出的角色配置：意志 / 技能栏 / 天赋 / 心相仪 / 映痕。</summary>
            public CharacterLoadoutSnapshot Loadout { get; set; } = CharacterLoadoutSnapshot.Empty;
        }

        public sealed class SocialDataInfo
        {
            public long CharId;
            public string? Name;
            /// <summary>角色等级：basic_data.level（字段 6）。</summary>
            public int RoleLevel;
            public bool HasRoleLevel;
            /// <summary>赛季等级：basic_data.season_level（字段 19），游戏内显示为 角色等级(+赛季等级)。</summary>
            public int SeasonLevel;
            public bool HasSeasonLevel;
            public int ProfessionId;
            public int StageCfgId;
            public bool HasStageCfgId;
            public int FightPoint;
            public bool HasFightPoint;
            public int SeasonStrength;
            public bool HasSeasonStrength;
            /// <summary>SocialData.team_data（field 12）里随包下发的队友资料，正式服队伍成员姓名/职业/流派都在这里。</summary>
            public readonly List<SocialDataInfo> TeamMembers = new();
            /// <summary>本包是否带 team_data（field 12）：带了才是权威的整队名单（可能为空表=不在队伍里）；没带则不能拿来覆盖队伍名单。</summary>
            public bool HasTeamData;
        }

        /// <summary>正式服社交服务 0x09d4a768 method=1 的聊天/公告消息发送者（UID + 名字）。</summary>
        public sealed class ChatSenderInfo
        {
            public long Uid;
            public string Name = string.Empty;
        }

        // ───────────── 逐字段解码 ─────────────

        /// <param name="failedDeltaCount">解码失败被跳过的 delta 数，调用方据此做限流告警，避免再次静默丢数据。</param>
        public static List<AoiSyncDelta> DecodeSyncNearDeltaInfo(byte[] data, out int failedDeltaCount)
        {
            var list = new List<AoiSyncDelta>();
            failedDeltaCount = 0;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                if (WireFormat.GetTagFieldNumber(tag) == 1 &&
                    WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                {
                    // 单个 delta 解码失败时只跳过该 delta，不能让同一包里的其他玩家伤害一起丢掉；
                    // 失败数量通过 failedDeltaCount 交回 PacketProcessor 做限流 WARN，不再完全静默。
                    var raw = input.ReadBytes().ToByteArray();
                    try { list.Add(DecodeAoiSyncDelta(raw)); }
                    catch { failedDeltaCount++; }
                }
                else
                    input.SkipLastField();
            }
            return list;
        }

        public static SyncToMeDeltaInfo DecodeSyncToMeDeltaInfo(byte[] data)
        {
            var result = new SyncToMeDeltaInfo();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                if (WireFormat.GetTagFieldNumber(tag) == 1 &&
                    WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                {
                    var inner = new CodedInputStream(input.ReadBytes().ToByteArray());
                    uint t2;
                    while ((t2 = inner.ReadTag()) != 0)
                    {
                        int innerField = WireFormat.GetTagFieldNumber(t2);
                        var innerWireType = WireFormat.GetTagWireType(t2);
                        if (innerField == 1 && innerWireType == WireFormat.WireType.LengthDelimited)
                            result.BaseDelta = DecodeAoiSyncDelta(inner.ReadBytes().ToByteArray());
                        else if (innerField == 5 && innerWireType == WireFormat.WireType.Varint)
                            result.Uuid = inner.ReadInt64();
                        else
                            inner.SkipLastField();
                    }
                }
                else input.SkipLastField();
            }
            return result;
        }

        /// <summary>
        /// 场景服 Notify method 0x03 载荷解码：field1 → AttrCollection（场景属性），field2 → Entity（自身实体 + 全量属性）。
        /// 其他字段（f7/f8 实例 uuid 字符串、f9 空）本方法直接跳过。
        /// 2026-12-30 起服务端把整个 SyncSceneInfo 又包了一层外层 field1：
        /// 外层 f1 → 内层 { f1 场景属性, f2 自身实体, f7/f8/f9 }；旧格式仍是顶层直接 f1/f2，两种都兼容。
        /// </summary>
        public static SceneSyncInfo? DecodeSceneSyncInfo(byte[] data)
        {
            if (data == null || data.Length == 0) return null;
            if (TryUnwrapSceneSyncInfoEnvelope(data, out byte[]? innerData))
                return DecodeSceneSyncInfoBody(innerData!);
            return DecodeSceneSyncInfoBody(data);
        }

        /// <summary>
        /// 判断并拆掉 0x03 新格式的外层 field1 包裹：顶层只有 field1 长度字段，且 field1 内容本身以 field1 长度字段开头。
        /// 旧格式顶层 field1 是 AttrCollection（内部是 f1 varint uuid 或 f2 attrs），不会命中该条件。
        /// </summary>
        private static bool TryUnwrapSceneSyncInfoEnvelope(byte[] data, out byte[]? innerData)
        {
            innerData = null;
            try
            {
                var input = new CodedInputStream(data);
                uint tag;
                byte[]? outerField1 = null;
                bool onlyField1 = true;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wireType = WireFormat.GetTagWireType(tag);
                    if (field == 1 && wireType == WireFormat.WireType.LengthDelimited && outerField1 == null)
                        outerField1 = input.ReadBytes().ToByteArray();
                    else
                    {
                        onlyField1 = false;
                        input.SkipLastField();
                    }
                }
                if (!onlyField1 || outerField1 == null || outerField1.Length == 0) return false;

                var innerInput = new CodedInputStream(outerField1);
                uint innerTag = innerInput.ReadTag();
                if (innerTag == 0
                    || WireFormat.GetTagFieldNumber(innerTag) != 1
                    || WireFormat.GetTagWireType(innerTag) != WireFormat.WireType.LengthDelimited)
                    return false;

                innerData = outerField1;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static SceneSyncInfo? DecodeSceneSyncInfoBody(byte[] data)
        {
            var result = new SceneSyncInfo();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    result.SceneAttrs = DecodeAttrCollection(input.ReadBytes().ToByteArray());
                else if (field == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    result.Self = DecodeEntity(input.ReadBytes().ToByteArray());
                else
                    input.SkipLastField();
            }
            return result.SceneAttrs != null || result.Self != null ? result : null;
        }

        /// <summary>
        /// 场景服 Notify method 0x08（展示 MessageTable 消息）载荷：
        /// field1 → field2 → { field1: code, field5: [消息ID字符串, 参数...] }。
        /// 抓包样本：0a 10 12 0e 08 01 2a 07 "1004702" 2a 01 "9"。
        /// </summary>
        public static ShowMessageEvent? DecodeShowMessage(byte[] data)
        {
            try
            {
                byte[]? wrapper = null;
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        wrapper = input.ReadBytes().ToByteArray();
                    else
                        input.SkipLastField();
                }
                if (wrapper == null || wrapper.Length == 0) return null;

                byte[]? body = null;
                var inner = new CodedInputStream(wrapper);
                while ((tag = inner.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        body = inner.ReadBytes().ToByteArray();
                    else
                        inner.SkipLastField();
                }
                body ??= wrapper;

                int code = 0;
                var values = new List<string>();
                var bodyInput = new CodedInputStream(body);
                while ((tag = bodyInput.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wireType = WireFormat.GetTagWireType(tag);
                    if (field == 1 && wireType == WireFormat.WireType.Varint)
                        code = bodyInput.ReadInt32();
                    else if (field == 5 && wireType == WireFormat.WireType.LengthDelimited)
                        values.Add(bodyInput.ReadString());
                    else
                        bodyInput.SkipLastField();
                }
                if (values.Count == 0) return null;

                return new ShowMessageEvent
                {
                    Code = code,
                    MessageId = values[0],
                    Args = values.Count > 1 ? values.GetRange(1, values.Count - 1) : Array.Empty<string>()
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 场景服 Notify 0x05 传送通知（异次元惩戒进场 / 出场抓包实测）：
        /// payload.f1 → f1 → { f1 场景基础 ID, f2, f3 → { f2 → { f1 → { f1/f2/f3 = x/y/z float32, f4 = 朝向 float32(可缺省) }, f2 = 传送特效 ID }, f3 → { f1 = 传送类型 } }, f5 }。
        /// 样本（进场 295）：0a2a0a28080b10021a2012190a140dae67ba43150ad770421d3d8ae142250000704210b9171a0308a7022801 → (372.81, 60.21, 112.77)。
        /// 样本（出场 298）：0a250a23080b10021a1b12140a0f0d6666b743159a9970421dcdccce4210b9171a0308aa022801 → (366.80, 60.15, 103.40)。
        /// 解不出场景 ID 与坐标时返回 null（不是传送通知）。
        /// </summary>
        public static TeleportNoticeEvent? DecodeTeleportNotice(byte[] data)
        {
            try
            {
                if (data == null || data.Length == 0) return null;

                // 外层 f1 → f1 才到传送详情
                byte[]? l1 = ReadFirstLengthDelimited(data, 1);
                if (l1 == null) return null;
                byte[]? l2 = ReadFirstLengthDelimited(l1, 1);
                if (l2 == null) return null;

                int sceneId = 0;
                int fxId = 0;
                int teleportType = 0;
                bool hasTeleportType = false;
                bool hasPosition = false;
                bool hasRotation = false;
                float x = 0, y = 0, z = 0, rotation = 0;

                var input = new CodedInputStream(l2);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wire = WireFormat.GetTagWireType(tag);
                    if (field == 1 && wire == WireFormat.WireType.Varint)
                    {
                        sceneId = input.ReadInt32();
                    }
                    else if (field == 3 && wire == WireFormat.WireType.LengthDelimited)
                    {
                        byte[] f3 = input.ReadBytes().ToByteArray();
                        var f3Input = new CodedInputStream(f3);
                        uint t3;
                        while ((t3 = f3Input.ReadTag()) != 0)
                        {
                            int f = WireFormat.GetTagFieldNumber(t3);
                            var w = WireFormat.GetTagWireType(t3);
                            if (f == 2 && w == WireFormat.WireType.LengthDelimited)
                            {
                                // f3.f2：传送落点 { f1 → 坐标 vec, f2 = 特效 ID }
                                byte[] target = f3Input.ReadBytes().ToByteArray();
                                var tInput = new CodedInputStream(target);
                                uint tt;
                                while ((tt = tInput.ReadTag()) != 0)
                                {
                                    int tf = WireFormat.GetTagFieldNumber(tt);
                                    var tw = WireFormat.GetTagWireType(tt);
                                    if (tf == 1 && tw == WireFormat.WireType.LengthDelimited)
                                    {
                                        byte[] pos = tInput.ReadBytes().ToByteArray();
                                        var pInput = new CodedInputStream(pos);
                                        uint pt;
                                        while ((pt = pInput.ReadTag()) != 0)
                                        {
                                            int pf = WireFormat.GetTagFieldNumber(pt);
                                            var pw = WireFormat.GetTagWireType(pt);
                                            if (pw == WireFormat.WireType.Fixed32 && pf >= 1 && pf <= 4)
                                            {
                                                float v = pInput.ReadFloat();
                                                if (pf == 1) { x = v; hasPosition = true; }
                                                else if (pf == 2) { y = v; hasPosition = true; }
                                                else if (pf == 3) { z = v; hasPosition = true; }
                                                else { rotation = v; hasRotation = true; }
                                            }
                                            else
                                            {
                                                pInput.SkipLastField();
                                            }
                                        }
                                    }
                                    else if (tf == 2 && tw == WireFormat.WireType.Varint)
                                    {
                                        fxId = tInput.ReadInt32();
                                    }
                                    else
                                    {
                                        tInput.SkipLastField();
                                    }
                                }
                            }
                            else if (f == 3 && w == WireFormat.WireType.LengthDelimited)
                            {
                                // f3.f3：传送类型 { f1 = 295 进场 / 298 出场 }
                                byte[] typeBytes = f3Input.ReadBytes().ToByteArray();
                                var tyInput = new CodedInputStream(typeBytes);
                                uint tyTag;
                                while ((tyTag = tyInput.ReadTag()) != 0)
                                {
                                    if (WireFormat.GetTagFieldNumber(tyTag) == 1 && WireFormat.GetTagWireType(tyTag) == WireFormat.WireType.Varint)
                                    {
                                        teleportType = tyInput.ReadInt32();
                                        hasTeleportType = true;
                                    }
                                    else
                                    {
                                        tyInput.SkipLastField();
                                    }
                                }
                            }
                            else
                            {
                                f3Input.SkipLastField();
                            }
                        }
                    }
                    else
                    {
                        input.SkipLastField();
                    }
                }

                if (sceneId == 0 && !hasPosition) return null;

                return new TeleportNoticeEvent
                {
                    SceneId = sceneId,
                    HasPosition = hasPosition,
                    X = x,
                    Y = y,
                    Z = z,
                    HasRotation = hasRotation,
                    Rotation = rotation,
                    FxId = fxId,
                    TeleportType = teleportType,
                    HasTeleportType = hasTeleportType
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>读 protobuf 消息里第一个长度为 field 的 length-delimited 字段（不存在返回 null）。</summary>
        private static byte[]? ReadFirstLengthDelimited(byte[] data, int field)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                if (WireFormat.GetTagFieldNumber(tag) == field && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    return input.ReadBytes().ToByteArray();
                input.SkipLastField();
            }
            return null;
        }

        /// <summary>
        /// 0x08 上的另一类负载 BossDeadlySkillCD（DBM 技能倒计时预告）：
        /// payload.f1 → wrapper.f2 → { f1 kind, f2 packed varint×3 = [SkillLevelId, 秒数, 有效次数], f3 服务端时间戳(ms) }。
        /// 不是 DBM 负载（例如普通文本消息）时返回 null，由 DecodeShowMessage 继续处理。
        /// 样本：0a15 1213 081d 1207 e1d8ddba02 0f 01 1a06 f4d9b28bab34。
        /// </summary>
        public static BossDeadlySkillCdEvent? DecodeBossDeadlySkillCd(byte[] data)
        {
            try
            {
                byte[]? wrapper = null;
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        wrapper = input.ReadBytes().ToByteArray();
                    else
                        input.SkipLastField();
                }
                if (wrapper == null || wrapper.Length == 0) return null;

                byte[]? body = null;
                var inner = new CodedInputStream(wrapper);
                while ((tag = inner.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        body = inner.ReadBytes().ToByteArray();
                    else
                        inner.SkipLastField();
                }
                if (body == null || body.Length == 0) return null;

                int kind = 0;
                var packed = new List<int>();
                long timestamp = 0;
                var bodyInput = new CodedInputStream(body);
                while ((tag = bodyInput.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wireType = WireFormat.GetTagWireType(tag);
                    if (field == 1 && wireType == WireFormat.WireType.Varint)
                        kind = bodyInput.ReadInt32();
                    else if (field == 2 && wireType == WireFormat.WireType.LengthDelimited)
                        packed = DecodePackedVarints(bodyInput.ReadBytes().ToByteArray());
                    else if (field == 3 && wireType == WireFormat.WireType.LengthDelimited)
                        timestamp = DecodeFirstVarint(bodyInput.ReadBytes().ToByteArray());
                    else if (field == 3 && wireType == WireFormat.WireType.Varint)
                        timestamp = bodyInput.ReadInt64();
                    else
                        bodyInput.SkipLastField();
                }

                // 技能等级 ID 至少 8 位（旧副本 10140301、新副本 660040801），时间戳是毫秒量级；两者都不满足说明不是 DBM 负载
                if (packed.Count < 3) return null;
                int skillLevelId = packed[0];
                if (skillLevelId < 1_000_000) return null;
                if (timestamp < 1_000_000_000_000L) return null;

                return new BossDeadlySkillCdEvent
                {
                    Kind = kind,
                    SkillLevelId = skillLevelId,
                    DurationSeconds = packed[1],
                    ValidCount = packed[2],
                    ServerTimeMs = timestamp
                };
            }
            catch
            {
                return null;
            }
        }

        private static List<int> DecodePackedVarints(byte[] data)
        {
            var list = new List<int>();
            if (data.Length == 0) return list;
            try
            {
                var input = new CodedInputStream(data);
                while (!input.IsAtEnd) list.Add(input.ReadInt32());
            }
            catch { }
            return list;
        }

        private static long DecodeFirstVarint(byte[] data)
        {
            if (data.Length == 0) return 0;
            try
            {
                var input = new CodedInputStream(data);
                return input.ReadInt64();
            }
            catch { return 0; }
        }

        /// <summary>
        /// 解码 Attr.RawData 中的 vec3（attr 52 坐标 / attr 53 前方点）：
        /// 裸 protobuf 片段 0d &lt;f32&gt; 15 &lt;f32&gt; 1d &lt;f32&gt;（field1/2/3 = x/y/z，wire type 5）。
        /// </summary>
        public static bool TryDecodeAttrFloat3(byte[]? raw, out float x, out float y, out float z)
        {
            x = y = z = 0f;
            if (raw == null || raw.Length == 0) return false;
            try
            {
                var input = new CodedInputStream(raw);
                bool hasX = false, hasY = false, hasZ = false;
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wireType = WireFormat.GetTagWireType(tag);
                    if (wireType != WireFormat.WireType.Fixed32)
                    {
                        input.SkipLastField();
                        continue;
                    }
                    switch (field)
                    {
                        case 1: x = input.ReadFloat(); hasX = true; break;
                        case 2: y = input.ReadFloat(); hasY = true; break;
                        case 3: z = input.ReadFloat(); hasZ = true; break;
                        default: input.SkipLastField(); break;
                    }
                }
                return hasX && hasY && hasZ;
            }
            catch
            {
                x = y = z = 0f;
                return false;
            }
        }

        /// <summary>
        /// 解码 0x2D / 0x2E 里的单条 AoiSyncDelta。
        ///
        /// 【字段号与改动前后说明 —— 2026-12-29 修正，勿再把 BuffEffectSync 改到 field 11】
        /// 2026-12-27 提交 8f570a34 曾把 BuffEffectSync 从 field 10 改到 field 11，理由是“field10 是 BuffInfoSync，field5 是 varint”。
        /// 用 2026-12-28~29 的 5 份实机抓包（UDP/ 下：其他地图到活动地图活动位置、完整传送流程、别人副本我不能报名、
        /// 不思议的追逃游戏/潜行者原地挂机不动、潜行者移动终点）复核：
        ///   - field 10 的每条记录都是 repeated field2 → BuffEffect{1 Type,2 BuffUuid,3 HostUuid,4 TriggerTime,5 LogicEffect}，
        ///     与 DecodeBuffEffect 的字段完全吻合；entry 内 field5 全部是 LengthDelimited，没有 varint；
        ///   - field 11 是另一条无关消息：{1 varint(递增ID),2 varint(4505/4507),3 varint,5 bytes(空),6 vec3}，其 field 2 是 varint。
        /// 改动前后的影响对比：
        ///   - 改前（field 10 = BuffEffectSync）：Buff 事件正常进入 PlayerBuffEffectReceived / ApplyBuffEffect；
        ///     field 11 落到 default 按自己的 wire type 跳过，delta 的 attrs / field7 伤害 / 坐标等全部正常。
        ///   - 改后（field 11 = BuffEffectSync）：field 10 被默认跳过 → 0x2D/0x2E 的 Buff 事件静默丢失；
        ///     field 11 被当 BuffEffectSync：DecodeBuffEffectSync 不校验 wire type，把 varint 4505 当字节长度调用 ReadBytes，
        ///     抛出 InvalidProtocolBufferException(TruncatedMessage)。0x2D 的 per-delta catch 会静默丢掉整条 delta
        ///     （木桩 uuid=19071040 的 delta 同时带 field11+field7，每次 666666 的 5250/5251 伤害全部漏算）；
        ///     0x2E 则整包解码失败并刷 ERROR；VS 调试时每次首次异常打印一行，输出窗口被刷几千条。
        /// 结论：field 10 恢复为 BuffEffectSync；field 11 不解析，按 default 的 SkipLastField 跳过。
        ///
        /// 所有字段分支都必须同时校验 wire type：字段号相同但 wire type 不符时交给 SkipLastField 按真实类型跳过，
        /// 绝不能把 varint 交给 ReadBytes/ReadString（本次异常就是这种误读造成的）。
        /// </summary>
        public static AoiSyncDelta DecodeAoiSyncDelta(byte[] data)
        {
            var m = new AoiSyncDelta();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                switch (field)
                {
                    case 1 when wireType == WireFormat.WireType.Varint:
                        m.Uuid = input.ReadInt64();
                        break;
                    case 2 when wireType == WireFormat.WireType.LengthDelimited:
                        m.Attrs = DecodeAttrCollection(input.ReadBytes().ToByteArray());
                        break;
                    case 7 when wireType == WireFormat.WireType.LengthDelimited:
                        m.SkillEffects = DecodeSkillEffect(input.ReadBytes().ToByteArray());
                        break;
                    // 正式服实测 field10 = BuffEffectSync；field11 是无关消息（varint field2），走 default 跳过，详见方法注释。
                    case 10 when wireType == WireFormat.WireType.LengthDelimited:
                        DecodeBuffEffectSync(input.ReadBytes().ToByteArray(), m.Buffs);
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            return m;
        }

        private static void DecodeBuffEffectSync(byte[] data, List<BuffEffectEntry> output)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                // 必须同时校验 wire type：只有 LengthDelimited 的 field 2 才是 BuffEffect 子消息。
                // 只判断字段号会把 varint 交给 ReadBytes() 当长度读取（2026-12-27~29 的 TruncatedMessage 刷屏即由此产生）。
                if (WireFormat.GetTagFieldNumber(tag) == 2 &&
                    WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    output.Add(DecodeBuffEffect(input.ReadBytes().ToByteArray()));
                else
                    input.SkipLastField();
            }
        }

        private static BuffEffectEntry DecodeBuffEffect(byte[] data)
        {
            var entry = new BuffEffectEntry();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                switch (field)
                {
                    case 1 when wireType == WireFormat.WireType.Varint:
                        entry.Type = input.ReadInt32();
                        break;
                    case 2 when wireType == WireFormat.WireType.Varint:
                        entry.BuffUuid = input.ReadInt32();
                        break;
                    case 3 when wireType == WireFormat.WireType.Varint:
                        entry.HostUuid = input.ReadInt64();
                        break;
                    case 4 when wireType == WireFormat.WireType.Varint:
                        entry.TriggerTime = input.ReadInt64();
                        break;
                    case 5 when wireType == WireFormat.WireType.LengthDelimited:
                        var logic = DecodeBuffLogicEffect(input.ReadBytes().ToByteArray());
                        if (logic.BuffId > 0) entry.BuffId = logic.BuffId;
                        if (logic.SourceUuid > 0) entry.SourceUuid = logic.SourceUuid;
                        entry.EffectType = logic.EffectType;
                        entry.HasStackCount = logic.HasStackCount;
                        entry.StackCount = logic.StackCount;
                        entry.DurationMs = logic.DurationMs;
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            return entry;
        }

        /// <summary>
        /// BuffEffectLogicInfo{1 EffectType, 2 RawData}。
        /// EffectType=18（AddTo）：RawData field2/5 是 BuffTable 的 BuffID，field7 是释放者/来源 UUID，field11 是持续时间(ms)；
        /// EffectType=19（Type=6 层数/持续更新）：RawData field1 是最新层数，field2 是持续时间(ms，可缺省)，field3 是时间戳。
        /// </summary>
        private static (int BuffId, long SourceUuid, int EffectType, bool HasStackCount, int StackCount, int DurationMs)
            DecodeBuffLogicEffect(byte[] data)
        {
            var input = new CodedInputStream(data);
            uint tag;
            int effectType = 0;
            byte[]? rawData = null;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (field == 1 && wireType == WireFormat.WireType.Varint)
                    effectType = input.ReadInt32();
                else if (field == 2 && wireType == WireFormat.WireType.LengthDelimited)
                    rawData = input.ReadBytes().ToByteArray();
                else input.SkipLastField();
            }
            if (rawData == null) return (0, 0, effectType, false, 0, 0);
            return DecodeBuffRawData(rawData, effectType);
        }

        private static (int BuffId, long SourceUuid, int EffectType, bool HasStackCount, int StackCount, int DurationMs)
            DecodeBuffRawData(byte[] data, int effectType)
        {
            bool isLayerUpdate = effectType == 19;
            var input = new CodedInputStream(data);
            uint tag;
            int fromField2 = 0, fromField5 = 0, stackCount = 0, durationMs = 0;
            bool hasStackCount = false;
            long sourceUuid = 0;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (wireType != WireFormat.WireType.Varint)
                {
                    input.SkipLastField();
                    continue;
                }
                if (isLayerUpdate)
                {
                    if (field == 1)
                    {
                        stackCount = input.ReadInt32();
                        hasStackCount = true;
                    }
                    else if (field == 2)
                    {
                        durationMs = input.ReadInt32();
                    }
                    else input.SkipLastField();
                    continue;
                }

                if (field == 2) fromField2 = input.ReadInt32();
                else if (field == 5) fromField5 = input.ReadInt32();
                else if (field == 7) sourceUuid = input.ReadInt64();
                else if (field == 11) durationMs = input.ReadInt32();
                else input.SkipLastField();
            }
            return (fromField2 > 0 ? fromField2 : fromField5, sourceUuid, effectType, hasStackCount, stackCount, durationMs);
        }

        private static SkillEffect DecodeSkillEffect(byte[] data)
        {
            var m = new SkillEffect();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                switch (field)
                {
                    case 1 when wireType == WireFormat.WireType.Varint:
                        m.Uuid = input.ReadInt64();
                        break;
                    case 2 when wireType == WireFormat.WireType.LengthDelimited:
                        m.Damages.Add(DecodeSyncDamageInfo(input.ReadBytes().ToByteArray()));
                        break;
                    case 3 when wireType == WireFormat.WireType.Varint:
                        m.TotalDamage = input.ReadInt64();
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            return m;
        }

        private static SyncDamageInfo DecodeSyncDamageInfo(byte[] data)
        {
            var m = new SyncDamageInfo();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                // SyncDamageInfo 需要读取的字段全部是 varint；wire type 不符时按真实类型跳过，避免误读。
                if (WireFormat.GetTagWireType(tag) != WireFormat.WireType.Varint)
                {
                    input.SkipLastField();
                    continue;
                }
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 2: m.IsMiss = input.ReadBool(); break;
                    case 3: m.IsCrit = input.ReadBool(); break;
                    case 4: m.Type = input.ReadInt32(); break;
                    case 5: m.TypeFlag = input.ReadInt32(); m.HasTypeFlag = true; break;
                    case 6: m.Value = input.ReadInt64(); m.HasValue = true; break;
                    case 8: m.LuckyValue = input.ReadInt64(); m.HasLuckyValue = true; break;
                    case 9: m.HpLessenValue = input.ReadInt64(); break;
                    case 11: m.AttackerUuid = input.ReadInt64(); break;
                    case 12: m.OwnerId = input.ReadInt32(); break;
                    case 17: m.IsDead = input.ReadBool(); break;
                    case 21: m.TopSummonerId = input.ReadInt64(); break;
                    default: input.SkipLastField(); break;
                }
            }
            return m;
        }

        public static List<Entity> DecodeSyncNearEntities(byte[] data)
        {
            return DecodeSyncNearEntities(data, out _);
        }

        /// <summary>同步解码 0x06 SyncNearEntities：field1 出现实体列表，field2 消失实体（EntityId.field1 = uuid）。</summary>
        public static List<Entity> DecodeSyncNearEntities(byte[] data, out List<long> disappearUuids)
        {
            var list = new List<Entity>();
            disappearUuids = new List<long>();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    list.Add(DecodeEntity(input.ReadBytes().ToByteArray()));
                else if (field == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                {
                    long uuid = DecodeDisappearUuid(input.ReadBytes().ToByteArray());
                    if (uuid != 0) disappearUuids.Add(uuid);
                }
                else
                    input.SkipLastField();
            }
            return list;
        }

        private static long DecodeDisappearUuid(byte[] data)
        {
            long uuid = 0;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                if (WireFormat.GetTagFieldNumber(tag) == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                    uuid = input.ReadInt64();
                else
                    input.SkipLastField();
            }
            return uuid;
        }

        private static Entity DecodeEntity(byte[] data)
        {
            var m = new Entity();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                switch (field)
                {
                    case 1 when wireType == WireFormat.WireType.Varint:
                        m.Uuid = input.ReadInt64();
                        break;
                    case 2 when wireType == WireFormat.WireType.Varint:
                        m.EntType = input.ReadInt32();
                        break;
                    case 3 when wireType == WireFormat.WireType.LengthDelimited:
                        m.Attrs = DecodeAttrCollection(input.ReadBytes().ToByteArray());
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            return m;
        }

        private static AttrCollection DecodeAttrCollection(byte[] data)
        {
            var m = new AttrCollection();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                switch (field)
                {
                    case 1 when wireType == WireFormat.WireType.Varint:
                        m.Uuid = input.ReadInt64();
                        break;
                    case 2 when wireType == WireFormat.WireType.LengthDelimited:
                        m.Attrs.Add(DecodeAttr(input.ReadBytes().ToByteArray()));
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            return m;
        }

        private static Attr DecodeAttr(byte[] data)
        {
            var m = new Attr();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                switch (field)
                {
                    case 1 when wireType == WireFormat.WireType.Varint:
                        m.Id = input.ReadInt32();
                        break;
                    case 2 when wireType == WireFormat.WireType.LengthDelimited:
                        m.RawData = input.ReadBytes().ToByteArray();
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            return m;
        }

        /// <summary>
        /// 解码 Attr.RawData 中的字符串（玩家名）。
        /// 注意：RawData 是「长度 varint + UTF-8 字节」的裸字符串，没有 protobuf 字段 tag，
        /// 必须直接 ReadString()，不能先 ReadTag()（否则 0x0c 会被当成 EndGroup 导致名字全部解析失败）。
        /// </summary>
        public static string? DecodeAttrString(byte[] raw)
        {
            try
            {
                if (raw.Length == 0) return null;
                var input = new CodedInputStream(raw);
                return input.ReadString();
            }
            catch { return null; }
        }

        /// <summary>解码 Attr.RawData 中的 int32（职业 ID / 能力评分 / 巡游强度）：RawData 是裸 varint，无字段 tag。</summary>
        public static int DecodeAttrInt32(byte[] raw)
        {
            try
            {
                if (raw.Length == 0) return 0;
                var input = new CodedInputStream(raw);
                return input.ReadInt32();
            }
            catch { return 0; }
        }

        /// <summary>解码 Attr.RawData 中的 int64（Boss 目标 UUID / 读条时间戳 106 / 生命值 11310 等超过 int32 的裸 varint）。</summary>
        public static long DecodeAttrInt64(byte[] raw)
        {
            try
            {
                if (raw.Length == 0) return 0;
                var input = new CodedInputStream(raw);
                return input.ReadInt64();
            }
            catch { return 0; }
        }

        /// <summary>
        /// SyncContainerData（pb2，google-protobuf 生成的同名消息）：1 VData → CharSerialize。
        /// 同步解码角色身份（职业 / 天赋阶段）与角色配置（意志 / 技能栏 / 天赋 / 心相仪 / 映痕）。
        /// </summary>
        public static SyncContainerDataInfo? DecodeSyncContainerData(byte[] data)
        {
            try
            {
                var info = new SyncContainerDataInfo();
                var input = new CodedInputStream(data);
                uint tag;
                bool found = false;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 1)
                    {
                        found = true;
                        ParseCharSerialize(input.ReadBytes().ToByteArray(), info);
                    }
                    else input.SkipLastField();
                }
                return found ? info : null;
            }
            catch { return null; }
        }

        private sealed class LoadoutParseState
        {
            public readonly List<LoadoutSkillSlot> Slots = new();
            public readonly Dictionary<int, LoadoutSkillProgress> SkillProgress = new();
            public readonly List<LoadoutWillSkill> OwnedWills = new();
            public readonly Dictionary<int, Dictionary<int, LoadoutSkillProgress>> ProfessionSkills = new();
            public readonly Dictionary<int, (int Used, List<int> Nodes, int Stage)> TalentsByProfession = new();
            public readonly List<LoadoutSeason> Seasons = new();
            public readonly List<LoadoutEquipTalentEntry> EquipTalentEntries = new();
            public int CurProfessionId;
            public int TotalTalentPoints;
            public bool HasEquipTalentEntryField;

            public CharacterLoadoutSnapshot Build(long charId, int stageCfgId, bool hasStage)
            {
                Dictionary<int, LoadoutSkillProgress>? professionSkills = null;
                if (ProfessionSkills.TryGetValue(CurProfessionId, out var matched)) professionSkills = matched;
                else if (ProfessionSkills.Count == 1) professionSkills = ProfessionSkills.Values.First();

                var progress = new Dictionary<int, LoadoutSkillProgress>();
                if (professionSkills != null)
                {
                    foreach (var pair in professionSkills) progress[pair.Key] = pair.Value;
                }
                foreach (var will in OwnedWills)
                {
                    if (will.SkillId != 0 && !progress.ContainsKey(will.SkillId))
                    {
                        progress[will.SkillId] = new LoadoutSkillProgress
                        {
                            SkillId = will.SkillId,
                            Level = will.Level,
                            RemodelLevel = will.RemodelLevel,
                        };
                    }
                }

                int usedTalentPoints = 0;
                int talentStage = hasStage ? stageCfgId : 0;
                IReadOnlyList<int> talentNodes = Array.Empty<int>();
                if (TalentsByProfession.TryGetValue(CurProfessionId, out var talent))
                {
                    usedTalentPoints = talent.Used;
                    talentNodes = talent.Nodes;
                    if (!hasStage && talent.Stage != 0) talentStage = talent.Stage;
                }
                else if (TalentsByProfession.Count == 1)
                {
                    var only = TalentsByProfession.Values.First();
                    usedTalentPoints = only.Used;
                    talentNodes = only.Nodes;
                    if (!hasStage && only.Stage != 0) talentStage = only.Stage;
                }

                return new CharacterLoadoutSnapshot
                {
                    CharId = charId,
                    ProfessionId = CurProfessionId,
                    TotalTalentPoints = TotalTalentPoints,
                    UsedTalentPoints = usedTalentPoints,
                    TalentStageCfgId = talentStage,
                    SkillProgress = progress,
                    OwnedWills = OwnedWills,
                    Slots = Slots.OrderBy(s => s.SlotId).ToList(),
                    TalentNodeIds = talentNodes,
                    Seasons = Seasons,
                    EquipTalentEntries = EquipTalentEntries,
                    HasEquipTalentEntryField = HasEquipTalentEntryField,
                    UpdatedAt = DateTimeOffset.Now,
                };
            }
        }

        private static void ParseCharSerialize(byte[] data, SyncContainerDataInfo info)
        {
            var state = new LoadoutParseState();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                switch (field)
                {
                    case 1: info.CharId = input.ReadInt64(); break;
                    case 2: ParseCharBaseInfo(input.ReadBytes().ToByteArray(), info); break;
                    case 12: TryParseEquipList(input.ReadBytes().ToByteArray(), state); break;
                    case 55: TryParseSlotContainer(input.ReadBytes().ToByteArray(), state); break;
                    case 61: ParseProfessionList(input.ReadBytes().ToByteArray(), info, state); break;
                    case 101: TryParseSeasonCultivateLineData(input.ReadBytes().ToByteArray(), state); break;
                    default: input.SkipLastField(); break;
                }
            }
            info.Loadout = state.Build(info.CharId, info.StageCfgId, info.HasStageCfgId);
        }

        /// <summary>
        /// CharSerialize field 55 Slot：容器 message，field1 repeated 条目 {1: slotId, 2: {1: slotId, 2: skillId}}；
        /// 同时兼容直接下发单条 {1: slotId, 2: {...}} 的结构。
        /// </summary>
        private static void TryParseSlotContainer(byte[] data, LoadoutParseState state)
        {
            try
            {
                var input = new CodedInputStream(data);
                uint tag;
                int directSlotId = 0;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wt = WireFormat.GetTagWireType(tag);
                    if (field == 1 && wt == WireFormat.WireType.LengthDelimited)
                    {
                        TryParseSlotEntry(input.ReadBytes().ToByteArray(), state);
                    }
                    else if (field == 1 && wt == WireFormat.WireType.Varint)
                    {
                        directSlotId = input.ReadInt32();
                    }
                    else if (field == 2 && wt == WireFormat.WireType.LengthDelimited)
                    {
                        int skillId = 0, innerSlotId = 0;
                        var inner = new CodedInputStream(input.ReadBytes().ToByteArray());
                        uint t2;
                        while ((t2 = inner.ReadTag()) != 0)
                        {
                            int f2 = WireFormat.GetTagFieldNumber(t2);
                            var w2 = WireFormat.GetTagWireType(t2);
                            if (f2 == 1 && w2 == WireFormat.WireType.Varint) innerSlotId = inner.ReadInt32();
                            else if (f2 == 2 && w2 == WireFormat.WireType.Varint) skillId = inner.ReadInt32();
                            else inner.SkipLastField();
                        }
                        if (directSlotId == 0) directSlotId = innerSlotId;
                        if (skillId != 0)
                            state.Slots.Add(new LoadoutSkillSlot { SlotId = directSlotId, SkillId = skillId });
                    }
                    else input.SkipLastField();
                }
            }
            catch { }
        }

        private static void TryParseSlotEntry(byte[] data, LoadoutParseState state)
        {
            try
            {
                int slotId = 0, skillId = 0;
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    var wt = WireFormat.GetTagWireType(tag);
                    if (field == 1 && wt == WireFormat.WireType.Varint) slotId = input.ReadInt32();
                    else if (field == 2 && wt == WireFormat.WireType.LengthDelimited)
                    {
                        var inner = new CodedInputStream(input.ReadBytes().ToByteArray());
                        uint t2;
                        while ((t2 = inner.ReadTag()) != 0)
                        {
                            int f2 = WireFormat.GetTagFieldNumber(t2);
                            if (f2 == 1 && WireFormat.GetTagWireType(t2) == WireFormat.WireType.Varint)
                            {
                                int innerSlot = inner.ReadInt32();
                                if (slotId == 0) slotId = innerSlot;
                            }
                            else if (f2 == 2 && WireFormat.GetTagWireType(t2) == WireFormat.WireType.Varint)
                                skillId = inner.ReadInt32();
                            else inner.SkipLastField();
                        }
                    }
                    else input.SkipLastField();
                }
                if (skillId != 0) state.Slots.Add(new LoadoutSkillSlot { SlotId = slotId, SkillId = skillId });
            }
            catch { }
        }

        /// <summary>ProfessionList：1 cur_profession_id，4 职业资料，7 奥义/绝技意志池，8 总天赋点，10 天赋节点。</summary>
        private static void ParseProfessionList(byte[] data, SyncContainerDataInfo info, LoadoutParseState state)
        {
            int curProfession = 0;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wt = WireFormat.GetTagWireType(tag);
                if (field == 1 && wt == WireFormat.WireType.Varint)
                {
                    curProfession = input.ReadInt32();
                    state.CurProfessionId = curProfession;
                }
                else if (field == 4 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.Key != 0 && entry.BytesValue != null)
                        TryParseProfessionInfo(entry.Key, entry.BytesValue, state);
                }
                else if (field == 7 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.BytesValue != null)
                    {
                        var progress = ParseProfessionSkillInfo(entry.BytesValue, entry.Key);
                        if (progress.SkillId != 0)
                        {
                            state.OwnedWills.Add(new LoadoutWillSkill
                            {
                                SkillId = progress.SkillId,
                                Level = progress.Level,
                                RemodelLevel = progress.RemodelLevel,
                            });
                        }
                    }
                }
                else if (field == 8 && wt == WireFormat.WireType.Varint)
                    state.TotalTalentPoints = input.ReadInt32();
                else if (field == 10 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.Key != 0 && entry.BytesValue != null)
                        TryParseProfessionTalentInfo(entry.Key, entry.BytesValue, state);
                }
                else input.SkipLastField();
            }

            state.CurProfessionId = curProfession;
            info.CurProfessionId = curProfession;
            // 天赋阶段取当前职业 ProfessionTalentInfo.field4；缺失时退回第一个非零阶段
            if (state.TalentsByProfession.Count > 0)
            {
                int stage = state.TalentsByProfession.TryGetValue(curProfession, out var matched) && matched.Stage != 0
                    ? matched.Stage
                    : state.TalentsByProfession.Values.First().Stage;
                if (stage != 0)
                {
                    info.StageCfgId = stage;
                    info.HasStageCfgId = true;
                }
            }
        }

        private static void TryParseProfessionInfo(int professionId, byte[] data, LoadoutParseState state)
        {
            try
            {
                var skills = new Dictionary<int, LoadoutSkillProgress>();
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (field == 4 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    {
                        var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                        if (entry.BytesValue == null) continue;
                        var progress = ParseProfessionSkillInfo(entry.BytesValue, entry.Key);
                        if (progress.SkillId != 0) skills[progress.SkillId] = progress;
                    }
                    else input.SkipLastField();
                }
                state.ProfessionSkills[professionId] = skills;
            }
            catch { }
        }

        private static void TryParseProfessionTalentInfo(int professionId, byte[] data, LoadoutParseState state)
        {
            try
            {
                int used = 0, stage = 0;
                var nodes = new List<int>();
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint) used = input.ReadInt32();
                    else if (field == 2) ReadRepeatedInt32(input, tag, nodes);
                    else if (field == 4 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint) stage = input.ReadInt32();
                    else input.SkipLastField();
                }
                state.TalentsByProfession[professionId] = (used, nodes, stage);
            }
            catch { }
        }

        private static LoadoutSkillProgress ParseProfessionSkillInfo(byte[] data, int fallbackSkillId)
        {
            int skillId = fallbackSkillId, level = 0, remodel = 0, skin = 0;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wt = WireFormat.GetTagWireType(tag);
                if (wt != WireFormat.WireType.Varint)
                {
                    input.SkipLastField();
                    continue;
                }
                switch (field)
                {
                    case 1: skillId = input.ReadInt32(); break;
                    case 2: level = input.ReadInt32(); break;
                    case 4: remodel = input.ReadInt32(); break;
                    case 5: skin = input.ReadInt32(); break;
                    default: input.SkipLastField(); break;
                }
            }
            return new LoadoutSkillProgress
            {
                SkillId = skillId,
                Level = level,
                RemodelLevel = remodel,
                CurSkinId = skin,
            };
        }

        private static (int Key, int IntValue, byte[]? BytesValue) ReadIntMapEntry(byte[] data)
        {
            int key = 0, intValue = 0;
            byte[]? bytesValue = null;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wt = WireFormat.GetTagWireType(tag);
                if (field == 1)
                {
                    if (wt == WireFormat.WireType.Varint) key = input.ReadInt32();
                    else input.SkipLastField();
                }
                else if (field == 2)
                {
                    if (wt == WireFormat.WireType.Varint) intValue = input.ReadInt32();
                    else if (wt == WireFormat.WireType.LengthDelimited) bytesValue = input.ReadBytes().ToByteArray();
                    else input.SkipLastField();
                }
                else input.SkipLastField();
            }
            return (key, intValue, bytesValue);
        }

        private static void ReadRepeatedInt32(CodedInputStream input, uint tag, List<int> target)
        {
            var wt = WireFormat.GetTagWireType(tag);
            if (wt == WireFormat.WireType.Varint)
            {
                target.Add(input.ReadInt32());
            }
            else if (wt == WireFormat.WireType.LengthDelimited)
            {
                ReadPackedInt32(input.ReadBytes().ToByteArray(), target);
            }
            else input.SkipLastField();
        }

        private static void ReadPackedInt32(byte[] bytes, List<int> target)
        {
            var sub = new CodedInputStream(bytes);
            while (!sub.IsAtEnd) target.Add(sub.ReadInt32());
        }

        /// <summary>
        /// SeasonCultivateLineData：field1 repeated map {1: seasonId, 2: CultivateLineData}。
        /// CultivateLineData：field1 map {lineId → CultivateLineSubTypeData}，field2 currentCultivateLineSchemeId（未下发时为 0）。
        /// </summary>
        private static void TryParseSeasonCultivateLineData(byte[] data, LoadoutParseState state)
        {
            try
            {
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    {
                        var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                        if (entry.Key == 0 || entry.BytesValue == null) continue;
                        state.Seasons.Add(new LoadoutSeason
                        {
                            SeasonId = entry.Key,
                            Lines = ParseCultivateLineData(entry.BytesValue),
                        });
                    }
                    else input.SkipLastField();
                }
            }
            catch { }
        }

        private static List<LoadoutHeartLine> ParseCultivateLineData(byte[] data)
        {
            var rawLines = new List<(int LineId, List<LoadoutHeartTemplate> Templates)>();
            int schemeId = 0;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wt = WireFormat.GetTagWireType(tag);
                if (field == 1 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.Key == 0 || entry.BytesValue == null) continue;
                    rawLines.Add((entry.Key, ParseCultivateLineSubTypeData(entry.BytesValue)));
                }
                else if (field == 2 && wt == WireFormat.WireType.Varint)
                {
                    int value = input.ReadInt32();
                    if (value != 0) schemeId = value;
                }
                else input.SkipLastField();
            }
            return rawLines.Select(line => new LoadoutHeartLine
            {
                LineId = line.LineId,
                CurrentSchemeId = schemeId,
                Templates = line.Templates,
            }).ToList();
        }

        private static List<LoadoutHeartTemplate> ParseCultivateLineSubTypeData(byte[] data)
        {
            var parsed = new List<(int TemplateId, byte[] AreaBytes)>();
            var areaList = new List<int>();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wt = WireFormat.GetTagWireType(tag);
                if (field == 1 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.Key != 0 && entry.BytesValue != null) parsed.Add((entry.Key, entry.BytesValue));
                }
                else if (field == 2) ReadRepeatedInt32(input, tag, areaList);
                else input.SkipLastField();
            }
            return parsed.Select(p => ParseCultivateAreaData(p.TemplateId, p.AreaBytes, areaList)).ToList();
        }

        private static LoadoutHeartTemplate ParseCultivateAreaData(int templateId, byte[] data, List<int> areaList)
        {
            var normal = new List<LoadoutHeartNormalNode>();
            var middle = new List<LoadoutHeartMiddleNode>();
            var big = new List<LoadoutHeartBigNode>();
            int score = 0;
            bool isActive = false;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                var wt = WireFormat.GetTagWireType(tag);
                if (field == 1 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.Key == 0 || entry.BytesValue == null) continue;
                    int level = ReadFirstVarintField(entry.BytesValue, 1);
                    normal.Add(new LoadoutHeartNormalNode { NodeId = entry.Key, ActiveLevel = level });
                }
                else if (field == 2 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.Key == 0 || entry.BytesValue == null) continue;
                    int itemId = 0;
                    long uuid = 0;
                    var sub = new CodedInputStream(entry.BytesValue);
                    uint t2;
                    while ((t2 = sub.ReadTag()) != 0)
                    {
                        int f2 = WireFormat.GetTagFieldNumber(t2);
                        var w2 = WireFormat.GetTagWireType(t2);
                        if (f2 == 1 && w2 == WireFormat.WireType.Varint) itemId = sub.ReadInt32();
                        else if (f2 == 2 && w2 == WireFormat.WireType.Varint) uuid = (long)sub.ReadUInt64();
                        else sub.SkipLastField();
                    }
                    middle.Add(new LoadoutHeartMiddleNode { NodeId = entry.Key, ItemId = itemId, FactorUuid = uuid });
                }
                else if (field == 3 && wt == WireFormat.WireType.LengthDelimited)
                {
                    var entry = ReadIntMapEntry(input.ReadBytes().ToByteArray());
                    if (entry.Key == 0 || entry.BytesValue == null) continue;
                    int fantasyId = ReadFirstVarintField(entry.BytesValue, 1);
                    big.Add(new LoadoutHeartBigNode { Slot = entry.Key, FantasyId = fantasyId });
                }
                else if (field == 4 && wt == WireFormat.WireType.Varint) score = input.ReadInt32();
                else if (field == 5 && wt == WireFormat.WireType.Varint) isActive = input.ReadInt32() != 0;
                else input.SkipLastField();
            }
            return new LoadoutHeartTemplate
            {
                TemplateId = templateId,
                IsActive = isActive,
                ActivateEffectScore = score,
                AreaList = areaList.ToList(),
                NormalNodes = normal,
                MiddleNodes = middle,
                BigNodes = big,
            };
        }

        private static int ReadFirstVarintField(byte[] data, int wantedField)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                if (field == wantedField && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                    return input.ReadInt32();
                input.SkipLastField();
            }
            return 0;
        }

        /// <summary>
        /// EquipList（field 12）：field7 为映痕 / 赛季刻痕镶嵌条目（容器字段按解包 lua 推测为 entrySlots）。
        /// 当前样本未携带该字段，解析做尽力兼容，不因缺失或结构差异影响其它字段。
        /// </summary>
        private static void TryParseEquipList(byte[] data, LoadoutParseState state)
        {
            try
            {
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (field == 7 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    {
                        state.HasEquipTalentEntryField = true;
                        var bytes = input.ReadBytes().ToByteArray();
                        ParseEquipTalentEntryContainer(bytes, state.EquipTalentEntries);
                    }
                    else input.SkipLastField();
                }
            }
            catch { }
        }

        private static void ParseEquipTalentEntryContainer(byte[] data, List<LoadoutEquipTalentEntry> entries)
        {
            bool parsedNested = false;
            try
            {
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    {
                        var entry = TryParseEquipTalentEntry(input.ReadBytes().ToByteArray());
                        if (entry != null)
                        {
                            entries.Add(entry);
                            parsedNested = true;
                        }
                    }
                    else input.SkipLastField();
                }
            }
            catch { return; }
            if (parsedNested) return;
            var direct = TryParseEquipTalentEntry(data);
            if (direct != null) entries.Add(direct);
        }

        private static LoadoutEquipTalentEntry? TryParseEquipTalentEntry(byte[] data)
        {
            try
            {
                int slotAttrId = 0, entryId = 0;
                long storedUid = 0;
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    if (WireFormat.GetTagWireType(tag) != WireFormat.WireType.Varint)
                    {
                        input.SkipLastField();
                        continue;
                    }
                    switch (field)
                    {
                        case 1: slotAttrId = input.ReadInt32(); break;
                        case 2: entryId = input.ReadInt32(); break;
                        case 3: storedUid = (long)input.ReadUInt64(); break;
                        default: input.SkipLastField(); break;
                    }
                }
                if (entryId == 0) return null;
                return new LoadoutEquipTalentEntry
                {
                    SlotAttrId = slotAttrId,
                    EntryId = entryId,
                    StoredEntryUid = storedUid,
                };
            }
            catch { return null; }
        }

        private static void ParseCharBaseInfo(byte[] data, SyncContainerDataInfo info)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 5: info.Name = input.ReadString(); break;
                    case 35: info.FightPoint = input.ReadInt32(); info.HasFightPoint = true; break;
                    default: input.SkipLastField(); break;
                }
            }
        }

        /// <summary>
        /// 社交资料推送（服务 0x254c89a3 / method 1）：NotifySocialDataRequest 外层有两层 field1 包装。
        /// 内层 SocialData 取自己的 basic_data.name(3.3)、profession_data(6)、user_attr_data(11)，
        /// 并解析 team_data(12) → team_member_data map(12.8) → TeamMemData.social_data(9) 里的全部队友资料。
        /// </summary>
        public static SocialDataInfo? DecodeSocialData(byte[] data)
        {
            try
            {
                byte[] current = data;
                for (int depth = 0; depth < 4; depth++)
                {
                    if (!TryUnwrapSingleField1(current, out var inner)) break;
                    current = inner;
                }

                var info = new SocialDataInfo();
                var input = new CodedInputStream(current);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    switch (WireFormat.GetTagFieldNumber(tag))
                    {
                        case 1: info.CharId = input.ReadInt64(); break;
                        case 3: ParseSocialBasicData(input.ReadBytes().ToByteArray(), info); break;
                        case 6: ParseSocialProfessionData(input.ReadBytes().ToByteArray(), info); break;
                        case 11: ParseSocialUserAttrData(input.ReadBytes().ToByteArray(), info); break;
                        case 12:
                            info.HasTeamData = true;
                            ParseSocialTeamData(input.ReadBytes().ToByteArray(), info);
                            break;
                        default: input.SkipLastField(); break;
                    }
                }
                return info.CharId != 0 || info.TeamMembers.Count > 0 ? info : null;
            }
            catch { return null; }
        }

        /// <summary>SocialData.team_data（CharTeam）：field 8 是 map&lt;charId, TeamMemData&gt;。</summary>
        private static void ParseSocialTeamData(byte[] data, SocialDataInfo owner)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                if (WireFormat.GetTagFieldNumber(tag) == 8 &&
                    WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                {
                    try { ParseTeamMemberEntry(input.ReadBytes().ToByteArray(), owner.TeamMembers); }
                    catch { /* 单个队友资料损坏不应影响其余成员 */ }
                }
                else input.SkipLastField();
            }
        }

        /// <summary>map 条目：1 key=char_id，2 value=TeamMemData。</summary>
        private static void ParseTeamMemberEntry(byte[] data, List<SocialDataInfo> output)
        {
            long mapKey = 0;
            byte[]? memData = null;
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                int field = WireFormat.GetTagFieldNumber(tag);
                if (field == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                    mapKey = input.ReadInt64();
                else if (field == 2 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    memData = input.ReadBytes().ToByteArray();
                else input.SkipLastField();
            }
            if (memData == null) return;

            var member = new SocialDataInfo();
            var memInput = new CodedInputStream(memData);
            while ((tag = memInput.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1: member.CharId = memInput.ReadInt64(); break;
                    case 9:
                        ParseTeamMemberSocialData(memInput.ReadBytes().ToByteArray(), member);
                        break;
                    default: memInput.SkipLastField(); break;
                }
            }
            if (member.CharId == 0) member.CharId = mapKey;
            if (member.CharId != 0) output.Add(member);
        }

        /// <summary>TeamMemberSocialData：1 basic_data、4 profession_data、8 user_attr_data。</summary>
        private static void ParseTeamMemberSocialData(byte[] data, SocialDataInfo member)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1: ParseSocialBasicData(input.ReadBytes().ToByteArray(), member); break;
                    case 4: ParseSocialProfessionData(input.ReadBytes().ToByteArray(), member); break;
                    case 8: ParseSocialUserAttrData(input.ReadBytes().ToByteArray(), member); break;
                    default: input.SkipLastField(); break;
                }
            }
        }

        /// <summary>
        /// 正式服聊天服务 0x09d4a768 / method 1：payload → field1 wrapper → field2 message → field2 sender
        /// → field1 UID、field2 名字。只取发送者资料；非聊天/结构不符返回 null。
        /// </summary>
        public static ChatSenderInfo? DecodeChatSenderInfo(byte[] data)
        {
            try
            {
                byte[]? wrapper = ReadNestedField(data, 1);
                if (wrapper == null) return null;
                byte[]? message = ReadNestedField(wrapper, 2);
                if (message == null) return null;
                byte[]? sender = ReadNestedField(message, 2);
                if (sender == null) return null;

                long uid = 0;
                string? name = null;
                var input = new CodedInputStream(sender);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    switch (WireFormat.GetTagFieldNumber(tag))
                    {
                        case 1: uid = input.ReadInt64(); break;
                        case 2: name = input.ReadString(); break;
                        default: input.SkipLastField(); break;
                    }
                }
                if (uid <= 0 || string.IsNullOrWhiteSpace(name) || name.Length > 64) return null;
                return new ChatSenderInfo { Uid = uid, Name = name };
            }
            catch { return null; }
        }

        private static byte[]? ReadNestedField(byte[] data, int fieldNumber)
        {
            try
            {
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == fieldNumber &&
                        WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        return input.ReadBytes().ToByteArray();
                    input.SkipLastField();
                }
            }
            catch { }
            return null;
        }

        private static bool TryUnwrapSingleField1(byte[] data, out byte[] inner)
        {
            inner = Array.Empty<byte>();
            try
            {
                var input = new CodedInputStream(data);
                uint tag = input.ReadTag();
                if (tag == 0 || WireFormat.GetTagFieldNumber(tag) != 1 ||
                    WireFormat.GetTagWireType(tag) != WireFormat.WireType.LengthDelimited)
                    return false;
                byte[] bytes = input.ReadBytes().ToByteArray();
                if (input.ReadTag() != 0) return false;
                inner = bytes;
                return true;
            }
            catch { return false; }
        }

        private static void ParseSocialBasicData(byte[] data, SocialDataInfo info)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1:
                        long charId = input.ReadInt64();
                        if (info.CharId == 0) info.CharId = charId;
                        break;
                    case 3: info.Name = input.ReadString(); break;
                    // 当前客户端 basic_data 字段：6 = role_level；19 = season_level（赛季等级，界面显示 60(+10) 的 +10）
                    case 6: info.RoleLevel = input.ReadInt32(); info.HasRoleLevel = info.RoleLevel > 0; break;
                    case 19: info.SeasonLevel = input.ReadInt32(); info.HasSeasonLevel = info.SeasonLevel >= 0; break;
                    default: input.SkipLastField(); break;
                }
            }
        }

        private static void ParseSocialProfessionData(byte[] data, SocialDataInfo info)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1: info.ProfessionId = input.ReadInt32(); break;
                    // 当前客户端 profession_data 新增字段：3 = talent_stage_cfg_id（流派阶段）
                    case 3: info.StageCfgId = input.ReadInt32(); info.HasStageCfgId = info.StageCfgId != 0; break;
                    default: input.SkipLastField(); break;
                }
            }
        }

        private static void ParseSocialUserAttrData(byte[] data, SocialDataInfo info)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 4: info.FightPoint = (int)input.ReadInt64(); info.HasFightPoint = true; break;
                    // 5 = seasonStrength：赛季强度（S5 UI「巡游强度」），不能与 field4 能力评分混用
                    case 5: info.SeasonStrength = input.ReadInt32(); info.HasSeasonStrength = true; break;
                    default: input.SkipLastField(); break;
                }
            }
        }

        /// <summary>SyncContainerDirtyData：1 VData → BufferStream：1 Buffer(byte[])。</summary>
        public static byte[]? DecodeSyncContainerDirtyBuffer(byte[] data)
        {
            try
            {
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 1)
                    {
                        var inner = new CodedInputStream(input.ReadBytes().ToByteArray());
                        uint t2;
                        while ((t2 = inner.ReadTag()) != 0)
                        {
                            if (WireFormat.GetTagFieldNumber(t2) == 1)
                                return inner.ReadBytes().ToByteArray();
                            inner.SkipLastField();
                        }
                    }
                    else input.SkipLastField();
                }
                return null;
            }
            catch { return null; }
        }
    }
}