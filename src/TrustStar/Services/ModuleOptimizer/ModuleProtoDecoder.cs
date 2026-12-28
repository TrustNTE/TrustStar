using Google.Protobuf;
using TrustStar.Models.ModuleOptimizer;

namespace TrustStar.Services.ModuleOptimizer
{
    public sealed class ModuleDecodeResult
    {
        public bool Success { get; init; }
        public string Error { get; init; } = string.Empty;
        public IReadOnlyList<GameModule> Modules { get; init; } = Array.Empty<GameModule>();
        public byte[] VData { get; init; } = Array.Empty<byte>();
        public int SkippedMissingModInfo { get; init; }
    }

    /// <summary>
    /// 解码 SyncContainerData / CharSerialize 中的模组与物品包裹数据。
    /// 只读取模组申报需要的字段，其余字段交给 CodedInputStream 跳过。
    /// </summary>
    public static class ModuleProtoDecoder
    {
        private sealed class ItemRecord
        {
            public long ItemKey;
            public long Uuid;
            public int ConfigId;
            public int Quality;
            public bool HasModNewAttr;
            public List<int> ModParts = new();
            public Dictionary<int, int>? ModAttrValues;
        }

        public static ModuleDecodeResult DecodeSyncContainerData(byte[] payload)
        {
            if (payload == null || payload.Length == 0)
            {
                return new ModuleDecodeResult { Success = false, Error = "SyncContainerData 数据为空" };
            }

            try
            {
                byte[]? vData = null;
                using var input = new CodedInputStream(payload);
                uint tag;
                while ((tag = input.ReadTag()) != 0)
                {
                    var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                    var wireType = WireFormat.GetTagWireType(tag);
                    if (fieldNumber == 1 && wireType == WireFormat.WireType.LengthDelimited)
                    {
                        vData = input.ReadBytes().ToByteArray();
                    }
                    else
                    {
                        input.SkipLastField();
                    }
                }

                if (vData == null || vData.Length == 0)
                {
                    return new ModuleDecodeResult { Success = false, Error = "SyncContainerData 中没有 VData" };
                }

                var result = DecodeVData(vData);
                return new ModuleDecodeResult
                {
                    Success = result.Success,
                    Error = result.Error,
                    Modules = result.Modules,
                    VData = vData,
                    SkippedMissingModInfo = result.SkippedMissingModInfo
                };
            }
            catch (Exception ex)
            {
                return new ModuleDecodeResult { Success = false, Error = $"解析 SyncContainerData 失败：{ex.Message}" };
            }
        }

