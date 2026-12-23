using Chrysalis.Codec;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>
/// L1-T1: a refusal for lack of funds names the shortfall and the counts its site has: TxBuilder (a short pool, then a short fee), the template, and the low CalculateFee (a short deficit, then a short fee).
/// A figure the test fixes is asserted whole; a fee-dependent figure by its form (a plain positive integer).
/// </summary>
public sealed class InsufficientFundsTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private const string Policy = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Fact]
    public async Task TxBuilder_ShortPool_NamesTheLovelaceShortfallAndTheCounts()
    {
        ResolvedInput small = CoinSelectionTests.MakeUtxo(1, 5_000_000);
        string address = CliSnapshotProvider.Bech32(small.Output);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(Parameters(), [small])).SetChangeAddress(address)
            .AddUnspentOutputs([small]).PayLovelace(address, 20_000_000);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Insufficient spending funds: short 15000000 lovelace from 1 UTxO.", error.Message);
    }

    [Fact]
    public async Task TxBuilder_ShortOfAToken_NamesTheTokenAndTheCounts()
    {
        ResolvedInput rich = CoinSelectionTests.MakeUtxo(1, 100_000_000);
        string address = CliSnapshotProvider.Bech32(rich.Output);
        OutputValue payment = ((OutputValue)Lovelace.Create(3_000_000)).WithToken(Policy, "00", 2);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(Parameters(), [rich])).SetChangeAddress(address)
            .AddUnspentOutputs([rich]).PayAssets(address, payment);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal($"Insufficient spending funds: short 1 token: {Policy}.00 2 from 1 UTxO.", error.Message);
    }

    // The one explicit input pays out whole, so nothing is left for the fee and no candidate remains: the request is the fee's own figure.
    [Fact]
    public async Task TxBuilder_ShortOfTheFee_NamesTheRequestAndTheCounts()
    {
        ResolvedInput only = CoinSelectionTests.MakeUtxo(1, 10_000_000);
        string address = CliSnapshotProvider.Bech32(only.Output);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(Parameters(), [only])).AddInput(only).SetChangeAddress(address)
            .PayLovelace(address, 10_000_000);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Matches(@"^Insufficient spending funds: short [1-9][0-9]* lovelace from 1 UTxO\.$", error.Message);
    }

    [Fact]
    public async Task Template_ShortPool_NamesTheLovelaceShortfallAndTheCounts()
    {
        ResolvedInput small = CoinSelectionTests.MakeUtxo(1, 5_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(Parameters(), [small]))
            .SetChangeAddress(CliSnapshotProvider.Bech32(small.Output))
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(20_000_000UL); }).Build();
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
        Assert.Equal("Insufficient spending funds: short 15000000 lovelace from 1 UTxO.", error.Message);
    }

    // A withdrawal pays for the output, so nothing is missing but an input: the text reads "no UTxO available to spend".
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoCandidateAtAll_SaysNoInput_AtTheBuilderAndTheTemplate(bool template)
    {
        string reward = "e0" + new string('3', 56);
        string address = CliSnapshotProvider.Bech32(CoinSelectionTests.MakeUtxo(1, 1).Output);
        CliSnapshotProvider provider = new(Parameters(), []);
        async Task Build()
        {
            if (template)
            {
                _ = await TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(address)
                    .AddStaticParty("rewards", WalletAddress.FromBytes(Convert.FromHexString(reward)).ToBech32())
                    .AddWithdrawal((options, _) => { options.From = "rewards"; options.Amount = 20_000_000; })
                    .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(5_000_000UL); }).Build()(0, TestContext.Current.CancellationToken);
                return;
            }
            _ = await new TxBuilder(provider).SetChangeAddress(address).AddWithdrawal(reward, 20_000_000).PayLovelace(address, 5_000_000).CompleteAsync(TestContext.Current.CancellationToken);
        }

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(Build);
        Assert.Equal("Insufficient spending funds: no UTxO available to spend.", error.Message);
    }

    // Three UTxOs of 5000000 against a request of 20000000: whatever the selection took, 5000000 is what is still missing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShortPoolOfThree_NamesWhatIsStillMissing_AtTheBuilderAndTheTemplate(bool template)
    {
        List<ResolvedInput> pool = [CoinSelectionTests.MakeUtxo(1, 5_000_000), CoinSelectionTests.MakeUtxo(2, 5_000_000), CoinSelectionTests.MakeUtxo(3, 5_000_000)];
        string address = CliSnapshotProvider.Bech32(pool[0].Output);
        CliSnapshotProvider provider = new(Parameters(), pool);
        async Task Build()
        {
            if (template)
            {
                _ = await TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(address)
                    .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(20_000_000UL); }).Build()(0, TestContext.Current.CancellationToken);
                return;
            }
            _ = await new TxBuilder(provider).SetChangeAddress(address).AddUnspentOutputs(pool).PayLovelace(address, 20_000_000).CompleteAsync(TestContext.Current.CancellationToken);
        }

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(Build);
        Assert.Equal("Insufficient spending funds: short 5000000 lovelace from 3 UTxOs.", error.Message);
    }

    // The low level selects no spending UTxO: its tail counts the inputs the builder already holds, never "of".
    [Fact]
    public void LowCalculateFee_ShortDeficit_NamesTheLovelaceShortfallAndTheInputCount()
    {
        ResolvedInput spend = CoinSelectionTests.MakeUtxo(1, 3_000_000);
        string address = CliSnapshotProvider.Bech32(spend.Output);
        TransactionBuilder builder = TransactionBuilder.Create(Parameters()).AddInput(spend.Outref).AddOutput(new OutputBuilder(address, Lovelace.Create(5_000_000)));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => builder.CalculateFee([], changeAddress: address, resolvedInputs: [spend]));
        Assert.Equal("Insufficient spending funds: short 2000000 lovelace from 1 input.", error.Message);
    }

    [Fact]
    public void LowCalculateFee_ShortOfTheFee_NamesTheRequestAndTheInputCount()
    {
        ResolvedInput spend = CoinSelectionTests.MakeUtxo(1, 10_000_000);
        string address = CliSnapshotProvider.Bech32(spend.Output);
        TransactionBuilder builder = TransactionBuilder.Create(Parameters()).AddInput(spend.Outref).AddOutput(new OutputBuilder(address, Lovelace.Create(10_000_000)));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => builder.CalculateFee([], changeAddress: address, resolvedInputs: [spend]));
        Assert.Matches(@"^Insufficient spending funds: short [1-9][0-9]* lovelace from 1 input\.$", error.Message);
    }

    private ProtocolParams Parameters() => fixture.Pp(fixture.Row("F01"));
}
