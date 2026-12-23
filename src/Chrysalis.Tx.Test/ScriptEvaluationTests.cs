using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.EvalTx;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test.Fees;
using Xunit;

namespace Chrysalis.Tx.Test;

public sealed class ScriptEvaluationTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private const string Trace = "(force (builtin trace))";
    private const string TracedError = $"(force [{Trace} (con string \"x\") (delay (error))])";

    private static readonly byte[] AddressBytes = [0x60, .. new byte[28]];
    private static readonly ResolvedInput Funds = new(TransactionInput.Create(new TxId(new byte[32]), 0),
        PostAlonzoTransactionOutput.Create(new AddressBytes(AddressBytes), Lovelace.Create(5_000_000)));
    private static readonly ResolvedInput Extra = new(TransactionInput.Create(new TxId([.. Enumerable.Repeat((byte)1, 32)]), 0),
        PostAlonzoTransactionOutput.Create(new AddressBytes(AddressBytes), Lovelace.Create(3_000_000)));

    [Fact]
    public void EvaluateRejectsANonUnitV3MintResult()
    {
        TransactionBuilder builder = WithMaximum(Mint(3, "(con integer 1)"));
        Assert.IsType<InvalidReturnValueException>(Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], SlotNetworkConfig.Preview)).InnerException);
    }

    [Fact]
    public void EvaluateSetsNonZeroUnitsForAV3UnitMintResult()
    {
        TransactionBuilder builder = WithMaximum(Mint(3, "(con unit ())")).Evaluate([Funds], null);
        RedeemerMap map = Assert.IsType<RedeemerMap>(builder.BuildWitnessSet().Redeemers?.Value);
        RedeemerValue redeemer = Assert.Single(map.Value).Value;
        Assert.True(redeemer.ExUnits.Mem > 0 && redeemer.ExUnits.Steps > 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void EvaluateOfAV1OrV2ScriptNeedsItsCostModel(int language)
    {
        TransactionBuilder builder = WithMaximum(Mint(language, "(lam ctx (con unit ()))"));
        Assert.IsType<ArgumentNullException>(Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], SlotNetworkConfig.Preview)).InnerException);
    }

    [Fact]
    public void EvaluateTxPassesTheRequestedProtocolVersion()
    {
        TransactionBuilder builder = Mint(3, "(con unit ())");
        Assert.IsType<NotSupportedException>(Assert.Throws<InvalidOperationException>(() => ScriptContextBuilder.EvaluateTx(
            builder.BuildBody(), builder.BuildWitnessSet(), [Funds], SlotNetworkConfig.Preview, protocolVersion: int.MaxValue)).InnerException);
    }

    [Fact]
    public void TxInfoTimesAValidityStartBeforeShelleyAsTheLedgerDoes()
    {
        TransactionBuilder builder = WithMaximum(Mint(3, "(con unit ())")).SetValidFrom(0).SetValidTo(86_500);
        UplcDataConstr info = Assert.IsType<UplcDataConstr>(ScriptContextBuilder.BuildTxInfoV3(builder.BuildBody(), builder.BuildWitnessSet(), [Funds], SlotNetworkConfig.Preprod));
        UplcDataConstr range = Assert.IsType<UplcDataConstr>(info.Fields[7]);
        Assert.Equal(1_654_041_600_000, Bound(range, 0));
        Assert.Equal(1_655_769_700_000, Bound(range, 1));
        _ = Assert.Throws<SlotConversionException>(() => builder.Evaluate([Funds], null));
    }

    // A script that traces "x" and then fails. The build's failure message ends with its traces.
    [Fact]
    public void FailedScript_MessageEndsWithItsTraces()
    {
        TransactionBuilder builder = WithMaximum(Mint(3, TracedError));
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], null));
        Assert.StartsWith("Script evaluation failed: mint:0", failure.Message, StringComparison.Ordinal);
        Assert.EndsWith("; traces: x", failure.Message, StringComparison.Ordinal);
    }

    // The message names the script by its own hash, the 56 characters the ledger knows it by.
    [Fact]
    public void FailedScript_MessageNamesTheScriptByItsHash()
    {
        Script script = PlutusV3Script.Create(TestScripts.Wrap($"(program 1.0.0 (lam redeemer {TracedError}))"));
        TransactionBuilder builder = WithMaximum(Mint(3, TracedError));
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], null));
        Assert.Contains(script.HashHex(), failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    // Four traces, the third with a line break and a line separator, the last 220 characters long: the message keeps the last three on one line, within the bound.
    [Fact]
    public void FailedScript_MessageKeepsTheLastTracesOnOneBoundedLine()
    {
        const string marker = "; traces: ";
        string longest = $"[(lam piece [(builtin appendString) piece piece]) (con string \"{new string('c', 110)}\")]";
        string program = Traced("(con string \"dropped\")", Traced("(con string \"first\")", Traced("(con string \"line one\\nline\u2028two\")", Traced(longest, "(error)"))));
        TransactionBuilder builder = WithMaximum(Mint(3, program));
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], null));
        Assert.Contains(marker, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("dropped", failure.Message, StringComparison.Ordinal);
        Assert.True(failure.Message.Length - failure.Message.IndexOf(marker, StringComparison.Ordinal) - marker.Length <= 203);
    }

    // Redeemers need a script data hash over their scripts' languages: CalculateFee given no Plutus script refuses, by the name of that parameter, unless the builder holds a hash.
    [Fact]
    public void CalculateFeeWithRedeemersRefusesNoPlutusScript()
    {
        TransactionBuilder builder = Priced(Mint(3, "(con unit ())"));
        Assert.Equal("scripts", Assert.Throws<ArgumentException>(() => builder.CalculateFee([])).ParamName);
        byte[] hash = [.. Enumerable.Repeat((byte)7, 32)];
        _ = builder.SetScriptDataHash(new Hash32(hash)).CalculateFee([]);
        Assert.Equal(hash, builder.BuildBody().ScriptDataHash?.ToArray());
    }

    // CalculateFee hashed the redeemer at 0 units; Evaluate measures it and clears that hash, CalculateFee after it hashes the measured units, and Build takes them.
    [Fact]
    public void EvaluateClearsTheHashCalculateFeeMade()
    {
        TransactionBuilder builder = Priced(Mint(3, "(con unit ())"));
        List<Script> scripts = [Assert.Single(builder.PlutusScripts)];
        byte[] unmeasured = Assert.NotNull(builder.CalculateFee(scripts).BuildBody().ScriptDataHash).ToArray();
        Assert.Null(builder.Evaluate([Funds], null).BuildBody().ScriptDataHash);
        byte[] measured = Assert.NotNull(builder.CalculateFee(scripts).BuildBody().ScriptDataHash).ToArray();
        Assert.NotEqual(unmeasured, measured);
        _ = builder.Build();
    }

    // Build refuses a redeemer still at 0 units, by its purpose and index; redeemers given with SetRedeemers are written as given, once a script data hash is set.
    [Fact]
    public void BuildRefusesARedeemerOfNoUnits()
    {
        TransactionBuilder builder = Mint(3, "(con unit ())");
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.StartsWith("Redeemer mint:0 has 0 memory units and 0 steps", refusal.Message, StringComparison.Ordinal);
        Redeemers given = Assert.NotNull(builder.Redeemers);
        _ = builder.SetRedeemers(given).SetScriptDataHash(new Hash32(new byte[32])).Build();
    }

    // CalculateFee hashed the redeemer at 0 units and Evaluate cleared that hash: a Build in that order refuses by the missing step, CalculateFee, which makes the hash again.
    [Fact]
    public void BuildAfterCalculateFeeAndEvaluateRefusesByTheMissingCalculateFee()
    {
        TransactionBuilder builder = Priced(Mint(3, "(con unit ())"));
        List<Script> scripts = [Assert.Single(builder.PlutusScripts)];
        _ = builder.CalculateFee(scripts).Evaluate([Funds], null);
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains("no script data hash", refusal.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(TransactionBuilderExtensions.CalculateFee), refusal.Message, StringComparison.Ordinal);
        _ = builder.CalculateFee(scripts).Build();
    }

    // The first CalculateFee took its fee from the change and Evaluate raised the units from 0: the second gives the change that fee back before it takes the new one, so the body is the one a single CalculateFee after Evaluate makes.
    [Fact]
    public void CalculateFeeAfterEvaluateTakesTheFeeFromTheChangeOnce()
    {
        TransactionBuilder builder = Changed(3_200_000).AddInput(Extra.Outref);
        List<Script> scripts = [Assert.Single(builder.PlutusScripts)];
        _ = builder.CalculateFee(scripts).Evaluate([Funds, Extra], null).CalculateFee(scripts);
        TransactionBuilder fresh = Changed(3_200_000).AddInput(Extra.Outref).Evaluate([Funds, Extra], null).CalculateFee(scripts);
        Assert.Equal(CborSerializer.Serialize(fresh.BuildBody()), CborSerializer.Serialize(builder.BuildBody()));
        BuilderFeeTests.AssertConservation(builder.Build(), 8_000_000);
    }

    // A change too small to stand beside the fee is dropped and all of it paid as fee: after Evaluate, the second CalculateFee keeps that leftover as the fee.
    [Fact]
    public void CalculateFeeAfterEvaluateKeepsADroppedChangeAsTheFee()
    {
        TransactionBuilder builder = Changed(200_000);
        List<Script> scripts = [Assert.Single(builder.PlutusScripts)];
        _ = builder.CalculateFee(scripts).Evaluate([Funds], null).CalculateFee(scripts);
        TransactionBuilder fresh = Changed(200_000).Evaluate([Funds], null).CalculateFee(scripts);
        Assert.Null(builder.ChangeOutputIndex);
        Assert.Equal(CborSerializer.Serialize(fresh.BuildBody()), CborSerializer.Serialize(builder.BuildBody()));
        BuilderFeeTests.AssertConservation(builder.Build(), 5_000_000);
    }

    // SetOutputs of a list that still holds the change moves the mark, and the fee taken from it with it: pricing again after Evaluate takes the fee once.
    [Fact]
    public void CalculateFeeAfterSetOutputsThatKeepsTheChangeTakesTheFeeOnce()
    {
        TransactionBuilder builder = Changed(3_200_000).AddInput(Extra.Outref);
        List<Script> scripts = [Assert.Single(builder.PlutusScripts)];
        _ = builder.CalculateFee(scripts);
        _ = builder.SetOutputs([builder.Outputs[1], builder.Outputs[0]]).Evaluate([Funds, Extra], null).CalculateFee(scripts);
        TransactionBuilder fresh = Changed(3_200_000).AddInput(Extra.Outref);
        _ = fresh.SetOutputs([fresh.Outputs[1], fresh.Outputs[0]]).Evaluate([Funds, Extra], null).CalculateFee(scripts);
        Assert.Equal(0, builder.ChangeOutputIndex);
        Assert.Equal(CborSerializer.Serialize(fresh.BuildBody()), CborSerializer.Serialize(builder.BuildBody()));
        BuilderFeeTests.AssertConservation(builder.Build(), 8_000_000);
    }

    // A witness datum needs the hash as a redeemer does: Build refuses until ComputeAndSetScriptDataHash, which CalculateFee calls, makes it.
    [Fact]
    public void BuildRefusesAWitnessDatumWithoutAScriptDataHash()
    {
        TransactionBuilder builder = Priced(new TransactionBuilder().AddPlutusData(PlutusInt.Create(1)));
        InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => builder.Build());
        Assert.Contains(nameof(TransactionBuilderExtensions.CalculateFee), refusal.Message, StringComparison.Ordinal);
        _ = builder.ComputeAndSetScriptDataHash([]).Build();
    }

    // EvaluateTx refuses a protocol version before Conway, 9; at 9 the script runs.
    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    public void EvaluateTxRefusesAVersionBeforeConway(int version)
    {
        TransactionBuilder builder = Mint(3, "(con unit ())");
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        if (version < 9)
        {
            Assert.Equal("protocolVersion", Assert.Throws<ArgumentOutOfRangeException>(
                () => ScriptContextBuilder.EvaluateTx(body, witnesses, [Funds], null, fixture.Pp(fixture.Row("F07")).CostModelsForScriptLanguage, version)).ParamName);
            return;
        }
        _ = Assert.Single(ScriptContextBuilder.EvaluateTx(body, witnesses, [Funds], null, fixture.Pp(fixture.Row("F07")).CostModelsForScriptLanguage, version));
    }

    // A Plutus V3 script does not run where an input is also a reference input (Conway TxInfo.hs:502-512): EvaluateTx refuses by TxBuilder's rule. A V2 script runs.
    [Theory]
    [InlineData(3)]
    [InlineData(2)]
    public void EvaluateTxRefusesAV3ScriptBesideAnInputAlsoReferenced(int language)
    {
        TransactionBuilder builder = Mint(language, language == 3 ? "(con unit ())" : "(lam ctx (con unit ()))").AddReferenceInput(Funds.Outref);
        ConwayTransactionBody body = builder.BuildBody();
        PostAlonzoTransactionWitnessSet witnesses = builder.BuildWitnessSet();
        if (language == 3)
        {
            Assert.Equal(TransactionRule.InputAlsoReferenced, Assert.Throws<TransactionRuleException>(
                () => ScriptContextBuilder.EvaluateTx(body, witnesses, [Funds], null, fixture.Pp(fixture.Row("F07")).CostModelsForScriptLanguage)).Rule);
            return;
        }
        _ = Assert.Single(ScriptContextBuilder.EvaluateTx(body, witnesses, [Funds], null, fixture.Pp(fixture.Row("F07")).CostModelsForScriptLanguage));
    }

    // BuildScriptContextV3 wants its lists in ledger order, which only the library makes: it is not public.
    [Fact]
    public void BuildScriptContextV3IsNotPublic() =>
        Assert.Null(typeof(ScriptContextBuilder).GetMethod(nameof(ScriptContextBuilder.BuildScriptContextV3)));

    // A trace call that says its message and then returns the term it was given.
    private static string Traced(string message, string rest) => $"(force [{Trace} {message} (delay {rest})])";

    // The time of a finite bound: side 0 is the lower bound, side 1 the upper; each is Constr 0 [Constr 1 [time], closed].
    private static long Bound(UplcDataConstr range, int side) =>
        (long)Assert.IsType<UplcDataInteger>(Assert.Single(Assert.IsType<UplcDataConstr>(Assert.IsType<UplcDataConstr>(range.Fields[side]).Fields[0]).Fields)).Value;

    // The builders run no script without a maximum in the parameters: these carry one, and no cost models, so each row keeps its own reason.
    private TransactionBuilder WithMaximum(TransactionBuilder builder)
    {
        builder.ProtocolParams = fixture.Pp(fixture.Row("F09")) with { CostModelsForScriptLanguage = null };
        return builder;
    }

    // F09's parameters whole: the maximum and the cost models, which CalculateFee hashes.
    private TransactionBuilder Priced(TransactionBuilder builder)
    {
        builder.ProtocolParams = fixture.Pp(fixture.Row("F09"));
        return builder;
    }

    // Mint's transaction with an ada-only change output marked by AsChange, added before the parameters so that its coin stands as given: Funds leaves 200,000 beside the minted output, and Extra pays for a larger change.
    private TransactionBuilder Changed(ulong coin) => Priced(Mint(3, "(con unit ())").AddOutput(new OutputBuilder(AddressBytes, Lovelace.Create(coin)).AsChange()));

    private static TransactionBuilder Mint(int language, string result)
    {
        byte[] wrapped = TestScripts.Wrap($"(program 1.0.0 (lam redeemer {result}))");
        Script script = language switch
        {
            1 => PlutusV1Script.Create(wrapped),
            2 => PlutusV2Script.Create(wrapped),
            _ => PlutusV3Script.Create(wrapped)
        };
        const string asset = "00";
        string policy = script.HashHex();
        return new TransactionBuilder()
            .AddInput(Funds.Outref)
            .AddOutput(new OutputBuilder(AddressBytes, LovelaceWithMultiAsset.Create(4_800_000, TestScripts.OneToken(policy))))
            .SetFee(200_000)
            .AddMint(PolicyId.Parse(policy), asset, 1, script, PlutusInt.Create(0));
    }
}
