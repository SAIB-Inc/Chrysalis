using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Utils;
using Xunit;

namespace Chrysalis.Tx.Test;

public class CoinSelectionTests
{
    private const string PolicyP = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string PolicyQ = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string PolicyR = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccc";

    internal static ResolvedInput MakeUtxo(byte id, ulong lovelace) =>
        new(
            TransactionInput.Create(new TxId([id, .. new byte[31]]), 0),
            AlonzoTransactionOutput.Create(
                AddressBytes.Create(new byte[57]),
                Lovelace.Create(lovelace),
                null));

    private static ResolvedInput MakeTokenUtxo(byte id, ulong lovelace, params (string Policy, string Name, ulong Quantity)[] tokens)
    {
        ResolvedInput utxo = MakeUtxo(id, lovelace);
        OutputValue value = utxo.Output.Amount;
        foreach ((string policy, string name, ulong quantity) in tokens)
        {
            value = value.WithToken(policy, name, quantity);
        }
        return utxo with { Output = AlonzoTransactionOutput.Create(AddressBytes.Create(utxo.Output.Address), value, null) };
    }

    [Fact]
    public void LargestFirstSelectsSufficientInputs()
    {
        List<ResolvedInput> utxos =
        [
            MakeUtxo(1, 1_000_000),
            MakeUtxo(2, 5_000_000),
            MakeUtxo(3, 3_000_000),
        ];

        CoinSelectionResult result = CoinSelectionUtil.Select(
            utxos, [Lovelace.Create(4_000_000)], CoinSelectionStrategy.LargestFirst);

        Assert.True(result.Inputs.Count >= 1);
        ulong totalSelected = 0;
        foreach (ResolvedInput input in result.Inputs)
        {
            totalSelected += input.Output.Amount.Lovelace;
        }
        Assert.True(totalSelected >= 4_000_000);
    }

    [Fact]
    public void LargestFirstThrowsOnInsufficientFunds()
    {
        List<ResolvedInput> utxos = [MakeUtxo(1, 1_000_000)];

        Assert.Throws<InvalidOperationException>(() =>
            CoinSelectionUtil.Select(utxos, [Lovelace.Create(5_000_000)], CoinSelectionStrategy.LargestFirst));
    }

