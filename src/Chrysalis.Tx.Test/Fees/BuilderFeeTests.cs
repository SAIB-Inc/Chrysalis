using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Test;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Byron;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Codec.Types.Plutus;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Utils;
using Chrysalis.Wallet.Models.Keys;
using Chrysalis.Wallet.Utils;
using Xunit;
using static Chrysalis.Tx.Test.Cli.CliVectors;
using Script = Chrysalis.Codec.Types.Cardano.Core.Scripts.Script;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test.Fees;

/// <summary>Prices actual signed builder bytes, independently of the builder's draft.</summary>
public sealed partial class BuilderFeeTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    [Fact]
    public async Task TransferUsesTheSignedQuote()
    {
        JsonElement row = fixture.Row("F01");
        ResolvedInput input = Assert.Single(fixture.Inputs(row));
        TransactionOutput payment = fixture.Tx(row).Body.Outputs.First();
        ProtocolParams pp = fixture.Pp(row);
        PostMaryTransaction result = Modern(await Transfer(pp, input, payment.Amount.Lovelace).CompleteAsync(TestContext.Current.CancellationToken));
        ulong quote = FeeEngine.MinFee(Sign(result), pp);
        ulong unsignedQuote = FeeEngine.MinFee(result, pp);
        Assert.True(quote > unsignedQuote);
        Assert.Equal(quote, result.Body.Fee);
        AssertConservation(result, input.Output.Amount.Lovelace);
    }

    [Theory]
    [InlineData("key")]
    [InlineData("keys")]
    [InlineData("witnesses")]
    public async Task SigningAgainWithOneKeyKeepsOneWitnessAndTheQuote(string overload)
    {
        JsonElement row = fixture.Row("F01");
        ProtocolParams pp = fixture.Pp(row);
        PostMaryTransaction once = Sign(await Transfer(pp, Assert.Single(fixture.Inputs(row)), fixture.Tx(row).Body.Outputs.First().Amount.Lovelace).CompleteAsync(TestContext.Current.CancellationToken));
        PostMaryTransaction again = Modern(overload switch
        {
            "key" => TransactionExtensions.Sign(once, SigningKey(1)),
            "keys" => TransactionExtensions.Sign(once, SigningKey(1), SigningKey(1)),
            _ => TransactionExtensions.AddWitnesses(once, [.. once.Witnesses.VKeyWitnesses!.Value])
        });
        Assert.Single(again.Witnesses.VKeyWitnesses!.Value);
        Assert.Equal(Hex(once), Hex(again));
        Assert.Equal(FeeEngine.MinFee(again, pp), again.Body.Fee);
    }

    // Signed by keys 1 and 2 under a fee priced for two witnesses; key 1's new witness keeps its place before key 2's.
    [Fact]
    public void ASameKeyWitnessWithAnotherSignatureReplacesTheEarlierInItsPlace()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        PostMaryTransaction both = Sign(Low(pp, Utxo(1, 5_000_000), 2_000_000).CalculateFee([], mockWitnessFee: 2).Build(), 2);
        VKeyWitness replacement = VKeyWitness.Create(SigningKey(1).GetPublicKey().Key, new byte[64]);
        PostMaryTransaction result = Modern(TransactionExtensions.AddWitnesses(both, [replacement]));
        Assert.Equal([Hex(replacement), Hex(both.Witnesses.VKeyWitnesses!.Value.Last())], result.Witnesses.VKeyWitnesses!.Value.Select(Hex));
        Assert.Equal(FeeEngine.MinFee(result, pp), result.Body.Fee);
    }

    [Fact]
    public async Task V3SpendPricesEvaluatedUnitsAndCollateral()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, input, collateral, script, (_, _, _) => Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
        ulong total = FeeEngine.RequiredCollateral(tx.Body.Fee, pp.CollateralPercentage!.Value);
        Assert.Equal(total, tx.Body.TotalCollateral);
        Assert.Equal(collateral.Output.Amount.Lovelace - total, tx.Body.CollateralReturn!.Value.Amount.Lovelace);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReferenceFeeCountsPlainInputsAndReadOnlyReferences(bool readOnly)
    {
        JsonElement row = fixture.Row("F11");
        PostMaryTransaction seed = fixture.Tx(row);
        ResolvedInput carrier = Assert.Single(fixture.Inputs(row));
        ProtocolParams pp = fixture.Pp(row);
        TxBuilder builder = readOnly ? Transfer(pp, Utxo(1, 30_000_000), 2_000_000).AddReferenceInput(carrier)
            : Transfer(pp, carrier, 2_000_000);
        PostMaryTransaction tx = Sign(await builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(FeeEngine.MinFee(tx, pp, referenceScriptSize: 25_700), tx.Body.Fee);
        ulong seedLinear = FeeEngine.MinFee(seed, pp, extraVKeyWitnesses: checked((int)Number(row, "w")));
        Assert.Equal(Number(row, "q") - seedLinear, tx.Body.Fee - FeeEngine.MinFee(tx, pp));
    }

    [Fact]
    public async Task ChangeWidthGapUsesLeastValidFee()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        const ulong bound = uint.MaxValue;
        const ulong payment = 2_000_000;
        // Price the shape at the narrower width before setting the input budget.
        TransactionBuilder shape = Low(pp, Utxo(0x11, 0), payment).AddOutput(new OutputBuilder(Recipient, Lovelace.Create(bound)).AsChange());
        ulong narrow = FeeEngine.MinFee(Sign(shape.Build()), pp);
        ResolvedInput input = Utxo(0x11, payment + bound + narrow);
        PostMaryTransaction tx = Modern(await Transfer(pp, input, payment).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(bound, tx.Body.Outputs.Last().Amount.Lovelace);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
        AssertConservation(tx, input.Output.Amount.Lovelace);
    }

    [Fact]
    public void SolveOnPreparedBuilderDraftIsAllocationFree()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        const ulong payment = 2_000_000, budget = uint.MaxValue + 100_000UL;
        ResolvedInput input = Utxo(1, payment + budget);
        TransactionBuilder builder = Low(pp, input, payment).AddOutput(new OutputBuilder(Recipient, Lovelace.Create(budget)).AsChange());
        FeeDraft draft = TransactionBuilderExtensions.PrepareStructure(builder, [input], new FeeInputs(Budget: budget), 0);
        FeeResult result = default;
        void Solve() => result = FeeSolver.Solve(draft);
        Assert.Equal(0, AllocationAssert.Measure(Solve, Solve));
        Assert.Equal(FeeStatus.Balanced, result.Status);
        Assert.True(result.Change <= uint.MaxValue);
    }

    [Fact]
    public async Task AFailedStructureAddsTheNextInputAndLeavesTheTransactionUnsigned()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { MinFeeA = 0, MinFeeB = 200_000 };
        const ulong payment = 2_000_000;
        ResolvedInput first = Utxo(1, payment + 200_000);
        ResolvedInput next = Utxo(2, 1_000_000);
        PostMaryTransaction tx = Modern(await Transfer(pp, first, payment).AddUnspentOutputs([next]).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, tx.Body.Inputs.Count());
        Assert.Null(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).VKeyWitnesses);
    }

    [Fact]
    public void InputComparerSortsByIdBytesThenIndexWithoutAllocating()
    {
        TransactionInput low9 = TransactionInput.Create(new TxId([0x0a, .. new byte[31]]), 9);
        TransactionInput low10 = TransactionInput.Create(low9.TransactionId, 10);
        TransactionInput high = TransactionInput.Create(new TxId([0xa0, .. new byte[31]]), 0);
        TransactionInput[] unsorted = [high, low10, low9];
        Assert.Equal([low9, low10, high], unsorted.Order(TxBuilder.InputComparer));
        int order = 0;
        void Compare() => order = TxBuilder.InputComparer.Compare(low9, low10);
        Assert.Equal(0, AllocationAssert.Measure(Compare, Compare));
        Assert.True(order < 0);
    }

    [Fact]
    public void LowLevelMultiAssetPricesItsOwnSignedBytes()
    {
        JsonElement row = fixture.Row("F03");
        PostMaryTransaction seed = fixture.Tx(row);
        ProtocolParams pp = fixture.Pp(row);
        TransactionOutput[] outputs = [.. seed.Body.Outputs];
        TransactionBuilder builder = TransactionBuilder.Create(pp).AddInput(seed.Body.Inputs.Single()).AddOutput(outputs[0])
            .AddOutput(new OutputBuilder(Recipient, outputs[1].Amount).AsChange());
        _ = builder.CalculateFee([]);
        PostMaryTransaction tx = Modern(builder.Build());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
        Assert.Equal((outputs[1].Amount is LovelaceWithMultiAsset expected ? expected : throw new InvalidOperationException("Expected multi-asset output.")).MultiAsset.Raw,
            (tx.Body.Outputs.Last().Amount is LovelaceWithMultiAsset actual ? actual : throw new InvalidOperationException("Expected multi-asset change.")).MultiAsset.Raw);
    }

    [Fact]
    public void AttachedScriptIsNotAReferenceFee()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        PlutusV3Script script = PlutusV3Script.Create(new byte[1000]);
        TransactionBuilder builder = Low(pp, Utxo(1, 5_000_000), 2_000_000)
            .AddPlutusScript(script).SetRedeemers(RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(new Dictionary<RedeemerKey, RedeemerValue>
            {
                [RedeemerKey.Create(0, 0)] = RedeemerValue.Create(PlutusInt.Create(0), ExUnits.Create(0, 0))
            })));
        _ = builder.CalculateFee([script]);
        PostMaryTransaction tx = Modern(builder.Build());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // An empty redeemer map is no redeemers: with a Plutus script given or without, the fee, the script data hash and the collateral come out as for a builder that holds none.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmptyRedeemerMapPricesAsNoRedeemers(bool withScript)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        ResolvedInput spend = Utxo(1, 5_000_000), collateral = Utxo(2, 2_000_000);
        PlutusV3Script script = PlutusV3Script.Create(new byte[1000]);
        List<Script> scripts = withScript ? [script] : [];
        TransactionBuilder none = Low(pp, spend, 2_000_000);
        TransactionBuilder empty = Low(pp, spend, 2_000_000).SetRedeemers(RedeemerMap.Create([]));

        _ = none.CalculateFee(scripts, resolvedInputs: [spend], availableInputs: [collateral]);
        _ = empty.CalculateFee(scripts, resolvedInputs: [spend], availableInputs: [collateral]);

        ConwayTransactionBody body = empty.BuildBody();
        Assert.Equal(none.Fee, empty.Fee);
        Assert.Null(body.ScriptDataHash);
        Assert.Null(body.Collateral);
    }

    [Fact]
    public void KnownInputsPriceReferenceScriptsAndRejectUnresolvedReferences()
    {
        JsonElement row = fixture.Row("F11");
        ProtocolParams pp = fixture.Pp(row);
        ResolvedInput reference = fixture.Inputs(row).Single(u => u.Output.ScriptRef is not null);
        TransactionBuilder b = Low(pp, reference, 2_000_000);
        _ = b.CalculateFee([], resolvedInputs: [reference]);
        Assert.Equal(FeeEngine.MinFee(Sign(b.Build()), pp, referenceScriptSize: 25_700), b.Fee);
        TransactionInput missing = Utxo(0xb6, 1).Outref;
        _ = b.AddReferenceInput(missing).AddRequiredSigner(new KeyHash(new byte[28]));
        ConwayTransactionBody body = b.BuildBody();
        Assert.True(SameOutref(missing, Assert.Single(body.ReferenceInputs!.Value)));
        Assert.Equal(new byte[28], Assert.Single(body.RequiredSigners!.Value).ToArray());
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => b.CalculateFee([], resolvedInputs: [reference]));
        Assert.Contains($"{missing.TransactionId}#{missing.Index}", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LowLevelReadOnlyReferencesAreResolvedButNeverFundChange()
    {
        JsonElement row = fixture.Row("F11");
        ProtocolParams pp = fixture.Pp(row);
        ResolvedInput reference = Assert.Single(fixture.Inputs(row));
        ResolvedInput spend = Utxo(0xb6, 5_000_000);
        TransactionBuilder builder = Low(pp, spend, 2_000_000).AddReferenceInput(reference.Outref);
        _ = builder.CalculateFee([], changeAddress: Recipient, resolvedInputs: [spend], referenceInputs: [reference]);
        PostMaryTransaction tx = Modern(builder.Build());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp, referenceScriptSize: 25_700), tx.Body.Fee);
        AssertConservation(tx, spend.Output.Amount.Lovelace);
    }

    [Fact]
    public void UnknownInputsUseTheStatedVKeyCount()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(1, 5_000_000), 2_000_000).CalculateFee([], mockWitnessFee: 2);
        Assert.Equal(FeeEngine.MinFee(Sign(builder.Build(), 2), pp), builder.Fee);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(8UL, false)]
    [InlineData(9UL, true)]
    public void MissingReferencePriceOnlyMeansZeroBeforeConway(ulong? major, bool reject)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F11")) with
        {
            MinFeeRefScriptCostPerByte = null,
            ProtocolVersion = major is { } version ? ProtocolVersion.Create(version, 0) : null
        };
        Assert.Equal(0UL, FeeEngine.ReferenceScriptFee(0, pp));
        if (reject)
        {
            Assert.Contains(nameof(pp.MinFeeRefScriptCostPerByte), Assert.Throws<InvalidDataException>(() => FeeEngine.ReferenceScriptFee(1, pp)).Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(0UL, FeeEngine.ReferenceScriptFee(1, pp));
        }
    }

    [Fact]
    public async Task TemplateValidSlotsDatumAndRequiredSignersSurvivePricing()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(1, 30_000_000);
        const ulong from = 10, until = 20;
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [input, Utxo(2, 5_000_000)]))
            .AddStaticParty("sender", Recipient).AddStaticParty("recipient", OtherRecipient).SetChangeAddress(Recipient)
            .AddInput((options, _) => options.Utxo = input)
            .SetValidFrom(from).SetValidTo(until)
            .AddRequiredSigner("recipient")
            .AddOutput((options, _) =>
            {
                options.To = "recipient";
                options.Amount = Lovelace.Create(10_000_000);
                options.SetDatum(PlutusInt.Create(42));
            }).Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(tx.Body.Value);
        Assert.Equal(from, body.ValidityIntervalStart);
        Assert.Equal(until, body.TimeToLive);
        Assert.Equal("182a", Convert.ToHexStringLower(Assert.IsType<InlineDatumOption>(Assert.IsType<PostAlonzoTransactionOutput>(body.Outputs.First().Value).Datum?.Value).Data.Value.Span));
        Assert.Equal(Enumerable.Repeat((byte)2, 28), Assert.Single(body.RequiredSigners!.Value).ToArray());
        Assert.Equal(FeeEngine.MinFee(Sign(tx, 2), pp), body.Fee);
    }

    [Fact]
    public void InitialWithdrawalAffectsWitnessesAndChange()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(1, 5_000_000);
        const ulong withdrawal = 1_000_000;
        TransactionBuilder b = Low(pp, input, 2_000_000).AddWithdrawal("e0" + new string('3', 56), withdrawal);
        _ = b.CalculateFee([], changeAddress: Recipient, resolvedInputs: [input]);
        PostMaryTransaction tx = Modern(b.Build());
        Assert.Equal(FeeEngine.MinFee(Sign(tx, 2), pp), b.Fee);
        AssertConservation(tx, input.Output.Amount.Lovelace + withdrawal);
    }

    // The change is made from the resolved inputs: a change address given without them is refused by its name, and the builder keeps the fee it had.
    [Fact]
    public void CalculateFeeWithAChangeAddressAndNoResolvedInputsRefuses()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(1, 5_000_000);
        TransactionBuilder b = Low(pp, input, 2_000_000);
        ArgumentException error = Assert.Throws<ArgumentException>(() => b.CalculateFee([], changeAddress: Recipient, availableInputs: [input]));
        Assert.Equal("changeAddress", error.ParamName);
        Assert.Contains("resolvedInputs", error.Message, StringComparison.Ordinal);
        Assert.Equal(200_000UL, b.Fee);
        Assert.Null(b.ChangeOutputIndex);
    }

    [Fact]
    public async Task SharedPaymentKeyAndDistinctChangeAddressRequireJustOneWitness()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput a = Utxo(1, 8_000_000), b = Utxo(2, 8_000_000);
        PostMaryTransaction tx = Modern(await Transfer(pp, a, 10_000_000).AddInput(b).SetChangeAddress(OtherRecipient).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    [Fact]
    public void SignPreservesEveryAlonzoWitnessField()
    {
        AlonzoTransactionWitnessSet old = AlonzoTransactionWitnessSet.Create(
            nativeScripts: CborList.Create<NativeScript>([ScriptPubKey.Create(new KeyHash(new byte[28]))]),
            bootstrapWitnesses: CborList.Create([Bootstrap()]),
            plutusV1Scripts: CborList.Create<ReadOnlyMemory<byte>>(["B"u8.ToArray()]),
            plutusDataSet: CborList.Create<PlutusData>([PlutusInt.Create(123)]),
            redeemers: RedeemerList.Create([RedeemerEntry.Create(0, 0, PlutusInt.Create(42), ExUnits.Create(1, 2))]));
        PostMaryTransaction source = Modern(Transaction.Read(
            CborSerializer.Serialize(PostMaryTransaction.Create(fixture.Tx(fixture.Row("F01")).Body, old, true, null)),
            Era.Alonzo));
        _ = Assert.IsType<AlonzoTransactionWitnessSet>(source.Witnesses.Value);
        PostMaryTransaction signed = Sign(source);
        PostAlonzoTransactionWitnessSet updated = Assert.IsType<PostAlonzoTransactionWitnessSet>(signed.Witnesses.Value);
        Assert.Equal(old.NativeScripts!.Value.Raw.ToArray(), updated.NativeScripts!.Value.Raw.ToArray());
        Assert.Equal(old.BootstrapWitnesses!.Value.Raw.ToArray(), updated.BootstrapWitnesses!.Value.Raw.ToArray());
        Assert.Equal(old.PlutusV1Scripts!.Value.Raw.ToArray(), updated.PlutusV1Scripts!.Value.Raw.ToArray());
        Assert.Equal(old.PlutusDataSet!.Value.Raw.ToArray(), updated.PlutusDataSet!.Value.Raw.ToArray());
        Assert.Equal(old.Redeemers!.Value.Raw.ToArray(), updated.Redeemers!.Value.Raw.ToArray());
        Assert.Single(updated.VKeyWitnesses!.Value);
    }

    [Fact]
    public async Task ReevaluatesTheActualFinalFeeUntilUnitsSettle()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        int calls = 0;
        TxBuilder builder = ScriptSpend(pp, input, collateral, script, async (_, _, _) =>
        {
            await Task.Yield();
            return [new(0, 0, new(++calls < 2 ? units.Mem : units.Mem + 100_000, units.Steps))];
        });
        PostMaryTransaction tx = Modern(await builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3, calls);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(witnesses.Redeemers?.Value);
        RedeemerValue entry = Assert.Single(redeemers.Value).Value;
        Assert.Equal(units.Mem + 100_000, entry.ExUnits.Mem);
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
    }

    // An outside evaluator is asked first on a body without change, where its failure is passed over, and then on the balanced transaction, where it passes.
    [Fact]
    public async Task AnOutsideEvaluatorThatFailsWithoutAChangeOutputBuilds()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, input, collateral, script, (candidate, _, _) => candidate.Body.Outputs.Count() == 1
            ? Task.FromException<IReadOnlyList<EvaluationResult>>(new InvalidOperationException("The script reads the change output."))
            : Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, tx.Body.Outputs.Count());
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value);
        Assert.Equal(units.Mem, Assert.Single(redeemers.Value).Value.ExUnits.Mem);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // A cancellation is no answer about a script: it comes out of the first run, and the evaluator is asked once.
    [Fact]
    public async Task ACancellationComesOutOfTheFirstRun()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int asked = 0;
        TxBuilder builder = ScriptSpend(pp, input, collateral, script, async (_, _, token) =>
        {
            asked++;
            await cancel.CancelAsync();
            token.ThrowIfCancellationRequested();
            return [new(0, 0, new(units.Mem, units.Steps))];
        });
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => builder.CompleteAsync(cancel.Token));
        Assert.Equal(1, asked);
    }

    // The node sends cost models as indefinite-length lists (the G1 wire reply); cardano-cli's F09 hash is the V3 reference, the ledger rule the V2 one.
    [Fact]
    public async Task ScriptDataHashUsesTheLedgersFixedLengthCostList()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        Assert.True(pp.CostModelsForScriptLanguage?.PlutusV3?.IsIndefinite);
        PostMaryTransaction seed = fixture.Tx(fixture.Row("F09"));
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, input, collateral, script, (_, _, _) => Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Assert.IsType<PostAlonzoTransactionWitnessSet>(seed.Witnesses.Value).Redeemers?.Raw.ToArray(), Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Raw.ToArray());
        Assert.Equal(seed.Body.ScriptDataHash?.ToArray(), LedgerScriptDataHash(seed, pp.CostModelsForScriptLanguage, 3));
        Assert.Equal(seed.Body.ScriptDataHash?.ToArray(), tx.Body.ScriptDataHash?.ToArray());
        Assert.True(pp.CostModelsForScriptLanguage?.PlutusV2?.IsIndefinite);
        PlutusV2Script v2 = PlutusV2Script.Create(script.ScriptBytes);
        ResolvedInput locked = new(input.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes((byte[])[input.Output.Address.Span[0], .. ((Script)v2).Hash().AsSpan()]),
            input.Output.Amount, InlineDatumOption.From(PlutusInt.Create(42))));
        PostMaryTransaction v2Tx = Modern(await ScriptSpend(pp, locked, collateral, v2, (_, _, _) => Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(LedgerScriptDataHash(v2Tx, pp.CostModelsForScriptLanguage, 2), v2Tx.Body.ScriptDataHash?.ToArray());
    }

    // F07 (V1 with a witness datum), F08 (V2) and F09, F10, F13 (V3) are cardano-cli's own transactions: the rule the rows below use gives each one's hash.
    [Theory]
    [InlineData("F07", 1)]
    [InlineData("F08", 2)]
    [InlineData("F09", 3)]
    [InlineData("F10", 3)]
    [InlineData("F13", 3)]
    public void TheRuleReproducesCardanoCli(string id, int version)
    {
        JsonElement row = fixture.Row(id);
        PostMaryTransaction seed = fixture.Tx(row);
        Assert.Equal(seed.Body.ScriptDataHash?.ToArray(), LedgerScriptDataHash(seed, fixture.Pp(row).CostModelsForScriptLanguage, version));
    }

    // A V1 spend is hashed as the ledger does, over cardano-cli's own redeemer and datum bytes.
    [Fact]
    public async Task AV1SpendCarriesTheLedgersHash()
    {
        JsonElement row = fixture.Row("F07");
        PostMaryTransaction seed = fixture.Tx(row);
        PostAlonzoTransactionWitnessSet cli = Assert.IsType<PostAlonzoTransactionWitnessSet>(seed.Witnesses.Value);
        ResolvedInput[] utxos = fixture.Inputs(row);
        ResolvedInput spend = utxos.Single(u => SameOutref(u.Outref, seed.Body.Inputs.Single()));
        ResolvedInput collateral = utxos.Single(u => !SameOutref(u.Outref, spend.Outref));
        ProtocolParams pp = fixture.Pp(row);
        ExUnits units = Assert.Single(Assert.IsType<RedeemerMap>(cli.Redeemers?.Value).Value).Value.ExUnits;
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [spend, collateral])).AddInput(spend, PlutusInt.Create(42), Assert.Single(cli.PlutusDataSet!.Value))
            .PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient).ProvideScript(PlutusV1Script.Create(Assert.Single(cli.PlutusV1Scripts!.Value)))
            .ProvideCollateral([collateral]).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken));
        PostAlonzoTransactionWitnessSet built = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        Assert.Equal(cli.Redeemers?.Raw.ToArray(), built.Redeemers?.Raw.ToArray());
        Assert.Equal(cli.PlutusDataSet?.Raw.ToArray(), built.PlutusDataSet?.Raw.ToArray());
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 1), tx.Body.ScriptDataHash?.ToArray());
        Assert.Equal(seed.Body.ScriptDataHash?.ToArray(), tx.Body.ScriptDataHash?.ToArray());
    }

    // A datum given beside a UTxO that holds an inline datum would stand in the witness set where nothing asks for it, which the ledger refuses.
    [Fact]
    public void ADatumGivenForAnInlineDatumUtxoIsRefused()
    {
        (ProtocolParams pp, ResolvedInput input, _, _, _) = ScriptVector();
        TxBuilder builder = new(new CliSnapshotProvider(pp, [input]));
        Assert.Equal("datum", Assert.Throws<ArgumentException>(() => builder.AddInput(input, PlutusInt.Create(42), PlutusInt.Create(42))).ParamName);
    }

    // A raw output keeps its coin as given: one under its minimum is refused by its index before the node would refuse it.
    [Fact]
    public async Task ARawOutputUnderItsMinimumIsRefused()
    {
        TxBuilder builder = Transfer(fixture.Pp(fixture.Row("F09")), Utxo(1, 30_000_000), 2_000_000).AddOutput(PostAlonzoTransactionOutput.Create(PayAddress, Lovelace.Create(1)));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("Output 1 holds 1 lovelace", error.Message, StringComparison.Ordinal);
    }

    // Each language that is run adds its view, a spend or a mint alike.
    [Theory]
    [InlineData(new[] { 2, 3 }, true)]
    [InlineData(new[] { 1, 2 }, false)]
    [InlineData(new[] { 1, 2, 3 }, false)]
    public async Task EveryLanguageRunGetsItsView(int[] versions, bool mint)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        PostMaryTransaction tx = Modern(await LanguageSpend(pp, versions, mint).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, versions), tx.Body.ScriptDataHash?.ToArray());
    }

    // A script that is supplied and not run adds no view, listed after the V3 script that is run or before it.
    [Fact]
    public async Task AProvidedScriptThatIsNotRunAddsNoView()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        PostMaryTransaction tx = Modern(await LanguageSpend(pp, [3]).ProvideScript(CliProgram(2)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
    }

    [Fact]
    public async Task AnUnusedScriptProvidedFirstAddsNoView()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        PostMaryTransaction tx = Modern(await LanguageSpend(pp, [3], first: CliProgram(2)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
    }

    // The same through Finalize: a reference input carries a V2 script that is not run beside the V3 witness script that is.
    [Fact]
    public async Task AReferenceScriptThatIsNotRunAddsNoView()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        ResolvedInput carrier = new(TransactionInput.Create(new TxId([.. Enumerable.Repeat((byte)0x44, 32)]), 0),
            new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(2_000_000)).WithScriptRef(CliProgram(2)).Build());
        TransactionBuilder builder = TransactionBuilder.Create(pp).AddInput(new InputBuilder(input.Outref, input.Output).PlutusScriptInlineDatum(script, PlutusInt.Create(42)))
            .AddReferenceInput(carrier.Outref).AddOutput(new OutputBuilder(Recipient, Lovelace.Create(2_000_000)));
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input, collateral, carrier])).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps))
            .Finalize(builder, Recipient, [input], [input, collateral, carrier], [collateral], [], cancellationToken: TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Finalize asked for a rebuild."));
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
    }

    // The ledger hashes A0, the datums and A0 when a transaction has witness datums and no redeemers.
    [Fact]
    public async Task DatumsWithoutRedeemersAreHashed()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        PlutusData datum = PlutusInt.Create(42);
        TransactionOutput hashed = new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(2_000_000)).WithDatumHash(new DatumHash(HashUtil.Blake2b256(CborSerializer.Serialize(datum)))).Build();
        PostMaryTransaction tx = Modern(await Transfer(pp, Utxo(1, 30_000_000), 2_000_000).AddOutput(hashed).ProvideDatum(datum).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage), tx.Body.ScriptDataHash?.ToArray());
    }

    [Fact]
    public async Task AUsedLanguageNeedsItsCostModel()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        ProtocolParams withoutV3 = pp with { CostModelsForScriptLanguage = new CostMdls(null, pp.CostModelsForScriptLanguage?.PlutusV2, null) };
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ScriptSpend(withoutV3, input, collateral, script, (_, _, _) => Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Plutus V3", error.Message, StringComparison.Ordinal);
    }

    // No redeemers, no datums and no Plutus script: the ledger expects no hash, and an empty script list is no error.
    [Fact]
    public void NoRedeemersDatumsOrLanguageSetsNoHash()
    {
        TransactionBuilder builder = Low(fixture.Pp(fixture.Row("F01")), Utxo(1, 5_000_000), 2_000_000).ComputeAndSetScriptDataHash([]);
        Assert.Null(builder.Build().Body.ScriptDataHash?.ToArray());
    }

    // The ledger's CDDL examples (conway.cddl:588-599): an all-zero V1 model of 166 costs, and a V2 one of 175.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ViewsAreTheCddlsExamples(int version)
    {
        long[] costs = new long[version == 1 ? 166 : 175];
        byte[] zeros = new byte[costs.Length];
        CostMdls models = version == 1 ? new CostMdls(CborList.Create(costs), null, null) : new CostMdls(null, CborList.Create(costs), null);
        byte[] expected = version == 1 ? [0xa1, 0x41, 0x00, 0x58, 0xa8, 0x9f, .. zeros, 0xff] : [0xa1, 0x01, 0x98, 0xaf, .. zeros];
        Assert.Equal(expected, TransactionBuilderExtensions.LanguageViews(models, 1 << (version - 1)));
    }

    // The view of V4 has the form of V2's and V3's (cardano-ledger 48bf9494a9, Alonzo/PParams.hs:550-585). The hash of the redeemers, the datums and the view is made with coreutils' b2sum -l 256.
    [Fact]
    public void AV4ViewIsHashed()
    {
        TransactionBuilder builder = TransactionBuilder.Create(fixture.Pp(fixture.Row("F01")) with { CostModelsForScriptLanguage = V4Costs })
            .AddPlutusData(PlutusInt.Create(42)).SetRedeemers(RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(
                [KeyValuePair.Create(RedeemerKey.Create(0, 0), RedeemerValue.Create(PlutusInt.Create(1), ExUnits.Create(100, 8000)))])))
            .ComputeAndSetScriptDataHash([V4]);
        Assert.Equal("A10383010203", Convert.ToHexString(TransactionBuilderExtensions.LanguageViews(V4Costs, 8)));
        Assert.Equal("48acac6ec0a145f9d048bad0dd5d08ca94ae6041e62bfe5b101f1fb36e485871", builder.BuildBody().ScriptDataHash.ToString());
    }

    // The Conway form takes a V4 script by reference. The built-in evaluator does not run it, and its error names the way out; with given units the hash covers the V4 view.
    [Fact]
    public async Task AV4ReferenceScriptNeedsGivenUnits()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, _, _) = ScriptVector();
        ResolvedInput locked = new(input.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes((byte[])[0x70, .. V4.Hash().AsSpan()]), input.Output.Amount,
            InlineDatumOption.From(PlutusInt.Create(42)), new CborEncodedValue(CborSerializer.Serialize(V4))));
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp with { CostModelsForScriptLanguage = V4Costs }, [locked, collateral])).AddInput(locked, PlutusInt.Create(42))
            .PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient).ProvideCollateral([collateral]);
        NotSupportedException error = await Assert.ThrowsAsync<NotSupportedException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains("UseEvaluator", error.Message, StringComparison.Ordinal);
        PostMaryTransaction tx = Modern(await builder.UseEvaluator((_, _, _) => Result(1_000, 200_000)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HashUtil.Blake2b256([.. tx.Witnesses.Redeemers?.Raw.ToArray() ?? [], 0xa1, 0x03, 0x83, 1, 2, 3]), tx.Body.ScriptDataHash?.ToArray());
    }

    private static readonly Script V4 = PlutusV4Script.Create(Convert.FromHexString("4701000022220011"));
    private static readonly CostMdls V4Costs = new(null, null, null, CborList.Create<long>([1, 2, 3], isIndefinite: true));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingOrOscillatingEvaluationThrows(bool oscillates)
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        int calls = 0;
        TxBuilder builder = ScriptSpend(pp, input, collateral, script, (_, _, _) => oscillates
            ? Result(units.Mem + ((ulong)(++calls % 2) * 100_000), units.Steps)
            : Task.FromResult<IReadOnlyList<EvaluationResult>>([]));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(oscillates ? "script units did not settle" : "(0, 0)", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateOrUnknownEvaluationPointerThrows(bool duplicate)
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        TxBuilder builder = ScriptSpend(pp, input, collateral, script, (_, _, _) => Task.FromResult<IReadOnlyList<EvaluationResult>>(
            [new(0, 0, new(units.Mem, units.Steps)), new(0, duplicate ? 0UL : 1UL, new(units.Mem, units.Steps))]));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(duplicate ? "(0, 0)" : "(0, 1)", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(10_000_000UL)]
    public async Task OutputsKeepRequestedCoinOrUseTheirOwnMinimum(ulong amount)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionOutput txOutput = (await Transfer(pp, Utxo(1, 30_000_000), amount).CompleteAsync(TestContext.Current.CancellationToken)).Body.Outputs.First();
        TransactionOutput lowOutput = Low(pp, Utxo(1, 30_000_000), amount).Outputs[0];
        TransactionOutput templateOutput = new OutputOptions { To = "p", Amount = Lovelace.Create(amount) }
            .BuildOutput(new Dictionary<string, string> { ["p"] = Recipient }, pp.AdaPerUTxOByte!.Value);
        TransactionOutput[] outputs = [txOutput, lowOutput, templateOutput];
        Assert.All(outputs, output => _ = Assert.IsType<AlonzoTransactionOutput>(output.Value));
        foreach (TransactionOutput output in outputs)
        {
            Assert.Equal(Math.Max(amount, FeeEngine.MinLovelace(output, pp.AdaPerUTxOByte!.Value)), output.Amount.Lovelace);
        }
    }

    [Fact]
    public void FixedFeeMustCoverItsOwnQuote()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(1, 30_000_000);
        const ulong fixedFee = 10;
        TransactionBuilder low = Low(pp, input, 2_000_000).SetFee(fixedFee);
        PostMaryTransaction atFixedFee = Sign(low.Build());
        ulong required = FeeEngine.LinearFee(DraftSize.EncodedLength(atFixedFee.Body) + DraftSize.LedgerOverhead(atFixedFee, 0), pp);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => low.CalculateFee([], defaultFee: fixedFee));
        Assert.Contains(required.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
        ulong valid = FeeEngine.MinFee(atFixedFee, pp) + 1_000;
        _ = low.CalculateFee([], defaultFee: valid);
        Assert.Equal(valid, low.Fee);
    }

    [Theory]
    [InlineData(0UL, false)]
    [InlineData(300_000UL, true)]
    public void SuppliedAdaDustIsAbsorbedOnlyWhenFeeIsFree(ulong fixedFee, bool throws)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        const ulong budget = 1_000_000;
        TransactionBuilder low = Low(pp, Utxo(1, 5_000_000), 2_000_000)
            .AddOutput(new OutputBuilder(Recipient, Lovelace.Create(budget)).AsChange());
        if (throws)
        {
            Assert.Throws<InvalidOperationException>(() => low.CalculateFee([], defaultFee: fixedFee));
        }
        else
        {
            _ = low.CalculateFee([]);
            Assert.Null(low.ChangeOutputIndex);
            Assert.Equal(budget, low.Fee);
        }
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(low.Build().Witnesses.Value);
        Assert.Null(witnesses.VKeyWitnesses);
        Assert.Null(witnesses.BootstrapWitnesses);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingSignaturesRejectedWithoutMutation(bool bootstrap)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder low = Low(pp, Utxo(1, 5_000_000), 2_000_000).SetFee(300_000);
        _ = bootstrap ? low.AddBootstrapWitness(Bootstrap()) : low.AddVKeyWitness(VKeyWitness.Create(new byte[32], new byte[64]));
        byte[] before = CborSerializer.Serialize(low.Build());
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => low.CalculateFee([]));
        Assert.Equal("sign after the fee is set", error.Message);
        Assert.Equal(before, CborSerializer.Serialize(low.Build()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AShortPoolIsTriedInsteadOfTakenAsProofOfInsufficiency(bool tokens)
    {
        const ulong payment = 2_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { MinFeeA = 0, MinFeeB = 200_000 };
        MultiAssetOutput assets = Assert.IsType<LovelaceWithMultiAsset>(fixture.Tx(fixture.Row("F03")).Body.Outputs.Last().Amount.Value).MultiAsset;
        OutputValue Value(ulong coin) => tokens ? LovelaceWithMultiAsset.Create(coin, assets) : Lovelace.Create(coin);
        TransactionOutput shape = TransactionBuilder.Create(pp).AddOutput(new OutputBuilder(Recipient, Value(1_000_000))).Outputs[0];
        ulong min = FeeEngine.MinLovelace(shape, pp.AdaPerUTxOByte!.Value);
        ResolvedInput input = Utxo(1, payment + 200_000 + min - 2);
        input = new(input.Outref, PostAlonzoTransactionOutput.Create(PayAddress, Value(input.Output.Amount.Lovelace)));
        ResolvedInput[] pool = [Utxo(2, 1), Utxo(3, 1)];
        PostMaryTransaction tx = Modern(await Transfer(pp, input, payment).AddUnspentOutputs(pool).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3, tx.Body.Inputs.Count());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
        AssertConservation(tx, input.Output.Amount.Lovelace + 2);
        if (tokens)
        {
            Assert.IsType<LovelaceWithMultiAsset>(tx.Body.Outputs.Last().Amount.Value);
        }
        PostAlonzoTransactionWitnessSet ws = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        Assert.Null(ws.VKeyWitnesses);
        Assert.Null(ws.BootstrapWitnesses);
    }

    [Fact]
    public void NoBudgetStillSynchronizesCollateralIntegers()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        ResolvedInput spend = Utxo(1, 5_000_000), collateral = Utxo(2, 2_000_000);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddCollateral(collateral.Outref).SetTotalCollateral(300_000)
            .SetCollateralReturn(PostAlonzoTransactionOutput.Create(PayAddress, Lovelace.Create(1_700_000)));
        _ = b.CalculateFee([], resolvedInputs: [spend], availableInputs: [collateral]);
        PostMaryTransaction tx = Modern(b.Build());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), b.Fee);
        ulong required = FeeEngine.RequiredCollateral(b.Fee, pp.CollateralPercentage!.Value);
        Assert.Equal(required, tx.Body.TotalCollateral);
        Assert.Equal(collateral.Output.Amount.Lovelace - required, tx.Body.CollateralReturn!.Value.Amount.Lovelace);
    }

    // A collateral return without a total, as the documentation of CalculateFee advises: the price writes both.
    [Fact]
    public void AReturnWithoutATotalGetsBothCollateralIntegers()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        ResolvedInput spend = Utxo(1, 5_000_000), collateral = Utxo(2, 2_000_000);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddCollateral(collateral.Outref)
            .SetCollateralReturn(PostAlonzoTransactionOutput.Create(PayAddress, Lovelace.Create(2_000_000)));
        _ = b.CalculateFee([], resolvedInputs: [spend, collateral]);
        PostMaryTransaction tx = Modern(b.Build());
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), b.Fee);
        ulong required = FeeEngine.RequiredCollateral(b.Fee, pp.CollateralPercentage!.Value);
        Assert.Equal(required, tx.Body.TotalCollateral);
        Assert.Equal(collateral.Output.Amount.Lovelace - required, tx.Body.CollateralReturn!.Value.Amount.Lovelace);
    }

    [Fact]
    public void TokenBearingChangeCannotBeAbsorbed()
    {
        JsonElement row = fixture.Row("F03");
        MultiAssetOutput assets = Assert.IsType<LovelaceWithMultiAsset>(fixture.Tx(row).Body.Outputs.Last().Amount.Value).MultiAsset;
        TransactionBuilder b = Low(fixture.Pp(row), Utxo(1, 5_000_000), 2_000_000);
        _ = b.AddOutput(PostAlonzoTransactionOutput.Create(PayAddress, LovelaceWithMultiAsset.Create(1, assets)));
        b.ChangeOutputIndex = 1;
        Assert.Throws<InvalidOperationException>(() => b.CalculateFee([]));
        PostAlonzoTransactionWitnessSet ws = b.BuildWitnessSet();
        Assert.Null(ws.VKeyWitnesses);
        Assert.Null(ws.BootstrapWitnesses);
    }

    [Fact]
    public void NativeMintUsesOnlyKeysFromNeededScripts()
    {
        JsonElement row = fixture.Row("F11");
        ProtocolParams pp = fixture.Pp(row);
        NativeScript mint = ScriptPubKey.Create(new KeyHash(Enumerable.Repeat((byte)0x11, 28).ToArray()));
        ScriptPubKey unused = ScriptPubKey.Create(new KeyHash(Enumerable.Repeat((byte)0x22, 28).ToArray()));
        ResolvedInput spend = NativeReference(Utxo(1, 5_000_000), mint), reference = NativeReference(Utxo(2, 5_000_000), unused);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddReferenceInput(reference.Outref)
            .AddMint(MintBuilder.Create().AddToken(PolicyId.Parse(mint.HashHex()), "00", 1).Build());
        _ = b.CalculateFee([], resolvedInputs: [spend, reference]);
        ulong size = FeeEngine.ReferenceScriptSize([spend.Outref], [reference.Outref], [spend, reference]);
        Assert.Equal(FeeEngine.MinFee(Sign(b.Build(), 2), pp, referenceScriptSize: size), b.Fee);
    }

    [Fact]
    public void NativeMintNeedsBothKeysFromADefiniteNestedScript()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F11"));
        NativeScript script = ScriptAll.Create(CborList.Create<NativeScript>(
            [ScriptPubKey.Create(new KeyHash(Key(0x11))), ScriptPubKey.Create(new KeyHash(Key(0x22)))]));
        ResolvedInput spend = NativeReference(Utxo(1, 5_000_000), script);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddMint(MintBuilder.Create().AddToken(PolicyId.Parse(script.HashHex()), "00", 1).Build());
        _ = b.CalculateFee([], resolvedInputs: [spend]);
        ulong size = FeeEngine.ReferenceScriptSize([spend.Outref], [], [spend]);
        Assert.Equal(FeeEngine.MinFee(Sign(b.Build(), 3), pp, referenceScriptSize: size), b.Fee);
    }

    private static byte[] Key(byte b) => [.. Enumerable.Repeat(b, 28)];

    private static ResolvedInput NativeReference(ResolvedInput input, NativeScript script) => new(input.Outref,
        PostAlonzoTransactionOutput.Create(PayAddress, input.Output.Amount, scriptRef: new CborEncodedValue(CborSerializer.Serialize(MultiSigScript.Create(script)))));

    [Fact]
    public async Task ByronUsesTheInputAddressAttributes()
    {
        JsonElement row = fixture.Row("F01b");
        PostMaryTransaction seed = fixture.Tx(row);
        string inputPath = Text(row, "utxo");
        using JsonDocument entries = JsonDocument.Parse(fixture.Vectors.Bytes(inputPath));
        JsonElement entry = entries.RootElement.EnumerateObject().Single().Value;
        AddressBytes address = new(CborSerializer.Serialize(ByronAddress.FromBase58(Text(entry, "address"))));
        ResolvedInput input = new(seed.Body.Inputs.Single(), PostAlonzoTransactionOutput.Create(address,
            Lovelace.Create(Number(entry.GetProperty("value"), "lovelace"))));
        ProtocolParams pp = fixture.Pp(row);
        PostMaryTransaction result = Modern(await Transfer(pp, input, 2_000_000).CompleteAsync(TestContext.Current.CancellationToken));
        PostAlonzoTransactionWitnessSet ws = Assert.IsType<PostAlonzoTransactionWitnessSet>(result.Witnesses.Value);
        BootstrapWitness real = Assert.Single(Assert.IsType<PostAlonzoTransactionWitnessSet>(seed.Witnesses.Value).BootstrapWitnesses!.Value);
        PostMaryTransaction signed = PostMaryTransaction.Create(result.Body, PostAlonzoTransactionWitnessSet.Create(bootstrapWitnesses: CborList.Create([real], hasSetTag: true)),
            result.IsValid, result.AuxiliaryData);
        Assert.Null(ws.BootstrapWitnesses);
        Assert.Equal(FeeEngine.MinFee(signed, pp), result.Body.Fee);
    }

    [Fact]
    public void ReselectsCollateralEvenIfItsGrowthIsSmallerThanTheRequest()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09")) with { MinFeeA = 0, MinFeeB = 200_000 };
        ulong total = FeeEngine.RequiredCollateral(pp.MinFeeB!.Value, pp.CollateralPercentage!.Value);
        TransactionOutput template = new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(1_000_000)).Build();
        ulong minReturn = FeeEngine.MinLovelace(template, pp.AdaPerUTxOByte!.Value);
        ResolvedInput spend = Utxo(1, 5_000_000), shortCollateral = Utxo(2, total + minReturn - 1), sufficient = Utxo(3, total + minReturn);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddCollateral(shortCollateral.Outref).SetTotalCollateral(total)
            .SetCollateralReturn(new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(minReturn - 1)).Build());
        _ = b.CalculateFee([], resolvedInputs: [spend, shortCollateral], availableInputs: [sufficient]);
        PostMaryTransaction tx = Modern(b.Build());
        Assert.True(SameOutref(sufficient.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        TransactionOutput actual = tx.Body.CollateralReturn!.Value;
        Assert.Equal(FeeEngine.MinLovelace(actual, pp.AdaPerUTxOByte!.Value), actual.Amount.Lovelace);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), b.Fee);
    }

    [Fact]
    public async Task SpendingRepairRepricesWhenCollateralSetStaysTheSame()
    {
        (ProtocolParams parameters, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = 200_000, ExecutionCosts = ExUnitPrices.Create(new(0, 1), new(0, 1)) };
        TransactionOutput model = new OutputBuilder(collateral.Output.Address.ToArray(), Lovelace.Create(1_000_000)).Build();
        ulong minReturn = FeeEngine.MinLovelace(model, pp.AdaPerUTxOByte!.Value);
        ulong required = FeeEngine.RequiredCollateral(pp.MinFeeB!.Value, pp.CollateralPercentage!.Value);
        const ulong payment = 2_000_000;
        ResolvedInput spend = new(input.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(input.Output.Address),
            Lovelace.Create(payment + 200_000), Assert.IsType<PostAlonzoTransactionOutput>(input.Output.Value).Datum));
        ResolvedInput tight = new(collateral.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(collateral.Output.Address),
            Lovelace.Create(required + minReturn)));
        TransactionBuilder draftBuilder = Low(pp, spend, payment).AddCollateral(tight.Outref).SetTotalCollateral(0)
            .SetCollateralReturn(new OutputBuilder(tight.Output.Address.ToArray(), tight.Output.Amount).Build())
            .AddOutput(new OutputBuilder(Recipient, Lovelace.Create(200_000)).AsChange());
        FeeDraft draft = TransactionBuilderExtensions.PrepareStructure(draftBuilder, [spend, tight], new FeeInputs(Budget: 200_000), 0);
        Assert.Equal(FeeStatus.SpendingShort | FeeStatus.CollateralShort, FeeSolver.Solve(draft).Status);
        ResolvedInput additional = Utxo(0xf1, 1_000_000);
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, spend, tight, script, (_, _, _) => Result(0, 0))
            .AddUnspentOutputs([additional]).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(tx.Body.Inputs, i => SameOutref(i, additional.Outref));
        Assert.True(SameOutref(tight.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        TransactionOutput returned = tx.Body.CollateralReturn!.Value;
        Assert.Equal(FeeEngine.MinLovelace(returned, pp.AdaPerUTxOByte!.Value), returned.Amount.Lovelace);
        Assert.Equal(FeeEngine.MinFee(Sign(tx, 2), pp), tx.Body.Fee);
        AssertConservation(tx, spend.Output.Amount.Lovelace + additional.Output.Amount.Lovelace);
    }

    [Fact]
    public async Task ScriptTemplateSettlesOnItsSignedQuote()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        string payer = CliSnapshotProvider.Bech32(collateral.Output);
        int calls = 0;
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [collateral]))
            .SetChangeAddress(payer)
            .AddInput((options, ignored) =>
            {
                options.Id = "spent";
                options.Utxo = input;
                _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(42));
            })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddPlutusScript(script))
            .UseEvaluator((_, resolved, _) =>
            {
                _ = resolved.ToDictionary(u => (u.Outref.TransactionId.ToString(), u.Outref.Index));
                return Result(++calls == 1 ? units.Mem : units.Mem + 1, units.Steps);
            })
            .Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.Equal(3, calls);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // Collateral of ADA alone with room for a return over its minimum at a fee of 0, but not at the fee, is taken whole as the total collateral with no return;
    // collateral that holds tokens must return them, so the same coin with tokens is still refused.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CalculateFeeTakesCollateralTooSmallForAReturnWholeOnlyWhenItIsAdaAlone(bool tokens)
    {
        (ProtocolParams pp, ResolvedInput spend, _, PlutusV3Script script, _) = ScriptVector();
        ulong minReturn = FeeEngine.MinLovelace(new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(1_000_000)).Build(), pp.AdaPerUTxOByte!.Value);
        MultiAssetOutput assets = Assert.IsType<LovelaceWithMultiAsset>(fixture.Tx(fixture.Row("F03")).Body.Outputs.Last().Amount.Value).MultiAsset;
        ResolvedInput tooSmall = tokens ? new(Utxo(0xc1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, LovelaceWithMultiAsset.Create(minReturn + 1, assets)))
            : Utxo(0xc1, minReturn + 1);
        TransactionBuilder b = Low(pp, spend, 2_000_000)
            .AddPlutusScript(script)
            .SetRedeemers(RedeemerMap.Create(CborMap<RedeemerKey, RedeemerValue>.Create(new Dictionary<RedeemerKey, RedeemerValue>
            {
                [RedeemerKey.Create(0, 0)] = RedeemerValue.Create(PlutusInt.Create(42), ExUnits.Create(0, 0))
            })));
        if (tokens)
        {
            InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
                b.CalculateFee([script], resolvedInputs: [spend], availableInputs: [tooSmall]));
            Assert.Equal("Insufficient collateral funds.", error.Message);
            return;
        }
        _ = b.CalculateFee([script], resolvedInputs: [spend], availableInputs: [tooSmall]);
        PostMaryTransaction tx = Modern(b.Build());
        Assert.True(SameOutref(tooSmall.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        Assert.Null(tx.Body.CollateralReturn);
        Assert.Equal(minReturn + 1, tx.Body.TotalCollateral);
    }

    // In CompleteAsync the same coin is taken whole when it is the only collateral given, but not in the pool beside a named key input: every choice that leaves a return
    // comes first.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteAsyncTakesCollateralWholeOnlyWhenNoChoiceLeavesAReturn(bool alone)
    {
        (ProtocolParams parameters, ResolvedInput input, _, PlutusV3Script script, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = 200_000, ExecutionCosts = ExUnitPrices.Create(new(0, 1), new(0, 1)) };
        ulong minReturn = FeeEngine.MinLovelace(new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(1_000_000)).Build(), pp.AdaPerUTxOByte!.Value);
        ResolvedInput small = Utxo(0xc1, minReturn + 1), named = Utxo(0xc2, 20_000_000);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [input, named, small]))
            .AddInput(input, PlutusInt.Create(42))
            .AddInput(named)
            .PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient)
            .ProvideScript(script)
            .UseEvaluator((_, _, _) => Result(0, 0));
        PostMaryTransaction tx = Modern(await (alone ? builder.ProvideCollateral([small]) : builder.AddUnspentOutputs([small])).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.True(SameOutref((alone ? small : named).Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        Assert.Equal(alone, tx.Body.CollateralReturn is null);
    }

    [Theory]
    [InlineData(1, 200_000UL)]
    [InlineData(3, 1_500_000UL)]
    public async Task CollateralRepairFallsBackToTokenBearingInputWhenAdaOnlyFails(int adaCount, ulong fee)
    {
        (ProtocolParams parameters, ResolvedInput input, _, PlutusV3Script script, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = fee, MaxCollateralInputs = 3, ExecutionCosts = ExUnitPrices.Create(new(0, 1), new(0, 1)) };
        MultiAssetOutput assets = Assert.IsType<LovelaceWithMultiAsset>(fixture.Tx(fixture.Row("F03")).Body.Outputs.Last().Amount.Value).MultiAsset;
        List<ResolvedInput> adaOnly = [.. Enumerable.Range(0, adaCount).Select(i => Utxo((byte)(0xc2 + i), 1_000_000))];
        ResolvedInput tokenBearing = new(Utxo(0xc5, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, LovelaceWithMultiAsset.Create(10_000_000, assets)));
        List<ResolvedInput> collateralPool = [.. adaOnly, tokenBearing];
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input, .. collateralPool]))
            .AddInput(input, PlutusInt.Create(42))
            .PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient)
            .ProvideScript(script)
            .ProvideCollateral(collateralPool)
            .UseEvaluator((_, _, _) => Result(0, 0))
            .CompleteAsync(TestContext.Current.CancellationToken));
        Assert.True(SameOutref(tokenBearing.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        TransactionOutput returned = tx.Body.CollateralReturn!.Value;
        Assert.Equal(assets.Raw, Assert.IsType<LovelaceWithMultiAsset>(returned.Amount.Value).MultiAsset.Raw);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    [Fact]
    public async Task AutoSelectedCollateralPoolIsNotMutatedBySpendingCoinSelection()
    {
        (ProtocolParams parameters, ResolvedInput input, _, PlutusV3Script script, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = 400_000, ExecutionCosts = ExUnitPrices.Create(new(0, 1), new(0, 1)) };
        ResolvedInput spend = new(input.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(input.Output.Address),
            Lovelace.Create(1_500_000), Assert.IsType<PostAlonzoTransactionOutput>(input.Output.Value).Datum));
        ResolvedInput u1 = Utxo(0xd1, 1_300_000), u2 = Utxo(0xd2, 1_300_000);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [spend, u1, u2]))
            .AddInput(spend, PlutusInt.Create(42))
            .AddUnspentOutputs([u1, u2])
            .PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient)
            .ProvideScript(script)
            .UseEvaluator((_, _, _) => Result(0, 0))
            .CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value.Count);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
        AssertConservation(tx, 4_100_000);
    }

    [Fact]
    public async Task TemplateSerializesFreshCustomCborSerializableRedeemer()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        string payer = CliSnapshotProvider.Bech32(collateral.Output);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [collateral]))
            .SetChangeAddress(payer)
            .AddInput((options, ignored) =>
            {
                options.Id = "spent";
                options.Utxo = input;
                _ = options.SetRedeemerBuilder(_ => new OutputReference(new TransactionId(new byte[32]), 7));
            })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddPlutusScript(script))
            .UseEvaluator((_, _, _) => Result(units.Mem, units.Steps))
            .Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value);
        PlutusConstr data = Assert.IsType<PlutusConstr>(Assert.Single(redeemers.Value).Value.Data.Value);
        Assert.Equal(7UL, Assert.IsType<PlutusUint64>(data.Fields.ElementAt(1).Value).Value);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // Two script inputs and one other UTxO, of 5 ADA: each redeemer is priced as using nothing until the run on the balanced transaction measures it, so the 5 ADA
    // is enough collateral and no input but the two is spent. Priced as a whole transaction each before that run, the two would ask more than 5.5 ADA of collateral.
    [Fact]
    public async Task ScriptTemplateOfTwoInputsBuildsOnFiveAdaOfCollateral()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, _) = ScriptVector();
        ResolvedInput copy = new(Utxo(0x34, 0).Outref, input.Output);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [collateral]))
            .SetChangeAddress(CliSnapshotProvider.Bech32(collateral.Output))
            .AddInput((options, ignored) =>
            {
                options.Id = "first";
                options.Utxo = input;
                _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(42));
            })
            .AddInput((options, ignored) =>
            {
                options.Id = "second";
                options.Utxo = copy;
                _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(42));
            })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddPlutusScript(script))
            .Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.Equal(2, tx.Body.Inputs.Count());
        Assert.DoesNotContain(tx.Body.Inputs, spent => SameOutref(spent, collateral.Outref));
        Assert.True(SameOutref(collateral.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // A mint on a key's one UTxO of 20 ADA, named as the input: with no other UTxO in the wallet that UTxO is the collateral too, as the ledger allows;
    // with another UTxO of 5 ADA in the wallet, that one is the collateral, as before.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AMintOnANamedInputTakesTheWalletsCollateralElseTheInput(bool anotherUtxo)
    {
        (ProtocolParams pp, _, _, _, ExUnits units) = ScriptVector();
        Script policy = CliProgram(3);
        ResolvedInput mine = Utxo(1, 20_000_000), pooled = Utxo(2, 5_000_000);
        List<ResolvedInput> wallet = anotherUtxo ? [mine, pooled] : [mine];
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, wallet)).From(Recipient).AddInput(mine).SetChangeAddress(Recipient)
            .AddMint(PolicyId.Parse(policy.HashHex()), new() { ["00"] = 1 }, policy, PlutusInt.Create(0))
            .UseEvaluator((candidate, _, _) => Answers(candidate, units)).CompleteAsync(TestContext.Current.CancellationToken));
        ResolvedInput collateral = anotherUtxo ? pooled : mine;
        Assert.True(SameOutref(mine.Outref, Assert.Single(tx.Body.Inputs)));
        Assert.True(SameOutref(collateral.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        Assert.Equal(FeeEngine.RequiredCollateral(tx.Body.Fee, pp.CollateralPercentage!.Value), tx.Body.TotalCollateral);
        Assert.Equal(collateral.Output.Amount.Lovelace - tx.Body.TotalCollateral!.Value, tx.Body.CollateralReturn!.Value.Amount.Lovelace);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
        AssertConservation(tx, mine.Output.Amount.Lovelace);
    }

    // A named input at a script's address is never collateral: a script spend of 20 ADA with nothing else in the wallet is still refused.
    [Fact]
    public async Task ANamedScriptInputIsNeverCollateral()
    {
        (ProtocolParams pp, ResolvedInput input, _, PlutusV3Script script, ExUnits units) = ScriptVector();
        ResolvedInput locked = new(input.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(input.Output.Address), Lovelace.Create(20_000_000),
            Assert.IsType<PostAlonzoTransactionOutput>(input.Output.Value).Datum));
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [locked])).AddInput(locked, PlutusInt.Create(42)).PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient).ProvideScript(script).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Insufficient collateral funds.", error.Message);
    }

    // A script that only a pre-build hook brings, on a template whose input pays for the outputs: the payers' other UTxO is offered as collateral, as for a config's script.
    [Fact]
    public async Task AScriptThatOnlyAHookMintsTakesTheWalletsOtherUtxoAsCollateral()
    {
        (ProtocolParams pp, _, _, _, ExUnits units) = ScriptVector();
        Script policy = CliProgram(3);
        ResolvedInput paying = Utxo(1, 10_000_000), other = Utxo(2, 20_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [paying, other]))
            .SetChangeAddress(Recipient)
            .AddInput((options, _) => options.Utxo = paying)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddMint(PolicyId.Parse(policy.HashHex()), "00", 1, policy, PlutusInt.Create(0)))
            .UseEvaluator((candidate, _, _) => Answers(candidate, units))
            .Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.True(SameOutref(paying.Outref, Assert.Single(tx.Body.Inputs)));
        Assert.True(SameOutref(other.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // Four inputs of 2 ADA named and nothing else, with units that grow on each run: the collateral grows from one of them to two, three and four, a repair
    // each, and the build settles on all four.
    [Fact]
    public async Task CollateralGrowsOverTheNamedInputsAsTheUnitsGrow()
    {
        (ProtocolParams parameters, _, _, _, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = 200_000, MaxCollateralInputs = 4, ExecutionCosts = ExUnitPrices.Create(new(1, 1), new(0, 1)) };
        Script policy = CliProgram(3);
        ulong minReturn = FeeEngine.MinLovelace(new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(1_000_000)).Build(), pp.AdaPerUTxOByte!.Value);
        ulong[] units = [UnitsFor(3_000_000), UnitsFor(5_000_000), UnitsFor(7_000_000)];
        List<ResolvedInput> named = [.. Enumerable.Range(1, 4).Select(id => Utxo((byte)id, 2_000_000))];
        int calls = 0;
        PostMaryTransaction tx = Modern(await named.Aggregate(new TxBuilder(new CliSnapshotProvider(pp, named)), (builder, input) => builder.AddInput(input))
            .SetChangeAddress(Recipient).AddMint(PolicyId.Parse(policy.HashHex()), new() { ["00"] = 1 }, policy, PlutusInt.Create(0))
            .UseEvaluator((candidate, _, _) => Answers(candidate, ExUnits.Create(units[Math.Min(calls++, 2)], 0))).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(4, Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value.Count);
        Assert.Equal(pp.MinFeeB!.Value + units[2], tx.Body.Fee);
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);

        // The memory units at which the collateral and its return come to the given coin, at a fee of the minimum and one lovelace per unit.
        ulong UnitsFor(ulong need) => ((need - minReturn) * 100 / pp.CollateralPercentage!.Value) - pp.MinFeeB!.Value;
    }

    // A payer at a script's address offers no collateral, as the ledger takes none there: a spend of the script's UTxO with only its other UTxO beside it is refused.
    [Fact]
    public async Task APayerAtAScriptsAddressOffersNoCollateral()
    {
        (ProtocolParams pp, ResolvedInput input, _, PlutusV3Script script, ExUnits units) = ScriptVector();
        ResolvedInput other = new(Utxo(0x35, 0).Outref, input.Output);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [input, other])).From(CliSnapshotProvider.Bech32(input.Output)).AddInput(input, PlutusInt.Create(42))
            .PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient).ProvideScript(script).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Insufficient collateral funds.", error.Message);
    }

    // A template's input that a key locks, at an address that neither pays nor takes the change, and a change address that holds nothing: a script that a hook
    // mints takes that input as its collateral.
    [Fact]
    public async Task ATemplateTakesItsInputAsCollateralWhenItsPayersHaveNone()
    {
        (ProtocolParams pp, _, _, _, ExUnits units) = ScriptVector();
        Script policy = CliProgram(3);
        ResolvedInput named = Utxo(1, 20_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [named]))
            .SetChangeAddress(OtherRecipient)
            .AddInput((options, _) => options.Utxo = named)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddMint(PolicyId.Parse(policy.HashHex()), "00", 1, policy, PlutusInt.Create(0)))
            .UseEvaluator((candidate, _, _) => Answers(candidate, units))
            .Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.True(SameOutref(named.Outref, Assert.Single(tx.Body.Inputs)));
        Assert.True(SameOutref(named.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        Assert.Equal(FeeEngine.MinFee(Sign(tx), pp), tx.Body.Fee);
    }

    // A pre-build hook names collateral too small for the script, the payers hold nothing more, and the template spends a key's UTxO of another party:
    // that input does not take its place, and the build is refused for its collateral.
    [Fact]
    public async Task AHooksShortCollateralIsNotReplacedByAnotherPartysInput()
    {
        (ProtocolParams pp, _, _, _, ExUnits units) = ScriptVector();
        Script policy = CliProgram(3);
        ResolvedInput theirs = Utxo(1, 20_000_000), small = new(Utxo(2, 0).Outref,
            PostAlonzoTransactionOutput.Create(new AddressBytes(WalletAddress.FromBech32(OtherRecipient).ToBytes()), Lovelace.Create(100_000)));
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [theirs, small]))
            .SetChangeAddress(OtherRecipient)
            .AddInput((options, _) => options.Utxo = theirs)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddMint(PolicyId.Parse(policy.HashHex()), "00", 1, policy, PlutusInt.Create(0)).AddCollateral(small.Outref))
            .UseEvaluator((candidate, _, _) => Answers(candidate, units))
            .Build();
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
        Assert.Equal("Insufficient collateral funds.", error.Message);
    }

    [Fact]
    public async Task ScriptEvaluationSettlesAfterStructureRepairReturnsToEarlierUnits()
    {
        (ProtocolParams parameters, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = 200_000, ExecutionCosts = ExUnitPrices.Create(new(1, 1), new(0, 1)) };
        const ulong payment = 2_000_000, u1 = 10_000, u2 = 20_000;
        ulong minChange = FeeEngine.MinLovelace(new OutputBuilder(Recipient, Lovelace.Create(1_000_000)).Build(), pp.AdaPerUTxOByte!.Value);
        ResolvedInput spend = new(input.Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(input.Output.Address),
            Lovelace.Create(payment + 200_000 + u1 + minChange), Assert.IsType<PostAlonzoTransactionOutput>(input.Output.Value).Datum));
        ResolvedInput bigCollateral = Utxo(0xe1, 10_000_000);
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, spend, bigCollateral, script, (candidate, _, _) =>
            Result(candidate.Body.Outputs.Count() == 2 ? u2 : u1, 0)).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Single(tx.Body.Outputs);
        Assert.Equal(200_000 + u1 + minChange, tx.Body.Fee);
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value);
        Assert.Equal(u1, Assert.Single(redeemers.Value).Value.ExUnits.Mem);
    }

    [Fact]
    public void FixedFeeAcceptsExactZeroChangeBudget()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        const ulong payment = 2_000_000, fixedFee = 300_000;
        ResolvedInput input = Utxo(0xe2, payment + fixedFee);
        TransactionBuilder fromChange = Low(pp, input, payment);
        _ = fromChange.CalculateFee([], defaultFee: fixedFee, changeAddress: Recipient, resolvedInputs: [input]);
        Assert.Null(fromChange.ChangeOutputIndex);
        Assert.Equal(fixedFee, fromChange.Fee);
        AssertConservation(fromChange.Build(), payment + fixedFee);
        const ulong suppliedFee = 1_000_000;
        TransactionBuilder supplied = Low(pp, Utxo(0xe2, payment + suppliedFee), payment).AddOutput(new OutputBuilder(Recipient, Lovelace.Create(suppliedFee)).AsChange());
        _ = supplied.CalculateFee([], defaultFee: suppliedFee);
        Assert.Null(supplied.ChangeOutputIndex);
        Assert.Equal(suppliedFee, supplied.Fee);
        AssertConservation(supplied.Build(), payment + suppliedFee);
        Assert.Throws<InvalidOperationException>(() => Low(pp, Utxo(0xe3, payment + 10), payment)
            .CalculateFee([], defaultFee: 10, changeAddress: Recipient, resolvedInputs: [Utxo(0xe3, payment + 10)]));
    }

    [Fact]
    public void CertificatesVotersAndProposalPoliciesAffectWitnessRequirements()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput spend = Utxo(0xe4, 10_000_000);
        ScriptPubKey policyScript = ScriptPubKey.Create(new KeyHash(Key(0x77)));
        PoolRegistration poolReg = PoolRegistration.Create(new PoolId(Key(0x22)), new Hash32(new byte[32]), 0, 0, new CborRationalNumber(0, 1),
            new RewardAccount((byte[])[0xe0, .. new byte[28]]), CborList.Create([new KeyHash(Key(0x33))]), CborList.Create<Relay>([]), null);
        VotingProcedures votes = new(new Dictionary<Voter, GovActionIdVotingProcedure>
        {
            [Voter.Create(2, new Hash28(Key(0x55)))] = new(new Dictionary<GovActionId, VotingProcedure>
            {
                [GovActionId.Create(new TxId(new byte[32]), 0)] = VotingProcedure.Create(1, null)
            }),
            [Voter.Create(3, new Hash28(Key(0x66)))] = new(new Dictionary<GovActionId, VotingProcedure>
            {
                [GovActionId.Create(new TxId(new byte[32]), 0)] = VotingProcedure.Create(1, null)
            })
        });
        ProposalProcedure proposal = ProposalProcedure.Create(0, new RewardAccount((byte[])[0xe0, .. new byte[28]]),
            TreasuryWithdrawalsAction.Create([], ScriptHash.Parse(((NativeScript)policyScript).HashHex())),
            Anchor.Create("https://example.invalid", new Hash32(new byte[32])));
        TransactionBuilder b = Low(pp, spend, 2_000_000)
            .AddCertificate(StakeDelegation.Create(Credential.Create(0, new Hash28(Key(0x11))), new PoolId(Key(0x99))))
            .AddCertificate(poolReg)
            .AddCertificate(PoolRetirement.Create(new PoolId(Key(0x44)), 10))
            .SetVotingProcedures(votes)
            .AddProposalProcedure(proposal)
            .AddNativeScript(policyScript);
        _ = b.CalculateFee([], resolvedInputs: [spend]);
        Assert.Equal(FeeEngine.MinFee(Sign(b.Build(), 7), pp), b.Fee);
    }

    [Fact]
    public async Task ReindexPreservesUnitsWhenCoinSelectionShiftsScriptInputIndex()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, _) = ScriptVector();
        ResolvedInput scriptInput = new(TransactionInput.Create(new TxId([0x20, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(new AddressBytes(input.Output.Address), Lovelace.Create(1_000_000),
                Assert.IsType<PostAlonzoTransactionOutput>(input.Output.Value).Datum));
        ResolvedInput earlierKey = Utxo(0x01, 5_000_000);
        const ulong expectedMem = 123_456, expectedSteps = 654_321;
        bool sawShiftedUnits = false;
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, scriptInput, collateral, script, (candidate, _, _) =>
        {
            if (candidate.Body.Inputs.Count() == 1)
            {
                return Result(expectedMem, expectedSteps);
            }
            RedeemerMap map = Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(candidate.Witnesses.Value).Redeemers?.Value);
            KeyValuePair<RedeemerKey, RedeemerValue> entry = Assert.Single(map.Value);
            Assert.Equal(1UL, entry.Key.Index);
            sawShiftedUnits = entry.Value.ExUnits.Mem == expectedMem && entry.Value.ExUnits.Steps == expectedSteps;
            return Task.FromResult<IReadOnlyList<EvaluationResult>>([new(0, 1, new(expectedMem, expectedSteps))]);
        }).AddUnspentOutputs([earlierKey]).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.True(sawShiftedUnits);
        Assert.Equal(FeeEngine.MinFee(Sign(tx, 2), pp), tx.Body.Fee);
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
    }

    // F03 matches because its input's tokens are read in the ledger's order (CliUtxo.ReadValue), and a change keeps its inputs' token order.
    [Theory]
    [InlineData("F01")]
    [InlineData("F03")]
    [InlineData("B1")]
    [InlineData("B2")]
    [InlineData("B5")]
    public async Task TransfersWriteTheCliBytes(string id)
    {
        JsonElement row = fixture.Row(id);
        ResolvedInput input = Assert.Single(fixture.Inputs(row));
        TransactionOutput[] outputs = [.. fixture.Tx(row).Body.Outputs];
        PostMaryTransaction built = Modern(await new TxBuilder(new CliSnapshotProvider(fixture.Pp(row), [input])).AddInput(input)
            .PayAssets(CliSnapshotProvider.Bech32(outputs[0]), outputs[0].Amount).SetChangeAddress(CliSnapshotProvider.Bech32(outputs[^1])).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Convert.ToHexStringLower(fixture.Vectors.Bytes(Text(row, "tx"))), Hex(built));
    }

    [Fact]
    public async Task DRepCertificatesWithoutAnAnchorWriteTheLedgerForm()
    {
        JsonElement row = fixture.Row("F14");
        RegDrepCert cli = Assert.IsType<RegDrepCert>(Assert.IsType<ConwayTransactionBody>(fixture.Tx(row).Body.Value).Certificates!.Value.ElementAt(1).Value);
        PostMaryTransaction built = Modern(await new TxBuilder(new CliSnapshotProvider(fixture.Pp(row), [Utxo(0x31, 600_000_000)])).AddInput(Utxo(0x31, 600_000_000))
            .AddRegisterDRep(cli.DRepCredential, cli.Coin).AddUpdateDRep(cli.DRepCredential).SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken));
        Certificate[] certificates = [.. Assert.IsType<ConwayTransactionBody>(built.Body.Value).Certificates!.Value];
        Assert.Equal(Convert.ToHexStringLower(cli.Raw.Span), Convert.ToHexStringLower(certificates[0].Raw.Span));
        Assert.Equal("8312" + Convert.ToHexStringLower(cli.DRepCredential.Raw.Span) + "f6", Convert.ToHexStringLower(certificates[1].Raw.Span));
    }

    [Fact]
    public async Task RegisterDRepWritesTheAnchorGiven()
    {
        JsonElement row = fixture.Row("F14");
        RegDrepCert cli = Assert.IsType<RegDrepCert>(Assert.IsType<ConwayTransactionBody>(fixture.Tx(row).Body.Value).Certificates!.Value.ElementAt(1).Value);
        Anchor anchor = Anchor.Create("https://example.invalid/drep.jsonld", new Hash32(new byte[32]));
        PostMaryTransaction built = Modern(await new TxBuilder(new CliSnapshotProvider(fixture.Pp(row), [Utxo(0x31, 600_000_000)])).AddInput(Utxo(0x31, 600_000_000))
            .AddRegisterDRep(cli.DRepCredential, cli.Coin, anchor).SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken));
        RegDrepCert written = Assert.IsType<RegDrepCert>(Assert.Single(Assert.IsType<ConwayTransactionBody>(built.Body.Value).Certificates!.Value).Value);
        Assert.Equal(Hex(anchor), Hex(written.Anchor!.Value));
    }

    [Fact]
    public async Task UpdateDRepWritesTheAnchorGiven()
    {
        JsonElement row = fixture.Row("F14");
        RegDrepCert cli = Assert.IsType<RegDrepCert>(Assert.IsType<ConwayTransactionBody>(fixture.Tx(row).Body.Value).Certificates!.Value.ElementAt(1).Value);
        Anchor anchor = Anchor.Create("https://example.invalid/drep.jsonld", new Hash32(new byte[32]));
        PostMaryTransaction built = Modern(await new TxBuilder(new CliSnapshotProvider(fixture.Pp(row), [Utxo(0x31, 600_000_000)])).AddInput(Utxo(0x31, 600_000_000))
            .AddUpdateDRep(cli.DRepCredential, anchor).SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken));
        UpdateDrepCert written = Assert.IsType<UpdateDrepCert>(Assert.Single(Assert.IsType<ConwayTransactionBody>(built.Body.Value).Certificates!.Value).Value);
        Assert.Equal(Hex(anchor), Hex(written.Anchor!.Value));
    }

    [Fact]
    public async Task TemplateTransferWritesTheCliBytes()
    {
        JsonElement row = fixture.Row("F01");
        ResolvedInput input = Assert.Single(fixture.Inputs(row));
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(fixture.Pp(row), [input]))
            .SetChangeAddress(CliSnapshotProvider.Bech32(input.Output))
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .Build();
        Assert.Equal(Convert.ToHexStringLower(fixture.Vectors.Bytes(Text(row, "tx"))), Hex(await template(0, TestContext.Current.CancellationToken)));
    }

    [Theory]
    [InlineData("stake registration", -2_000_000L)]
    [InlineData("stake deregistration", 2_000_000L)]
    [InlineData("DRep registration", -500_000_000L)]
    [InlineData("DRep deregistration", 500_000_000L)]
    [InlineData("pool registration", -500_000_000L)]
    [InlineData("pool retirement", 0L)]
    [InlineData("proposal", -1_000_000_000L)]
    [InlineData("donation", -100_000L)]
    [InlineData("withdrawal", 1_000_000L)]
    public async Task CompleteBalancesEveryLedgerTerm(string term, long delta)
    {
        const ulong coin = 2_000_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        Credential credential = Credential.Create(0, new Hash28(Key(0x22)));
        TxBuilder builder = Transfer(pp, Utxo(1, coin), 2_000_000);
        _ = term switch
        {
            "stake registration" => builder.AddRegisterStake(credential),
            "stake deregistration" => builder.AddDeregisterStake(credential),
            "DRep registration" => builder.AddRegisterDRep(credential, 500_000_000),
            "DRep deregistration" => builder.AddUnregisterDRep(credential, 500_000_000),
            "pool registration" => builder.AddRegisterPool(Assert.IsType<PoolRegistration>(
                Assert.Single(Assert.IsType<ConwayTransactionBody>(fixture.Tx(fixture.Row("F15")).Body.Value).Certificates!.Value).Value)),
            "pool retirement" => builder.AddRetirePool(new PoolId(Key(0x22)), 10),
            "proposal" => builder.AddProposal(Assert.Single(Assert.IsType<ConwayTransactionBody>(fixture.Tx(fixture.Row("F16")).Body.Value).ProposalProcedures!.Value)),
            "donation" => builder.SetDonation(100_000),
            "withdrawal" => builder.AddWithdrawal("e0" + new string('3', 56), 1_000_000),
            _ => throw new ArgumentOutOfRangeException(nameof(term))
        };
        AssertConservation(await builder.CompleteAsync(TestContext.Current.CancellationToken), (ulong)((long)coin + delta));
    }

    [Theory]
    [InlineData("F06")]
    [InlineData("F14")]
    [InlineData("F15")]
    [InlineData("F16")]
    public void StoredCliRowsRebalance(string id)
    {
        JsonElement row = fixture.Row(id);
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(fixture.Tx(row).Body.Value);
        ResolvedInput[] inputs = fixture.Inputs(row);
        TransactionOutput[] outputs = [.. ((TransactionBody)body).Outputs];
        TransactionBuilder b = TransactionBuilder.Create(fixture.Pp(row));
        foreach (TransactionInput input in ((TransactionBody)body).Inputs) { _ = b.AddInput(input); }
        foreach (TransactionOutput output in outputs[..^1]) { _ = b.AddOutput(output); }
        if (body.Certificates is { } certs)
        {
            foreach (Certificate certificate in certs) { _ = b.AddCertificate(certificate); }
        }
        if (body.Withdrawals is { } withdrawals) { _ = b.SetWithdrawals(withdrawals); }
        if (body.Mint is { } mint) { _ = b.SetMint(mint); }
        if (body.ProposalProcedures is { } proposals)
        {
            foreach (ProposalProcedure proposal in proposals) { _ = b.AddProposalProcedure(proposal); }
        }
        if (body.TreasuryValue is { } treasury) { _ = b.SetTreasuryValue(treasury); }
        if (body.Donation is { } donation) { _ = b.SetDonation(donation); }
        _ = b.CalculateFee([], changeAddress: CliSnapshotProvider.Bech32(outputs[^1]), resolvedInputs: [.. inputs]);
        PostMaryTransaction tx = Modern(b.Build());
        AssertConservation(tx, outputs.Aggregate(((TransactionBody)body).Fee, (coin, output) => coin + output.Amount.Lovelace));
        Assert.Equal(outputs[^1].Amount.ToAssetList().Order(), tx.Body.Outputs.Last().Amount.ToAssetList().Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteSelectsTokensFromThePool(bool burn)
    {
        const ulong payment = 2_000_000, explicitCoin = 10_000_000, poolCoin = 3_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        NativeScript script = ScriptPubKey.Create(new KeyHash(Key(0x22)));
        string policy = script.HashHex();
        const string name = "00";
        OutputValue assets = ((OutputValue)Lovelace.Create(poolCoin)).WithToken(policy, name, 2);
        ResolvedInput holder = new(Utxo(2, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, assets));
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [holder])).SetChangeAddress(Recipient)
            .AddInput(Utxo(1, explicitCoin)).AddUnspentOutputs([holder]);
        _ = burn ? builder.PayLovelace(Recipient, payment).AddMint(PolicyId.Parse(policy), new() { [name] = -1 }, script)
            : builder.PayAssets(Recipient, ((OutputValue)Lovelace.Create(payment)).WithToken(policy, name, 1));

        PostMaryTransaction tx = Modern(await builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Contains(tx.Body.Inputs, input => SameOutref(input, holder.Outref));
        AssertConservation(tx, explicitCoin + poolCoin);
        long minted = Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Mint?.Value.Single().Value.Value.Single().Value ?? 0;
        ulong tokensOut = tx.Body.Outputs.Aggregate(0UL, (n, output) => n + (output.Amount.QuantityOf(policy, name) ?? 0));
        Assert.Equal((ulong)(2 + minted), tokensOut);
        Assert.Equal(burn ? -1L : 0L, minted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RandomImproveDoesNotRejectAFundedTwoAssetPayment(bool funded)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        OutputValue funds = Policies(funded ? 2 : 1).WithLovelace(20_000_000);
        ResolvedInput wallet = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, funds));
        OutputValue payment = Policies(2).WithLovelace(3_000_000);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [wallet])).SetChangeAddress(Recipient)
            .AddUnspentOutputs([wallet]).UseCoinSelector(CoinSelectionStrategy.RandomImprove).PayAssets(Recipient, payment);
        if (!funded)
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
            Assert.StartsWith("Insufficient spending funds: ", error.Message, StringComparison.Ordinal);
            return;
        }

        PostMaryTransaction tx = Modern(await builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.True(SameOutref(wallet.Outref, Assert.Single(tx.Body.Inputs)));
        AssertConservation(tx, 20_000_000);
        Assert.Equal(funds.ToAssetList().Order(), tx.Body.Outputs.SelectMany(output => output.Amount.ToAssetList()).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemplateBalancesHookAddedSpendingFromTheSnapshot(bool retry)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput specified = Utxo(1, 20_000_000), hooked = Utxo(2, 3_000_000), spare = Utxo(3, 2_500_000);
        CliSnapshotProvider provider = new(pp, [hooked, spare]);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(Recipient)
            .AddInput((options, _) => options.Utxo = specified)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(retry ? 25_000_000UL : 5_000_000UL); })
            .AddPreBuildHook((builder, _, _) => builder.AddInput(hooked.Outref)).Build();

        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        TransactionInput[] expected = retry ? [specified.Outref, hooked.Outref, spare.Outref] : [specified.Outref, hooked.Outref];
        Assert.Equal(expected.Select(Hex).Order(), tx.Body.Inputs.Select(Hex).Order());
        AssertConservation(tx, retry ? 25_500_000UL : 23_000_000UL);
        Assert.Equal(1, provider.UtxoQueries);
        Assert.Equal(1, provider.ParameterQueries);
        Assert.Equal(0, provider.OutrefQueries);
    }

    // Each completion reads the protocol parameters again: the builder completed after its provider's parameters changed prices with the new ones.
    [Fact]
    public async Task EachCompletionReadsTheParametersAgain()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { MinFeeA = 0, MinFeeB = 200_000 };
        ResolvedInput funds = Utxo(1, 20_000_000);
        CliSnapshotProvider provider = new(pp, [funds]);
        TxBuilder builder = new TxBuilder(provider).SetChangeAddress(Recipient).AddUnspentOutputs([funds]).PayLovelace(Recipient, 5_000_000);
        Assert.Equal(200_000UL, Modern(await builder.CompleteAsync(TestContext.Current.CancellationToken)).Body.Fee);
        provider.Parameters = pp with { MinFeeB = 300_000 };
        Assert.Equal(300_000UL, Modern(await builder.CompleteAsync(TestContext.Current.CancellationToken)).Body.Fee);
        Assert.Equal(2, provider.ParameterQueries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemplateRejectsInvalidHookSpendingOutrefs(bool duplicate)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput specified = Utxo(1, 20_000_000);
        CliSnapshotProvider provider = new(pp, []);
        TransactionInput outref = Utxo(duplicate ? (byte)1 : (byte)2, 0).Outref;
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(Recipient)
            .AddInput((options, _) => options.Utxo = specified)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(5_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddInput(outref)).Build();

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
        Assert.StartsWith(duplicate ? "Duplicate spending input " : "Unresolved input ", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, provider.UtxoQueries);
        Assert.Equal(0, provider.OutrefQueries);
    }

    [Fact]
    public async Task TemplateCreditsANormalizedSpendingOutrefOnlyOnce()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput specified = Utxo(1, 20_000_000);
        CliSnapshotProvider provider = new(pp, []);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(Recipient)
            .AddInput((options, _) => options.Utxo = specified)
            .AddInput((options, _) => options.Utxo = specified)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(5_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.SetInputs([builder.Inputs[0]])).Build();

        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.True(SameOutref(specified.Outref, Assert.Single(tx.Body.Inputs)));
        AssertConservation(tx, 20_000_000);
        Assert.Equal(1, provider.UtxoQueries);
        Assert.Equal(0, provider.OutrefQueries);
    }

    [Fact]
    public async Task CompleteDoesNotCreditDuplicateWalletOutrefs()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        OutputValue funds = Policies(1).WithLovelace(10_000_000);
        ResolvedInput first = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, funds));
        ResolvedInput copy = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, funds));
        Assert.True(SameOutref(first.Outref, copy.Outref));
        OutputValue payment = ((OutputValue)Lovelace.Create(3_000_000)).WithToken(Key(1), [0], 2);
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [first])).SetChangeAddress(Recipient)
            .AddUnspentOutputs([first]).AddUnspentOutputs([copy]).PayAssets(Recipient, payment);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("Insufficient spending funds: ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATokenShortfallThrows()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput spend = Utxo(1, 10_000_000);
        OutputValue payment = ((OutputValue)Lovelace.Create(2_000_000)).WithToken(Key(1), [0], 1);
        TransactionBuilder b = TransactionBuilder.Create(pp).AddInput(spend.Outref).AddOutput(new OutputBuilder(Recipient, payment));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            b.CalculateFee([], changeAddress: Recipient, resolvedInputs: [spend]));
        Assert.StartsWith("Insufficient spending funds: short ", error.Message, StringComparison.Ordinal);
        Assert.Contains(" short 1 token: ", error.Message, StringComparison.Ordinal);
        Assert.EndsWith(" from 1 input.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TemplateSelectsAgainFromItsSnapshot(bool covered)
    {
        const ulong fee = 200_000, payment = 2_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { MinFeeA = 0, MinFeeB = fee };
        OutputValue change = Policies(40).WithLovelace(2_000_000);
        ulong min = FeeEngine.MinLovelace(new OutputBuilder(PayAddress.Value.ToArray(), change).Build(), pp.AdaPerUTxOByte!.Value);
        byte[] paidPolicy = Key(41);
        OutputValue paid = ((OutputValue)Lovelace.Create(payment)).WithToken(paidPolicy, [0], 1);
        ulong coin = payment + fee + min - 990_000;
        OutputValue value = change.WithLovelace(coin).WithToken(paidPolicy, [0], 1);
        ResolvedInput a = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, value));
        ResolvedInput b = Utxo(2, covered ? 1_000_000UL : 1UL);
        CliSnapshotProvider provider = new(pp, [a, b]);
        int outputs = 0;
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(Recipient)
            .AddOutput((options, _) => { outputs++; options.To = "change"; options.Amount = paid; })
            .AddPreBuildHook((builder, _, _) =>
            {
                if (outputs == 1) { Assert.True(SameOutref(a.Outref, Assert.Single(builder.Inputs))); }
            }).Build();
        if (covered)
        {
            PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
            Assert.Contains(tx.Body.Inputs, input => SameOutref(input, b.Outref));
            AssertConservation(tx, coin + 1_000_000);
            Assert.Equal(value.ToAssetList().Order(), tx.Body.Outputs.SelectMany(output => output.Amount.ToAssetList()).Order());
            TransactionOutput returned = tx.Body.Outputs.Last();
            Assert.True(returned.Amount.Lovelace >= FeeEngine.MinLovelace(returned, pp.AdaPerUTxOByte!.Value));
            CliSnapshotProvider control = new(pp, [new(a.Outref, PostAlonzoTransactionOutput.Create(PayAddress, value.WithLovelace(coin + 1_000_000)))]);
            _ = await TransactionTemplateBuilder.Create<int>(control).SetChangeAddress(Recipient)
                .AddOutput((options, _) => { options.To = "change"; options.Amount = paid; }).Build()(0, TestContext.Current.CancellationToken);
            Assert.Equal(control.ParameterQueries, provider.ParameterQueries);
        }
        else
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
            Assert.StartsWith("Insufficient spending funds: ", error.Message, StringComparison.Ordinal);
        }
        Assert.Equal(2, outputs);
        Assert.Equal(1, provider.UtxoQueries);
    }

    [Fact]
    public async Task TemplateRetryBuildsRedeemersAtTheNewIndices()
    {
        const ulong fee = 200_000;
        (ProtocolParams parameters, ResolvedInput seed, _, PlutusV3Script script, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = fee, ExecutionCosts = ExUnitPrices.Create(new(0, 1), new(0, 1)) };
        ResolvedInput spent = new(Utxo(0x20, 0).Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(seed.Output.Address),
            Lovelace.Create(1_000_000), Assert.IsType<PostAlonzoTransactionOutput>(seed.Output.Value).Datum));
        OutputValue change = Policies(40).WithLovelace(2_000_000);
        ulong min = FeeEngine.MinLovelace(new OutputBuilder(PayAddress.Value.ToArray(), change).Build(), pp.AdaPerUTxOByte!.Value);
        byte[] paidPolicy = Key(41);
        OutputValue paid = ((OutputValue)Lovelace.Create(2_000_000)).WithToken(paidPolicy, [0], 1);
        OutputValue firstValue = change.WithLovelace(min + fee + 10_000).WithToken(paidPolicy, [0], 1);
        ResolvedInput first = new(Utxo(0x30, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, firstValue));
        ResolvedInput spare = Utxo(0x01, 1_000_000);
        bool sawNewPointer = false;
        List<ulong> hookIndices = [];
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [first, spare]))
            .SetChangeAddress(Recipient)
            .AddInput((options, ignored) =>
            {
                options.Utxo = spent;
                options.Id = "script";
                _ = options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("script").InputIndex));
            })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = paid; })
            .AddPreBuildHook((builder, mapping, ignored) =>
            {
                hookIndices.Add(mapping.GetInput("script").InputIndex);
                _ = builder.AddPlutusScript(script);
            })
            .UseEvaluator((candidate, _, _) =>
            {
                KeyValuePair<RedeemerKey, RedeemerValue> entry = Entry(candidate);
                sawNewPointer |= entry.Key.Index == 1 && Hex(entry.Value.Data) == Hex(PlutusInt.Create(1));
                return Task.FromResult<IReadOnlyList<EvaluationResult>>([new(0, entry.Key.Index, new(0, 0))]);
            }).Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.True(SameOutref(spent.Outref, tx.Body.Inputs.ElementAt(1)));
        Assert.Equal(1UL, Entry(tx).Key.Index);
        Assert.Equal(Hex(PlutusInt.Create(1)), Hex(Entry(tx).Value.Data));
        Assert.Equal([0UL, 1UL], hookIndices);
        Assert.True(sawNewPointer);

        static KeyValuePair<RedeemerKey, RedeemerValue> Entry(Transaction tx) =>
            Assert.Single(Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value).Value);
    }

    /// <summary>A hook's input moves the spend redeemer of a template input with it: index and data follow the ledger's order of the final inputs (transaction id, then index; TxIn.hs:65-71; redeemer index = indexOf, Conway/TxBody.hs:713-728).</summary>
    [Theory]
    [InlineData(0x01, 1)] // the hooked input 01… sorts before 20…: the script is input 1
    [InlineData(0x40, 0)] // the hooked input 40… sorts after 20…: the script stays input 0
    public async Task TemplateBuildsASpendRedeemerAgainstTheInputsAHookLeaves(int hooked, int index)
    {
        (ProtocolParams pp, ResolvedInput seed, _, PlutusV3Script script, _) = ScriptVector();
        ResolvedInput spent = new(Utxo(0x20, 0).Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(seed.Output.Address),
            Lovelace.Create(20_000_000), Assert.IsType<PostAlonzoTransactionOutput>(seed.Output.Value).Datum));
        ResolvedInput added = Utxo((byte)hooked, 3_000_000), collateral = Utxo(0x30, 10_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [added, collateral]))
            .SetChangeAddress(Recipient)
            .AddInput((options, ignored) =>
            {
                options.Utxo = spent;
                options.Id = "script";
                _ = options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("script").InputIndex));
            })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddInput(added.Outref).AddPlutusScript(script))
            .Build(eval: false);

        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.Equal(2, tx.Body.Inputs.Count());
        KeyValuePair<RedeemerKey, RedeemerValue> entry = Assert.Single(
            Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers?.Value).Value);
        Assert.Equal((0, (ulong)index), (entry.Key.Tag, entry.Key.Index));
        Assert.Equal(Hex(PlutusInt.Create(index)), Hex(entry.Value.Data));
    }

    /// <summary>A hook that drops the input of a spend redeemer builder fails the build, and the error names that input.</summary>
    [Fact]
    public async Task TemplateNamesTheSpendInputAHookRemoved()
    {
        (ProtocolParams pp, ResolvedInput seed, _, _, _) = ScriptVector();
        ResolvedInput spent = new(Utxo(0x20, 0).Outref, PostAlonzoTransactionOutput.Create(new AddressBytes(seed.Output.Address),
            Lovelace.Create(20_000_000), Assert.IsType<PostAlonzoTransactionOutput>(seed.Output.Value).Datum));
        ResolvedInput key = Utxo(0x01, 5_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, []))
            .SetChangeAddress(Recipient)
            .AddInput((options, ignored) =>
            {
                options.Utxo = spent;
                options.Id = "locked";
                _ = options.SetRedeemerBuilder((mapping, _, _) => PlutusInt.Create((int)mapping.GetInput("locked").InputIndex));
            })
            .AddInput((options, _) => options.Utxo = key)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.SetInputs([key.Outref]))
            .Build(eval: false);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
        Assert.Contains("locked", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task TemplateNeverSpendsAReferenceInput(bool hook, bool retry)
    {
        const ulong fee = 200_000, payment = 2_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { MinFeeA = 0, MinFeeB = fee };
        ResolvedInput reference = Utxo(1, 30_000_000);
        ResolvedInput spare = Utxo(2, retry ? 1_000_000UL : 20_000_000UL);
        List<ResolvedInput> wallet = [reference, spare];
        OutputValue paid = Lovelace.Create(payment);
        if (retry)
        {
            OutputValue change = Policies(40).WithLovelace(2_000_000);
            ulong min = FeeEngine.MinLovelace(new OutputBuilder(PayAddress.Value.ToArray(), change).Build(), pp.AdaPerUTxOByte!.Value);
            paid = paid.WithToken(Key(41), [0], 1);
            OutputValue first = change.WithLovelace(payment + fee + min - 990_000).WithToken(Key(41), [0], 1);
            wallet.Add(new(Utxo(3, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, first)));
        }
        CliSnapshotProvider provider = new(pp, wallet);
        int hooks = 0;
        TransactionTemplateBuilder<int> builder = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(Recipient)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = paid; });
        if (hook)
        {
            _ = builder.AddPreBuildHook((draft, _, _) => { hooks++; _ = draft.AddReferenceInput(reference.Outref); });
        }
        else
        {
            _ = builder.AddReferenceInput((options, _) => options.Utxo = reference);
        }
        PostMaryTransaction tx = Modern(await builder.Build()(0, TestContext.Current.CancellationToken));
        Assert.DoesNotContain(tx.Body.Inputs, input => SameOutref(input, reference.Outref));
        Assert.True(SameOutref(reference.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).ReferenceInputs!.Value)));
        Assert.Contains(tx.Body.Inputs, input => SameOutref(input, spare.Outref));
        if (hook && !retry) { Assert.Equal(2, hooks); }
        Assert.Equal(1, provider.UtxoQueries);
    }

    [Fact]
    public async Task TemplateWithAmpleExplicitInputsNeedsNoWalletUtxo()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(1, 30_000_000);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [input]))
            .SetChangeAddress(Recipient).AddInput((options, _) => options.Utxo = input)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(10_000_000); }).Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.True(SameOutref(input.Outref, Assert.Single(tx.Body.Inputs)));
        AssertConservation(tx, 30_000_000);
    }

    [Fact]
    public async Task TemplatePaysOnePoolDepositPerOperator()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        PoolRegistration pool = Assert.IsType<PoolRegistration>(
            Assert.Single(Assert.IsType<ConwayTransactionBody>(fixture.Tx(fixture.Row("F15")).Body.Value).Certificates!.Value).Value);
        PoolRegistration update = PoolRegistration.Create(pool.Operator, pool.VrfKeyHash, pool.Pledge,
            pool.Cost + 1, pool.Margin, pool.RewardAccount, pool.PoolOwners, pool.Relays, pool.PoolMetadata);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [Utxo(1, 600_000_000)]))
            .SetChangeAddress(Recipient)
            .AddCertificate((options, _) => options.Certificate = pool)
            .AddCertificate((options, _) => options.Certificate = update)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); }).Build();
        AssertConservation(Modern(await template(0, TestContext.Current.CancellationToken)), 100_000_000);
    }

    // A pool registration whose options mark the update of a registered pool pays no deposit, as AddUpdatePool's does; unmarked, it pays one.
    [Theory]
    [InlineData(true, 600_000_000UL)]
    [InlineData(false, 100_000_000UL)]
    public async Task TemplatePoolUpdatePaysNoDeposit(bool updates, ulong outputsAndFee)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        PoolRegistration pool = Assert.IsType<PoolRegistration>(
            Assert.Single(Assert.IsType<ConwayTransactionBody>(fixture.Tx(fixture.Row("F15")).Body.Value).Certificates!.Value).Value);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [Utxo(1, 600_000_000)]))
            .SetChangeAddress(Recipient)
            .AddCertificate((options, _) => { options.Certificate = pool; options.UpdatesRegisteredPool = updates; })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); }).Build();
        AssertConservation(Modern(await template(0, TestContext.Current.CancellationToken)), outputsAndFee);
    }

    // The same registration in its eleven-element form, its BLS key nil, pays the pool deposit as the ten-element one does, and none when its options mark an update.
    [Theory]
    [InlineData(true, 600_000_000UL)]
    [InlineData(false, 100_000_000UL)]
    public async Task TemplatePoolRegistrationWithABlsKeyPaysTheSameDeposit(bool updates, ulong outputsAndFee)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        PoolRegistration plain = Assert.IsType<PoolRegistration>(
            Assert.Single(Assert.IsType<ConwayTransactionBody>(fixture.Tx(fixture.Row("F15")).Body.Value).Certificates!.Value).Value);
        PoolRegistrationWithBlsKey pool = PoolRegistrationWithBlsKey.Create(plain.Operator, plain.VrfKeyHash, plain.Pledge, plain.Cost, plain.Margin, plain.RewardAccount,
            plain.PoolOwners, plain.Relays, null, plain.PoolMetadata);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [Utxo(1, 600_000_000)]))
            .SetChangeAddress(Recipient)
            .AddCertificate((options, _) => { options.Certificate = pool; options.UpdatesRegisteredPool = updates; })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); }).Build();
        AssertConservation(Modern(await template(0, TestContext.Current.CancellationToken)), outputsAndFee);
    }

    [Fact]
    public async Task TemplateBurnSelectsTheBurnedTokens()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        NativeScript script = ScriptPubKey.Create(new KeyHash(Key(1)));
        string policy = script.HashHex();
        OutputValue token = ((OutputValue)Lovelace.Create(3_000_000)).WithToken(policy, "00", 2);
        ResolvedInput holder = new(Utxo(2, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, token));
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [Utxo(1, 30_000_000), holder]))
            .SetChangeAddress(Recipient).AddMint((options, _) => { options.Policy = PolicyId.Parse(policy); options.Assets["00"] = -1; })
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(2_000_000); })
            .AddPreBuildHook((builder, _, _) => builder.AddNativeScript(script)).Build();
        PostMaryTransaction tx = Modern(await template(0, TestContext.Current.CancellationToken));
        Assert.Contains(tx.Body.Inputs, input => SameOutref(input, holder.Outref));
        Assert.Equal(-1L, Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Mint!.Value.Value.Single().Value.Value.Single().Value);
        Assert.Equal((policy, "00", 1UL), Assert.Single(tx.Body.Outputs.SelectMany(output => output.Amount.ToAssetList())));
    }

    [Fact]
    public async Task CompleteSpendsItsCollateralWhenOnlyItHoldsTheToken()
    {
        (ProtocolParams parameters, ResolvedInput input, _, PlutusV3Script script, _) = ScriptVector();
        ProtocolParams pp = parameters with { MinFeeA = 0, MinFeeB = 200_000, ExecutionCosts = ExUnitPrices.Create(new(0, 1), new(0, 1)) };
        byte[] policy = Key(1);
        OutputValue assets = ((OutputValue)Lovelace.Create(10_000_000)).WithToken(policy, [0], 2).WithToken(Key(3), [0], 1);
        ResolvedInput large = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, assets));
        OutputValue other = ((OutputValue)Lovelace.Create(3_000_000)).WithToken(Key(2), [0], 1);
        ResolvedInput small = new(Utxo(2, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, other));
        OutputValue payment = ((OutputValue)Lovelace.Create(2_000_000)).WithToken(policy, [0], 2);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input, large, small]))
            .AddInput(input, PlutusInt.Create(42)).PayAssets(Recipient, payment).SetChangeAddress(Recipient)
            .AddUnspentOutputs([large, small]).ProvideScript(script).ProvideCollateral([large, small])
            .UseEvaluator((candidate, _, _) =>
            {
                Redeemers? redeemers = Assert.IsType<PostAlonzoTransactionWitnessSet>(candidate.Witnesses.Value).Redeemers;
                return Task.FromResult<IReadOnlyList<EvaluationResult>>(
                    [.. TransactionBuilderExtensions.RedeemerUnits(redeemers).Select(unit => new EvaluationResult(unit.Tag, unit.Index, new(0, 0)))]);
            }).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.True(SameOutref(large.Outref, Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Collateral!.Value)));
        Assert.Contains(tx.Body.Inputs, spent => SameOutref(spent, large.Outref));
        Assert.Equal(assets.ToAssetList().Order(), tx.Body.Outputs.SelectMany(output => output.Amount.ToAssetList()).Order());
        TransactionOutput returned = tx.Body.CollateralReturn!.Value;
        Assert.Equal(assets.Lovelace - tx.Body.TotalCollateral!.Value, returned.Amount.Lovelace);
        Assert.Equal(assets.ToAssetList().Order(), returned.Amount.ToAssetList().Order());
        Assert.True(returned.Amount.Lovelace >= FeeEngine.MinLovelace(returned, pp.AdaPerUTxOByte!.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACollateralReturnOfZeroIsSkipped(bool tokens)
    {
        const ulong fee = 200_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        ulong coin = FeeEngine.RequiredCollateral(fee, pp.CollateralPercentage!.Value);
        OutputValue amount = tokens ? Policies(1).WithLovelace(coin) : Lovelace.Create(coin);
        ResolvedInput candidate = new(Utxo(1, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, amount));
        TransactionBuilder b = TransactionBuilder.Create(pp);
        Assert.False(TransactionBuilderExtensions.TrySelectCollateral(b, fee, [candidate]));
        Assert.Null(b.CollateralInputs);
        Assert.Null(b.CollateralReturn);
    }

    [Fact]
    public void AByronCollateralInputReturnsItsCollateralAtItsByronAddress()
    {
        const ulong fee = 200_000;
        JsonElement row = fixture.Row("F01b");
        using JsonDocument entries = JsonDocument.Parse(fixture.Vectors.Bytes(Text(row, "utxo")));
        ByronAddress address = ByronAddress.FromBase58(Text(entries.RootElement.EnumerateObject().Single().Value, "address"));
        ResolvedInput candidate = new(Utxo(1, 0).Outref, ByronTxOut.Create(address, 20_000_000));
        TransactionBuilder b = TransactionBuilder.Create(fixture.Pp(row));
        Assert.True(TransactionBuilderExtensions.TrySelectCollateral(b, fee, [candidate]));
        TransactionOutput returned = b.CollateralReturn!.Value;
        Assert.Equal(CborSerializer.Serialize(address), returned.Address.ToArray());
        Assert.Equal(20_000_000UL - b.TotalCollateral!.Value, returned.Amount.Lovelace);
    }

    [Fact]
    public void APoolRegisteredTwicePaysOneDeposit()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput spend = Utxo(1, 2_000_000_000);
        PoolRegistration pool = Assert.IsType<PoolRegistration>(
            Assert.Single(Assert.IsType<ConwayTransactionBody>(fixture.Tx(fixture.Row("F15")).Body.Value).Certificates!.Value).Value);
        PoolRegistration update = PoolRegistration.Create(pool.Operator, pool.VrfKeyHash, pool.Pledge,
            pool.Cost + 1, pool.Margin, pool.RewardAccount, pool.PoolOwners, pool.Relays, pool.PoolMetadata);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddCertificate(pool).AddCertificate(update);
        _ = b.CalculateFee([], changeAddress: Recipient, resolvedInputs: [spend]);
        AssertConservation(b.Build(), 1_500_000_000);
    }

    [Fact]
    public async Task AddUpdatePoolPaysNoDeposit()
    {
        const ulong coin = 2_000_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        PoolRegistration pool = Assert.IsType<PoolRegistration>(
            Assert.Single(Assert.IsType<ConwayTransactionBody>(fixture.Tx(fixture.Row("F15")).Body.Value).Certificates!.Value).Value);
        PoolRegistration update = PoolRegistration.Create(pool.Operator, pool.VrfKeyHash, pool.Pledge,
            pool.Cost + 1, pool.Margin, pool.RewardAccount, pool.PoolOwners, pool.Relays, pool.PoolMetadata);
        AssertConservation(await Transfer(pp, Utxo(1, coin), 2_000_000).AddUpdatePool(update).CompleteAsync(TestContext.Current.CancellationToken), coin);
        PostMaryTransaction tx = Modern(await Transfer(pp, Utxo(1, coin), 2_000_000).AddRegisterPool(pool).AddUpdatePool(update).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Certificates!.Value.Count);
        AssertConservation(tx, coin);
    }

    [Fact]
    public async Task DeregistrationWithAStatedDepositRefundsIt()
    {
        const ulong input = 10_000_000, deposit = 3_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { KeyDeposit = 2_000_000 };
        PostMaryTransaction tx = Modern(await Transfer(pp, Utxo(1, input), 2_000_000)
            .AddDeregisterStake(Credential.Create(0, new Hash28(Key(1))), deposit).CompleteAsync(TestContext.Current.CancellationToken));
        Certificate certificate = Assert.Single(Assert.IsType<ConwayTransactionBody>(tx.Body.Value).Certificates!.Value);
        Assert.Equal(deposit, Assert.IsType<UnRegCert>(certificate.Value).Coin);
        AssertConservation(tx, input + deposit);
    }

    [Fact]
    public void MissingDepositParameterThrows()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01")) with { KeyDeposit = null };
        ResolvedInput spend = Utxo(1, 10_000_000);
        TransactionBuilder b = Low(pp, spend, 2_000_000).AddCertificate(StakeRegistration.Create(Credential.Create(0, new Hash28(Key(1)))));
        InvalidDataException error = Assert.Throws<InvalidDataException>(() =>
            b.CalculateFee([], changeAddress: Recipient, resolvedInputs: [spend]));
        Assert.Equal("Missing protocol parameter KeyDeposit.", error.Message);
    }

    [Fact]
    public async Task CoinSumsDoNotWrap()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TxBuilder builder = Transfer(pp, Utxo(1, ulong.MaxValue), 2_000_000).AddInput(Utxo(2, ulong.MaxValue));
        _ = await Assert.ThrowsAsync<OverflowException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ABuildPaidByRewardsStillSpendsOneInput(bool template, bool hasUtxo)
    {
        const ulong withdrawal = 20_000_000, payment = 5_000_000;
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        string reward = "e0" + new string('3', 56);
        ResolvedInput wallet = Utxo(1, 10_000_000);
        List<ResolvedInput> pool = hasUtxo ? [wallet] : [];
        CliSnapshotProvider provider = new(pp, pool);
        async Task<PostMaryTransaction> Build() => template
            ? Modern(await TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(Recipient)
                .AddStaticParty("rewards", WalletAddress.FromBytes(Convert.FromHexString(reward)).ToBech32())
                .AddWithdrawal((options, _) => { options.From = "rewards"; options.Amount = withdrawal; })
                .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(payment); }).Build()(0, TestContext.Current.CancellationToken))
            : Modern(await new TxBuilder(provider).SetChangeAddress(Recipient).AddUnspentOutputs(pool)
                .AddWithdrawal(reward, withdrawal).PayLovelace(Recipient, payment).CompleteAsync(TestContext.Current.CancellationToken));

        if (hasUtxo)
        {
            PostMaryTransaction tx = await Build();
            Assert.True(SameOutref(wallet.Outref, Assert.Single(tx.Body.Inputs)));
            AssertConservation(tx, 30_000_000);
        }
        else
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(Build);
            Assert.StartsWith("Insufficient spending funds: ", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnmetEstimateDoesNotSweepTheWallet(bool explicitInput)
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput largest = Utxo(1, 6_000_000);
        OutputValue token = Policies(1).WithLovelace(1_000_000);
        List<ResolvedInput> wallet = [largest, .. Enumerable.Range(2, 3).Select(id => new ResolvedInput(
            Utxo((byte)id, 0).Outref, PostAlonzoTransactionOutput.Create(PayAddress, token)))];
        TransactionTemplateBuilder<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, wallet))
            .SetChangeAddress(Recipient)
            .AddOutput((options, _) => { options.To = "change"; options.Amount = Lovelace.Create(450_000_000); })
            .AddCertificate((options, _) => options.Certificate = UnRegDrepCert.Create(Credential.Create(0, new Hash28(Key(1))), 500_000_000));
        if (explicitInput) { _ = template.AddInput((options, _) => options.Utxo = largest); }
        PostMaryTransaction tx = Modern(await template.Build()(0, TestContext.Current.CancellationToken));
        Assert.True(SameOutref(largest.Outref, Assert.Single(tx.Body.Inputs)));
        AssertConservation(tx, 506_000_000);
    }

    private static OutputValue Policies(int count)
    {
        Dictionary<PolicyId, Dictionary<ReadOnlyMemory<byte>, ulong>> tokens = [];
        for (int policy = 1; policy <= count; policy++)
        {
            tokens.Add(new PolicyId(Key((byte)policy)), new() { [(byte[])[0]] = 1 });
        }
        return OutputValue.FromPolicyMap(0, tokens);
    }

    [Fact]
    public async Task ScriptSpendWritesTheCliOutputsAndCollateralReturn()
    {
        (ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        PostMaryTransaction stored = fixture.Tx(fixture.Row("F09"));
        PostMaryTransaction tx = Modern(await ScriptSpend(pp, input, collateral, script, (_, _, _) => Result(units.Mem, units.Steps),
            CliSnapshotProvider.Bech32(collateral.Output)).CompleteAsync(TestContext.Current.CancellationToken));
        PostMaryTransaction built = Assert.IsType<PostMaryTransaction>(Transaction.Read(CborSerializer.Serialize(tx), Era.Conway).Value);
        Assert.Equal(Parts(stored), Parts(built));
    }

    [Fact]
    public async Task HandedInOutputsKeepTheirBytes()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        PostAlonzoTransactionOutput handed = PostAlonzoTransactionOutput.Create(PayAddress, Lovelace.Create(2_000_000));
        ResolvedInput input = Utxo(1, 30_000_000);
        PostMaryTransaction tx = Modern(await new TxBuilder(new CliSnapshotProvider(pp, [input])).AddInput(input).SetChangeAddress(Recipient).AddOutput(handed).CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Hex(handed), Hex(tx.Body.Outputs.First()));
        _ = Assert.IsType<AlonzoTransactionOutput>(tx.Body.Outputs.Last().Value);
    }

    [Fact]
    public void AHashNextToAReferenceScriptKeepsTheMapForm()
    {
        (_, _, _, PlutusV3Script script, _) = ScriptVector();
        TransactionOutput built = new OutputBuilder(PayAddress.Value.ToArray(), Lovelace.Create(2_000_000)).WithDatumHash(new DatumHash(new byte[32]))
            .WithScriptRef(script).Build();
        _ = Assert.IsType<DatumHashOption>(Assert.IsType<PostAlonzoTransactionOutput>(built.Value).Datum?.Value);
    }

    [Fact]
    public void SetOutputsAfterPricingWithChangeAddressPaysEachNewOutputWhole()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(0xc1, 10_000_000);
        TransactionBuilder builder = Low(pp, input, 2_000_000);
        _ = builder.CalculateFee([], changeAddress: OtherRecipient, resolvedInputs: [input]);
        _ = builder.SetOutputs([Paying(3_000_000), Paying(4_000_000)]).CalculateFee([], changeAddress: OtherRecipient, resolvedInputs: [input]);
        Transaction tx = builder.Build();
        Assert.Equal(("3000000,4000000", 1), Payments(tx));
        AssertConservation(tx, 10_000_000);
    }

    [Fact]
    public void SetOutputsWithoutTheMarkedChangeUnmarksIt()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xc2, 10_000_000), 2_000_000).AddOutput(new OutputBuilder(OtherRecipient, Lovelace.Create(7_800_000)).AsChange());
        _ = builder.CalculateFee([]);
        _ = builder.SetOutputs([Paying(3_000_000), Paying(4_000_000)]).CalculateFee([]);
        Assert.Null(builder.ChangeOutputIndex);
        Assert.Equal(("3000000,4000000", 0), Payments(builder.Build()));
    }

    [Fact]
    public void SetOutputsShorterThanTheChangeIndexPricesAgain()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(0xc3, 10_000_000);
        TransactionBuilder builder = Low(pp, input, 2_000_000);
        _ = builder.CalculateFee([], changeAddress: OtherRecipient, resolvedInputs: [input]);
        _ = builder.SetOutputs([Paying(3_000_000)]).CalculateFee([], changeAddress: OtherRecipient, resolvedInputs: [input]);
        Transaction tx = builder.Build();
        Assert.Equal(("3000000", 1), Payments(tx));
        AssertConservation(tx, 10_000_000);
    }

    [Fact]
    public void SetOutputsOfAnEditedCopyKeepsOneChangeOutput()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput input = Utxo(0xc4, 10_000_000);
        TransactionBuilder builder = Low(pp, input, 2_000_000);
        _ = builder.CalculateFee([], changeAddress: OtherRecipient, resolvedInputs: [input]);
        List<TransactionOutput> copy = [.. builder.Outputs];
        copy[0] = Paying(2_500_000);
        copy.Insert(1, Paying(1_000_000));
        _ = builder.SetOutputs(copy).CalculateFee([], changeAddress: OtherRecipient, resolvedInputs: [input]);
        Transaction tx = builder.Build();
        Assert.Equal(2, builder.ChangeOutputIndex);
        Assert.Equal(("2500000,1000000", 1), Payments(tx));
        AssertConservation(tx, 10_000_000);
    }

    // A wallet pays its own address, prices with that address as the change address, gives its payment list back by SetOutputs, adds an input and prices again: the payment, which differs from the change in its coin alone, stands whole, with one change beside it.
    [Fact]
    public void SetOutputsOfAPaymentToTheChangeAddressPaysItWhole()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        ResolvedInput first = Utxo(0xcd, 10_000_000);
        ResolvedInput second = Utxo(0xce, 5_000_000);
        TransactionBuilder builder = Low(pp, first, 2_000_000);
        List<TransactionOutput> payments = [.. builder.Outputs];
        _ = builder.CalculateFee([], changeAddress: Recipient, resolvedInputs: [first]);
        _ = builder.SetOutputs(payments).AddInput(second.Outref).CalculateFee([], changeAddress: Recipient, resolvedInputs: [first, second]);
        Transaction tx = builder.Build();
        Assert.Equal(2, tx.Body.Outputs.Count());
        Assert.Equal(Hex(payments[0]), Hex(tx.Body.Outputs.First()));
        Assert.Equal(1, builder.ChangeOutputIndex);
        AssertConservation(tx, 15_000_000);
    }

    // To give the change another coin, the list leaves the change out and AddOutput marks the edited change: CalculateFee takes the fee out of it once, and the transaction balances.
    [Fact]
    public void AnEditedChangeMarkedAfterSetOutputsPaysTheFeeOnce()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xcf, 10_000_000), 2_000_000).AddOutput(new OutputBuilder(OtherRecipient, Lovelace.Create(8_000_000)).Build(), isChange: true);
        _ = builder.CalculateFee([]);
        TransactionOutput edited = new OutputBuilder(OtherRecipient, Lovelace.Create(5_000_000)).Build();
        _ = builder.SetOutputs([Paying(2_000_000), Paying(3_000_000)]).AddOutput(edited, isChange: true).CalculateFee([]);
        Transaction tx = builder.Build();
        Assert.Equal(2, builder.ChangeOutputIndex);
        Assert.Equal(5_000_000 - tx.Body.Fee, builder.Outputs[2].Amount.Lovelace);
        AssertConservation(tx, 10_000_000);
    }

    // A change priced once, then an input and an output of one value more: pricing again gives the change its first fee back, so it pays only the last fee.
    [Fact]
    public void CalculateFeeAfterAnInputAndAnOutputOfOneValueTakesOnlyTheLastFee()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xc5, 10_000_000), 2_000_000).AddOutput(new OutputBuilder(OtherRecipient, Lovelace.Create(8_000_000)).AsChange());
        _ = builder.CalculateFee([]);
        _ = builder.AddInput(Utxo(0xc6, 1_500_000).Outref).AddOutput(Paying(1_500_000)).CalculateFee([]);
        Transaction tx = builder.Build();
        Assert.Equal(8_000_000 - tx.Body.Fee, builder.Outputs[1].Amount.Lovelace);
        AssertConservation(tx, 11_500_000);
    }

    // A call that throws leaves the outputs and the change mark as they were: a change too small for the fee is priced short, and the retry with one more input and its own change keeps the first change.
    [Fact]
    public void CalculateFeeThatFailsShortKeepsTheChangeForTheRetry()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xc7, 2_100_000), 2_000_000).AddOutput(new OutputBuilder(OtherRecipient, Lovelace.Create(100_000)).Build(), isChange: true);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => builder.CalculateFee([]));
        Assert.StartsWith("Insufficient spending funds", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, builder.ChangeOutputIndex);
        Assert.Equal(100_000UL, builder.Outputs[1].Amount.Lovelace);
        _ = builder.AddInput(Utxo(0xc8, 5_000_000).Outref).AddOutput(new OutputBuilder(OtherRecipient, Lovelace.Create(5_000_000)).Build(), isChange: true).CalculateFee([]);
        Transaction tx = builder.Build();
        Assert.Equal(3, tx.Body.Outputs.Count());
        AssertConservation(tx, 7_100_000);
    }

    // A fixed fee that takes the whole change and is too low throws and leaves the change marked; priced again without it, the same change is short.
    [Fact]
    public void CalculateFeeWithAFixedFeeTooLowKeepsTheChange()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xc9, 2_100_000), 2_000_000).AddOutput(new OutputBuilder(OtherRecipient, Lovelace.Create(100_000)).Build(), isChange: true);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => builder.CalculateFee([], defaultFee: 100_000));
        Assert.StartsWith("Fixed fee is below", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, builder.ChangeOutputIndex);
        Assert.Equal(100_000UL, builder.Outputs[1].Amount.Lovelace);
        error = Assert.Throws<InvalidOperationException>(() => builder.CalculateFee([]));
        Assert.StartsWith("Insufficient spending funds", error.Message, StringComparison.Ordinal);
    }

    // Metadata needs its hash as redeemers need theirs: Build refuses it without one, by the step that makes it; a hash set by hand is written as given, even over metadata added after it.
    [Fact]
    public void BuildRefusesMetadataWithoutAnAuxiliaryDataHashAndWritesOneSetByHand()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xd1, 10_000_000), 2_000_000).AddMetadata(674, MetadatumText.Create("msg"));
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("no auxiliary data hash", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(TransactionBuilderExtensions.CalculateFee), refusal.Message, StringComparison.Ordinal);
        byte[] given = [.. Enumerable.Repeat((byte)7, 32)];
        PostMaryTransaction tx = Modern(builder.SetAuxiliaryDataHash(new Hash32(given)).AddMetadata(721, MetadatumText.Create("nft")).Build());
        Assert.Equal(new Hash32(given), tx.Body.AuxiliaryDataHash);
    }

    // The hash CalculateFee made goes with the metadata it was made from: Build refuses until CalculateFee makes it again over the metadata as it stands.
    [Fact]
    public void BuildRefusesMetadataChangedAfterCalculateFeeUntilPricedAgain()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xd2, 10_000_000), 2_000_000).AddMetadata(674, MetadatumText.Create("msg")).CalculateFee([]);
        _ = builder.AddMetadata(721, MetadatumText.Create("nft"));
        Assert.Contains(nameof(TransactionBuilderExtensions.CalculateFee), Assert.Throws<InvalidOperationException>(() => builder.Build()).Message, StringComparison.Ordinal);
        PostMaryTransaction tx = Modern(builder.CalculateFee([]).Build());
        AuxiliaryData aux = Assert.NotNull(tx.AuxiliaryData);
        Assert.Equal(new Hash32(HashUtil.Blake2b256(CborSerializer.Serialize(aux))), tx.Body.AuxiliaryDataHash);
    }

    // A script input left out by SetInputs takes its redeemer with it: priced again, the transaction has no script data, and the hash the first CalculateFee made goes.
    [Fact]
    public void CalculateFeeAfterSetInputsWithoutTheScriptInputSetsNoScriptDataHash()
    {
        (ProtocolParams pp, ResolvedInput input, _, PlutusV3Script script, _) = ScriptVector();
        TransactionBuilder builder = TransactionBuilder.Create(pp).AddInput(new InputBuilder(input.Outref, input.Output).PlutusScriptInlineDatum(script, PlutusInt.Create(42)))
            .AddOutput(new OutputBuilder(Recipient, Lovelace.Create(2_000_000))).CalculateFee([script]);
        Assert.NotNull(builder.BuildBody().ScriptDataHash);
        _ = builder.SetInputs([Utxo(0xd3, 10_000_000).Outref]).CalculateFee([script]);
        Assert.Null(builder.Redeemers);
        Assert.Null(builder.BuildBody().ScriptDataHash);
    }

    // The script data hash CalculateFee made goes with the datums it was made from: Build refuses until CalculateFee makes it again over the datums as they stand.
    [Fact]
    public void BuildRefusesADatumAddedAfterCalculateFeeUntilPricedAgain()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TransactionBuilder builder = Low(pp, Utxo(0xd4, 10_000_000), 2_000_000).AddPlutusData(PlutusInt.Create(1)).CalculateFee([]);
        _ = builder.AddPlutusData(PlutusInt.Create(2));
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("no script data hash", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(TransactionBuilderExtensions.CalculateFee), refusal.Message, StringComparison.Ordinal);
        PostMaryTransaction tx = Modern(builder.CalculateFee([]).Build());
        Assert.Equal(LedgerScriptDataHash(tx, pp.CostModelsForScriptLanguage), tx.Body.ScriptDataHash?.ToArray());
    }

    private static TransactionOutput Paying(ulong coin) => new OutputBuilder(Recipient, Lovelace.Create(coin)).Build();

    // The coins paid to Recipient in order, and the count of outputs at OtherRecipient, where these tests put the change.
    private static (string Paid, int Changes) Payments(Transaction tx) => (string.Join(',', tx.Body.Outputs.Where(output => output.Address.Span[1] == 0).Select(output => output.Amount.Lovelace)),
        tx.Body.Outputs.Count(output => output.Address.Span[1] == 2));

    private static readonly AddressBytes PayAddress = AddressBytes.Create(new byte[29] { 0x60, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
    private static readonly string Recipient = WalletAddress.FromBytes(PayAddress.Value.ToArray()).ToBech32();
    private static readonly string OtherRecipient = WalletAddress.FromBytes([0x60, .. Enumerable.Repeat((byte)2, 28)]).ToBech32();

    private static PostMaryTransaction Modern(Transaction value) => Assert.IsType<PostMaryTransaction>(value.Value);

    internal static PostMaryTransaction Sign(Transaction tx, int count = 1) => Modern(TransactionExtensions.Sign(tx,
        [.. Enumerable.Range(1, count).Select(SigningKey)]));
    private static PrivateKey SigningKey(int number) => new([.. Enumerable.Repeat((byte)number, 32)], new byte[32]);
    private static BootstrapWitness Bootstrap() => BootstrapWitness.Create(new byte[32], new byte[64], new byte[32], (byte[])[0xa0]);
    private static bool SameOutref(TransactionInput a, TransactionInput b) => a.Index == b.Index && a.TransactionId == b.TransactionId;
    private static ResolvedInput Utxo(byte id, ulong coin) => new(TransactionInput.Create(new TxId([.. Enumerable.Repeat(id, 32)]), 0),
        PostAlonzoTransactionOutput.Create(PayAddress, Lovelace.Create(coin)));
    private static TransactionBuilder Low(ProtocolParams pp, ResolvedInput input, ulong payment) => TransactionBuilder.Create(pp)
        .AddInput(input.Outref).AddOutput(new OutputBuilder(Recipient, Lovelace.Create(payment))).SetFee(200_000);
    private static TxBuilder Transfer(ProtocolParams pp, ResolvedInput input, ulong payment) => new TxBuilder(new CliSnapshotProvider(pp, [input]))
        .AddInput(input).SetChangeAddress(Recipient).PayLovelace(Recipient, payment);
    internal static void AssertConservation(Transaction tx, ulong input) => Assert.Equal(input,
        tx.Body.Outputs.Aggregate(tx.Body.Fee, (sum, output) => sum + output.Amount.Lovelace));
    private static string Hex<T>(T value) where T : ICborType => Convert.ToHexStringLower(CborSerializer.Serialize(value));
    private static (string, string?, ulong, ulong?) Parts(PostMaryTransaction x) => (string.Join('|', x.Body.Outputs.Select(output => Convert.ToHexStringLower(output.Raw.Span))),
        Assert.IsType<ConwayTransactionBody>(x.Body.Value).CollateralReturn is { } r ? Convert.ToHexStringLower(r.Raw.Span) : null, x.Body.Fee, x.Body.TotalCollateral);

    private (ProtocolParams, ResolvedInput, ResolvedInput, PlutusV3Script, ExUnits) ScriptVector()
    {
        JsonElement row = fixture.Row("F09");
        PostMaryTransaction seed = fixture.Tx(row);
        ResolvedInput[] utxos = fixture.Inputs(row);
        ResolvedInput spend = utxos.Single(u => SameOutref(u.Outref, seed.Body.Inputs.Single()));
        ResolvedInput collateral = utxos.Single(u => !SameOutref(u.Outref, spend.Outref));
        ReadOnlyMemory<byte> program = Assert.Single(Assert.IsType<PostAlonzoTransactionWitnessSet>(seed.Witnesses.Value).PlutusV3Scripts!.Value);
        TransactionOutput output = PostAlonzoTransactionOutput.Create(new AddressBytes(spend.Output.Address), spend.Output.Amount,
            InlineDatumOption.From(PlutusInt.Create(42)));
        RedeemerMap redeemers = Assert.IsType<RedeemerMap>(Assert.IsType<PostAlonzoTransactionWitnessSet>(seed.Witnesses.Value).Redeemers?.Value);
        return (fixture.Pp(row), new ResolvedInput(spend.Outref, output), collateral, PlutusV3Script.Create(program), Assert.Single(redeemers.Value).Value.ExUnits);
    }

    private static readonly int[] ViewOrder = [2, 3, 1];

    // The ledger's script integrity hash (cardano-ledger 95b369053f, Alonzo/PParams.hs:547-585): the redeemers (A0 when there are none) and datums as the transaction carries them,
    // then a map with one view for each Plutus version run, shorter keys first, so V2, V3, V1. A V2 or V3 view is {language id: its costs as a fixed-length list}, a list of
    // 256 to 65,535 costs having the head 99 hh ll; V1's is {h'00': the costs as an indefinite-length list, held in a byte string}, whose head is 59 hh ll.
    internal static byte[] LedgerScriptDataHash(PostMaryTransaction tx, CostMdls? models, params int[] versions)
    {
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        int[] used = [.. ViewOrder.Intersect(versions)];
        List<byte> views = [];
        foreach (int version in used)
        {
            long[] costs = [.. (version == 1 ? models?.PlutusV1 : version == 2 ? models?.PlutusV2 : models?.PlutusV3) ?? throw new InvalidOperationException("No cost model.")];
            Assert.InRange(costs.Length, 256, ushort.MaxValue);
            byte[] items = CborSerializer.Serialize(CborList.Create(costs, isIndefinite: true))[1..^1];
            if (version == 1)
            {
                Assert.InRange(items.Length + 2, 256, ushort.MaxValue);
                views.AddRange([0x41, 0, 0x59, (byte)((items.Length + 2) >> 8), (byte)(items.Length + 2), 0x9f, .. items, 0xff]);
            }
            else
            {
                views.AddRange([(byte)(version - 1), 0x99, (byte)(costs.Length >> 8), (byte)costs.Length, .. items]);
            }
        }
        byte[] datums = witnesses.PlutusDataSet is { Count: > 0 } set ? set.Raw.ToArray() : [];
        return HashUtil.Blake2b256([.. witnesses.Redeemers?.Raw.ToArray() ?? [0xa0], .. datums, (byte)(0xa0 + used.Length), .. views]);
    }

    // The always-succeeding program cardano-cli wrote for a Plutus version: F07's is V1, F08's V2, F09's V3.
    private Script CliProgram(int version)
    {
        PostAlonzoTransactionWitnessSet cli = Assert.IsType<PostAlonzoTransactionWitnessSet>(fixture.Tx(fixture.Row($"F0{6 + version}")).Witnesses.Value);
        return version switch
        {
            1 => PlutusV1Script.Create(Assert.Single(cli.PlutusV1Scripts!.Value)),
            2 => PlutusV2Script.Create(Assert.Single(cli.PlutusV2Scripts!.Value)),
            _ => PlutusV3Script.Create(Assert.Single(cli.PlutusV3Scripts!.Value))
        };
    }

    private static PlutusData Datum(int index) => PlutusInt.Create(40 + index);

    // Runs one script of each version: a spend of that script's own output (a datum hash and the datum in the witness set, no inline datum), the last one a mint when `mint`.
    // `first` is provided before the others. The evaluator answers every redeemer under its own tag and index.
    private TxBuilder LanguageSpend(ProtocolParams pp, int[] versions, bool mint = false, Script? first = null)
    {
        (_, _, ResolvedInput collateral, _, ExUnits units) = ScriptVector();
        Script[] programs = [.. versions.Select(CliProgram)];
        ResolvedInput[] spends = [.. programs.Take(mint ? programs.Length - 1 : programs.Length).Select((script, i) => new ResolvedInput(
            TransactionInput.Create(new TxId([.. Enumerable.Repeat((byte)(0x30 + i), 32)]), 0),
            new OutputBuilder([0x70, .. script.Hash().AsSpan()], Lovelace.Create(30_000_000)).WithDatumHash(new DatumHash(HashUtil.Blake2b256(CborSerializer.Serialize(Datum(i))))).Build()))];
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(pp, [.. spends, collateral])).PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient)
            .ProvideCollateral([collateral]).UseEvaluator((tx, _, _) => Task.FromResult<IReadOnlyList<EvaluationResult>>([.. ScriptContextBuilder.ExtractRedeemers(
                Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value).Redeemers).Select(redeemer => new EvaluationResult(redeemer.Tag, redeemer.Index, new(units.Mem, units.Steps)))]));
        if (first is { } unused)
        {
            _ = builder.ProvideScript(unused);
        }
        for (int i = 0; i < programs.Length; i++)
        {
            if (i < spends.Length)
            {
                _ = builder.ProvideScript(programs[i]).AddInput(spends[i], PlutusInt.Create(42), Datum(i));
            }
            else
            {
                _ = builder.AddMint(PolicyId.Parse(programs[i].HashHex()), new() { ["00"] = 1 }, programs[i], PlutusInt.Create(0));
            }
        }
        return builder;
    }

    private static TxBuilder ScriptSpend(ProtocolParams pp, ResolvedInput input, ResolvedInput collateral, Script script,
        Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<EvaluationResult>>> evaluate, string? to = null) =>
        new TxBuilder(new CliSnapshotProvider(pp, [input, collateral])).AddInput(input, PlutusInt.Create(42)).PayLovelace(to ?? Recipient, 2_000_000)
            .SetChangeAddress(to ?? Recipient).ProvideScript(script).ProvideCollateral([collateral]).UseEvaluator(evaluate);
    private static Task<IReadOnlyList<EvaluationResult>> Result(ulong mem, ulong steps) => Task.FromResult<IReadOnlyList<EvaluationResult>>([new(0, 0, new(mem, steps))]);

}

