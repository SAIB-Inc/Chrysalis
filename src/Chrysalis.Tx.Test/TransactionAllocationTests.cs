using Chrysalis.Codec.Test;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>A built transaction held as a Transaction, a match on its case, and its Body, Id and Size allocate 0 bytes.</summary>
public sealed class TransactionAllocationTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    // Each measured action adds what it read here, so that the JIT cannot drop it.
    private static long s_read;

    [Fact]
    public void HoldingTheBuiltCaseAsATransactionAllocatesNothing()
    {
        Transaction built = Built();
        PostMaryTransaction modern = Assert.IsType<PostMaryTransaction>(built.Value);
        AssertAllocatesNothing(() =>
        {
            Transaction wrapped = modern;
            s_read += wrapped.Size;
        });
    }

    [Fact]
    public void MatchingTheCaseAllocatesNothing()
    {
        Transaction built = Built();
        AssertAllocatesNothing(() => s_read += Case(built));
    }

    [Fact]
    public void BodyAllocatesNothing()
    {
        Transaction built = Built();
        AssertAllocatesNothing(() => s_read += built.Body.Raw.Length);
    }

    [Fact]
    public void IdAllocatesNothing()
    {
        Transaction built = Built();
        AssertAllocatesNothing(() =>
        {
            TxId id = built.Id;
            s_read += id.AsSpan()[0] + 1;
        });
    }

    [Fact]
    public void SizeAllocatesNothing()
    {
        Transaction built = Built();
        AssertAllocatesNothing(() => s_read += built.Size);
    }

    private static int Case(Transaction value) => value switch
    {
        PostMaryTransaction => 1,
        AllegraTransaction => 2,
        ShelleyTransaction => 3,
        DijkstraTransaction => 4,
        DijkstraLegacyTransaction => 5,
        null => 0
    };

    private static void AssertAllocatesNothing(Action action)
    {
        s_read = 0;
        Assert.Equal(0L, AllocationAssert.Measure(action, action));
        Assert.True(s_read > 0);
    }

    // A one-input, one-output transaction built from the F01 parameters with a fixed fee.
    private Transaction Built()
    {
        ResolvedInput funds = CoinSelectionTests.MakeUtxo(1, 10_000_000);
        string address = CliSnapshotProvider.Bech32(funds.Output);
        return TransactionBuilder.Create(fixture.Pp(fixture.Row("F01"))).AddInput(funds.Outref).AddOutput(new OutputBuilder(address, Lovelace.Create(5_000_000))).SetFee(200_000).Build();
    }
}