    [Fact]
    public void SelectRefusesAnUndefinedStrategy() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CoinSelectionUtil.Select([], [], (CoinSelectionStrategy)99));

    [Fact]
    public void RandomImproveSelectsSufficientInputs()
    {
        List<ResolvedInput> utxos =
        [
            MakeUtxo(1, 1_000_000),
            MakeUtxo(2, 5_000_000),
            MakeUtxo(3, 3_000_000),
            MakeUtxo(4, 2_000_000),
        ];

        CoinSelectionResult result = CoinSelectionUtil.Select(
            utxos, [Lovelace.Create(4_000_000)], CoinSelectionStrategy.RandomImprove);

        ulong totalSelected = 0;
        foreach (ResolvedInput input in result.Inputs)
        {
            totalSelected += input.Output.Amount.Lovelace;
        }
        Assert.True(totalSelected >= 4_000_000);
        Assert.Equal(totalSelected - 4_000_000, result.LovelaceChange);
    }

    [Fact]
    public void RandomImproveThrowsOnInsufficientFunds()
    {
        List<ResolvedInput> utxos = [MakeUtxo(1, 1_000_000)];

        Assert.Throws<InvalidOperationException>(() =>
            CoinSelectionUtil.Select(utxos, [Lovelace.Create(5_000_000)], CoinSelectionStrategy.RandomImprove));
    }

    [Fact]
    public void SelectRespectsMaxInputs()
    {
        List<ResolvedInput> utxos =
        [
            MakeUtxo(1, 1_000_000),
            MakeUtxo(2, 1_000_000),
            MakeUtxo(3, 1_000_000),
            MakeUtxo(4, 1_000_000),
            MakeUtxo(5, 1_000_000),
        ];

        CoinSelectionResult result = CoinSelectionUtil.Select(
            utxos, [Lovelace.Create(2_000_000)], CoinSelectionStrategy.LargestFirst, maxInputs: 2);

        Assert.True(result.Inputs.Count <= 2);
    }

    [Fact]
    public void SelectDispatchesCorrectStrategy()
    {
        List<ResolvedInput> utxos = [MakeUtxo(1, 10_000_000)];

        // Both strategies should work for a simple case
        CoinSelectionResult r1 = CoinSelectionUtil.Select(utxos, [Lovelace.Create(5_000_000)], CoinSelectionStrategy.LargestFirst);
        CoinSelectionResult r2 = CoinSelectionUtil.Select(utxos, [Lovelace.Create(5_000_000)], CoinSelectionStrategy.RandomImprove);

        Assert.Single(r1.Inputs);
        Assert.Single(r2.Inputs);
        Assert.Equal(5_000_000UL, r1.LovelaceChange);
        Assert.Equal(5_000_000UL, r2.LovelaceChange);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomImproveCountsOneUtxoTowardEveryAsset(bool samePolicy)
    {
        string otherPolicy = samePolicy ? PolicyP : PolicyQ;
        ResolvedInput utxo = MakeTokenUtxo(1, 20_000_000, (PolicyP, "01", 1), (otherPolicy, "02", 1));
        OutputValue request = ((OutputValue)Lovelace.Create(3_000_000)).WithToken(PolicyP, "01", 1).WithToken(otherPolicy, "02", 1);

        CoinSelectionResult result = CoinSelectionUtil.Select([utxo], [request], CoinSelectionStrategy.RandomImprove);

        Assert.Equal(utxo, Assert.Single(result.Inputs));
        Assert.Equal(17_000_000UL, result.LovelaceChange);
        Assert.Empty(result.AssetsChange);
    }

    [Fact]
    public void RandomImproveCountsEarlierUtxosTowardLaterAssets()
    {
        List<ResolvedInput> utxos =
        [
            MakeTokenUtxo(1, 5_000_000, (PolicyP, "01", 1), (PolicyQ, "02", 1)),
            MakeTokenUtxo(2, 5_000_000, (PolicyP, "01", 1), (PolicyQ, "02", 1)),
        ];
        OutputValue request = ((OutputValue)Lovelace.Create(2_000_000)).WithToken(PolicyP, "01", 2).WithToken(PolicyQ, "02", 2);

        CoinSelectionResult result = CoinSelectionUtil.Select(utxos, [request], CoinSelectionStrategy.RandomImprove);

        Assert.Equal(2, result.Inputs.Count);
        Assert.All(utxos, input => Assert.Contains(input, result.Inputs));
        Assert.Equal(8_000_000UL, result.LovelaceChange);
        Assert.Empty(result.AssetsChange);
    }

    [Fact]
    public void AssetsChangeThrowsWhenTheDifferenceExceedsUlong()
    {
        List<ResolvedInput> utxos =
        [
            MakeTokenUtxo(1, 5_000_000, (PolicyP, "01", ulong.MaxValue)),
            MakeTokenUtxo(2, 5_000_000, (PolicyP, "01", 1)),
        ];

        Assert.Throws<OverflowException>(() =>
            CoinSelectionUtil.Select(utxos, [Lovelace.Create(10_000_000)], CoinSelectionStrategy.LargestFirst));
    }

    [Fact]
    public void AssetsChangeReturnsADifferenceThatFitsAfterASideSumPassesUlong()
    {
        List<ResolvedInput> utxos = [MakeTokenUtxo(1, 5_000_000, (PolicyP, "01", ulong.MaxValue)), MakeTokenUtxo(2, 5_000_000, (PolicyP, "01", 1))];
        OutputValue request = ((OutputValue)Lovelace.Create(10_000_000)).WithToken(PolicyP, "01", 1);
        CoinSelectionResult result = CoinSelectionUtil.Select(utxos, [request], CoinSelectionStrategy.LargestFirst);

        Assert.Equal(2, result.Inputs.Count);
        Assert.All(utxos, input => Assert.Contains(input, result.Inputs));
        KeyValuePair<PolicyId, TokenBundleOutput> policy = Assert.Single(result.AssetsChange);
        Assert.Equal(PolicyP, policy.Key.ToString());
        KeyValuePair<ReadOnlyMemory<byte>, ulong> token = Assert.Single(policy.Value.Value);
        Assert.Equal(("01", ulong.MaxValue), (Convert.ToHexStringLower(token.Key.Span), token.Value));
        Assert.Equal(0UL, result.LovelaceChange);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RandomImproveRefusesAPoolThatLacksTokens(bool shortQuantity)
    {
        ResolvedInput utxo = shortQuantity
            ? MakeTokenUtxo(1, 5_000_000, (PolicyP, "01", 1), (PolicyQ, "02", 1))
            : MakeTokenUtxo(1, 5_000_000, (PolicyP, "01", 1));
        OutputValue request = ((OutputValue)Lovelace.Create(2_000_000)).WithToken(PolicyP, "01", shortQuantity ? 2UL : 1UL).WithToken(PolicyQ, "02", 1);
        string missing = shortQuantity ? PolicyP + "01" : PolicyQ + "02";
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            CoinSelectionUtil.Select([utxo], [request], CoinSelectionStrategy.RandomImprove));
        Assert.Equal($"UTxO Balance Insufficient - missing asset: {missing}", error.Message, ignoreCase: true);
    }

    [Fact]
    public void AssetsChangeIsSelectedMinusRequested()
    {
        ResolvedInput utxo = MakeTokenUtxo(1, 10_000_000, (PolicyP, "01", 5), (PolicyP, "03", 2), (PolicyQ, "02", 7), (PolicyR, "04", 1));
        OutputValue request = ((OutputValue)Lovelace.Create(2_000_000)).WithToken(PolicyP, "01", 2).WithToken(PolicyP, "03", 2).WithToken(PolicyR, "04", 1);

        CoinSelectionResult result = CoinSelectionUtil.Select([utxo], [request], CoinSelectionStrategy.LargestFirst);

        Assert.Equal(2, result.AssetsChange.Count);
        KeyValuePair<ReadOnlyMemory<byte>, ulong> p = Assert.Single(result.AssetsChange[PolicyId.Parse(PolicyP)].Value);
        KeyValuePair<ReadOnlyMemory<byte>, ulong> q = Assert.Single(result.AssetsChange[PolicyId.Parse(PolicyQ)].Value);
        Assert.Equal(("01", 3UL), (Convert.ToHexString(p.Key.Span), p.Value));
        Assert.Equal(("02", 7UL), (Convert.ToHexString(q.Key.Span), q.Value));
        Assert.Equal(8_000_000UL, result.LovelaceChange);
    }

    [Fact]
    public void AssetsChangeSumsTheSelectedUtxos()
    {
        List<ResolvedInput> utxos = [MakeTokenUtxo(1, 5_000_000, (PolicyP, "01", 5)), MakeTokenUtxo(2, 4_000_000, (PolicyP, "01", 4))];
        OutputValue request = ((OutputValue)Lovelace.Create(1_000_000)).WithToken(PolicyP, "01", 6);

        CoinSelectionResult result = CoinSelectionUtil.Select(utxos, [request], CoinSelectionStrategy.LargestFirst);

        Assert.Equal(2, result.Inputs.Count);
        Assert.All(utxos, input => Assert.Contains(input, result.Inputs));
        Assert.Single(result.AssetsChange);
        KeyValuePair<ReadOnlyMemory<byte>, ulong> token = Assert.Single(result.AssetsChange[PolicyId.Parse(PolicyP)].Value);
        Assert.Equal(("01", 3UL), (Convert.ToHexString(token.Key.Span), token.Value));
    }

    [Theory]
    [InlineData(CoinSelectionStrategy.LargestFirst)]
    [InlineData(CoinSelectionStrategy.RandomImprove)]
    public void SelectReachesALargeUtxoWhenPlainOnesWouldFillTheLimit(CoinSelectionStrategy strategy)
    {
        ResolvedInput plain = MakeUtxo(1, 2_000_000);
        ResolvedInput large = MakeTokenUtxo(2, 100_000_000, (PolicyP, "01", 1));

        CoinSelectionResult result = CoinSelectionUtil.Select([plain, large], [Lovelace.Create(50_000_000)], strategy, maxInputs: 1);

        Assert.Equal(large, Assert.Single(result.Inputs));
        Assert.Equal(50_000_000UL, result.LovelaceChange);
    }

    [Theory]
    [InlineData(CoinSelectionStrategy.LargestFirst)]
    [InlineData(CoinSelectionStrategy.RandomImprove)]
    public void SelectTakesTheLargestHolderOfTheAssetStillShortWhenTheLimitIsReached(CoinSelectionStrategy strategy)
    {
        ResolvedInput rich = MakeTokenUtxo(1, 100_000_000, (PolicyP, "01", 1));
        ResolvedInput holder = MakeTokenUtxo(2, 2_000_000, (PolicyP, "01", 5));
        OutputValue request = ((OutputValue)Lovelace.Create(1_000_000)).WithToken(PolicyP, "01", 5);

        CoinSelectionResult result = CoinSelectionUtil.Select([rich, holder], [request], strategy, maxInputs: 1);

        Assert.Equal(holder, Assert.Single(result.Inputs));
        Assert.Equal(1_000_000UL, result.LovelaceChange);
        Assert.Empty(result.AssetsChange);
    }

    [Theory]
    [InlineData(CoinSelectionStrategy.LargestFirst)]
    [InlineData(CoinSelectionStrategy.RandomImprove)]
    public void SelectNamesTheLimitAndTheSumWhenTheLimitCannotCoverTheLovelace(CoinSelectionStrategy strategy)
    {
        List<ResolvedInput> utxos = [MakeUtxo(1, 3_000_000), MakeUtxo(2, 2_000_000), MakeUtxo(3, 1_000_000)];

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            CoinSelectionUtil.Select(utxos, [Lovelace.Create(50_000_000)], strategy, maxInputs: 2));

        Assert.Equal("UTxO Balance Insufficient - need 50000000 lovelace but a selection within the input limit of 2 reaches only 5000000", error.Message);
    }

    [Theory]
    [InlineData(CoinSelectionStrategy.LargestFirst)]
    [InlineData(CoinSelectionStrategy.RandomImprove)]
    public void SelectNamesTheLimitWhenTheLimitCannotCoverAnAsset(CoinSelectionStrategy strategy)
    {
        List<ResolvedInput> utxos = [MakeTokenUtxo(1, 5_000_000, (PolicyP, "01", 1)), MakeTokenUtxo(2, 5_000_000, (PolicyP, "01", 1))];
        OutputValue request = ((OutputValue)Lovelace.Create(1_000_000)).WithToken(PolicyP, "01", 2);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            CoinSelectionUtil.Select(utxos, [request], strategy, maxInputs: 1));

        Assert.Equal($"UTxO Balance Insufficient - missing assets: {PolicyP.ToUpperInvariant()}01 within the input limit of 1", error.Message);
    }

    [Theory]
    [InlineData(CoinSelectionStrategy.LargestFirst, int.MaxValue)]
    [InlineData(CoinSelectionStrategy.LargestFirst, 2)]
    [InlineData(CoinSelectionStrategy.RandomImprove, int.MaxValue)]
    [InlineData(CoinSelectionStrategy.RandomImprove, 2)]
    public void SelectBlamesTheUtxosNotTheLimitWhenAllOfThemAreUsed(CoinSelectionStrategy strategy, int maxInputs)
    {
        List<ResolvedInput> utxos = [MakeUtxo(1, 1_000_000), MakeUtxo(2, 2_000_000)];

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            CoinSelectionUtil.Select(utxos, [Lovelace.Create(50_000_000)], strategy, maxInputs));

        Assert.Equal("UTxO Balance Insufficient - need 50000000 lovelace but only found 3000000", error.Message);
    }
}
