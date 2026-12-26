using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Xunit;
using Script = Chrysalis.Codec.Types.Cardano.Core.Scripts.Script;

namespace Chrysalis.Tx.Test.Fees;

// The ledger's rules that need no chain state (cardano-ledger 95b369053f, cited at each rule below), the native reference scripts, and the evaluator's protocol version.
// The expectation of every row is the ledger's, written here; no row asks the code under test what the rule says.
public sealed partial class BuilderFeeTests
{
    // The ledger's encoding of Policies(30) with a coin of 20,000,000 (Mary/Value.hs:354-362, cardano-ledger 95b369053f): [coin, {policy: {name: quantity}}] with shortest integers.
    // 1 (array head) + 5 (the coin) + 2 (a map of 30, opened and closed) + 30 policies of 34 (2 + 28 for the policy, 1 for its map head, 2 for the name, 1 for the quantity).
    private const ulong CanonicalValue = 1 + 5 + 2 + (30 * 34);
    private const ulong ValueCoin = 20_000_000;

    // ── Helpers ──

    private ProtocolParams Parameters(ulong? major) => Versioned(fixture.Pp(fixture.Row("F09")), major);

    private static ProtocolParams Versioned(ProtocolParams pp, ulong? major) => pp with
    {
        ProtocolVersion = major is { } version ? ProtocolVersion.Create(version, 0) : null
    };

    private static string OutrefText(TransactionInput input) => $"{input.TransactionId}#{input.Index}";

    private static async Task Refused(Func<Task> build, params string[] parts)
    {
        InvalidOperationException error = await Assert.ThrowsAnyAsync<InvalidOperationException>(build);
        Assert.Equal("TransactionRuleException", error.GetType().Name);
        foreach (string part in parts)
        {
            Assert.Contains(part, error.Message, StringComparison.Ordinal);
        }
    }

    // Answers every redeemer it is given with that redeemer's own tag and index (`Result` answers (0, 0) only).
    private static Task<IReadOnlyList<EvaluationResult>> Answers(Transaction tx, ExUnits units) => Task.FromResult<IReadOnlyList<EvaluationResult>>(
        [.. ScriptContextBuilder.ExtractRedeemers(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers)
            .Select(redeemer => new EvaluationResult(redeemer.Tag, redeemer.Index, new(units.Mem, units.Steps)))]);

    // A builder whose one input is also a reference input, and the out ref that both lists hold. `LanguageSpend` puts its first spend at Utxo(0x30, …).
    private (TxBuilder Builder, TransactionInput Shared) Overlap(ProtocolParams pp, string shape)
    {
        (_, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        ResolvedInput funds = Utxo(1, 30_000_000), first = Utxo(0x30, 5_000_000);
        // The V3 script sits on a reference input and the spent script UTxO is referenced too (`ScriptSpend` also provides the script, but a reference input is looked at first).
        ResolvedInput carrier = new(Utxo(0x44, 0).Outref, new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(2_000_000)).WithScriptRef(script).Build());
        // The V4 script's own UTxO holds the script, and its units are given: the built-in evaluator runs no V4 script.
        ResolvedInput v4 = new(input.Outref, new OutputBuilder([0x70, .. V4.Hash().AsSpan()], input.Output.Amount).WithInlineDatum(PlutusInt.Create(42)).WithScriptRef(V4).Build());
        return shape switch
        {
            "key" => (Transfer(pp, funds, 2_000_000).AddReferenceInput(funds), funds.Outref),
            "v2" => (LanguageSpend(pp, [2]).AddReferenceInput(first), first.Outref),
            "v3" => (LanguageSpend(pp, [3]).AddReferenceInput(first), first.Outref),
            "unused-v3" => (LanguageSpend(pp, [2], first: CliProgram(3)).AddReferenceInput(first), first.Outref),
            "v3-ref" => (ScriptSpend(pp, input, collateral, script, (_, _, _) => Result(units.Mem, units.Steps)).AddReferenceInput(carrier).AddReferenceInput(input), input.Outref),
            "v3-mint" => (Transfer(pp, funds, 2_000_000).AddReferenceInput(funds).ProvideCollateral([collateral])
                .AddMint(PolicyId.Parse(CliProgram(3).HashHex()), new() { ["00"] = 1 }, CliProgram(3), PlutusInt.Create(0)).UseEvaluator((tx, _, _) => Answers(tx, units)), funds.Outref),
            "v4" => (ScriptSpend(pp with { CostModelsForScriptLanguage = V4Costs }, v4, collateral, V4, (_, _, _) => Result(units.Mem, units.Steps)).AddReferenceInput(v4), v4.Outref),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
    }

    // A native-script mint of one token whose name is the given hex, paid out as change.
    private (TxBuilder Builder, string Policy) NativeMint(string nameHex)
    {
        NativeScript script = ScriptPubKey.Create(new KeyHash(Key(0x22)));
        string policy = script.HashHex();
        return (Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000).AddMint(PolicyId.Parse(policy), new() { [nameHex] = 1 }, script), policy);
    }

