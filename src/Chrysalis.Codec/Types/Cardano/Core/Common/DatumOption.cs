using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

[CborSerializable]
[CborUnion]
public readonly partial union DatumOption(DatumHashOption, InlineDatumOption) : ICborType;

[CborSerializable]
[CborList]
[CborIndex(0)]
public readonly partial record struct DatumHashOption : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ReadOnlyMemory<byte> DatumHash { get; }
}

[CborSerializable]
[CborList]
[CborIndex(1)]
public readonly partial record struct InlineDatumOption : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial CborEncodedValue Data { get; }
}
