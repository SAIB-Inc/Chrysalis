using System.Runtime.CompilerServices;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;

namespace Chrysalis.Codec.Test;

/// <summary>The shape of the Transaction union: its size, the era in its equality, and the error of a default value.</summary>
public sealed class TransactionShapeTests
{
    // A transaction envelope [body, witnesses, is_valid, auxiliary data]: the body {0: [], 1: [], 2: 0}, an empty witness map, true, null.
    private const string Envelope = "84A3008001800200A0F5F6";

    [Fact]
    public void ATransactionIsTwentyFourBytes() => Assert.Equal(24, Unsafe.SizeOf<Transaction>());

    [Fact]
    public void TheEraIsPartOfEquality()
    {
        byte[] bytes = Convert.FromHexString(Envelope);
        Transaction babbage = Transaction.Read(bytes, Era.Babbage);
        Transaction conway = Transaction.Read(bytes, Era.Conway);
        Assert.True(babbage.Raw.Span.SequenceEqual(conway.Raw.Span));
        Assert.Equal(Transaction.Read(bytes, Era.Conway), conway);
        Assert.NotEqual(babbage, conway);
        Assert.False(babbage.Equals(conway));
    }

    [Fact]
    public void ADefaultTransactionThrowsTheUninitializedErrorOnEveryMember()
    {
        Action[] reads =
        [
            () => _ = default(Transaction).Body,
            () => _ = default(Transaction).Witnesses,
            () => _ = default(Transaction).AuxiliaryData,
            () => _ = default(Transaction).Size,
            () => _ = default(Transaction).Id
        ];
        foreach (Action read in reads)
        {
            CborValidationException error = Assert.Throws<CborValidationException>(read);
            Assert.Equal("initialized union value", error.Expected);
        }
    }
}