        public static ModuleDecodeResult DecodeVData(byte[] vData)
        {
            if (vData == null || vData.Length == 0)
            {
                return new ModuleDecodeResult { Success = false, Error = "模组数据为空" };
            }

            try
            {
                byte[]? itemPackageBytes = null;
                byte[]? modBytes = null;

                using (var input = new CodedInputStream(vData))
                {
                    uint tag;
                    while ((tag = input.ReadTag()) != 0)
                    {
                        var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                        var wireType = WireFormat.GetTagWireType(tag);
                        if (fieldNumber == 7 && wireType == WireFormat.WireType.LengthDelimited)
                        {
                            itemPackageBytes = input.ReadBytes().ToByteArray();
                        }
                        else if (fieldNumber == 57 && wireType == WireFormat.WireType.LengthDelimited)
                        {
                            modBytes = input.ReadBytes().ToByteArray();
                        }
                        else
                        {
                            input.SkipLastField();
                        }
                    }
                }

                var modInfos = modBytes != null ? ParseModInfos(modBytes) : new Dictionary<long, List<int>>();
                var items = itemPackageBytes != null ? ParseItemPackage(itemPackageBytes) : new List<ItemRecord>();

                var modules = new List<GameModule>();
                var skippedMissingInfo = 0;
                foreach (var item in items)
                {
                    if (!item.HasModNewAttr || item.ModParts.Count == 0)
                    {
                        continue;
                    }

                    List<int>? initLinkNums = null;
                    if (item.ModAttrValues is { Count: > 0 })
                    {
                        var partsFromItem = new List<GameModulePart>(item.ModParts.Count);
                        for (var i = 0; i < item.ModParts.Count; i++)
                        {
                            var partId = item.ModParts[i];
                            var value = item.ModAttrValues.TryGetValue(partId, out var attrValue) ? attrValue : 0;
                            partsFromItem.Add(new GameModulePart(partId, ModuleCatalog.GetAttrName(partId), value));
                        }

                        modules.Add(new GameModule(
                            ModuleCatalog.GetModuleName(item.ConfigId),
                            item.ConfigId,
                            item.Uuid,
                            item.Quality,
                            partsFromItem));
                        continue;
                    }

                    if (!modInfos.TryGetValue(item.ItemKey, out initLinkNums))
                    {
                        skippedMissingInfo++;
                        continue;
                    }

                    var parts = new List<GameModulePart>(item.ModParts.Count);
                    for (var i = 0; i < item.ModParts.Count; i++)
                    {
                        var partId = item.ModParts[i];
                        var value = i < initLinkNums.Count ? initLinkNums[i] : 0;
                        parts.Add(new GameModulePart(partId, ModuleCatalog.GetAttrName(partId), value));
                    }

                    modules.Add(new GameModule(
                        ModuleCatalog.GetModuleName(item.ConfigId),
                        item.ConfigId,
                        item.Uuid,
                        item.Quality,
                        parts));
                }

                return new ModuleDecodeResult
                {
                    Success = true,
                    Modules = modules,
                    VData = (byte[])vData.Clone(),
                    SkippedMissingModInfo = skippedMissingInfo
                };
            }
            catch (Exception ex)
            {
                return new ModuleDecodeResult { Success = false, Error = $"解析模组数据失败：{ex.Message}" };
            }
        }

        private static Dictionary<long, List<int>> ParseModInfos(byte[] modBytes)
        {
            var result = new Dictionary<long, List<int>>();
            using var input = new CodedInputStream(modBytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 2 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    ParseMapEntry(input.ReadBytes().ToByteArray(), out var key, out var valueBytes);
                    if (valueBytes != null)
                    {
                        result[key] = ParseInitLinkNums(valueBytes);
                    }
                }
                else
                {
                    input.SkipLastField();
                }
            }
            return result;
        }

