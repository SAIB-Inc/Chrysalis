using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Xunit;
using Script = Chrysalis.Codec.Types.Cardano.Core.Scripts.Script;

namespace Chrysalis.Tx.Test.Fees;

// DEVNET-RC-3 (T8 section 12, the VERD item): the node's verdict on each overlap and native reference-script shape, as a devnet run kept it in TestData/verd/verdicts.json (the facts of the default call
// under "v10", of the pv11 call under "v11"; words and numbers only, no transaction and no output), and the builder's answer for the same shape rebuilt from T8's own shape builders: it builds where the node
// accepted, and where the node refused it throws the rule's exception (an input that is also a reference input, or for RC-GATE 37a a V3 script with a byte after its program) or "Insufficient collateral funds." (E10-d).
public sealed partial class BuilderFeeTests
{
    private static readonly string[] VerdictWords = ["Accepted", "RefusedAtBuild", "RefusedAtSubmission"];

    private static readonly string[] CommandWords = ["CliBuild", "CliBuildRaw", "TxBuilder"];

    [Theory]
    [InlineData("e3a", 10UL)]
    [InlineData("e3b", 10UL)]
    [InlineData("e3c", 10UL)]
    [InlineData("e3d", 10UL)]
    [InlineData("e10a", 10UL)]
    [InlineData("e10b", 10UL)]
    [InlineData("e10c", 10UL)]
    [InlineData("e10d", 10UL)]
    [InlineData("trail3", 10UL)]
    [InlineData("trail2", 10UL)]
    [InlineData("e3a", 11UL)]
    [InlineData("e3b", 11UL)]
    [InlineData("e3c", 11UL)]
    [InlineData("e3d", 11UL)]
    public async Task TheBuilderGivesTheVerdictTheNodeKept(string shape, ulong major)
    {
        using JsonDocument file = LoadVerdicts();
        string verdict = file.RootElement.GetProperty("v" + major).GetProperty(shape + "_v" + major + "_verdict").GetString()!;
        Func<Task<Transaction>> complete = VerdictShape(shape, major);
        if (verdict == "Accepted")
        {
            Assert.NotEmpty((await complete()).Body.Inputs);
        }
        else if (shape.StartsWith("e3", StringComparison.Ordinal))
        {
            Assert.Equal(TransactionRule.InputAlsoReferenced, (await Assert.ThrowsAsync<TransactionRuleException>(complete)).Rule);
        }
        else if (shape == "trail3")
        {
            Assert.Equal(TransactionRule.ScriptTrailingBytes, (await Assert.ThrowsAsync<TransactionRuleException>(complete)).Rule);
        }
        else
        {
            Assert.Equal("Insufficient collateral funds.", (await Assert.ThrowsAsync<InvalidOperationException>(complete)).Message);
        }
    }

    // The recorded file is address-free (DEVNET-RC plan D12) and has exactly the shape the facts writer gives: two calls, "v10" with ten rows and "v11" with four; every key lower-case words and digits;
    // a verdict is one of three words and a command one of three; a tag path (at most 16 numbers of 0 to 99, as DevnetChain.TagPath writes it) stands only under a key ending "_path" and only for a refusal at
    // submission; every other value is a flag or a whole number that fits 64 bits, so that no hash, key or transaction can be kept as a number. A failure names the key, never the value.
    [Fact]
    public void TheRecordedVerdictsHoldOnlyNumbersAndWords()
    {
        using JsonDocument file = LoadVerdicts();
        Assert.True(file.RootElement.EnumerateObject().Select(call => call.Name).SequenceEqual(["v10", "v11"]), "the calls are v10 and v11");
        foreach ((string call, int rows) in new[] { ("v10", 10), ("v11", 4) })
        {
            Dictionary<string, JsonElement> facts = file.RootElement.GetProperty(call).EnumerateObject().ToDictionary(fact => fact.Name, fact => fact.Value, StringComparer.Ordinal);
            string[] verdicts = [.. facts.Keys.Where(name => name.EndsWith("_verdict", StringComparison.Ordinal))];
            Assert.True(verdicts.Length == rows, call + " holds " + rows + " verdict rows");
            foreach ((string name, JsonElement value) in facts)
            {
                Assert.Matches("^[a-z][a-z0-9_]*$", name);
                Assert.True(name.EndsWith("_verdict", StringComparison.Ordinal) ? value.ValueKind == JsonValueKind.String && VerdictWords.Contains(value.GetString()!)
                    : name.EndsWith("_command", StringComparison.Ordinal) ? value.ValueKind == JsonValueKind.String && CommandWords.Contains(value.GetString()!)
                    : name.EndsWith("_path", StringComparison.Ordinal) ? value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= 16 && value.EnumerateArray().All(step => step.TryGetInt32(out int tag) && tag is >= 0 and <= 99)
                    : value.ValueKind is JsonValueKind.True or JsonValueKind.False || (value.ValueKind == JsonValueKind.Number && value.TryGetUInt64(out _)), call + " " + name + " is not of its kind");
            }
            foreach (string verdict in verdicts)
            {
                string label = verdict[..^"_verdict".Length];
                Assert.True(facts.ContainsKey(label + "_command"), call + " " + label + " has a command");
                bool refused = facts[verdict].GetString() == "RefusedAtSubmission";
                Assert.True(refused == facts.ContainsKey(label + "_path"), call + " " + label + " has a path exactly when refused at submission");
            }
        }
    }

