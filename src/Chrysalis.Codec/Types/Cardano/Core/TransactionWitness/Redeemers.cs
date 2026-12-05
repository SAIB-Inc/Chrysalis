using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;

namespace Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;

[CborSerializable]
[CborUnion]
public readonly partial union Redeemers(RedeemerList, RedeemerMap) : ICborType;

[CborSerializable]
public readonly partial record struct RedeemerList : ICborType
{
    public partial List<RedeemerEntry> Value { get; }
}

[CborSerializable]
public readonly partial record struct RedeemerMap : ICborType
{
    public partial CborMap<RedeemerKey, RedeemerValue> Value { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct RedeemerEntry : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ulong Index { get; }
    [CborOrder(2)] public partial IPlutusData Data { get; }
    [CborOrder(3)] public partial ExUnits ExUnits { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct RedeemerKey : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ulong Index { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct RedeemerValue : ICborType
{
    [CborOrder(0)] public partial IPlutusData Data { get; }
    [CborOrder(1)] public partial ExUnits ExUnits { get; }
}
