using Google.Protobuf;

namespace StarTrustDPS.Services.Protocol
{
    /// <summary>
    /// TeamNtf（service 0x399FCA69）进副本相关消息解码。
    /// 字段号来自正式服 serv_grpc_team_ntf.proto / stru_team_activity.proto / stru_assign_scene_params.proto。
    /// </summary>
    public static class TeamProtoDecoder
    {
        public sealed class TeamBaseInfoData
        {
            public long TeamId;
            public long LeaderId;
            public int MemberCount;
        }

        public sealed class TeamActivityData
        {
            public int ActivityId;
            public int State;
            public long Time;
            public int SceneId;
            public long CreatorCharId;
            public readonly List<long> AgreeMembers = new();
            public readonly List<long> MemberCharIds = new();
        }

        public sealed class TeamVoteResultData
        {
            public int Code;
            public long CharId;
        }

        public static TeamBaseInfoData? DecodeNoticeUpdateTeamInfo(byte[] payload)
        {
            try
            {
                var vRequest = ReadNestedField(payload, 1);
                if (vRequest == null) return null;
                var baseInfo = ReadNestedField(vRequest, 1);
                return baseInfo == null ? null : DecodeTeamBaseInfo(baseInfo);
            }
            catch { return null; }
        }

        public static TeamBaseInfoData? DecodeNotifyJoinTeam(byte[] payload)
        {
            try
            {
                var vRequest = ReadNestedField(payload, 1);
                if (vRequest == null) return null;
                var baseInfo = ReadNestedField(vRequest, 1);
                if (baseInfo == null) return null;
                var data = DecodeTeamBaseInfo(baseInfo);
                // NotifyJoinTeam 的 member_data(field 2) 是整队成员列表，用于同步队伍人数
                data.MemberCount = CountRepeatedMessages(vRequest, 2);
                return data;
            }
            catch { return null; }
        }

        public static long? DecodeNotifyLeaveCharId(byte[] payload)
        {
            try
            {
                var vRequest = ReadNestedField(payload, 1);
                if (vRequest == null) return null;
                var input = new CodedInputStream(vRequest);
                long charId = 0;
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 1) charId = input.ReadInt64();
                    else input.SkipLastField();
                }
                return charId;
            }
            catch { return null; }
        }

        public static TeamActivityData? DecodeNotifyTeamActivityState(byte[] payload)
        {
            try
            {
                var vRequest = ReadNestedField(payload, 1);
                if (vRequest == null) return null;
                var activity = ReadNestedField(vRequest, 1);
                if (activity == null) return null;

                var data = new TeamActivityData();
                var input = new CodedInputStream(activity);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    int field = WireFormat.GetTagFieldNumber(tag);
                    switch (field)
                    {
                        case 1: data.ActivityId = (int)input.ReadInt64(); break;
                        case 2: data.State = (int)input.ReadInt64(); break;
                        case 3: data.Time = input.ReadInt64(); break;
                        case 5: ReadRepeatedInt64(input, tag, data.AgreeMembers); break;
                        case 6: ReadRepeatedInt64(input, tag, data.MemberCharIds); break;
                        case 8:
                            var assign = input.ReadBytes().ToByteArray();
                            ParseAssignSceneParams(assign, data);
                            break;
                        case 9:
                            var entry = input.ReadBytes().ToByteArray();
                            long memberId = ReadMapEntryKey(entry);
                            if (memberId > 0 && !data.MemberCharIds.Contains(memberId))
                                data.MemberCharIds.Add(memberId);
                            break;
                        default: input.SkipLastField(); break;
                    }
                }
                return data;
            }
            catch { return null; }
        }

        public static TeamVoteResultData? DecodeTeamActivityVoteResult(byte[] payload)
        {
            try
            {
                var vRequest = ReadNestedField(payload, 1);
                if (vRequest == null) return null;
                var input = new CodedInputStream(vRequest);
                var data = new TeamVoteResultData();
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    switch (WireFormat.GetTagFieldNumber(tag))
                    {
                        case 1: data.Code = (int)input.ReadInt64(); break;
                        case 2: data.CharId = input.ReadInt64(); break;
                        default: input.SkipLastField(); break;
                    }
                }
                return data;
            }
            catch { return null; }
        }

        private static TeamBaseInfoData DecodeTeamBaseInfo(byte[] data)
        {
            var info = new TeamBaseInfoData();
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1: info.TeamId = input.ReadInt64(); break;
                    case 3: info.LeaderId = input.ReadInt64(); break;
                    default: input.SkipLastField(); break;
                }
            }
            return info;
        }

        private static void ParseAssignSceneParams(byte[] data, TeamActivityData activity)
        {
            var input = new CodedInputStream(data);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                switch (WireFormat.GetTagFieldNumber(tag))
                {
                    case 1: activity.SceneId = (int)input.ReadInt64(); break;
                    case 2: activity.CreatorCharId = input.ReadInt64(); break;
                    case 4:
                        var initParam = input.ReadBytes().ToByteArray();
                        if (activity.CreatorCharId == 0)
                            activity.CreatorCharId = ReadFirstOwner(initParam);
                        break;
                    default: input.SkipLastField(); break;
                }
            }
        }

        private static long ReadFirstOwner(byte[] initParam)
        {
            try
            {
                var input = new CodedInputStream(initParam);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 1)
                    {
                        if (WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                        {
                            var packed = input.ReadBytes().ToByteArray();
                            var sub = new CodedInputStream(packed);
                            uint t;
                            while ((t = sub.ReadTag()) != 0)
                            {
                                if (WireFormat.GetTagFieldNumber(t) == 1) return sub.ReadInt64();
                                sub.SkipLastField();
                            }
                        }
                        else return input.ReadInt64();
                    }
                    else input.SkipLastField();
                }
            }
            catch { }
            return 0;
        }

        private static long ReadMapEntryKey(byte[] entry)
        {
            try
            {
                var input = new CodedInputStream(entry);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == 1) return input.ReadInt64();
                    input.SkipLastField();
                }
            }
            catch { }
            return 0;
        }

        private static void ReadRepeatedInt64(CodedInputStream input, uint tag, List<long> list)
        {
            if (WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
            {
                var packed = input.ReadBytes().ToByteArray();
                var sub = new CodedInputStream(packed);
                uint t;
                while ((t = sub.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(t) == 1) list.Add(sub.ReadInt64());
                    else sub.SkipLastField();
                }
            }
            else list.Add(input.ReadInt64());
        }

        private static int CountRepeatedMessages(byte[] data, int fieldNumber)
        {
            try
            {
                int count = 0;
                var input = new CodedInputStream(data);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    if (WireFormat.GetTagFieldNumber(tag) == fieldNumber &&
                        WireFormat.GetTagWireType(tag) == WireFormat.WireType.LengthDelimited)
                    {
                        input.ReadBytes();
                        count++;
                    }
                    else input.SkipLastField();
                }
                return count;
            }
            catch { return 0; }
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
    }
}