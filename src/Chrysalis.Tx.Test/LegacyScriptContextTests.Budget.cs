using System.Text.Json;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.Cek;
using Chrysalis.Plutus.Types;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Xunit;

namespace Chrysalis.Tx.Test;

// TCTX: scripts run with the protocol's maximum execution units as their budget (cardano-ledger 95b369053f, Alonzo/Plutus/Evaluate.hs:336-394),
// and a V3 script with bytes after its program is refused (plutus 1.71.0.0, SerialisedScript.hs:261-264). The expectations are the ledger's, written here.
public sealed partial class LegacyScriptContextTests
{
    // A script with no normal form: it runs until a budget stops it.
    private static Script Omega => PlutusV3Script.Create(3, TestScripts.Wrap("(program 1.0.0 (lam ctx [ (lam x [ x x ]) (lam x [ x x ]) ]))"));

    private ProtocolParams Parameters => fixture.Pp(fixture.Row("F09"));

    // The F09 parameters with one part of the maximum ("memory" or "steps") replaced.
    private ProtocolParams WithMaximum(string part, ulong value) => Parameters with
    {
        MaxTxExUnits = part == "memory" ? ExUnits.Create(value, Parameters.MaxTxExUnits!.Value.Steps) : ExUnits.Create(Parameters.MaxTxExUnits!.Value.Mem, value)
    };

    // A Probe of the language with one byte after its program.
    private static Script WithTrailingByte(int language)
    {
        byte[] bytes = [.. Probe(language, language == 3 ? "ctx" : "red ctx").Bytes().Span, 0x00];
        return language switch
        {
            1 => PlutusV1Script.Create(1, bytes),
            2 => PlutusV2Script.Create(2, bytes),
            _ => PlutusV3Script.Create(3, bytes)
        };
    }

    // ── Controls: green on the base, and they stay green ──

    // R2's builder evaluates for real, using part of the maximum.
    [Fact]
    public void AScriptUnderTheMaximumEvaluates()
    {
        TransactionBuilder builder = Mint(Probe(3, "ctx"));
        builder.ProtocolParams = Parameters;
        ExUnits units = Assert.Single(Assert.IsType<RedeemerMap>(builder.Evaluate([Funds], SlotNetworkConfig.Preview).BuildWitnessSet().Redeemers?.Value).Value).Value.ExUnits;
        ExUnits maximum = Parameters.MaxTxExUnits!.Value;
        Assert.True(units.Mem > 0 && units.Steps > 0 && units.Mem < maximum.Mem && units.Steps < maximum.Steps);
    }

