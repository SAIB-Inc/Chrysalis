using System.Buffers;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

[CborSerializable]
[CborUnion]
public readonly partial union OutputValue(Lovelace, LovelaceWithMultiAsset) : ICborType;

[CborSerializable]
public readonly partial record struct Lovelace : ICborType
{
    [CborOrder(0)] public partial ulong Amount { get; }

    public static Lovelace FromAmount(ulong amount)
    {
        ArrayBufferWriter<byte> buffer = new(9);
        CborWriter writer = new(buffer);
        writer.WriteUInt64(amount);
        return Read(buffer.WrittenMemory);
    }
}

[CborSerializable]
[CborList]
public readonly partial record struct LovelaceWithMultiAsset : ICborType
{
    [CborOrder(0)] public partial ulong Amount { get; }
    [CborOrder(1)] public partial MultiAssetOutput MultiAsset { get; }
}