public sealed class BuilderFeeFixture
{
    internal CliVectors Vectors { get; } = Load(CliVectors.Root);
    internal JsonElement Row(string id, int index = 0) => Vectors.Cases.Single(item => Text(item, "id") == id).GetProperty("rows")[index];
    internal PostMaryTransaction Tx(JsonElement row) => Assert.IsType<PostMaryTransaction>(Transaction.Read(Vectors.Bytes(Text(row, "tx")), Era.Conway).Value);
    internal ProtocolParams Pp(JsonElement row) => Vectors.Parameters(Text(row, "parameters"));
    internal ResolvedInput[] Inputs(JsonElement row) => CliUtxo.Read(Vectors, Text(row, "utxo"));

    public BuilderFeeFixture()
    {
        JsonElement row = Row("F01");
        PostMaryTransaction list = Tx(row);
        ulong l = Number(row, "q");
        TransactionBuilder control = TransactionBuilder.Create(Pp(row)).AddInput(list.Body.Inputs.Single()).SetFee(l);
        foreach (TransactionOutput output in list.Body.Outputs)
        {
            _ = control.AddOutput(PostAlonzoTransactionOutput.Create(new AddressBytes(output.Address), output.Amount));
        }
        Assert.Equal(l + 176, FeeEngine.MinFee(BuilderFeeTests.Sign(control.Build()), Pp(row)));
    }
}
