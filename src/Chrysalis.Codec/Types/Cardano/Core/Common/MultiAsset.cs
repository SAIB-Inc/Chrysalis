using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

[CborSerializable]
[CborUnion]
public readonly partial union MultiAsset(MultiAssetOutput, MultiAssetMint) : ICborType;

[CborSerializable]
public readonly partial record struct MultiAssetOutput : ICborType
{
    public partial CborMap<ReadOnlyMemory<byte>, TokenBundleOutput> Value { get; }
}

[CborSerializable]
public readonly partial record struct MultiAssetMint : ICborType
{
    public partial CborMap<ReadOnlyMemory<byte>, TokenBundleMint> Value { get; }
}