    // The shape of T8 section 12 as T8's own builders make it, at one protocol version, ready to complete.
    private Func<Task<Transaction>> VerdictShape(string shape, ulong major)
    {
        ProtocolParams pp = Parameters(major);
        (_, ResolvedInput input, ResolvedInput collateral, PlutusV3Script script, ExUnits units) = ScriptVector();
        (_, ResolvedInput native, ResolvedInput carrier) = NativeScriptInput(0x40);
        return shape switch
        {
            "e3a" => () => Overlap(pp, "key").Builder.CompleteAsync(TestContext.Current.CancellationToken),
            "e3b" => () => Overlap(pp, "v2").Builder.CompleteAsync(TestContext.Current.CancellationToken),
            "e3c" => () => Overlap(pp, "v3").Builder.CompleteAsync(TestContext.Current.CancellationToken),
            "e3d" => () => ScriptSpend(pp, input, collateral, script, (_, _, _) => Result(units.Mem, units.Steps)).AddReferenceInput(Utxo(0x50, 5_000_000)).CompleteAsync(TestContext.Current.CancellationToken),
            "e10a" => () => new TxBuilder(new CliSnapshotProvider(pp, [native, carrier])).AddInput(native).AddReferenceInput(carrier).PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient).CompleteAsync(TestContext.Current.CancellationToken),
            "e10b" => () => new TxBuilder(new CliSnapshotProvider(pp, [native, carrier, collateral])).AddInput(native).AddReferenceInput(carrier).PayLovelace(Recipient, 2_000_000).SetChangeAddress(Recipient)
                .ProvideCollateral([collateral]).CompleteAsync(TestContext.Current.CancellationToken),
            "e10c" => () => V3Spend(pp, collateral, native, carrier).ProvideCollateral([collateral]).AddInput(native).AddReferenceInput(carrier).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken),
            "e10d" => () => V3Spend(pp, native, carrier).AddInput(native).AddReferenceInput(carrier).UseEvaluator((_, _, _) => Result(units.Mem, units.Steps)).CompleteAsync(TestContext.Current.CancellationToken),
            "trail3" => () => TailSpend(pp, 3).CompleteAsync(TestContext.Current.CancellationToken),
            "trail2" => () => TailSpend(pp, 2).CompleteAsync(TestContext.Current.CancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
    }

    // RC-GATE 37a: a spend of the cli's V2 program and one byte after it, as a V2 script or, byte for byte, as a V3 script, under the built-in evaluator (where the trailing-bytes rule runs), with F09's collateral.
    private TxBuilder TailSpend(ProtocolParams pp, int language)
    {
        (_, _, ResolvedInput collateral, _, _) = ScriptVector();
        byte[] bytes = [.. CliProgram(2).Bytes().Span, 0x00];
        Script script = language == 2 ? PlutusV2Script.Create(2, bytes) : PlutusV3Script.Create(3, bytes);
        ResolvedInput input = new(Utxo(0x30, 0).Outref, new OutputBuilder([0x70, .. script.Hash().AsSpan()], Lovelace.FromAmount(30_000_000)).WithInlineDatum(PlutusInt.Create(42)).Build());
        return new TxBuilder(new CliSnapshotProvider(pp, [input, collateral])).AddInput(input, PlutusInt.Create(42)).PayLovelace(Recipient, 2_000_000)
            .SetChangeAddress(Recipient).ProvideScript(script).ProvideCollateral([collateral]);
    }

    private static JsonDocument LoadVerdicts() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "verd", "verdicts.json")));
}
