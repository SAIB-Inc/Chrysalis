using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Governance;

[CborSerializable]
[CborList]
public readonly partial record struct GovActionId : ICborType
{
    [CborOrder(0)] public partial TxId TransactionId { get; }
    [CborOrder(1)] public partial ulong GovActionIndex { get; }

    /// <summary>Compares the transaction id and the action index, whatever buffer or encoding each id was read from; the default value equals only itself.</summary>
    /// <param name="other">The id to compare.</param>
    /// <returns>Whether both ids name the same governance action.</returns>
    public bool Equals(GovActionId other) =>
        Raw.IsEmpty ? other.Raw.IsEmpty : !other.Raw.IsEmpty && TransactionId == other.TransactionId && GovActionIndex == other.GovActionIndex;

    /// <summary>Returns a hash of the transaction id and the action index.</summary>
    /// <returns>The hash; 0 for the default value.</returns>
    public override int GetHashCode() => Raw.IsEmpty ? 0 : HashCode.Combine(TransactionId, GovActionIndex);
}
