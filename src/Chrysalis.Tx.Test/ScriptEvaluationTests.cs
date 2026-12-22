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
        PostAlonzoTransactionOutput.Create(new Address(AddressBytes), Lovelace.Create(5_000_000)));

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
        PlutusDataConstr info = Assert.IsType<PlutusDataConstr>(ScriptContextBuilder.BuildTxInfoV3(builder.BuildBody(), builder.BuildWitnessSet(), [Funds], SlotNetworkConfig.Preprod));
        PlutusDataConstr range = Assert.IsType<PlutusDataConstr>(info.Fields[7]);
        Assert.Equal(1_654_041_600_000, Bound(range, 0));
        Assert.Equal(1_655_769_700_000, Bound(range, 1));
        _ = Assert.Throws<SlotConversionException>(() => builder.Evaluate([Funds], null));
    }

    // L1-T3a: a script that traces "x" and then fails. The build's failure message ends with its traces.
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
        Script script = PlutusV3Script.Create(3, TestScripts.Wrap($"(program 1.0.0 (lam redeemer {TracedError}))"));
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
        string program = Traced("(con string \"dropped\")", Traced("(con string \"first\")", Traced("(con string \"line one\\nline\\u2028two\")", Traced(longest, "(error)"))));
        TransactionBuilder builder = WithMaximum(Mint(3, program));
        InvalidOperationException failure = Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], null));
        Assert.Contains(marker, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("dropped", failure.Message, StringComparison.Ordinal);
        Assert.True(failure.Message.Length - failure.Message.IndexOf(marker, StringComparison.Ordinal) - marker.Length <= 203);
    }

    // A trace call that says its message and then returns the term it was given.
    private static string Traced(string message, string rest) => $"(force [{Trace} {message} (delay {rest})])";

    // The time of a finite bound: side 0 is the lower bound, side 1 the upper; each is Constr 0 [Constr 1 [time], closed].
    private static long Bound(PlutusDataConstr range, int side) =>
        (long)Assert.IsType<PlutusDataInteger>(Assert.Single(Assert.IsType<PlutusDataConstr>(Assert.IsType<PlutusDataConstr>(range.Fields[side]).Fields[0]).Fields)).Value;

    // The builders run no script without a maximum in the parameters: these carry one, and no cost models, so each row keeps its own reason.
    private TransactionBuilder WithMaximum(TransactionBuilder builder)
    {
        builder.ProtocolParams = fixture.Pp(fixture.Row("F09")) with { CostModelsForScriptLanguage = null };
        return builder;
    }

    private static TransactionBuilder Mint(int language, string result)
    {
        byte[] wrapped = TestScripts.Wrap($"(program 1.0.0 (lam redeemer {result}))");
        Script script = language switch
        {
            1 => PlutusV1Script.Create(1, wrapped),
            2 => PlutusV2Script.Create(2, wrapped),
            _ => PlutusV3Script.Create(3, wrapped)
        };
        const string asset = "00";
        string policy = script.HashHex();
        return new TransactionBuilder()
            .AddInput(Funds.Outref)
            .AddOutput(AddressBytes, LovelaceWithMultiAsset.Create(4_800_000, TestScripts.OneToken(policy)))
            .SetFee(200_000)
            .AddMint(PolicyId.Parse(policy), asset, 1, script, PlutusInt.Create(0));
    }
}
