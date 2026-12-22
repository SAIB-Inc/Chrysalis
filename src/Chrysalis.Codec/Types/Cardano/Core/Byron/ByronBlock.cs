using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Byron;

[CborSerializable]
[CborList]
public readonly partial record struct ByronMainBlock : ICborType
{
    [CborOrder(0)] public partial ByronBlockHead Header { get; }
    [CborOrder(1)] public partial ByronBlockBody Body { get; }
    [CborOrder(2)] public partial ByronExtraAttributes Extra { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct ByronEbBlock : ICborType
{
    [CborOrder(0)] public partial ByronEbbHead Header { get; }
    [CborOrder(1)] public partial CborList<Hash28> Body { get; }
    [CborOrder(2)] public partial ByronExtraAttributes Extra { get; }
}
