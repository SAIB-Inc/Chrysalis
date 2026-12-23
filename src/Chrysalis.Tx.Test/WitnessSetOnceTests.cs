using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Wallet.Utils;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>
/// A script or a datum that a transaction uses twice is written to its witness set once, where it was first added, and the fee is counted on what is written:
/// a Conway node refuses a witness set that holds a Plutus script twice, and from protocol version 12 a native script or a datum too. A UTxO that a collateral pool names twice is collateral once.
/// A reference input, a collateral input, a key witness or a bootstrap witness given twice is written once, where it was first given, and the collateral counts its coin once.
/// </summary>
public sealed class WitnessSetOnceTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] OwnAddress = [0x60, .. new byte[28]];
    private static readonly Script Lock = TestScripts.ValidityRange;
    private static readonly ResolvedInput Funds = Owned(0x01, 30_000_000);

    // An evaluator that charges every redeemer nothing.
    private static readonly Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<EvaluationResult>>> NoUnits = (candidate, _, _) =>
        Task.FromResult<IReadOnlyList<EvaluationResult>>([.. TransactionBuilderExtensions.RedeemerUnits(Assert.IsType<PostAlonzoTransactionWitnessSet>(candidate.Witnesses.Value).Redeemers)
            .Select(unit => new EvaluationResult(unit.Tag, unit.Index, new(0, 0)))]);

    [Fact]
    public async Task TwoOutputsOfOneScriptWithOneProvidedScriptWriteTheScriptOnce()
    {
        ResolvedInput first = InlineLocked(0x31), second = InlineLocked(0x32);

        PostMaryTransaction tx = await BuildAsync(new TxBuilder(Provider(first, second)).AddInput(first, PlutusInt.Create(42)).AddInput(second, PlutusInt.Create(42)).ProvideScript(Lock));

        PostAlonzoTransactionWitnessSet witnesses = Witnesses(tx);
        Assert.Equal([Code(Lock.Bytes())], witnesses.PlutusV3Scripts!.Value.Select(Code));
        Assert.Equal(2, ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers).Count);
        Assert.Equal(FeeEngine.MinFee(BuilderFeeTests.Sign(tx), Pp), tx.Body.Fee);
    }

    [Fact]
    public async Task AScriptThatSpendsAndMintsIsWrittenOnce()
    {
        ResolvedInput locked = InlineLocked(0x31);

        PostMaryTransaction tx = await BuildAsync(new TxBuilder(Provider(locked)).AddInput(locked, PlutusInt.Create(42))
            .AddMint(PolicyId.Parse(Lock.HashHex()), new() { ["00"] = 1 }, Lock, PlutusInt.Create(0)).ProvideScript(Lock));

        PostAlonzoTransactionWitnessSet witnesses = Witnesses(tx);
        Assert.Equal([Code(Lock.Bytes())], witnesses.PlutusV3Scripts!.Value.Select(Code));
        Assert.Equal(2, ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers).Count);
        Assert.Equal(FeeEngine.MinFee(BuilderFeeTests.Sign(tx), Pp), tx.Body.Fee);
    }

    [Fact]
    public async Task ANativeScriptOfTwoMintsIsWrittenOnce()
    {
        NativeScript always = ScriptAll.Create(CborList.Create<NativeScript>([]));
        PolicyId policy = PolicyId.Parse(always.HashHex());

        PostMaryTransaction tx = await BuildAsync(new TxBuilder(Provider()).AddMint(policy, new() { ["00"] = 1 }, always).AddMint(policy, new() { ["01"] = 1 }, always));

        Assert.Equal([Hex(always)], Witnesses(tx).NativeScripts!.Value.Select(Hex));
        Assert.Equal(FeeEngine.MinFee(BuilderFeeTests.Sign(tx), Pp), tx.Body.Fee);
    }

    // The script data hash covers the datums as written: the one copy.
    [Fact]
    public async Task ADatumOfTwoOutputsIsWrittenOnce()
    {
        PlutusData datum = PlutusInt.Create(7);
        ResolvedInput first = HashLocked(0x31, datum), second = HashLocked(0x32, datum);

        PostMaryTransaction tx = await BuildAsync(new TxBuilder(Provider(first, second)).AddInput(first, PlutusInt.Create(42), datum).AddInput(second, PlutusInt.Create(42), datum)
            .ProvideScript(Lock));

        Assert.Equal([Hex(datum)], Witnesses(tx).PlutusDataSet!.Value.Select(Hex));
        Assert.Equal(BuilderFeeTests.LedgerScriptDataHash(tx, Pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
        Assert.Equal(FeeEngine.MinFee(BuilderFeeTests.Sign(tx), Pp), tx.Body.Fee);
    }

    // A Plutus script is the same by its language and bytes, a native script and a datum by the bytes they are written as.
    [Fact]
    public void EachScriptAndDatumIsWrittenOnceWhereItWasFirstAdded()
    {
        byte[] code = Lock.Bytes().ToArray(), other = [0x43, 0xAA, 0xBB, 0xCC];
        PlutusData one = PlutusInt.Create(1), two = PlutusInt.Create(2);
        NativeScript always = ScriptAll.Create(CborList.Create<NativeScript>([]));
        NativeScript nested = ScriptAll.Create(CborList.Create([always]));

        PostAlonzoTransactionWitnessSet witnesses = new TransactionBuilder()
            .AddPlutusV3Script(code).AddPlutusV2Script(code).AddPlutusScript(PlutusV3Script.Create(other)).AddPlutusV3Script(Convert.ToHexString(code))
            .AddPlutusData(one).AddPlutusData(two).AddPlutusData(PlutusInt.Create(1))
            .AddNativeScript(always).AddNativeScript(nested).AddNativeScript(ScriptAll.Create(CborList.Create<NativeScript>([])))
            .BuildWitnessSet();

        Assert.Equal([Code(code), Code(other)], witnesses.PlutusV3Scripts!.Value.Select(Code));
        Assert.Equal([Code(code)], witnesses.PlutusV2Scripts!.Value.Select(Code));
        Assert.Equal([Hex(one), Hex(two)], witnesses.PlutusDataSet!.Value.Select(Hex));
        Assert.Equal([Hex(always), Hex(nested)], witnesses.NativeScripts!.Value.Select(Hex));
    }

    // A template's pool names a UTxO it was handed at the change address twice. Alone that UTxO leaves no collateral return, so a second UTxO is taken, not its own second copy.
    [Fact]
    public void AUtxoThePoolNamesTwiceIsCollateralOnce()
    {
        ProtocolParams pp = Pp;
        const ulong fee = 2_000_000;
        ulong total = FeeEngine.RequiredCollateral(fee, pp.CollateralPercentage!.Value);
        ResolvedInput twice = Owned(0x41, total), other = Owned(0x42, total);
        TransactionBuilder builder = TransactionBuilder.Create(pp);

        Assert.True(TransactionBuilderExtensions.TrySelectCollateral(builder, fee, [twice, twice, other]));

        Assert.Equal([twice.Outref.TransactionId, other.Outref.TransactionId], builder.Collateral!.Select(input => input.TransactionId));
        Assert.Equal(total, builder.TotalCollateral);
        Assert.Equal(total, builder.CollateralReturn!.Value.Amount.Lovelace);
    }

    // TxBuilder and each AddReferenceInput form of TransactionBuilder write a reference input given twice once.
    [Fact]
    public async Task AReferenceInputGivenTwiceIsWrittenOnce()
    {
        ResolvedInput reference = Owned(0x51, 2_000_000);

        PostMaryTransaction tx = await BuildAsync(new TxBuilder(Provider()).AddReferenceInput(reference).AddReferenceInput(reference).PayLovelace(Own, 2_000_000));

        Assert.Equal([Hex(reference.Outref)], tx.Body.ReferenceInputs!.Value.Select(Hex));
        Assert.Equal(FeeEngine.MinFee(BuilderFeeTests.Sign(tx), Pp), tx.Body.Fee);

        string hex = new('5', 64);
        TransactionInput first = TransactionInput.Create(TxId.Parse(hex), 0), other = TransactionInput.Create(TxId.Parse(hex), 1);
        TransactionBuilder low = new TransactionBuilder().AddReferenceInput(first).AddReferenceInput(other).AddReferenceInput(TxId.Parse(hex), 0).AddReferenceInput($"{hex}#0");
        Assert.Equal([Hex(first), Hex(other)], low.ReferenceInputs!.Select(Hex));
    }

    // SetReferenceInputs replaces what was added and keeps an input its list names twice once, where it first appears.
    [Fact]
    public void AReferenceInputSetTwiceInOneListIsWrittenOnce()
    {
        string hex = new('7', 64);
        TransactionInput first = TransactionInput.Create(TxId.Parse(hex), 0), other = TransactionInput.Create(TxId.Parse(hex), 1);

        TransactionBuilder builder = new TransactionBuilder().AddReferenceInput(TxId.Parse(hex), 2).SetReferenceInputs([first, other, TransactionInput.Create(TxId.Parse(hex), 0)]);

        Assert.Equal([Hex(first), Hex(other)], builder.ReferenceInputs!.Select(Hex));
    }

    // TxBuilder's collateral pool and each AddCollateral form of TransactionBuilder take a collateral input given twice once, and its coin counts once.
    [Fact]
    public async Task ACollateralInputGivenTwiceIsWrittenAndCountedOnce()
    {
        ResolvedInput locked = InlineLocked(0x31), collateral = Owned(0x61, 5_000_000);

        PostMaryTransaction tx = await BuildAsync(new TxBuilder(Provider(locked)).AddInput(locked, PlutusInt.Create(42)).ProvideScript(Lock).ProvideCollateral([collateral, collateral]));

        Assert.Equal([Hex(collateral.Outref)], tx.Body.Collateral!.Value.Select(Hex));
        Assert.Equal(collateral.Output.Amount.Lovelace, tx.Body.TotalCollateral!.Value + tx.Body.CollateralReturn!.Value.Amount.Lovelace);
        Assert.Equal(FeeEngine.MinFee(BuilderFeeTests.Sign(tx), Pp), tx.Body.Fee);

        ProtocolParams pp = Pp;
        ResolvedInput spend = Owned(0x62, 5_000_000), pledged = Owned(0x63, 2_000_000);
        TransactionBuilder low = TransactionBuilder.Create(pp).AddInput(spend.Outref).AddOutput(new OutputBuilder(OwnAddress, Lovelace.Create(2_000_000))).SetFee(200_000)
            .AddCollateral(pledged.Outref).AddCollateral(pledged.Outref.TransactionId, pledged.Outref.Index)
            .AddCollateral($"{pledged.Outref.TransactionId}#{pledged.Outref.Index}").SetTotalCollateral(300_000)
            .SetCollateralReturn(PostAlonzoTransactionOutput.Create(AddressBytes.Create(OwnAddress), Lovelace.Create(1_700_000)));
        _ = low.CalculateFee([], resolvedInputs: [spend], availableInputs: [pledged]);
        ulong required = FeeEngine.RequiredCollateral(low.Fee, pp.CollateralPercentage!.Value);
        Assert.Equal([Hex(pledged.Outref)], low.Collateral!.Select(Hex));
        Assert.Equal(required, low.TotalCollateral);
        Assert.Equal(pledged.Output.Amount.Lovelace - required, low.CollateralReturn!.Value.Amount.Lovelace);
    }

    // The same key and signature given twice is one key witness; another signature is another witness.
    [Fact]
    public void AKeyWitnessGivenTwiceIsWrittenOnce()
    {
        byte[] key = new byte[32], signature = new byte[64], otherSignature = [.. new byte[63], 1];
        VKeyWitness first = VKeyWitness.Create(key, signature), other = VKeyWitness.Create(key, otherSignature);

        PostAlonzoTransactionWitnessSet witnesses = new TransactionBuilder().AddVKeyWitness(first).AddVKeyWitness(other).AddVKeyWitness(VKeyWitness.Create(new byte[32], new byte[64]))
            .BuildWitnessSet();

        Assert.Equal([Hex(first), Hex(other)], witnesses.VKeyWitnesses!.Value.Select(Hex));
    }

    // A bootstrap witness written as the same bytes given twice is one witness; another key is another witness.
    [Fact]
    public void ABootstrapWitnessGivenTwiceIsWrittenOnce()
    {
        byte[] key = new byte[32], otherKey = [.. new byte[31], 1], signature = new byte[64], chainCode = new byte[32];
        BootstrapWitness first = BootstrapWitness.Create(key, signature, chainCode, (byte[])[0xa0]), other = BootstrapWitness.Create(otherKey, signature, chainCode, (byte[])[0xa0]);

        PostAlonzoTransactionWitnessSet witnesses = new TransactionBuilder().AddBootstrapWitness(first).AddBootstrapWitness(other)
            .AddBootstrapWitness(BootstrapWitness.Create(new byte[32], new byte[64], new byte[32], (byte[])[0xa0])).BuildWitnessSet();

        Assert.Equal([Hex(first), Hex(other)], witnesses.BootstrapWitnesses!.Value.Select(Hex));
    }

    private ProtocolParams Pp => fixture.Pp(fixture.Row("F09"));

    private static string Own => WalletAddress.FromBytes(OwnAddress).ToBech32();

    private CliSnapshotProvider Provider(params ResolvedInput[] utxos) => new(Pp, [Funds, .. utxos]);

    private static async Task<PostMaryTransaction> BuildAsync(TxBuilder builder) =>
        Assert.IsType<PostMaryTransaction>((await builder.From(Own).UseEvaluator(NoUnits).CompleteAsync(TestContext.Current.CancellationToken)).Value);

    private static PostAlonzoTransactionWitnessSet Witnesses(PostMaryTransaction tx) => Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);

    private static ResolvedInput Owned(byte id, ulong lovelace) => new(TransactionInput.Create(new TxId([id, .. new byte[31]]), 0),
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(OwnAddress), Lovelace.Create(lovelace)));

    private static ResolvedInput InlineLocked(byte id) => new(TransactionInput.Create(new TxId([id, .. new byte[31]]), 0),
        new OutputBuilder([0x70, .. Lock.Hash().AsSpan()], Lovelace.Create(10_000_000)).WithInlineDatum(PlutusInt.Create(1)).Build());

    private static ResolvedInput HashLocked(byte id, PlutusData datum) => new(TransactionInput.Create(new TxId([id, .. new byte[31]]), 0),
        new OutputBuilder([0x70, .. Lock.Hash().AsSpan()], Lovelace.Create(10_000_000)).WithDatumHash(new DatumHash(HashUtil.Blake2b256(CborSerializer.Serialize(datum)))).Build());

    private static string Hex<T>(T value) where T : ICborType => Convert.ToHexStringLower(CborSerializer.Serialize(value));

    private static string Code(ReadOnlyMemory<byte> bytes) => Convert.ToHexStringLower(bytes.Span);
}
