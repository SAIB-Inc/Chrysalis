using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

// Both cases are written alike, so no reading can tell them apart: a caller reads the case it wants, MultiAssetOutput or MultiAssetMint.
#pragma warning disable CHCB001
[CborSerializable]
[CborUnion]
public readonly partial union MultiAsset(MultiAssetOutput, MultiAssetMint) : ICborType;
#pragma warning restore CHCB001

[CborSerializable]
public readonly partial record struct MultiAssetOutput : ICborType
{
    public partial CborMap<PolicyId, TokenBundleOutput> Value { get; }
}

[CborSerializable]
public readonly partial record struct MultiAssetMint : ICborType
{
    public partial CborMap<PolicyId, TokenBundleMint> Value { get; }
}
