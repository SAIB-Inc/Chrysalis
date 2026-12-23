using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Common;

[CborSerializable]
[CborUnion]
public readonly partial union PlutusData(PlutusConstr, PlutusMap, PlutusList, PlutusUint64, PlutusInt64, PlutusInt, PlutusBigUint, PlutusBigNint, PlutusBoundedBytes, PlutusFalse, PlutusTrue, PlutusVoid) : ICborType;

[CborSerializable]
[CborConstr]
public readonly partial record struct PlutusConstr : ICborType
{
    [CborOrder(0)] public partial CborList<PlutusData> Fields { get; }
}

[CborSerializable]
public readonly partial record struct PlutusMap : ICborType
{
    public partial List<KeyValuePair<PlutusData, PlutusData>> Value { get; }
}

/// <summary>A Plutus map with typed keys and values: a list of pairs in their order, equal keys kept.</summary>
[CborSerializable]
public readonly partial record struct PlutusMap<TKey, TValue> : ICborType
{
    public partial List<KeyValuePair<TKey, TValue>> Value { get; }
}

[CborSerializable]
public readonly partial record struct PlutusList : ICborType
{
    public partial CborList<PlutusData> Value { get; }
}

[CborSerializable]
[CborUnion]
public readonly partial union PlutusBigInt(PlutusUint64, PlutusInt64, PlutusInt, PlutusBigUint, PlutusBigNint) : ICborType;

[CborSerializable]
public readonly partial record struct PlutusUint64 : ICborType
{
    public partial ulong Value { get; }
}

[CborSerializable]
public readonly partial record struct PlutusInt64 : ICborType
{
    public partial long Value { get; }
}

[CborSerializable]
public readonly partial record struct PlutusInt : ICborType
{
    public partial int Value { get; }
}

[CborSerializable]
[CborTag(2)]
public readonly partial record struct PlutusBigUint : ICborType
{
    [CborSize(PlutusWire.BoundedBytesSize)] public partial ReadOnlyMemory<byte> Value { get; }
}

[CborSerializable]
[CborTag(3)]
public readonly partial record struct PlutusBigNint : ICborType
{
    [CborSize(PlutusWire.BoundedBytesSize)] public partial ReadOnlyMemory<byte> Value { get; }
}

[CborSerializable]
public readonly partial record struct PlutusBoundedBytes : ICborType
{
    [CborSize(PlutusWire.BoundedBytesSize)] public partial ReadOnlyMemory<byte> Value { get; }
}

[CborSerializable]
[CborUnion]
public readonly partial union PlutusBool(PlutusFalse, PlutusTrue) : ICborType;

[CborSerializable]
[CborConstr(0)]
public readonly partial record struct PlutusFalse : ICborType;

[CborSerializable]
[CborConstr(1)]
public readonly partial record struct PlutusTrue : ICborType;
