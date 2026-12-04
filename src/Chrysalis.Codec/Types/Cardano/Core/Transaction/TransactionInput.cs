using System.Globalization;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Serialization.Attributes;

namespace Chrysalis.Codec.Types.Cardano.Core.Transaction;

[CborSerializable]
[CborList]
public readonly partial record struct TransactionInput : ICborType
{
    [CborOrder(0)] public partial ReadOnlyMemory<byte> TransactionId { get; }
    [CborOrder(1)] public partial ulong Index { get; }
}

internal readonly record struct TransactionInputValidator : ICborValidator<TransactionInput>
{
    public bool Validate(TransactionInput input)
    {
        int length = input.TransactionId.Length;
        if (length != 32)
        {
            _ = input.Raw.Span.Overlaps(input._field0.Span, out int offset);
            throw CborError.Validation(offset, "TransactionInput.TransactionId", "32-byte transaction id", length.ToString(CultureInfo.InvariantCulture));
        }
        return true;
    }
}
