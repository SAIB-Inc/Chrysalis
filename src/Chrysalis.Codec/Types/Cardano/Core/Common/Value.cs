using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

[CborSerializable]
[CborUnion]
public readonly partial union OutputValue(Lovelace, LovelaceWithMultiAsset) : ICborType;

[CborSerializable]
public readonly partial record struct Lovelace : ICborType
{
    [CborOrder(0)] public partial ulong Amount { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct LovelaceWithMultiAsset : ICborType
{
    [CborOrder(0)] public partial ulong Amount { get; }
    [CborOrder(1)] public partial MultiAssetOutput MultiAsset { get; }
}