        private static List<int> ParseInitLinkNums(byte[] modInfoBytes)
        {
            var values = new List<int>();
            using var input = new CodedInputStream(modInfoBytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 4)
                {
                    if (wireType == WireFormat.WireType.LengthDelimited)
                    {
                        AppendPackedInt32(input.ReadBytes(), values);
                    }
                    else if (wireType == WireFormat.WireType.Varint)
                    {
                        values.Add(input.ReadInt32());
                    }
                    else
                    {
                        input.SkipLastField();
                    }
                }
                else
                {
                    input.SkipLastField();
                }
            }
            return values;
        }

        private static List<ItemRecord> ParseItemPackage(byte[] itemPackageBytes)
        {
            var items = new List<ItemRecord>();
            using var input = new CodedInputStream(itemPackageBytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 1 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    ParseMapEntry(input.ReadBytes().ToByteArray(), out _, out var packageBytes);
                    if (packageBytes != null)
                    {
                        ParsePackage(packageBytes, items);
                    }
                }
                else
                {
                    input.SkipLastField();
                }
            }
            return items;
        }

        private static void ParsePackage(byte[] packageBytes, List<ItemRecord> output)
        {
            using var input = new CodedInputStream(packageBytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 4 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    ParseMapEntry(input.ReadBytes().ToByteArray(), out var itemKey, out var itemBytes);
                    if (itemBytes != null)
                    {
                        output.Add(ParseItem(itemKey, itemBytes));
                    }
                }
                else
                {
                    input.SkipLastField();
                }
            }
        }

        private static ItemRecord ParseItem(long itemKey, byte[] itemBytes)
        {
            var item = new ItemRecord { ItemKey = itemKey };
            using var input = new CodedInputStream(itemBytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                switch (fieldNumber)
                {
                    case 1 when wireType == WireFormat.WireType.Varint:
                        item.Uuid = input.ReadInt64();
                        break;
                    case 2 when wireType == WireFormat.WireType.Varint:
                        item.ConfigId = input.ReadInt32();
                        break;
                    case 9 when wireType == WireFormat.WireType.Varint:
                        item.Quality = input.ReadInt32();
                        break;
                    case 13 when wireType == WireFormat.WireType.LengthDelimited:
                        item.HasModNewAttr = true;
                        item.ModParts = ParseModNewAttr(input.ReadBytes().ToByteArray());
                        break;
                    case 21 when wireType == WireFormat.WireType.LengthDelimited:
                        item.ModAttrValues = ParseModAttrValues(input.ReadBytes().ToByteArray());
                        break;
                    default:
                        input.SkipLastField();
                        break;
                }
            }
            return item;
        }

        private static List<int> ParseModNewAttr(byte[] bytes)
        {
            var parts = new List<int>();
            using var input = new CodedInputStream(bytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 1)
                {
                    if (wireType == WireFormat.WireType.LengthDelimited)
                    {
                        AppendPackedInt32(input.ReadBytes(), parts);
                    }
                    else if (wireType == WireFormat.WireType.Varint)
                    {
                        parts.Add(input.ReadInt32());
                    }
                    else
                    {
                        input.SkipLastField();
                    }
                }
                else
                {
                    input.SkipLastField();
                }
            }
            return parts;
        }

        /// <summary>
        /// Item field 21：当前版本模组词条数值表。外层 field 1 为重复消息，每条包含词条 ID(field 1) 与等级/数值(field 2)。
        /// </summary>
        private static Dictionary<int, int> ParseModAttrValues(byte[] bytes)
        {
            var result = new Dictionary<int, int>();
            using var input = new CodedInputStream(bytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 1 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    ParseModAttrEntry(input.ReadBytes().ToByteArray(), result);
                }
                else
                {
                    input.SkipLastField();
                }
            }
            return result;
        }

        private static void ParseModAttrEntry(byte[] bytes, Dictionary<int, int> output)
        {
            int partId = 0;
            int value = 0;
            using var input = new CodedInputStream(bytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 1 && wireType == WireFormat.WireType.Varint)
                {
                    partId = input.ReadInt32();
                }
                else if (fieldNumber == 2 && wireType == WireFormat.WireType.Varint)
                {
                    value = input.ReadInt32();
                }
                else
                {
                    input.SkipLastField();
                }
            }
            if (partId != 0)
            {
                output[partId] = value;
            }
        }

        private static void ParseMapEntry(byte[] entryBytes, out long key, out byte[]? value)
        {
            key = 0;
            value = null;
            using var input = new CodedInputStream(entryBytes);
            uint tag;
            while ((tag = input.ReadTag()) != 0)
            {
                var fieldNumber = WireFormat.GetTagFieldNumber(tag);
                var wireType = WireFormat.GetTagWireType(tag);
                if (fieldNumber == 1)
                {
                    if (wireType == WireFormat.WireType.Varint)
                    {
                        key = input.ReadInt64();
                    }
                    else if (wireType == WireFormat.WireType.LengthDelimited)
                    {
                        // 兼容非标准编码：key 用长度前缀包装。
                        var raw = input.ReadBytes().ToByteArray();
                        using var keyInput = new CodedInputStream(raw);
                        key = keyInput.ReadInt64();
                    }
                    else
                    {
                        input.SkipLastField();
                    }
                }
                else if (fieldNumber == 2 && wireType == WireFormat.WireType.LengthDelimited)
                {
                    value = input.ReadBytes().ToByteArray();
                }
                else
                {
                    input.SkipLastField();
                }
            }
        }

        private static void AppendPackedInt32(ByteString bytes, List<int> output)
        {
            using var packed = new CodedInputStream(bytes.ToByteArray());
            while (!packed.IsAtEnd)
            {
                output.Add(packed.ReadInt32());
            }
        }
    }
}