    // A metadatum whose one text or bytes is the given number of bytes long: a text of two-byte characters (after one ASCII letter when the number is odd),
    // so that a count of characters falls short of it; bytes; or that text in a list, the value of a map's one key.
    private static TransactionMetadatum Metadatum(string shape, int size)
    {
        TransactionMetadatum text = MetadatumText.Create(new string('a', size % 2) + new string('\u00e9', size / 2));
        return shape switch
        {
            "text" => text,
            "bytes" => MetadatumBytes.Create(new byte[size]),
            "map" => MetadatumMap.Create([new(MetadatumText.Create("msg"), MetadatumList.Create([text]))]),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
    }

    // The input holds Policies(30); the payment is Policies(30) with a coin of 20,000,000 unless another value is given.
    private static TxBuilder ValueTransfer(ProtocolParams pp, OutputValue? paid = null)
    {
        ResolvedInput holder = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, Policies(30).WithLovelace(40_000_000)));
        return new TxBuilder(new CliSnapshotProvider(pp, [holder])).AddInput(holder).SetChangeAddress(Recipient)
            .PayAssets(Recipient, paid ?? Policies(30).WithLovelace(ValueCoin));
    }

    // The signed transaction as the ledger measures it: [body, witnesses, auxiliary data], that is the whole less the one is_valid byte.
    private async Task<(PostMaryTransaction Tx, ulong Size)> Measured()
    {
        PostMaryTransaction tx = Modern(await Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000).CompleteAsync(TestContext.Current.CancellationToken));
        return (tx, (ulong)CborSerializer.Serialize(Sign(tx)).Length - 1);
    }

    private static ProposalProcedure Proposal(GovAction action) => ProposalProcedure.Create(0, new RewardAccount((byte[])[0xe0, .. new byte[28]]),
        action, Anchor.Create("https://example.invalid", new Hash32(new byte[32])));

    // A spend of F09's V3 script UTxO with no evaluator (the built-in one runs) and no collateral.
    private TxBuilder V3Spend(ProtocolParams pp, params ResolvedInput[] wallet)
    {
        (_, ResolvedInput input, _, PlutusV3Script script, _) = ScriptVector();
        return new TxBuilder(new CliSnapshotProvider(pp, [input, .. wallet])).AddInput(input, PlutusInt.Create(42)).PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient).ProvideScript(script);
    }

    // Spends of F09's V3 script UTxO and of a copy of it at another out ref, with a maximum `under` memory units short of the two runs together: each run is within it.
    private TxBuilder TwoSpends(ulong under)
    {
        (_, ResolvedInput input, ResolvedInput collateral, _, ExUnits units) = ScriptVector();
        ResolvedInput copy = new(Utxo(0x31, 0).Outref, input.Output);
        ProtocolParams pp = Parameters(11) with { MaxTxExUnits = ExUnits.Create((2 * units.Mem) - under, 2 * units.Steps) };
        return V3Spend(pp, collateral, copy).AddInput(copy, PlutusInt.Create(42)).ProvideCollateral([collateral]);
    }

    // A UTxO at a native script's address, and a reference input carrying the script. The script needs two keys.
    private static (NativeScript Script, ResolvedInput Spend, ResolvedInput Carrier) NativeScriptInput(byte id)
    {
        NativeScript script = ScriptAll.Create(CborList.Create<NativeScript>(
            [ScriptPubKey.Create(new KeyHash(Key(0x11))), ScriptPubKey.Create(new KeyHash(Key(0x22)))]));
        ResolvedInput spend = new(Utxo(id, 0).Outref, new OutputBuilder([0x70, .. script.Hash().AsSpan()], Lovelace.Create(30_000_000)).Build());
        return (script, spend, NativeReference(Utxo(2, 5_000_000), script));
    }

    // ── Controls: green on the base, and they stay green ──

    [Theory]
    [InlineData(10UL)]
    [InlineData(11UL)]
    public async Task ADisjointReferenceInputBuilds(ulong major)
    {
        (_, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        ResolvedInput other = Utxo(0x50, 5_000_000);
        PostMaryTransaction tx = Modern(await ScriptSpend(Parameters(major), input, collateral, script, (_, _, _) => Result(units.Mem, units.Steps)).AddReferenceInput(other).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(tx.Body.Inputs, spent => SameOutref(spent, input.Outref));
        Assert.True(SameOutref(other.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).ReferenceInputs!.Value)));
    }

    // Without a Plutus V3 script that runs, an overlap is allowed from protocol version 11 (and when the parameters name none, which counts as 11); Babbage/Rules/Utxo.hs:214-229 and Conway/TxInfo.hs:502-512, cardano-ledger 95b369053f.
    [Theory]
    [InlineData(11UL, "key")]
    [InlineData(11UL, "v2")]
    [InlineData(11UL, "unused-v3")]
    [InlineData(null, "v2")]
    public async Task AnOverlapWithoutPlutusV3Builds(ulong? major, string shape)
    {
        (TxBuilder builder, TransactionInput overlap) = Overlap(Parameters(major), shape);
        PostMaryTransaction tx = Modern(await builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(tx.Body.Inputs, spent => SameOutref(spent, overlap));
        Assert.True(SameOutref(overlap, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).ReferenceInputs!.Value)));
    }

    // The same filter through Finalize (the template's path): a V2 spend that is also a reference input, and a reference input with a V3 script nothing runs.
    [Fact]
    public async Task FinalizeIgnoresAV3ReferenceScriptThatIsNotRun()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        PlutusV2Script v2 = PlutusV2Script.Create(script.ScriptBytes);
        ResolvedInput locked = new(input.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes((byte[])[input.Output.Address.Span[0], .. ((Script)v2).Hash().AsSpan()]),
            input.Output.Amount, InlineDatumOption.From(PlutusInt.Create(42))));
        ResolvedInput carrier = new(Utxo(0x44, 0).Outref, new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(2_000_000)).WithScriptRef(script).Build());
        TransactionBuilder builder = TransactionBuilder.Create(pp).AddInput(new InputBuilder(locked.Outref, locked.Output).PlutusScriptInlineDatum(v2, PlutusInt.Create(42)))
            .AddReferenceInput(locked.Outref).AddReferenceInput(carrier.Outref).AddOutput(new OutputBuilder(Recipient, Lovelace.Create(2_000_000)));
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [locked, collateral, carrier])).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps))
            .Finalize(builder, Recipient, [locked], [locked, collateral, carrier], [collateral], [], cancellationToken: TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Finalize asked for a rebuild."));
        Assert.True(SameOutref(locked.Outref, Assert.Single(tx.Body.Inputs)));
        Assert.True(SameOutref(locked.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).ReferenceInputs!.Value, reference => SameOutref(reference, locked.Outref))));
    }

    // Collateral is checked only when the transaction has redeemers (Babbage/Rules/Utxo.hs:209-211, :231-253; cardano-ledger 95b369053f), so a transaction whose only script is a native reference script needs no collateral, and the builder asks for none.
    [Fact]
    public async Task ANativeReferenceScriptAloneNeedsNoCollateral()
    {
        ProtocolParams pp = Parameters(11);
        (_, ResolvedInput spend, ResolvedInput carrier) = NativeScriptInput(0x40);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [spend, carrier])).AddInput(spend).AddReferenceInput(carrier)
            .PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken));
        AssertNoCollateralNoScriptData(tx);
        ulong referenceSize = FeeEngine.ReferenceScriptSize([spend.Outref], [carrier.Outref], [spend, carrier]);
        Assert.Equal(FeeEngine.MinFee(Sign(tx, 2), pp, referenceScriptSize: referenceSize), tx.Body.Fee);
    }

    [Fact]
    public async Task ANativeReferenceScriptWithCollateralSuppliedStillBuilds()
    {
        ProtocolParams pp = Parameters(11);
        (_, ResolvedInput spend, ResolvedInput carrier) = NativeScriptInput(0x40);
        ResolvedInput collateral = Utxo(3, 10_000_000);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [spend, carrier, collateral])).AddInput(spend).AddReferenceInput(carrier)
            .PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient).ProvideCollateral([collateral]).CompleteAsync(TestContext.Current.CancellationToken));
        AssertNoCollateralNoScriptData(tx);
    }

    [Fact]
    public void TheLowLevelBuilderKeepsSuppliedCollateral()
    {
        ProtocolParams pp = Parameters(11);
        (_, ResolvedInput spend, ResolvedInput carrier) = NativeScriptInput(0x40);
        ResolvedInput collateral = Utxo(3, 10_000_000);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddReferenceInput(carrier.Outref).AddCollateral(collateral.Outref);
        _ = b.CalculateFee([], resolvedInputs: [spend, carrier, collateral]);
        PostMaryTransaction tx = Modern(b.Build());
        Assert.True(SameOutref(collateral.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
    }

    // A Plutus script beside the native one still needs collateral. The native input sorts after F09's (Utxo(0x40, …) after 33…#0), so the V3 redeemer stays (0, 0), the pointer `Result` answers.
    [Fact]
    public async Task ANativeReferenceBesideAPlutusScriptKeepsCollateral()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, _, ExUnits units) = ScriptVector();
        (_, ResolvedInput native, ResolvedInput carrier) = NativeScriptInput(0x40);
        int calls = 0;
        PostMaryTransaction tx = Modern(await V3Spend(pp, collateral, native, carrier).ProvideCollateral([collateral]).AddInput(native).AddReferenceInput(carrier)
            .UseEvaluator((_, _, _) => { calls++; return Result(units.Mem, units.Steps); }).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.True(SameOutref(collateral.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        _ = Assert.Single(Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value).Value);
        Assert.Equal(2, calls);
        Assert.Equal(2, tx.Body.Inputs.Count(spent => SameOutref(spent, input.Outref) || SameOutref(spent, native.Outref)));
        TxBuilder bare = V3Spend(pp, native, carrier).AddInput(native).AddReferenceInput(carrier).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => bare.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Insufficient collateral funds.", error.Message);
    }

    private static void AssertNoCollateralNoScriptData(PostMaryTransaction tx)
    {
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(tx.Body.Value);
        Assert.Null(body.Collateral);
        Assert.Null(body.CollateralReturn);
        Assert.Null(body.TotalCollateral);
        Assert.Null(tx.Body.ScriptDataHash);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        Assert.Null(witnesses.Redeemers);
        Assert.Null(witnesses.NativeScripts);
    }

    // ── Each script where the ledger looks for it (cardano-ledger 95b369053f: Babbage/Rules/Utxow.hs babbageMissingScripts, Babbage/UTxO.hs getBabbageScriptsProvided, Alonzo/Rules/Utxow.hs checkScriptIntegrityHash) ──

    // A native script given to ProvideScript goes to the witness set, also when coin selection spends its UTxO, and both its keys are priced and named as missing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AProvidedNativeScriptIsWrittenAndItsKeysPriced(bool selected)
    {
        ProtocolParams pp = Parameters(11);
        (NativeScript script, ResolvedInput spend, _) = NativeScriptInput(0x40);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [spend])).ProvideScript(MultiSigScript.Create(script)).PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient);
        Transaction built = await (selected ? builder.AddUnspentOutputs([spend]) : builder.AddInput(spend)).CompleteAsync(TestContext.Current.CancellationToken);
        PostMaryTransaction tx = Modern(built);
        Assert.Equal(script.Hash(), Assert.Single(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).NativeScripts!.Value).Hash());
        Assert.Equal(FeeEngine.MinFee(Sign(tx, 2), pp), tx.Body.Fee);
        IReadOnlyList<KeyHash> missing = built.MissingSigners([spend]);
        Assert.Equal(2, missing.Count);
        Assert.Contains(new KeyHash(Key(0x11)), missing);
        Assert.Contains(new KeyHash(Key(0x22)), missing);
    }

    // A withdrawal of a native credential takes the script given to ProvideScript; its two keys are priced beside the payment key.
    [Fact]
    public async Task AProvidedNativeScriptWitnessesAWithdrawal()
    {
        ProtocolParams pp = Parameters(11);
        (NativeScript script, _, _) = NativeScriptInput(0x40);
        PostMaryTransaction tx = Modern(await Transfer(pp, Utxo(1, 30_000_000), 2_000_000).AddWithdrawal($"f0{script.HashHex()}", 1_000_000).ProvideScript(MultiSigScript.Create(script))
            .CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(script.Hash(), Assert.Single(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).NativeScripts!.Value).Hash());
        Assert.Equal(FeeEngine.MinFee(Sign(tx, 3), pp), tx.Body.Fee);
        AssertConservation(tx, 31_000_000);
    }

    // A Plutus script given to ProvideScript for a mint named by its hash, with no input holding it, goes to the witness set.
    [Fact]
    public async Task AProvidedPlutusScriptOfAMintByHashIsWritten()
    {
        (ProtocolParams pp, _, _, _, ExUnits units) = ScriptVector();
        Script script = CliProgram(3);
        PostMaryTransaction tx = Modern(await Transfer(pp, Utxo(1, 30_000_000), 2_000_000).AddMint(PolicyId.Parse(script.HashHex()), new() { ["00"] = 1 }, script.Hash(), PlutusInt.Create(0))
            .ProvideScript(script).ProvideCollateral([Utxo(3, 10_000_000)]).UseEvaluator((candidate, _, _) => Answers(candidate, units)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(script.Bytes().ToArray(), Assert.Single(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).PlutusV3Scripts!.Value).ToArray());
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // A policy that lies on a spent key-locked UTxO, minted by its hash: no copy in the witness set, and the hash covers its view.
    [Fact]
    public async Task AMintWhosePolicyLiesOnASpentInputIsHashed()
    {
        (ProtocolParams pp, _, _, _, ExUnits units) = ScriptVector();
        Script script = CliProgram(3);
        ResolvedInput holder = Carrier(script);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [holder, Utxo(3, 10_000_000)])).AddInput(holder)
            .AddMint(PolicyId.Parse(script.HashHex()), new() { ["00"] = 1 }, script.Hash(), PlutusInt.Create(0)).PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient)
            .ProvideCollateral([Utxo(3, 10_000_000)]).UseEvaluator((candidate, _, _) => Answers(candidate, units)).CompleteAsync(TestContext.Current.CancellationToken));
        AssertHeldScript(tx, pp, [holder.Outref], [], [holder]);
    }

    // A spend whose validator lies on another spent key-locked UTxO, where the ledger finds it (cardano-ledger 95b369053f: Babbage/UTxO.hs getBabbageScriptsProvided
    // reads the spent and reference inputs): no copy in the witness set, and the hash covers its view.
    [Fact]
    public async Task ASpendWhoseValidatorLiesOnAnotherSpentInputIsHashed()
    {
        (ProtocolParams pp, ResolvedInput input, _, _, ExUnits units) = ScriptVector();
        ResolvedInput holder = Carrier(CliProgram(3));
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input, holder, Utxo(3, 10_000_000)])).AddInput(holder).AddInput(input, PlutusInt.Create(42))
            .PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient).ProvideCollateral([Utxo(3, 10_000_000)]).UseEvaluator((candidate, _, _) => Answers(candidate, units))
            .CompleteAsync(TestContext.Current.CancellationToken));
        AssertHeldScript(tx, pp, [input.Outref, holder.Outref], [], [input, holder]);
    }

    // A draft spends by a reference script and the builder, not the draft, names the reference input that holds it.
    [Fact]
    public async Task ADraftsReferenceSpendOnTheBuildersReferenceInputIsHashed()
    {
        (ProtocolParams pp, ResolvedInput input, _, _, ExUnits units) = ScriptVector();
        Script script = CliProgram(3);
        ResolvedInput carrier = Carrier(script);
        TransactionBuilder draft = new TransactionBuilder().AddInput(new InputBuilder(input.Outref, input.Output).PlutusScriptRef(script.Hash(), PlutusInt.Create(42)));
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input, carrier, Utxo(3, 10_000_000)])).AddReferenceInput(carrier).PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient).ProvideCollateral([Utxo(3, 10_000_000)]).UseEvaluator((candidate, _, _) => Answers(candidate, units))
            .CompleteAsync(draft, TestContext.Current.CancellationToken));
        AssertHeldScript(tx, pp, [input.Outref], [carrier.Outref], [input, carrier]);
    }

    // One validator spends by a reference script and publishes a certificate: neither use writes it to the witness set (ExtraneousScriptWitnessesUTXOW).
    [Fact]
    public async Task AValidatorOnAReferenceInputIsNotWrittenForItsCertificate()
    {
        (ProtocolParams pp, ResolvedInput input, _, _, ExUnits units) = ScriptVector();
        Script script = CliProgram(3);
        ResolvedInput carrier = Carrier(script);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input, carrier, Utxo(3, 10_000_000)])).AddReferenceInput(carrier).AddInput(input, PlutusInt.Create(42))
            .AddDelegation(Credential.Create(1, new Hash28(script.Hash().AsSpan())), new PoolId(Key(0x99)), script, PlutusInt.Create(0)).PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient).ProvideCollateral([Utxo(3, 10_000_000)]).UseEvaluator((candidate, _, _) => Answers(candidate, units)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, ScriptContextBuilder.ExtractRedeemers(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers).Count);
        AssertHeldScript(tx, pp, [input.Outref], [carrier.Outref], [input, carrier]);
    }

    // A script given to ProvideScript leaves the witness set once coin selection spends a UTxO that carries it.
    [Fact]
    public async Task AProvidedScriptLeavesTheWitnessSetWhenCoinSelectionSpendsItsCarrier()
    {
        (ProtocolParams pp, ResolvedInput input, _, _, ExUnits units) = ScriptVector();
        Script script = CliProgram(3);
        ResolvedInput carrier = Carrier(script);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input, carrier, Utxo(3, 10_000_000)])).AddInput(input, PlutusInt.Create(42)).ProvideScript(script)
            .AddUnspentOutputs([carrier]).PayLovelace(Recipient, input.Output.Amount.Lovelace + 5_000_000).SetChangeAddress(Recipient).ProvideCollateral([Utxo(3, 10_000_000)])
            .UseEvaluator((candidate, _, _) => Answers(candidate, units)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(tx.Body.Inputs, spent => SameOutref(spent, carrier.Outref));
        AssertHeldScript(tx, pp, [input.Outref, carrier.Outref], [], [input, carrier]);
    }

    // Coin selection spends a UTxO that carries a script last: a payment that another UTxO covers leaves the deployed script where it lies.
    [Fact]
    public async Task CoinSelectionSpendsAScriptCarrierLast()
    {
        ResolvedInput carrier = Carrier(CliProgram(3)), funds = Utxo(1, 30_000_000);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(Parameters(11), [carrier, funds])).AddUnspentOutputs([carrier, funds]).PayLovelace(Recipient, 10_000_000)
            .SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.True(SameOutref(funds.Outref, Assert.Single(tx.Body.Inputs)));
    }

    // TxBuilder has no road to the redeemer of a vote or a proposal, which the ledger asks of a Plutus script (Alonzo/Rules/Utxow.hs MissingRedeemers): such a script is refused by its hash,
    // given to the builder for a script DRep's or committee member's vote, on a reference input for a proposal's policy, or for a DRep's vote on the UTxO that coin selection spends (30 ADA do not pay 32).
    [Theory]
    [InlineData("vote")]
    [InlineData("committee")]
    [InlineData("proposal")]
    [InlineData("selected")]
    public async Task AVoteOrProposalThatNeedsAPlutusScriptIsRefused(string guarded)
    {
        Script script = CliProgram(3);
        VotingProcedures votes = new(new Dictionary<Voter, GovActionIdVotingProcedure>
        {
            [Voter.Create(guarded == "committee" ? 1 : 3, new Hash28(script.Hash().AsSpan()))] = new(new Dictionary<GovActionId, VotingProcedure> { [GovActionId.Create(new TxId(new byte[32]), 0)] = VotingProcedure.Create(1, null) })
        });
        TxBuilder builder = Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000);
        _ = guarded switch
        {
            "proposal" => builder.AddReferenceInput(Carrier(script)).AddProposal(Proposal(TreasuryWithdrawalsAction.Create([], script.Hash()))),
            "selected" => builder.AddUnspentOutputs([Carrier(script)]).PayLovelace(Recipient, 30_000_000).SetVotingProcedures(votes),
            _ => builder.ProvideScript(script).SetVotingProcedures(votes)
        };
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(script.HashHex(), error.Message, StringComparison.Ordinal);
    }

    // A key-locked UTxO of 50 ADA that carries the script.
    private static ResolvedInput Carrier(Script script) =>
        new(Utxo(0x44, 0).Outref, new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(50_000_000)).WithScriptRef(script).Build());

    // The V3 script is not in the witness set, the script data hash covers its view, and the fee prices it where it lies.
    private static void AssertHeldScript(PostMaryTransaction tx, ProtocolParams pp, TransactionInput[] spent, TransactionInput[] references, ResolvedInput[] utxos)
    {
        Assert.Null(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).PlutusV3Scripts);
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp, referenceScriptSize: FeeEngine.ReferenceScriptSize(spent, references, utxos)), tx.Body.Fee);
    }

    // The limits are the ledger's (cardano-ledger 95b369053f: Mary/Value.hs:130-139, Alonzo/Rules/Utxo.hs:420-444, Shelley/Rules/Utxo.hs:567-584, Conway/PParams.hs:936-955, BaseTypes.hs:212): 32 bytes, at most the value and transaction sizes, nOpt from version 11, a minor that fits in 32 bits.
    [Fact]
    public async Task AnAssetNameOf32BytesBuilds()
    {
        (TxBuilder builder, _) = NativeMint(new string('a', 64));
        PostMaryTransaction tx = Modern(await builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(32, Assert.Single(Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Mint!.Value.Value).Value.Value).Key.Length);
    }

    [Fact]
    public async Task AValueAtTheLimitBuilds()
    {
        OutputValue value = Policies(30).WithLovelace(ValueCoin);
        Assert.Equal((int)CanonicalValue, CborSerializer.Serialize(value).Length);
        PostMaryTransaction tx = Modern(await ValueTransfer(Parameters(11) with { MaxValueSize = CanonicalValue }).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(value.ToAssetList().Order(), tx.Body.Outputs.First().Amount.ToAssetList().Order());
    }

    // 40 ADA with the tokens of Policies(30), 5 ADA of it paid: all 30 tokens are change.
    private static ResolvedInput HolderOf30(ulong coin) => new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, Policies(30).WithLovelace(coin)));

    private async Task<PostMaryTransaction> ChangeOf30(ulong? maximum, ulong coin = 40_000_000, ulong paid = 5_000_000, params ResolvedInput[] wallet) =>
        Modern(await new TxBuilder(new CliSnapshotProvider(Parameters(11) with { MaxValueSize = maximum }, [HolderOf30(coin), .. wallet])).AddInput(HolderOf30(coin)).From(Recipient)
            .PayLovelace(Recipient, paid).CompleteAsync(TestContext.Current.CancellationToken));

    // The limit holds for each output (OutputTooBigUTxO, cardano-ledger 95b369053f, Alonzo/Rules/Utxo.hs:425-444). A change at the limit is the output it is without one.
    // The second coin leaves 2^32 + 100,000 before the fee, a coin of nine bytes, and less than 2^32 after it, one of five: that change fits too.
    [Theory]
    [InlineData(40_000_000UL)]
    [InlineData(4_300_067_296UL)]
    public async Task AChangeAtTheValueLimitIsNotSplit(ulong coin)
    {
        PostMaryTransaction tx = await ChangeOf30(CanonicalValue, coin);
        Assert.Equal(2, tx.Body.Outputs.Count());
        Assert.Equal(Hex(await ChangeOf30(null, coin)), Hex(tx));
    }

    // The ledger opens and closes a map of more than 23 entries with a byte each (cardano-ledger 95b369053f, Encoder.hs:433-443). One policy with 261 names of 17 bytes, 260 of quantity 1 and one of 256:
    // 1 (array head) + 5 (the coin) + 1 (map of one policy) + 30 (the policy) + 2 (the names' map) + 261 * 18 (the names) + 260 + 3 (the quantities) = 5,000 bytes. At that limit the change is one output, a byte under it two.
    [Theory]
    [InlineData(5_000UL, 2)]
    [InlineData(4_999UL, 3)]
    public async Task AChangeOf261NamesIsMeasuredAsTheLedgerWritesIt(ulong maximum, int outputs)
    {
        Dictionary<ReadOnlyMemory<byte>, ulong> names = Enumerable.Range(0, 261).ToDictionary(name => (ReadOnlyMemory<byte>)(byte[])[.. new byte[15], (byte)(name >> 8), (byte)name], name => name == 0 ? 256UL : 1UL);
        ResolvedInput holder = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, OutputValue.FromPolicyMap(40_000_000, new() { [new PolicyId(Key(1))] = names })));
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(Parameters(11) with { MaxValueSize = maximum }, [holder])).AddInput(holder).SetChangeAddress(Recipient)
            .PayLovelace(Recipient, 5_000_000).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(outputs, tx.Body.Outputs.Count());
    }

    // One byte less and the tokens go by halves: each value is, as CanonicalValue counts it, 1 (array head) + 5 (the coin) + 1 (head of a map of 15) + 15 policies of 34, 517 bytes. The first half stands before the change in an
    // output of 1 + 2 + 29 (the address) + 517 = 549 bytes and holds the least coin the ledger takes for it: 160 bytes more, times the cost of a byte (cardano-ledger 95b369053f, Babbage/TxOut.hs:678-701).
    [Fact]
    public async Task AChangeOverTheValueLimitIsSplit()
    {
        PostMaryTransaction tx = await ChangeOf30(CanonicalValue - 1);
        TransactionOutput[] change = [.. tx.Body.Outputs.Skip(1)];
        Assert.Equal(2, change.Length);
        Assert.All(change, output => Assert.Equal(517, CborSerializer.Serialize(output.Amount).Length));
        Assert.Equal((160 + 549) * Parameters(11).AdaPerUTxOByte, change[0].Amount.Lovelace);
        Assert.Equal(Policies(30).ToAssetList().Order(), change.SelectMany(output => output.Amount.ToAssetList()).Order());
        AssertConservation(tx, 40_000_000);
    }

    // Of 10,000 ADA, 9,995 are left over, a coin of nine bytes even after the fee: as the ledger writes it, the change of the 30 tokens is 1 (array head) + 9 (the coin) + 2 (a map of 30, opened and closed)
    // + 30 policies of 34, 1,032 bytes, over a limit four bytes or one byte under that. Its first half goes out as above, 517 bytes, and the change keeps the coin of nine bytes: 1 + 9 + 1 + 15 policies of 34, 521 bytes.
    [Theory]
    [InlineData(CanonicalValue)]
    [InlineData(CanonicalValue + 3)]
    public async Task AChangeWhoseCoinKeepsNineBytesIsSplit(ulong maximum)
    {
        PostMaryTransaction tx = await ChangeOf30(maximum, 10_000_000_000);
        TransactionOutput[] change = [.. tx.Body.Outputs.Skip(1)];
        Assert.Equal(2, change.Length);
        Assert.Equal(517, CborSerializer.Serialize(change[0].Amount).Length);
        Assert.Equal(521, CborSerializer.Serialize(change[1].Amount).Length);
        Assert.Equal(Policies(30).ToAssetList().Order(), change.SelectMany(output => output.Amount.ToAssetList()).Order());
        AssertConservation(tx, 10_000_000_000);
    }

    // 2.8 ADA is left over, less than the first half's least coin alone: the wallet's other output is spent too.
    [Fact]
    public async Task ASplitChangeSelectsTheCoinItsOutputsNeed()
    {
        PostMaryTransaction tx = await ChangeOf30(CanonicalValue - 1, 5_300_000, 2_500_000, Utxo(2, 10_000_000));
        Assert.Equal((2, 3), (tx.Body.Inputs.Count(), tx.Body.Outputs.Count()));
        AssertConservation(tx, 15_300_000);
    }

    // Priced again after a call that throws and another payment, a split change is made anew: no output of the first one stays, and every token is written once.
    [Fact]
    public void PricingAgainReplacesASplitChangeWhole()
    {
        List<ResolvedInput> spent = [HolderOf30(40_000_000)];
        TransactionBuilder builder = Low(Parameters(11) with { MaxValueSize = CanonicalValue - 1 }, spent[0], 5_000_000)
            .CalculateFee([], changeAddress: Recipient, resolvedInputs: spent);
        _ = Assert.Throws<InvalidOperationException>(() => builder.CalculateFee([], defaultFee: 1, changeAddress: Recipient, resolvedInputs: spent));
        _ = builder.AddOutput(new OutputBuilder(Recipient, Lovelace.Create(2_000_000))).CalculateFee([], changeAddress: Recipient, resolvedInputs: spent);
        Assert.Equal(4, builder.Outputs.Count);
        Assert.Equal(3, builder.ChangeOutputIndex);
        Assert.Equal(Policies(30).ToAssetList().Order(), builder.Outputs.SelectMany(output => output.Amount.ToAssetList()).Order());
        AssertConservation(builder.Build(), 40_000_000);
    }

    // Set again from Outputs with a payment of a token its first output holds, a split change stays whole: pricing takes all of it out, pays the token from the inputs and writes every token once.
    // The 29 tokens left are one policy of 34 bytes fewer than Policies(30), 994 bytes as CanonicalValue counts them; at a limit a byte under that (OutputTooBigUTxO, cardano-ledger 95b369053f,
    // Alonzo/Rules/Utxo.hs:425-444) they are split again, and the mark is on the last part.
    [Fact]
    public void SettingOutputsAgainKeepsASplitChangeWhole()
    {
        List<ResolvedInput> spent = [HolderOf30(40_000_000)];
        TransactionBuilder builder = Low(Parameters(11) with { MaxValueSize = CanonicalValue - 34 - 1 }, spent[0], 5_000_000)
            .CalculateFee([], changeAddress: Recipient, resolvedInputs: spent);
        Assert.Contains(Policies(1).ToAssetList().Single(), builder.Outputs[1].Amount.ToAssetList());
        _ = builder.SetOutputs([.. builder.Outputs, new OutputBuilder(Recipient, Policies(1).WithLovelace(2_000_000)).Build()])
            .CalculateFee([], changeAddress: Recipient, resolvedInputs: spent);
        Assert.Equal(4, builder.Outputs.Count);
        Assert.Equal(3, builder.ChangeOutputIndex);
        Assert.Equal(Policies(30).ToAssetList().Order(), builder.Outputs.SelectMany(output => output.Amount.ToAssetList()).Order());
        AssertConservation(builder.Build(), 40_000_000);
    }

    // Set again with a payment in the place of the first part of a split change and the last part after it, the change is the last part alone: pricing takes out only that part,
    // pays the payment and splits the 30 tokens again, so the payment stays and every token is written once.
    [Fact]
    public void APaymentInThePlaceOfAPartOfASplitChangeStays()
    {
        List<ResolvedInput> spent = [HolderOf30(40_000_000)];
        TransactionBuilder builder = Low(Parameters(11) with { MaxValueSize = CanonicalValue - 1 }, spent[0], 5_000_000)
            .CalculateFee([], changeAddress: Recipient, resolvedInputs: spent);
        TransactionOutput payment = Paying(2_000_000);
        _ = builder.SetOutputs([builder.Outputs[0], payment, builder.Outputs[2]]).CalculateFee([], changeAddress: Recipient, resolvedInputs: spent);
        Assert.Equal(4, builder.Outputs.Count);
        Assert.Equal(Hex(payment), Hex(builder.Outputs[1]));
        Assert.Equal(3, builder.ChangeOutputIndex);
        Assert.Equal(Policies(30).ToAssetList().Order(), builder.Outputs.SelectMany(output => output.Amount.ToAssetList()).Order());
        AssertConservation(builder.Build(), 40_000_000);
    }

    // A pre-build hook prices the builder, which splits its change of the 30 tokens and the minted one, 31 policies of 34 bytes (1 + 5 + 2 + 31 * 34 = 1,062 bytes), into a first part of 16 (551 bytes)
    // and the change of 15 (517), then moves "tip" after both, to 2. Finalize takes out both and adds the template's own change, split again, after "tip": "tip" is at 0 in the transaction, where its redeemer points.
    [Fact]
    public async Task AnOutputIdAfterASplitChangeAHookMadePointsAtItsPlaceInTheTransaction()
    {
        ResolvedInput holder = HolderOf30(40_000_000);
        Transaction tx = await TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(Parameters(11) with { MaxValueSize = CanonicalValue - 1 }, [holder, Utxo(2, 10_000_000)]))
            .SetChangeAddress(Recipient)
            .AddInput((options, _) => options.Utxo = holder)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); options.AssociatedInputId = "fee"; options.Id = "tip"; })
            .AddMint((options, ignored) =>
            {
                options.Policy = new PolicyId(Key(41));
                options.Assets["00"] = 1;
                _ = options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("fee").OutputIndexes["tip"]));
            })
            .AddPreBuildHook((builder, _, _) =>
            {
                _ = builder.CalculateFee([], changeAddress: Recipient, resolvedInputs: [holder]);
                _ = builder.SetOutputs([.. builder.Outputs.Skip(1), builder.Outputs[0]]);
            })
            .Build(eval: false)(0, TestContext.Current.CancellationToken);
        Assert.Equal(3, tx.Body.Outputs.Count());
        Assert.Equal(2_000_000UL, tx.Body.Outputs.First().Amount.Lovelace);
        Assert.Equal(Hex(PlutusInt.Create(0)), Hex(Assert.Single(Assert.IsType<RedeemerMap>(tx.Witnesses.Redeemers?.Value).Value).Value.Data));
    }

    // The ledger measures its own encoding of a value, not the bytes the transaction carries: the same value read from indefinite-length maps is as large as the canonical one.
    [Fact]
    public async Task AValueReadFromIndefiniteMapsIsMeasuredAsTheLedgerWritesIt()
    {
        List<byte> bytes = [0x82, 0x1a, 0x01, 0x31, 0x2d, 0x00, 0xb8, 30];
        for (int policy = 1; policy <= 30; policy++)
        {
            bytes.AddRange([0x58, 0x1c, .. Key((byte)policy), 0xbf, 0x41, 0x00, 0x01, 0xff]);
        }
        Assert.True((ulong)bytes.Count > CanonicalValue);
        OutputValue value = CborSerializer.Deserialize<OutputValue>(bytes.ToArray());
        Assert.Equal(Policies(30).WithLovelace(ValueCoin).ToAssetList().Order(), value.ToAssetList().Order());
        PostMaryTransaction tx = Modern(await ValueTransfer(Parameters(11) with { MaxValueSize = CanonicalValue }, value).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(value.ToAssetList().Order(), tx.Body.Outputs.First().Amount.ToAssetList().Order());
    }

    [Fact]
    public async Task ATransactionAtTheSizeLimitBuilds()
    {
        (PostMaryTransaction tx, ulong size) = await Measured();
        PostMaryTransaction limited = Modern(await Transfer(Parameters(11) with { MaxTransactionSize = size }, Utxo(1, 30_000_000), 2_000_000).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Hex(tx), Hex(limited));
    }

    // Largest first takes token holders by their ADA: 60 holders of 3 ADA come before the one of 2 ADA that holds enough, and 61 inputs do not fit 2,000 bytes.
    // Two inputs do: one selection takes no more inputs than the size holds at 36 bytes each, then selects again by the token still short.
    [Fact]
    public async Task ATokenPaymentSelectsWithinTheTransactionSize()
    {
        string policy = new('5', 56);
        ResolvedInput large = Holder(0x80, 2_000_000, 1_000_000);
        List<ResolvedInput> wallet = [.. Enumerable.Range(1, 60).Select(id => Holder((byte)id, 3_000_000, 1)), large];
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(Parameters(11) with { MaxTransactionSize = 2_000 }, wallet)).AddUnspentOutputs(wallet)
            .PayAssets(Recipient, ((OutputValue)Lovelace.Create(2_000_000)).WithToken(policy, "00", 100)).SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, tx.Body.Inputs.Count());
        Assert.Contains(tx.Body.Inputs, spent => SameOutref(spent, large.Outref));

        ResolvedInput Holder(byte id, ulong coin, ulong tokens) =>
            new(Utxo(id, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, ((OutputValue)Lovelace.Create(coin)).WithToken(policy, "00", tokens)));
    }

    // 57 ADA from 60 UTxOs of 1 ADA: only more inputs than 2,000 bytes hold (55 at 36 bytes each) cover it. The pool is not short, so the size check refuses it, with the size.
    [Fact]
    public async Task APaymentThatOnlyMoreInputsThanFitCoverIsRefusedAsTooLarge()
    {
        List<ResolvedInput> wallet = [.. Enumerable.Range(1, 60).Select(id => Utxo((byte)id, 1_000_000))];
        await Refused(() => new TxBuilder(new CliSnapshotProvider(Parameters(11) with { MaxTransactionSize = 2_000 }, wallet)).AddUnspentOutputs(wallet).PayLovelace(Recipient, 57_000_000)
            .SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken), "the protocol allows 2000.");
    }

    [Fact]
    public async Task NOptZeroBuildsBeforeVersion11()
    {
        PostMaryTransaction tx = Modern(await Transfer(Parameters(10), Utxo(1, 30_000_000), 2_000_000)
            .AddProposal(Proposal(ParameterChangeAction.Create(ConwayProtocolParamUpdate.Create(nOpt: 0), null, null))).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).ProposalProcedures!.Value);
    }

    [Fact]
    public async Task AMinorOf32BitsBuilds()
    {
        PostMaryTransaction tx = Modern(await Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000)
            .AddProposal(Proposal(HardForkInitiationAction.Create(ProtocolVersion.Create(11, uint.MaxValue), null))).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).ProposalProcedures!.Value);
    }

    // The built-in evaluator runs at the parameters' version. F09's V3 spend is valid at version 10, and at version 12 in the Dijkstra form, whose V3 context the ledger makes as Conway's.
    [Theory]
    [InlineData(10UL, Era.Conway)]
    [InlineData(12UL, Era.Dijkstra)]
    public async Task TheBuiltInEvaluatorRunsAtTheParametersVersion(ulong major, Era era)
    {
        (_, _, ResolvedInput collateral, _, _) = ScriptVector();
        Transaction tx = await V3Spend(Parameters(major), collateral).SetEra(era).ProvideCollateral([collateral]).CompleteAsync(TestContext.Current.CancellationToken);
        Assert.Equal(era is Era.Dijkstra, tx is DijkstraTransaction);
        RedeemerValue redeemer = Assert.Single(Assert.IsType<RedeemerMap>(tx.Witnesses.Redeemers?.Value).Value).Value;
        Assert.True(redeemer.ExUnits.Mem > 0 && redeemer.ExUnits.Steps > 0);
    }

    // ── Red first: each row fails on the base because the builder writes what the ledger refuses ──

    // The ledger refuses an overlap of inputs and reference inputs at protocol version 9 and 10 (Babbage/Rules/Utxo.hs:214-229), and at 11 and later only when a Plutus V3 or later script runs
    // (Conway/TxInfo.hs:502-512; cardano-ledger 95b369053f). Parameters that name no version count as 11.
    [Theory]
    [InlineData(10UL, "key")]
    [InlineData(10UL, "v2")]
    [InlineData(10UL, "v3")]
    [InlineData(11UL, "v3")]
    [InlineData(11UL, "v3-ref")]
    [InlineData(11UL, "v3-mint")]
    [InlineData(11UL, "v4")]
    [InlineData(null, "v3")]
    public async Task AnInputThatIsAlsoReferencedIsRefused(ulong? major, string shape)
    {
        (TxBuilder builder, TransactionInput overlap) = Overlap(Parameters(major), shape);
        await Refused(() => builder.CompleteAsync(TestContext.Current.CancellationToken), OutrefText(overlap), major is 10 ? "protocol version 10" : "Plutus V3 or later");
    }

    [Fact]
    public async Task ATemplateRefusesAnInputThatIsAlsoReferenced()
    {
        ResolvedInput input = Utxo(1, 30_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(Parameters(10), [input])).SetChangeAddress(Recipient)
            .AddInput((options, _) => options.Utxo = input).AddReferenceInput((options, _) => options.Utxo = input)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); }).Build();
        await Refused(() => template(0, TestContext.Current.CancellationToken), OutrefText(input.Outref), "protocol version 10");
    }

    [Fact]
    public async Task ASpentOutputCarryingAnotherScriptStillWitnessesItsOwn()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        byte[] other = [.. script.ScriptBytes.Span, 0x00];
        TransactionOutput carrying = new OutputBuilder(input.Output.Address.ToArray(), input.Output.Amount).WithInlineDatum(PlutusInt.Create(42))
            .WithScriptRef(PlutusV3Script.Create(other)).Build();
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, new ResolvedInput(input.Outref, carrying), collateral, script, (_, _, _) => Result(units.Mem, units.Steps))
            .CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(script.ScriptBytes.ToArray(), Assert.Single(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).PlutusV3Scripts!.Value).ToArray());
    }

    [Fact]
    public async Task ASpentOutputCarryingItsOwnScriptDoesNotWitnessIt()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        TransactionOutput carrying = new OutputBuilder(input.Output.Address.ToArray(), input.Output.Amount).WithInlineDatum(PlutusInt.Create(42))
            .WithScriptRef(script).Build();
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, new ResolvedInput(input.Outref, carrying), collateral, script, (_, _, _) => Result(units.Mem, units.Steps))
            .CompleteAsync(TestContext.Current.CancellationToken));
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        Assert.Null(witnesses.PlutusV3Scripts);
        _ = Assert.Single(Assert.IsType<RedeemerMap>(witnesses.Redeemers?.Value).Value);
    }

    [Theory]
    [InlineData("mint")]
    [InlineData("output")]
    public async Task AnAssetNameOver32BytesIsRefused(string place)
    {
        string name = new('a', 66);
        TxBuilder builder;
        string policy;
        if (place == "mint")
        {
            (builder, policy) = NativeMint(name);
        }
        else
        {
            policy = Convert.ToHexStringLower(Key(7));
            OutputValue token = ((OutputValue)Lovelace.Create(5_000_000)).WithToken(policy, name, 1);
            ResolvedInput holder = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, token.WithLovelace(30_000_000)));
            builder = new TxBuilder(new CliSnapshotProvider(Parameters(11), [holder])).AddInput(holder).SetChangeAddress(Recipient).PayAssets(Recipient, token);
        }
        await Refused(() => builder.CompleteAsync(TestContext.Current.CancellationToken), $"Asset name {name} of policy {policy} is 33 bytes; the ledger allows 32.");
    }

    // The ledger refuses a metadata text or bytes over 64 bytes, a text counted in UTF-8, in a list or a map too (cardano-ledger core Metadata.hs, validMetadatum).
    [Theory]
    [InlineData("text")]
    [InlineData("bytes")]
    [InlineData("map")]
    public async Task AMetadatumOf64BytesBuilds(string shape)
    {
        TransactionMetadatum metadatum = Metadatum(shape, 64);
        PostMaryTransaction tx = Modern(await Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000).AddMetadata(674, metadatum).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Hex(metadatum), Hex(Assert.NotNull(tx.AuxiliaryData?.Metadata).Value[674]));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("bytes")]
    [InlineData("map")]
    public Task AMetadatumOver64BytesIsRefused(string shape) => Refused(
        () => Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000).AddMetadata(674, Metadatum(shape, 65)).CompleteAsync(TestContext.Current.CancellationToken),
        "A text or bytes under metadata label 674 is 65 bytes; the ledger allows 64.");

    [Fact]
    public Task AnOutputValueOverTheLimitIsRefused() => Refused(() => ValueTransfer(Parameters(11) with { MaxValueSize = CanonicalValue - 1 }).CompleteAsync(TestContext.Current.CancellationToken),
        $"Output 0 carries a value of {CanonicalValue} bytes; the protocol allows {CanonicalValue - 1}.");

    [Fact]
    public async Task ATransactionOverTheSizeLimitIsRefused()
    {
        (_, ulong size) = await Measured();
        await Refused(() => Transfer(Parameters(11) with { MaxTransactionSize = size - 1 }, Utxo(1, 30_000_000), 2_000_000).CompleteAsync(TestContext.Current.CancellationToken),
            $"The transaction is {size} bytes with its signatures; the protocol allows {size - 1}.");
    }

    [Theory]
    [InlineData(11UL, "conway")]
    [InlineData(null, "conway")]
    [InlineData(11UL, "babbage")]
    public async Task NOptZeroIsRefused(ulong? major, string update)
    {
        ProtocolParamUpdate zero = update == "conway" ? ConwayProtocolParamUpdate.Create(nOpt: 0) : BabbageProtocolParamUpdate.Create(nOpt: 0);
        TxBuilder builder = Transfer(Parameters(major), Utxo(1, 30_000_000), 2_000_000).AddProposal(Proposal(ParameterChangeAction.Create(zero, null, null)));
        await Refused(() => builder.CompleteAsync(TestContext.Current.CancellationToken), "Proposal 0 sets the stake pool target to 0; protocol version 11 refuses that.");
    }

    [Fact]
    public async Task NOptZeroInADijkstraUpdateIsRefused()
    {
        // SYNTHETIC: [0, nil, {8: 0, 35: 1}, nil], an update that sets the stake pool target to 0 and holds a Dijkstra parameter.
        ParameterChangeAction action = CborSerializer.Deserialize<ParameterChangeAction>(Convert.FromHexString("8400F6A20800182301F6"));
        TxBuilder builder = Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000).AddProposal(Proposal(action));
        await Refused(() => builder.CompleteAsync(TestContext.Current.CancellationToken), "Proposal 0 sets the stake pool target to 0; protocol version 11 refuses that.");
    }

    // Point 33 (known only by reading): the baseline for the check that does not exist yet.
    [Fact]
    public async Task AMinorOver32BitsIsRefused()
    {
        TxBuilder builder = Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000)
            .AddProposal(Proposal(HardForkInitiationAction.Create(ProtocolVersion.Create(11, 1UL << 32), null)));
        await Refused(() => builder.CompleteAsync(TestContext.Current.CancellationToken), "Proposal 0 names protocol version 11.4294967296; the minor version must fit in 32 bits.");
    }

    // Version 13 is above what the evaluator supports: the build stops with its error (before, the builders evaluated at 11 whatever the parameters said).
    [Theory]
    [InlineData("complete")]
    [InlineData("evaluate")]
    public async Task AnUnsupportedProtocolVersionStopsEvaluation(string path)
    {
        (_, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, _) = ScriptVector();
        if (path == "complete")
        {
            InvalidOperationException error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => V3Spend(Parameters(13), collateral).ProvideCollateral([collateral]).CompleteAsync(TestContext.Current.CancellationToken));
            _ = Assert.IsType<NotSupportedException>(error.InnerException);
        }
        else
        {
            TransactionBuilder builder = Low(Parameters(13), input, 2_000_000).AddMint(PolicyId.Parse(((Script)script).HashHex()), "00", 1, script, PlutusInt.Create(0));
            _ = Assert.IsType<NotSupportedException>(Assert.Throws<InvalidOperationException>(() => builder.Evaluate([input], null)).InnerException);
        }
    }

    // The built-in evaluator runs every script with the protocol's maximum as its budget (cardano-ledger 95b369053f, Alonzo/Plutus/Evaluate.hs:336-394).
    // F09's spend with one part of the maximum cut to 1 stops the build with the evaluator's error inside. With no maximum, the build is refused, as no script runs without a limit.
    [Theory]
    [InlineData("memory")]
    [InlineData("steps")]
    public async Task AScriptOverTheMaximumStopsTheBuild(string part)
    {
        (_, _, ResolvedInput collateral, _, _) = ScriptVector();
        ExUnits maximum = Parameters(11).MaxTxExUnits!.Value;
        ProtocolParams pp = Parameters(11) with { MaxTxExUnits = part == "memory" ? ExUnits.Create(1, maximum.Steps) : ExUnits.Create(maximum.Mem, 1) };
        InvalidOperationException error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => V3Spend(pp, collateral).ProvideCollateral([collateral]).CompleteAsync(TestContext.Current.CancellationToken));
        _ = Assert.IsType<BudgetExceededException>(error.InnerException);
    }

    [Fact]
    public async Task ABuildWithoutAMaximumIsRefused()
    {
        (_, _, ResolvedInput collateral, _, _) = ScriptVector();
        InvalidOperationException error = await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => V3Spend(Parameters(11) with { MaxTxExUnits = null }, collateral).ProvideCollateral([collateral]).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Null(error.InnerException);
        Assert.Contains("maximum execution units", error.Message, StringComparison.Ordinal);
    }

    // The maximum is mapped by name, not by position: F09's script needs exactly the units cardano-cli wrote (500 memory, 64,100 steps), and a maximum of exactly those runs it (ExBudgetMode.hs:155).
    // With the two parts swapped the budget would be 500 steps and the build would stop.
    [Fact]
    public async Task AMaximumOfExactlyTheScriptsUnitsBuilds()
    {
        (_, _, ResolvedInput collateral, _, ExUnits units) = ScriptVector();
        Assert.Equal((500UL, 64_100UL), (units.Mem, units.Steps));
        PostMaryTransaction tx = Modern(await V3Spend(Parameters(11) with { MaxTxExUnits = units }, collateral).ProvideCollateral([collateral]).CompleteAsync(TestContext.Current.CancellationToken));
        RedeemerValue redeemer = Assert.Single(Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value).Value).Value;
        Assert.Equal((units.Mem, units.Steps), (redeemer.ExUnits.Mem, redeemer.ExUnits.Steps));
    }

    // With the code: one typed error names the rule, whichever way the transaction broke it.
    [Theory]
    [InlineData(TransactionRule.InputAlsoReferenced)]
    [InlineData(TransactionRule.AssetNameTooLong)]
    [InlineData(TransactionRule.MetadatumTooLong)]
    [InlineData(TransactionRule.OutputValueTooLarge)]
    [InlineData(TransactionRule.TransactionTooLarge)]
    [InlineData(TransactionRule.StakePoolTargetZero)]
    [InlineData(TransactionRule.ProtocolVersionMinorTooLarge)]
    [InlineData(TransactionRule.ExecutionUnitsTooLarge)]
    public async Task TheErrorNamesItsRule(TransactionRule rule)
    {
        (_, ulong size) = await Measured();
        TxBuilder builder = rule switch
        {
            TransactionRule.InputAlsoReferenced => Overlap(Parameters(10), "key").Builder,
            TransactionRule.AssetNameTooLong => NativeMint(new string('a', 66)).Builder,
            TransactionRule.MetadatumTooLong => Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000).AddMetadata(674, Metadatum("bytes", 65)),
            TransactionRule.OutputValueTooLarge => ValueTransfer(Parameters(11) with { MaxValueSize = CanonicalValue - 1 }),
            TransactionRule.TransactionTooLarge => Transfer(Parameters(11) with { MaxTransactionSize = size - 1 }, Utxo(1, 30_000_000), 2_000_000),
            TransactionRule.StakePoolTargetZero => Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000)
                .AddProposal(Proposal(ParameterChangeAction.Create(ConwayProtocolParamUpdate.Create(nOpt: 0), null, null))),
            TransactionRule.ProtocolVersionMinorTooLarge => Transfer(Parameters(11), Utxo(1, 30_000_000), 2_000_000)
                .AddProposal(Proposal(HardForkInitiationAction.Create(ProtocolVersion.Create(11, 1UL << 32), null))),
            TransactionRule.ExecutionUnitsTooLarge => TwoSpends(1),
            TransactionRule.None or TransactionRule.ScriptTrailingBytes or TransactionRule.WrongNetwork or TransactionRule.AddressWithoutPaymentPart or TransactionRule.CertificateWithoutDeposit or TransactionRule.ScriptAlsoInOutput or _ => throw new ArgumentOutOfRangeException(nameof(rule))
        };
        Assert.Equal(rule, (await Assert.ThrowsAsync<TransactionRuleException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken))).Rule);
    }

    // The ledger holds the redeemers' units together to the maximum (ExUnitsTooBigUTxO, Alonzo Utxo.hs), while each script runs with the whole maximum as its budget.
    // F09's script needs 500 memory and 64,100 steps on each of two spends: a maximum one memory unit short of the two together is refused by its rule, and the two together exactly build.
    [Theory]
    [InlineData(0UL)]
    [InlineData(1UL)]
    public async Task TheRedeemersAreHeldToTheMaximumTogether(ulong under)
    {
        (_, _, _, _, ExUnits units) = ScriptVector();
        if (under > 0)
        {
            Assert.Equal(TransactionRule.ExecutionUnitsTooLarge, (await Assert.ThrowsAsync<TransactionRuleException>(() => TwoSpends(under).CompleteAsync(TestContext.Current.CancellationToken))).Rule);
            return;
        }
        PostMaryTransaction tx = Modern(await TwoSpends(under).CompleteAsync(TestContext.Current.CancellationToken));
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value);
        Assert.Equal(2, redeemers.Value.Count);
        Assert.All(redeemers.Value, entry => Assert.Equal((units.Mem, units.Steps), (entry.Value.ExUnits.Mem, entry.Value.ExUnits.Steps)));
    }

    // Units over the maximum raise the fee and so the collateral: at one lovelace a memory unit, 5,000,000 units ask more than a collateral of 5,000,000 holds.
    // The error names the units, which no more collateral would mend; with a maximum that holds them it is the collateral's.
    [Fact]
    public async Task UnitsOverTheMaximumAreNamedBeforeTheCollateralTheyAsk()
    {
        ResolvedInput collateral = Utxo(3, 5_000_000);
        ExUnits asked = ExUnits.Create(5_000_000, 0);
        ProtocolParams pp = Parameters(11) with { ExecutionCosts = ExUnitPrices.Create(new(1, 1), new(0, 1)) };
        Assert.Equal(TransactionRule.ExecutionUnitsTooLarge, (await Assert.ThrowsAsync<TransactionRuleException>(() => Build(asked.Mem - 1))).Rule);
        Assert.Equal("Insufficient collateral funds.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Build(asked.Mem))).Message);

        Task<Transaction> Build(ulong maximum) => V3Spend(pp with { MaxTxExUnits = ExUnits.Create(maximum, 0) }, collateral).ProvideCollateral([collateral])
            .UseEvaluator((tx, _, _) => Answers(tx, asked)).CompleteAsync(TestContext.Current.CancellationToken);
    }

    // Units that a template's redeemer builder wrote are not measured until the run on the balanced transaction: a guess over the maximum whose fee asks more
    // collateral than there is keeps the collateral's error, and more collateral mends it, as the run replaces the guess with F09's 500 memory and 64,100 steps.
    [Fact]
    public async Task UnitsATemplateWroteAreNamedOnlyOnceMeasured()
    {
        (_, ResolvedInput input, _, PlutusV3Script script, ExUnits units) = ScriptVector();
        ExUnits asked = ExUnits.Create(5_000_000, units.Steps);
        ProtocolParams pp = Parameters(11) with { ExecutionCosts = ExUnitPrices.Create(new(1, 1), new(0, 1)), MaxTxExUnits = ExUnits.Create(asked.Mem - 1, asked.Steps) };
        Assert.Equal("Insufficient collateral funds.", (await Assert.ThrowsAsync<InvalidOperationException>(() => Complete(5_000_000))).Message);
        _ = await Complete(10_000_000);

        Task<Transaction> Complete(ulong coin) => TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [Utxo(3, coin)])).SetChangeAddress(Recipient)
            .AddInput((options, _) => { options.Utxo = input; options.RedeemerBuilder = (_, _, _) => new Redeemer<ICborType>(RedeemerTag.Spend, PlutusInt.Create(42), asked); })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddPlutusScript(script)).UseEvaluator((tx, _, _) => Answers(tx, units)).Build()(0, TestContext.Current.CancellationToken);
    }

    // TxBuilder's placeholder units, which a build without evaluation writes for the caller to replace, are left out of the total; units a caller gave count.
    // Two redeemers of the placeholder pass a maximum of 17,500,000 memory and 10,000,000,000 steps; two of one step less are refused.
    [Theory]
    [InlineData(0UL, false)]
    [InlineData(1UL, true)]
    public void PlaceholderUnitsAreLeftOutOfTheTotal(ulong less, bool refused)
    {
        ExUnits units = ExUnits.Create(TxBuilder.PlaceholderExUnits.Mem, TxBuilder.PlaceholderExUnits.Steps - less);
        TransactionBuilder builder = TransactionBuilder.Create(Parameters(11)).SetRedeemers(RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(new Dictionary<RedeemerKey, RedeemerValue>
        {
            [RedeemerKey.Create(0, 0)] = RedeemerValue.Create(PlutusInt.Create(0), units),
            [RedeemerKey.Create(1, 0)] = RedeemerValue.Create(PlutusInt.Create(0), units)
        })));
        Assert.Equal(refused, TransactionValidator.Sizes(builder, 0).Any(finding => finding.Rule == TransactionRule.ExecutionUnitsTooLarge));
    }
}
