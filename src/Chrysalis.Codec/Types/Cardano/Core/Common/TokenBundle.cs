using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

[CborSerializable]
[CborUnion]
public readonly partial union TokenBundle(TokenBundleOutput, TokenBundleMint) : ICborType;

[CborSerializable]
public readonly partial record struct TokenBundleOutput : ICborType
{
    public partial CborMap<ReadOnlyMemory<byte>, ulong> Value { get; }
}

[CborSerializable]
public readonly partial record struct TokenBundleMint : ICborType
{
    public partial CborMap<ReadOnlyMemory<byte>, long> Value { get; }
}
