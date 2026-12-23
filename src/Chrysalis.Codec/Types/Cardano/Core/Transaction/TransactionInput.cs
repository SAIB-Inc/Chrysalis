using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborList]
public readonly partial record struct TransactionInput : ICborType
{
    [CborOrder(0)] public partial TxId TransactionId { get; }
    [CborOrder(1)] public partial ulong Index { get; }
}

internal readonly record struct TransactionInputValidator : ICborValidator<TransactionInput>
{
    public bool Validate(TransactionInput input)
    {
        _ = input.TransactionId;
        return true;
    }
}
