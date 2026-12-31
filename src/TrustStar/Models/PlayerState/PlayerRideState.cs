namespace TrustStar.Models.PlayerState
{
    /// <summary>
    /// 玩家骑乘状态（来自自身 0x2e / 0x03 属性）：
    /// AttrState=11（ActorStateRide=33 / ActorStateRideControl=34）、AttrRideId=600、AttrRideStage=603、AttrRideType=604、AttrRideUuid=605。
    /// ERideStage：0=None / 1=Up / 2=Riding / 3=Down；ERideType：0=Normal / 1=Rider / 2=Vehicle / 3=Platform。
    /// </summary>
    public readonly record struct PlayerRideState(bool IsRiding, int RideStage, int RideType, long RideId)
    {
        public const int ActorStateRide = 33;
        public const int ActorStateRideControl = 34;
        public const int RideStageNone = 0;
        public const int RideStageUp = 1;
        public const int RideStageRiding = 2;
        public const int RideStageDown = 3;
        public const int RideTypeNormal = 0;
        public const int RideTypeRider = 1;
        public const int RideTypeVehicle = 2;
        public const int RideTypePlatform = 3;

        private const int AttrActorState = 11;
        private const int AttrRideId = 600;
        private const int AttrRideStage = 603;
        private const int AttrRideType = 604;
        private const int AttrRideUuid = 605;

        public static PlayerRideState Walking { get; } = new(false, 0, 0, 0);

        /// <summary>骑乘载具（例如坐骑/载具形态）；骑乘载具时不能战斗。</summary>
        public bool IsVehicle => IsRiding && RideType == RideTypeVehicle;

        public string DisplayText => !IsRiding
            ? "步行"
            : RideType switch
            {
                RideTypeRider => "骑乘中",
                RideTypeVehicle => "骑乘载具",
                RideTypePlatform => "骑乘平台",
                _ => "骑乘中",
            };

        /// <summary>从自身属性原始 varint 集合解析骑乘状态；属性清空或服务端下发空值时回到步行。</summary>
        public static PlayerRideState FromAttributes(IReadOnlyDictionary<int, byte[]>? values)
        {
            if (values == null || values.Count == 0) return Walking;

            int actorState = ReadInt32(values, AttrActorState);
            int rideStage = ReadInt32(values, AttrRideStage);
            int rideType = ReadInt32(values, AttrRideType);
            long rideId = ReadInt64(values, AttrRideId);
            long rideUuid = ReadInt64(values, AttrRideUuid);

            bool isRiding = rideStage is RideStageUp or RideStageRiding or RideStageDown
                            || actorState is ActorStateRide or ActorStateRideControl
                            || rideId > 0
                            || rideType > RideTypeNormal
                            || rideUuid > 0;
            return isRiding ? new PlayerRideState(true, rideStage, rideType, rideId) : Walking;
        }

        private static int ReadInt32(IReadOnlyDictionary<int, byte[]> values, int id) =>
            unchecked((int)ReadRawVarint(values, id));

        private static long ReadInt64(IReadOnlyDictionary<int, byte[]> values, int id) =>
            unchecked((long)ReadRawVarint(values, id));

        private static ulong ReadRawVarint(IReadOnlyDictionary<int, byte[]> values, int id)
        {
            if (!values.TryGetValue(id, out byte[]? raw) || raw == null || raw.Length == 0) return 0;

            ulong result = 0;
            int shift = 0;
            for (int i = 0; i < raw.Length && i < 10; i++)
            {
                byte b = raw[i];
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) return result;
                shift += 7;
            }
            return 0;
        }
    }
}
