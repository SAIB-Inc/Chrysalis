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
    [CborOrder(2)] public partial PlutusData Data { get; }
    [CborOrder(3)] public partial ExUnits ExUnits { get; }
}

[CborSerializable]
[CborList]
public readonly partial record struct RedeemerKey : ICborType
{
    [CborOrder(0)] public partial int Tag { get; }
    [CborOrder(1)] public partial ulong Index { get; }

    /// <summary>Compares the tag and the index, whatever buffer or encoding each key was read from; the default value equals only itself.</summary>
    /// <param name="other">The key to compare.</param>
    /// <returns>Whether both keys point at the same item.</returns>
    public bool Equals(RedeemerKey other) =>
        Raw.IsEmpty ? other.Raw.IsEmpty : !other.Raw.IsEmpty && Tag == other.Tag && Index == other.Index;

    /// <summary>Returns a hash of the tag and the index.</summary>
    /// <returns>The hash; 0 for the default value.</returns>
    public override int GetHashCode() => Raw.IsEmpty ? 0 : HashCode.Combine(Tag, Index);
}

[CborSerializable]
[CborList]
public readonly partial record struct RedeemerValue : ICborType
{
    [CborOrder(0)] public partial PlutusData Data { get; }
    [CborOrder(1)] public partial ExUnits ExUnits { get; }
}
