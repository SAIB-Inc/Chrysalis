using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types;

[CborSerializable]
[CborUnion]
public readonly partial union CborOption<T>(Some<T>, None<T>) : ICborType;

[CborSerializable]
[CborConstr(0)]
[CborIndefinite]
public readonly partial record struct Some<T> : ICborType
{
    [CborOrder(0)] public partial T Value { get; }
}

[CborSerializable]
[CborConstr(1)]
public readonly partial record struct None<T> : ICborType;
