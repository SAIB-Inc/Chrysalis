using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Byron;

/// <summary>Byron <c>attributes</c>, a map of any item to any item: its entries in wire order, each key and value one whole CBOR item.</summary>
[CborSerializable]
public readonly partial record struct ByronAttributes : ICborType
{
    public partial List<KeyValuePair<CborAny, CborAny>> Value { get; }
}

/// <summary>The one-item list <c>[attributes]</c> that ends a Byron block and an EBB header.</summary>
[CborSerializable]
[CborList]
public readonly partial record struct ByronExtraAttributes : ICborType
{
    [CborOrder(0)] public partial ByronAttributes Attributes { get; }
}
