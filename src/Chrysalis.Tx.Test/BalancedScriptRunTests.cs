using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Tx.Test.Fees;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>
/// CompleteAsync lets the balanced transaction decide whether a script passes: its first run measures a body that has no change output yet.
/// </summary>
public sealed class BalancedScriptRunTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] OwnerAddress = [0x60, .. Enumerable.Repeat((byte)0x0A, 28)];
    private static readonly byte[] CollateralAddress = [0x60, .. Enumerable.Repeat((byte)0x0B, 28)];

    // The owner's address as a script sees it: a key credential and no stake credential.
    private static readonly PlutusData Owner = Constr(0, Constr(0, PlutusBoundedBytes.Create(OwnerAddress.AsMemory(1))), Constr(1));

    // A V3 spend that succeeds when the transaction's first output is paid to the address its redeemer gives; with no output it fails.
    private static readonly Script PaysTheRedeemer = PlutusV3Script.Create(TestScripts.Wrap(PaysTheRedeemerProgram()));

    // The validator asks that the owner be paid, and the change pays him: the first run, on a body with no output, fails, and the transaction builds.
    // Two outputs locked by it build on the same 5 ADA of collateral: a redeemer that no run has measured is priced as using nothing, not as a whole transaction.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AScriptThatWantsTheOwnerPaidByTheChangePasses(int outputs)
    {
        Transaction transaction = await Locked(PaysTheRedeemer, outputs: outputs).CompleteAsync(TestContext.Current.CancellationToken);
        byte[] paid = Assert.Single(transaction.Body.Outputs).Address.ToArray();
        Assert.Equal(OwnerAddress, paid);
    }

    // A script that always fails still stops the build, named by its purpose and its hash; with two outputs locked by it, by its first spend and not by a shortage of collateral.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AScriptThatAlwaysFailsStillFailsWithItsName(int outputs)
    {
        Script failing = PlutusV3Script.Create(TestScripts.Wrap("(program 1.0.0 (lam ctx (error)))"));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => Locked(failing, outputs: outputs).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal($"Script evaluation failed: spend:0 (script={Convert.ToHexString(failing.Hash().AsSpan())})", error.Message);
    }

    // That first run only measures, and only the script's own failure is passed over there. A provider that fails to answer about the network's slots stops the build
    // with its own error, though the same script passes on the balanced transaction and a second ask would have been answered.
    [Fact]
    public Task AProviderThatFailsOnTheFirstRunStopsTheBuild() => FirstRunStopsFor(new ProviderException("The network's slots are lost."));

    // A slot conversion failure is no script's failure either, even when it carries a cause.
    [Fact]
    public Task ASlotConversionFailureOnTheFirstRunStopsTheBuild() => FirstRunStopsFor(new SlotConversionException("The slot table is lost.", new TimeoutException()));

    // An outside evaluator's failure is its own: passed over on the first run, it comes again on the balanced transaction and stops the build there, so the evaluator is asked twice.
    [Fact]
    public async Task AnOutsideEvaluatorThatFailsStopsTheBuild()
    {
        InvalidOperationException failure = new("The evaluator is away.", new TimeoutException());
        int asked = 0;
        TxBuilder builder = Locked(PaysTheRedeemer).UseEvaluator((_, _, _) =>
        {
            asked++;
            return Task.FromException<IReadOnlyList<EvaluationResult>>(failure);
        });
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken)));
        Assert.Equal(2, asked);
    }

    // The script fails on the first run, which has no output to pay the owner, and passes on the balanced transaction; the provider's slot answer fails the first time it is asked
    // and comes the second, so the build would succeed if that failure were passed over. It is asked once, and its error comes out as it is.
    private async Task FirstRunStopsFor<TException>(TException failure) where TException : Exception
    {
        FlakySlots? slots = null;
        TxBuilder builder = Locked(PaysTheRedeemer, snapshot => slots = new FlakySlots(snapshot, failure)).SetValidTo(200);
        Assert.Same(failure, await Assert.ThrowsAsync<TException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken)));
        Assert.NotNull(slots);
        Assert.Equal(1, slots.SlotQueries);
    }

    // The script's outputs of 10 ADA each, one unless more are asked for, redeemed with the owner's address, their change to the owner, and a collateral of 5 ADA at a key address.
    private TxBuilder Locked(Script script, Func<CliSnapshotProvider, ICardanoDataProvider>? serve = null, int outputs = 1)
    {
        ResolvedInput[] locked = [.. Enumerable.Range(0, outputs).Select(index => new ResolvedInput(TransactionInput.Create(new TxId([1, .. new byte[31]]), (ulong)index),
            PostAlonzoTransactionOutput.Create(new AddressBytes((byte[])[0x70, .. script.Hash().AsSpan()]), Lovelace.Create(10_000_000), InlineDatumOption.From(PlutusInt.Create(0)))))];
        ResolvedInput collateral = new(TransactionInput.Create(new TxId([2, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(AddressBytes.Create(CollateralAddress), Lovelace.Create(5_000_000)));
        CliSnapshotProvider snapshot = new(fixture.Pp(fixture.Row("F09")), [.. locked, collateral]);
        TxBuilder builder = new TxBuilder(serve is null ? snapshot : serve(snapshot)).ProvideScript(script)
            .ProvideCollateral([collateral]).SetChangeAddress(WalletAddress.FromBytes(OwnerAddress).ToBech32());
        foreach (ResolvedInput input in locked)
        {
            _ = builder.AddInput(input, Owner);
        }
        return builder;
    }

    private static PlutusConstr Constr(ulong tag, params PlutusData[] fields) => PlutusConstr.Create(tag, CborList.Create(fields));

    // [address of first output] == redeemer, where the outputs are field 2 of the transaction info and the address is field 0 of an output.
    private static string PaysTheRedeemerProgram()
    {
        const string head = "(force (builtin headList))", tail = "(force (builtin tailList))", second = "(force (force (builtin sndPair)))";
        string info = $"[ {second} [ (builtin unConstrData) [ {head} fields ] ] ]";
        string outputs = $"[ {head} [ {tail} [ {tail} {info} ] ] ]";
        string address = $"[ {head} [ {second} [ (builtin unConstrData) [ {head} [ (builtin unListData) {outputs} ] ] ] ] ]";
        string redeemer = $"[ {head} [ {tail} fields ] ]";
        return $"(program 1.0.0 (lam ctx [ (lam fields (force [ [ [ (force (builtin ifThenElse)) [ [ (builtin equalsData) {address} ] {redeemer} ] ] (delay (con unit ())) ] (delay (error)) ])) [ {second} [ (builtin unConstrData) ctx ] ] ]))";
    }

    // The snapshot provider, but its first answer about the network's slots fails with the given error; from the second ask on it gives the Preprod table.
    private sealed class FlakySlots(CliSnapshotProvider snapshot, Exception failure) : ICardanoDataProvider
    {
        internal int SlotQueries { get; private set; }
        public NetworkType NetworkType => snapshot.NetworkType;
        public Task<SlotNetworkConfig> GetSlotNetworkConfigAsync(CancellationToken cancellationToken = default) =>
            ++SlotQueries == 1 ? Task.FromException<SlotNetworkConfig>(failure) : Task.FromResult(SlotNetworkConfig.Preprod);
        public Task<ProtocolParams> GetParametersAsync(CancellationToken cancellationToken = default) => snapshot.GetParametersAsync(cancellationToken);
        public Task<List<ResolvedInput>> GetUtxosAsync(List<string> address, CancellationToken cancellationToken = default) => snapshot.GetUtxosAsync(address, cancellationToken);
        public Task<ResolvedInput?> GetUtxoByOutRefAsync(TxId txId, ulong index, CancellationToken cancellationToken = default) => snapshot.GetUtxoByOutRefAsync(txId, index, cancellationToken);
        public Task<TxId> SubmitTransactionAsync(Transaction tx, CancellationToken cancellationToken = default) => snapshot.SubmitTransactionAsync(tx, cancellationToken);
        public Task<Metadata?> GetTransactionMetadataAsync(TxId txId, CancellationToken cancellationToken = default) => snapshot.GetTransactionMetadataAsync(txId, cancellationToken);
    }
}