    // The ledger keeps the remainder of a V1 or V2 script: it runs, at the cost of the same program without the byte.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AV1OrV2ScriptWithTrailingBytesStillRuns(int language) => Assert.Equal(
        Assert.Single(Evaluate(Mint(Probe(language, "red ctx")), [Funds])).ExUnits, Assert.Single(Evaluate(Mint(WithTrailingByte(language)), [Funds])).ExUnits);

    // A transaction that runs no script needs no maximum.
    [Fact]
    public void AScriptlessBuilderNeedsNoMaximum()
    {
        TransactionBuilder builder = new TransactionBuilder().AddInput(Funds.Outref).SetFee(Fee);
        Assert.Same(builder, builder.Evaluate([Funds], null));
    }

    // ── Red first: each row fails on the base, where nothing limits a script or checks its bytes ──

    // The ledger gives each script the whole maximum and fails one that needs more (Evaluate.hs:352, :380-391).
    [Theory]
    [InlineData("memory")]
    [InlineData("steps")]
    public void EvaluateStopsAScriptOverTheMaximum(string part)
    {
        TransactionBuilder builder = Mint(Probe(3, "ctx"));
        builder.ProtocolParams = WithMaximum(part, 1);
        _ = Assert.IsType<BudgetExceededException>(Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], SlotNetworkConfig.Preview)).InnerException);
    }

    // On the base nothing stops the script: the join waits its 30 seconds and its assertion fails.
    [Fact]
    public void AScriptThatNeverEndsStopsUnderTheMaximum()
    {
        TransactionBuilder builder = Mint(Omega);
        builder.ProtocolParams = Parameters;
        Exception? thrown = null;
        Thread run = new(() => thrown = Record.Exception(() => builder.Evaluate([Funds], SlotNetworkConfig.Preview))) { IsBackground = true };
        run.Start();
        Assert.True(run.Join(TimeSpan.FromSeconds(30)), "The script was still running after 30 seconds: no budget stopped it.");
        _ = Assert.IsType<BudgetExceededException>(Assert.IsType<InvalidOperationException>(thrown).InnerException);
    }

    // With no maximum a script is not run.
    [Theory]
    [InlineData("no parameters")]
    [InlineData("no maximum")]
    public void EvaluationWithoutAMaximumIsRefused(string shape)
    {
        TransactionBuilder builder = Mint(Probe(3, "ctx"));
        builder.ProtocolParams = shape == "no maximum" ? Parameters with { MaxTxExUnits = null } : null;
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], SlotNetworkConfig.Preview));
        Assert.Null(error.InnerException);
        Assert.Contains("maximum execution units", error.Message, StringComparison.Ordinal);
    }

    // A V3 script with a byte after its program is refused, carried in the witness set or by a reference input (SerialisedScript.hs:261-264).
    [Theory]
    [InlineData("witness")]
    [InlineData("reference")]
    public void AV3ScriptWithTrailingBytesIsRefused(string source)
    {
        Script script = WithTrailingByte(3);
        bool witness = source == "witness";
        TransactionBuilder builder = witness ? Mint(script) : new TransactionBuilder().AddInput(Funds.Outref).SetFee(Fee).AddReferenceInput(Reference.Outref)
            .AddMint(PolicyId.Parse(script.HashHex()), "00", 1).SetRedeemers(RedeemerWire((1, 0, PlutusInt.Create(9))));
        ResolvedInput[] inputs = witness ? [Funds] : [Funds, IndefiniteReference(script)];
        _ = Assert.Throws<TransactionRuleException>(() => Evaluate(builder, inputs));
    }

    // The ledger refuses a part of a maximum above the signed 64-bit range (ExUnits.hs:209-225); the builders refuse it too, not cap it.
    [Theory]
    [InlineData("memory")]
    [InlineData("steps")]
    public void AMaximumAboveTheLedgersRangeIsRefused(string part)
    {
        TransactionBuilder builder = Mint(Probe(3, "ctx"));
        builder.ProtocolParams = WithMaximum(part, 1UL << 63);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => builder.Evaluate([Funds], SlotNetworkConfig.Preview));
        Assert.Null(error.InnerException);
        Assert.Contains("9223372036854775807", error.Message, StringComparison.Ordinal);
    }

    // ── With the code: they name the new parameter and the new rule ──

    // F07 to F09 as CliScriptSpendsEvaluateToTheCliUnits reads them, run under a budget of the units cardano-cli wrote less the given cuts.
    private (RedeemerInfo Declared, EvaluationResult Result) CliEvaluate(string id, long memoryCut, long stepsCut)
    {
        JsonElement row = fixture.Row(id);
        PostMaryTransaction tx = fixture.Tx(row);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(tx.Witnesses.Value);
        RedeemerInfo declared = Assert.Single(ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers));
        return (declared, Assert.Single(ScriptContextBuilder.EvaluateTx(Assert.IsType<ConwayTransactionBody>(tx.Body.Value), witnesses, CliInputs(row), SlotNetworkConfig.Preview,
            fixture.Pp(row).CostModelsForScriptLanguage, budget: new ExBudget((long)declared.ExUnitsSteps - stepsCut, (long)declared.ExUnitsMem - memoryCut))));
    }

    // A script that uses exactly its budget passes (ExBudgetMode.hs:155: it fails only below zero).
    [Theory]
    [InlineData("F07")]
    [InlineData("F08")]
    [InlineData("F09")]
    public void ACliVectorEvaluatesAtExactlyItsUnits(string id)
    {
        (RedeemerInfo declared, EvaluationResult result) = CliEvaluate(id, 0, 0);
        Assert.Equal((declared.ExUnitsMem, declared.ExUnitsSteps), (result.ExUnits.Mem, result.ExUnits.Steps));
    }

    // One unit less of either part stops it.
    [Theory]
    [InlineData("F07", "memory")]
    [InlineData("F07", "steps")]
    [InlineData("F08", "memory")]
    [InlineData("F08", "steps")]
    [InlineData("F09", "memory")]
    [InlineData("F09", "steps")]
    public void ACliVectorOneUnitShortIsStopped(string id, string part) =>
        Assert.IsType<BudgetExceededException>(Assert.Throws<InvalidOperationException>(() => CliEvaluate(id, part == "memory" ? 1 : 0, part == "steps" ? 1 : 0)).InnerException);

    [Fact]
    public void TheTrailingBytesErrorNamesItsRule()
    {
        TransactionRuleException error = Assert.Throws<TransactionRuleException>(() => Evaluate(Mint(WithTrailingByte(3)), [Funds]));
        Assert.Equal(TransactionRule.ScriptTrailingBytes, error.Rule);
        Assert.Equal("A Plutus V3 script has 1 bytes after its program; the ledger refuses it.", error.Message);
    }
}
