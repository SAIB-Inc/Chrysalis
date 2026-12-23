using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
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
    [Fact]
    public async Task AScriptThatWantsTheOwnerPaidByTheChangePasses()
    {
        Transaction transaction = await Locked(PaysTheRedeemer).CompleteAsync(TestContext.Current.CancellationToken);
        byte[] paid = Assert.Single(transaction.Body.Outputs).Address.ToArray();
        Assert.Equal(OwnerAddress, paid);
    }

    // A script that always fails still stops the build, named by its purpose and its hash.
    [Fact]
    public async Task AScriptThatAlwaysFailsStillFailsWithItsName()
    {
        Script failing = PlutusV3Script.Create(TestScripts.Wrap("(program 1.0.0 (lam ctx (error)))"));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => Locked(failing).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal($"Script evaluation failed: spend:0 (script={Convert.ToHexString(failing.Hash().AsSpan())})", error.Message);
    }

    // The script's own output of 10 ADA, redeemed with the owner's address, its change to the owner, and a collateral of 5 ADA at a key address.
    private TxBuilder Locked(Script script)
    {
        ResolvedInput locked = new(TransactionInput.Create(new TxId([1, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(new AddressBytes((byte[])[0x70, .. script.Hash().AsSpan()]), Lovelace.Create(10_000_000), InlineDatumOption.From(PlutusInt.Create(0))));
        ResolvedInput collateral = new(TransactionInput.Create(new TxId([2, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(AddressBytes.Create(CollateralAddress), Lovelace.Create(5_000_000)));
        return new TxBuilder(new CliSnapshotProvider(fixture.Pp(fixture.Row("F09")), [locked, collateral])).AddInput(locked, Owner).ProvideScript(script)
            .ProvideCollateral([collateral]).SetChangeAddress(WalletAddress.FromBytes(OwnerAddress).ToBech32());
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
}
