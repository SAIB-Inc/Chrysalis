using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborList]
public readonly partial record struct TransactionInput : ICborType
{
    [CborOrder(0)] public partial TxId TransactionId { get; }
    [CborOrder(1)] public partial ulong Index { get; }

    /// <summary>Compares the transaction id and the index, whatever buffer or encoding each input was read from; the default value equals only itself.</summary>
    /// <param name="other">The input to compare.</param>
    /// <returns>Whether both inputs name the same output.</returns>
    public bool Equals(TransactionInput other) =>
        Raw.IsEmpty ? other.Raw.IsEmpty : !other.Raw.IsEmpty && TransactionId == other.TransactionId && Index == other.Index;

    /// <summary>Returns a hash of the transaction id and the index.</summary>
    /// <returns>The hash; 0 for the default value.</returns>
    public override int GetHashCode() => Raw.IsEmpty ? 0 : HashCode.Combine(TransactionId, Index);
}

internal readonly record struct TransactionInputValidator : ICborValidator<TransactionInput>
{
    public bool Validate(TransactionInput input)
    {
        _ = input.TransactionId;
        return true;
    }
}
