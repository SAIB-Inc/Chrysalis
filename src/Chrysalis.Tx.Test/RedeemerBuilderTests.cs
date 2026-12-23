// Contains code adapted from cardano-multiplatform-lib (MIT), Copyright (c) 2022 dcSpark; changed for Chrysalis. See THIRD-PARTY-NOTICES.md.
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Models;
using Xunit;

namespace Chrysalis.Tx.Test;

/// <summary>
/// Tests ported from CML's redeemer_builder.rs — verifies deferred index computation
/// assigns correct indices based on sorted input order.
/// </summary>
public class RedeemerBuilderTests
{
    private static TransactionInput MakeInput(byte hashByte, ulong index)
    {
        byte[] hash = new byte[32];
        hash[0] = hashByte;
        return TransactionInput.Create(new TxId(hash), index);
    }

    private static AlonzoTransactionOutput MakeOutput() =>
        AlonzoTransactionOutput.Create(
            AddressBytes.Create(new byte[57]),
            Lovelace.Create(0),
            null);

    private static PlutusInt MakeRedeemer(int value) =>
        PlutusInt.Create(value);

    private static bool HasKey(RedeemerMap map, int tag, ulong index) =>
        map.Value.Any(kv => kv.Key.Tag == tag && kv.Key.Index == index);

    private static RedeemerValue GetValue(RedeemerMap map, int tag, ulong index) =>
        map.Value.First(kv => kv.Key.Tag == tag && kv.Key.Index == index).Value;

    [Fact]
    public void SpendRedeemerGetsCorrectIndexFromSortedInputOrder()
    {
        RedeemerBuilder builder = new();
        TransactionBuilder body = new();
        _ = body.AddInput(MakeInput(1, 1)).AddInput(MakeInput(1, 0)).AddInput(MakeInput(0, 0));

        builder.AddSpend(new InputBuilderResult(MakeInput(1, 1), MakeOutput(), new WitnessRequirements()));
        builder.AddSpend(new InputBuilderResult(MakeInput(1, 0), MakeOutput(), new WitnessRequirements()));

        WitnessRequirements reqs = new() { RedeemerData = MakeRedeemer(42) };
        builder.AddSpend(new InputBuilderResult(MakeInput(0, 0), MakeOutput(), reqs));

        RedeemerMap map = Assert.IsType<RedeemerMap>(builder.Build(body)?.Value);

        Assert.Single(map.Value);
        Assert.True(HasKey(map, 0, 0)); // Spend tag=0, Index=0 (sorts first)
    }

    [Fact]
    public void MultipleSpendRedeemersGetSequentialIndices()
    {
        RedeemerBuilder builder = new();
        TransactionBuilder body = new();
        _ = body.AddInput(MakeInput(2, 0)).AddInput(MakeInput(1, 0)).AddInput(MakeInput(0, 0));

        builder.AddSpend(new InputBuilderResult(MakeInput(2, 0), MakeOutput(), new() { RedeemerData = MakeRedeemer(3) }));
        builder.AddSpend(new InputBuilderResult(MakeInput(1, 0), MakeOutput(), new() { RedeemerData = MakeRedeemer(2) }));
        builder.AddSpend(new InputBuilderResult(MakeInput(0, 0), MakeOutput(), new() { RedeemerData = MakeRedeemer(1) }));

        RedeemerMap map = Assert.IsType<RedeemerMap>(builder.Build(body)?.Value);

        Assert.Equal(3, map.Value.Count);
        Assert.Equal(1UL, Assert.IsType<PlutusUint64>(GetValue(map, 0, 0).Data.Value).Value);
        Assert.Equal(2UL, Assert.IsType<PlutusUint64>(GetValue(map, 0, 1).Data.Value).Value);
        Assert.Equal(3UL, Assert.IsType<PlutusUint64>(GetValue(map, 0, 2).Data.Value).Value);
    }

    [Fact]
    public void MintRedeemersGetSortedPolicyIndices()
    {
        RedeemerBuilder builder = new();
        TransactionBuilder body = new();
        _ = body.AddMint(PolicyId.Parse(new string('C', 56)), "00", 1).AddMint(PolicyId.Parse(new string('A', 56)), "00", 1).AddMint(PolicyId.Parse(new string('B', 56)), "00", 1);

        builder.AddMint(PolicyId.Parse(new string('C', 56)), MakeRedeemer(2));
        builder.AddMint(PolicyId.Parse(new string('A', 56)), MakeRedeemer(1));
        builder.AddMint(PolicyId.Parse(new string('B', 56)), MakeRedeemer(3));

        RedeemerMap map = Assert.IsType<RedeemerMap>(builder.Build(body)?.Value);

        Assert.Equal(3, map.Value.Count);
        Assert.Equal(1UL, Assert.IsType<PlutusUint64>(GetValue(map, 1, 0).Data.Value).Value);
        Assert.Equal(3UL, Assert.IsType<PlutusUint64>(GetValue(map, 1, 1).Data.Value).Value);
        Assert.Equal(2UL, Assert.IsType<PlutusUint64>(GetValue(map, 1, 2).Data.Value).Value);
    }

    [Fact]
    public void UpdateExUnitsAppliesCorrectly()
    {
        RedeemerBuilder builder = new();
        TransactionBuilder body = new();
        _ = body.AddInput(MakeInput(0, 0));

        builder.AddSpend(new InputBuilderResult(MakeInput(0, 0), MakeOutput(), new() { RedeemerData = MakeRedeemer(1) }));
        builder.UpdateExUnits(RedeemerTag.Spend, 0, ExUnits.Create(1000, 2000));

        RedeemerMap map = Assert.IsType<RedeemerMap>(builder.Build(body)?.Value);

        RedeemerValue val = GetValue(map, 0, 0);
        Assert.Equal(1000UL, val.ExUnits.Mem);
        Assert.Equal(2000UL, val.ExUnits.Steps);
    }

    [Fact]
    public void ExUnitsStayOnTheLedgerIndexWhenAnInputHoldsNoRedeemer()
    {
        RedeemerBuilder builder = new();
        TransactionBuilder body = new();
        _ = body.AddInput(MakeInput(0, 0)).AddInput(MakeInput(1, 0));

        _ = builder.AddSpend(new InputBuilderResult(MakeInput(1, 0), MakeOutput(), new() { RedeemerData = MakeRedeemer(1) }));
        _ = builder.UpdateExUnits(RedeemerTag.Spend, 0, ExUnits.Create(1000, 2000));

        RedeemerMap map = Assert.IsType<RedeemerMap>(builder.Build(body)?.Value);

        Assert.Single(map.Value);
        RedeemerValue val = GetValue(map, 0, 1);
        Assert.Equal(1000UL, val.ExUnits.Mem);
        Assert.Equal(2000UL, val.ExUnits.Steps);
    }

    [Fact]
    public void HasRedeemersReturnsFalseWhenEmpty() =>
        Assert.False(new RedeemerBuilder().HasRedeemers);

    [Fact]
    public void HasRedeemersReturnsTrueAfterAddingSpend()
    {
        RedeemerBuilder builder = new();
        builder.AddSpend(new InputBuilderResult(MakeInput(0, 0), MakeOutput(), new() { RedeemerData = MakeRedeemer(1) }));
        Assert.True(builder.HasRedeemers);
    }
}
