using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>From: CompleteAsync fetches the address's UTxOs itself for the coin-selection pool and the collateral pool, and pays the change there.</summary>
public sealed class TxBuilderFromTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] OwnAddress = [0x60, .. new byte[28]];
    private static readonly byte[] PayeeAddress = [0x60, .. Enumerable.Repeat((byte)2, 28)];
    private static readonly byte[] ChangeAddress = [0x60, .. Enumerable.Repeat((byte)3, 28)];

    // An evaluator that charges every redeemer nothing.
    private static readonly Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<EvaluationResult>>> NoUnits = (candidate, _, _) =>
        Task.FromResult<IReadOnlyList<EvaluationResult>>([.. TransactionBuilderExtensions.RedeemerUnits(Assert.IsType<PostAlonzoTransactionWitnessSet>(candidate.Witnesses.Value).Redeemers)
            .Select(unit => new EvaluationResult(unit.Tag, unit.Index, new(0, 0)))]);

    [Fact]
    public async Task From_FetchesTheUtxosOfTheAddressOnceAndSpendsFromThem()
    {
        ResolvedInput funds = Funds(30_000_000);
        CliSnapshotProvider provider = Provider(funds);

        Transaction transaction = await new TxBuilder(provider).From(Own).PayLovelace(Payee, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, provider.UtxoQueries);
        Assert.Equal(funds.Outref.TransactionId, Assert.Single(transaction.Body.Inputs).TransactionId);
    }

    [Fact]
    public async Task From_PaysTheChangeToTheAddress()
    {
        Transaction transaction = await new TxBuilder(Provider(Funds(30_000_000))).From(Own).PayLovelace(Payee, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);

        string[] outputs = [.. transaction.Body.Outputs.Select(CliSnapshotProvider.Bech32)];
        Assert.Equal(2, outputs.Length);
        Assert.Contains(Payee, outputs);
        Assert.Contains(Own, outputs);
    }

    [Fact]
    public async Task From_AnAddress_GivesTheTransactionOfItsBech32()
    {
        ResolvedInput funds = Funds(30_000_000);

        Transaction byString = await new TxBuilder(Provider(funds)).From(Own).PayLovelace(Payee, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);
        Transaction byAddress = await new TxBuilder(Provider(funds)).From(WalletAddress.FromBytes(OwnAddress)).PayLovelace(Payee, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(byString.Id, byAddress.Id);
    }

    // SetChangeAddress names the change address whichever of the two is called first; the fetch still happens once.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetChangeAddress_WinsOverFromForTheChange(bool fromFirst)
    {
        CliSnapshotProvider provider = Provider(Funds(30_000_000));
        TxBuilder builder = new(provider);
        _ = fromFirst ? builder.From(Own).SetChangeAddress(Change) : builder.SetChangeAddress(Change).From(Own);

        Transaction transaction = await builder.PayLovelace(Payee, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);

        string[] outputs = [.. transaction.Body.Outputs.Select(CliSnapshotProvider.Bech32)];
        Assert.Contains(Change, outputs);
        Assert.DoesNotContain(Own, outputs);
        Assert.Equal(1, provider.UtxoQueries);
    }

    [Fact]
    public async Task From_AddsTheFetchedUtxosToThoseOfAddUnspentOutputs()
    {
        ResolvedInput small = Funds(3_000_000, 1);
        ResolvedInput large = Funds(30_000_000, 2);

        // 31 ADA is more than either UTxO alone and less than both after the fee and the change, so the transaction spends both.
        Transaction transaction = await new TxBuilder(Provider(large)).From(Own).AddUnspentOutputs([small]).PayLovelace(Payee, 31_000_000).CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Contains(small.Outref.TransactionId, transaction.Body.Inputs.Select(input => input.TransactionId));
        Assert.Contains(large.Outref.TransactionId, transaction.Body.Inputs.Select(input => input.TransactionId));
    }

    [Fact]
    public async Task WithoutFrom_NothingIsFetched()
    {
        ResolvedInput funds = Funds(30_000_000);
        CliSnapshotProvider provider = Provider(funds);

        _ = await new TxBuilder(provider).SetChangeAddress(Own).AddUnspentOutputs([funds]).PayLovelace(Payee, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, provider.UtxoQueries);
    }

    // The collateral pool is the fetched pool when no collateral was provided: the UTxO of the address covers a script spend's collateral.
    [Fact]
    public async Task From_GivesTheCollateralOfAScriptSpend()
    {
        Script script = TestScripts.ValidityRange;
        ResolvedInput funds = Funds(30_000_000);
        ResolvedInput locked = new(TransactionInput.Create(new TxId([0x30, .. new byte[31]]), 0),
            new OutputBuilder([0x70, .. script.Hash().AsSpan()], Lovelace.Create(10_000_000)).WithInlineDatum(PlutusInt.Create(1)).Build());
        CliSnapshotProvider provider = Provider(funds);

        Transaction transaction = await new TxBuilder(provider).From(Own).AddInput(locked, PlutusInt.Create(42)).ProvideScript(script).UseEvaluator(NoUnits)
            .CompleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, provider.UtxoQueries);
        Assert.Equal(funds.Outref.TransactionId, Assert.Single(transaction.Body.Collateral!.Value).TransactionId);
    }

    [Fact]
    public async Task CompleteAsync_WithNeitherSetChangeAddressNorFrom_Throws()
    {
        TxBuilder builder = new TxBuilder(Provider(Funds(30_000_000))).PayLovelace(Payee, 2_000_000);

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));

        Assert.Equal("Change address is required. Call SetChangeAddress() or From() before CompleteAsync().", refusal.Message);
    }

    [Fact]
    public void From_ANullAddress_Throws()
    {
        TxBuilder builder = new(Provider());

        _ = Assert.Throws<ArgumentNullException>(() => builder.From((string)null!));
        _ = Assert.Throws<ArgumentNullException>(() => builder.From((WalletAddress)null!));
    }

    private static string Own => WalletAddress.FromBytes(OwnAddress).ToBech32();

    private static string Payee => WalletAddress.FromBytes(PayeeAddress).ToBech32();

    private static string Change => WalletAddress.FromBytes(ChangeAddress).ToBech32();

    private static ResolvedInput Funds(ulong lovelace, byte id = 1) => new(TransactionInput.Create(new TxId([id, .. new byte[31]]), 0),
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(OwnAddress), Lovelace.Create(lovelace)));

    private CliSnapshotProvider Provider(params ResolvedInput[] utxos) => new(fixture.Pp(fixture.Row("F01")), [.. utxos]);
}
