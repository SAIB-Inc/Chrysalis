using System.Globalization;
using System.Text.Json;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Multiplexer;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test;
using Chrysalis.Wallet.Models.Keys;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;
using EvaluationResult = Chrysalis.Plutus.VM.Models.EvaluationResult;

namespace Chrysalis.IntegrationTests;

/// <summary>
/// VERD of the release-candidate gate (T8 plan section 12, DEVNET-RC plan 5.6): the node's verdict on the overlap and native reference-script shapes, each built by cardano-cli (trail3: TxBuilder's body when both cli commands refuse it, DEVNET-RC-4).
/// The case reads the node's protocol version, builds the shapes of that version from one confirmed set-up, signs the body in process (the cli's, or TxBuilder's for trail3 when both cli commands refuse it), submits it and keeps the verdict,
/// the command that built the body and, for a refusal, its constructor-tag path as facts (words, numbers and tag paths only); then TxBuilder, given the same real outputs, must give the node's verdict before submission. Every credential is the wallet's key hash or the hash of a public script.
/// </summary>
public sealed class VerdictCaptureRcTests
{
    private const string Unit = "(con unit ())";
    private const ulong RawFee = 600_000;
    private static readonly Script V2 = PlutusV2Script.Create(2, TestScripts.Wrap("(program 1.0.0 (lam d (lam r (lam c " + Unit + "))))"));
    private static readonly Script V3 = PlutusV3Script.Create(3, TestScripts.Wrap("(program 1.0.0 (lam c " + Unit + "))"));
    // RC-GATE 37a (TCTX plan section 8): the V2 program and one byte after it, as a V2 script and, byte for byte, as a V3 script; the ledger keeps the byte for V2 and refuses it from V3 on (plutus SerialisedScript.hs:261-264).
    private static readonly byte[] Tail = [.. V2.Bytes().Span, 0x00];
    private static readonly Script V2Tail = PlutusV2Script.Create(2, Tail);
    private static readonly Script V3Tail = PlutusV3Script.Create(3, Tail);
    private static readonly NativeScript Native = ScriptAll.Create(1, CborList.Create<NativeScript>([]));
    private static readonly MultiSigScript NativeReference = MultiSigScript.Create(0, Native);

    // The ledger's verdicts, from T8 section 4 (L1 and L2), never from the code under test: a shape's outputs and what it does with them, then whether the node accepts it at version 10 and at 11.
    // Overlap: its first spent output is also a reference input; Elsewhere: another output (the reference-script output) is its reference input; a native spend names the reference-script output as its script.
    private static readonly Shape[] Shapes =
    [
        new("e3a", FactWord.E3A, [Lock.Key], Overlap: true, Elsewhere: false, Collateral: false, Accepted10: false, Accepted11: true),
        new("e3b", FactWord.E3B, [Lock.V2], Overlap: true, Elsewhere: false, Collateral: true, Accepted10: false, Accepted11: true),
        new("e3c", FactWord.E3C, [Lock.V3], Overlap: true, Elsewhere: false, Collateral: true, Accepted10: false, Accepted11: false),
        new("e3d", FactWord.E3D, [Lock.V3], Overlap: false, Elsewhere: true, Collateral: true, Accepted10: true, Accepted11: true),
        new("e10a", FactWord.E10A, [Lock.Native], Overlap: false, Elsewhere: false, Collateral: false, Accepted10: true, Accepted11: null),
        new("e10b", FactWord.E10B, [Lock.Native], Overlap: false, Elsewhere: false, Collateral: true, Accepted10: true, Accepted11: null),
        new("e10c", FactWord.E10C, [Lock.Native, Lock.V3], Overlap: false, Elsewhere: false, Collateral: true, Accepted10: true, Accepted11: null),
        new("e10d", FactWord.E10D, [Lock.Native, Lock.V3], Overlap: false, Elsewhere: false, Collateral: false, Accepted10: false, Accepted11: null),
        new("trail3", FactWord.Trail3, [Lock.V3Tail], Overlap: false, Elsewhere: false, Collateral: true, Accepted10: false, Accepted11: null),
        new("trail2", FactWord.Trail2, [Lock.V2Tail], Overlap: false, Elsewhere: false, Collateral: true, Accepted10: true, Accepted11: null)
    ];

    // Why the ledger refuses a shape, from cardano-ledger f649f97510, as the first constructor tags of the node's refusal: the ledger's UTXOW failure (ConwayLedger.hs, tag 1) holding its UTXO failure
    // (ConwayUtxow.hs:227, tag 0), which is BabbageNonDisjointRefInputs (ConwayUtxo.hs:333, tag 22), InsufficientCollateral (:323, tag 12), or, for a Plutus V3 script that runs beside an overlap at
    // version 11, the UTXOS failure (:311, tag 0) CollectErrors (ConwayUtxos.hs:120, tag 1).
    // The E3-c reason at version 11 is pinned to the UTXOS failure's CollectErrors level only: DevnetChain.TagPath stops there, so the level below it (the V3 context's refusal of an input that is also a reference input)
    // is not read, and a raw body that failed for another collect error (a missing redeemer, script or cost model) would match too. What else holds the row: the same flags pass cli build at version 10 and fail it
    // at 11, and E3-d, which differs only in its reference input, is accepted at 11.
    // Trail3 (RC-GATE 37a): the UTXOW failure (tag 1) MalformedScriptWitnesses (cardano-ledger f649f97510, the devnet node's, ConwayUtxow.hs:243, tag 16; 95b369053f has it at :254): a V3 script with a byte after its program; read as a prefix like the others.
    private static readonly Dictionary<(FactWord Shape, int Version), int[]> Reasons = new()
    {
        [(FactWord.E3A, 10)] = [1, 0, 22],
        [(FactWord.E3B, 10)] = [1, 0, 22],
        [(FactWord.E3C, 10)] = [1, 0, 22],
        [(FactWord.E3C, 11)] = [1, 0, 0, 1],
        [(FactWord.E10D, 10)] = [1, 0, 12],
        [(FactWord.Trail3, 10)] = [1, 16]
    };

    private enum Lock { Key, V2, V3, Native, V2Tail, V3Tail }

    private sealed record Shape(string Key, FactWord Id, Lock[] Spends, bool Overlap, bool Elsewhere, bool Collateral, bool Accepted10, bool? Accepted11)
    {
        internal bool? Accepted(int version) => version switch { 10 => Accepted10, 11 => Accepted11, _ => null };
    }

    private sealed record Observed(Shape Shape, int Version, FactWord Verdict, int[]? Path);

    /// <summary>Builds each shape of the node's protocol version with cardano-cli (trail3: TxBuilder's body when both cli commands refuse it), submits it and keeps the node's verdict, which must be the ledger's (T8 section 12); TxBuilder must give the same verdict.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task TheNodesVerdictsAreTheLedgers()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        List<Observed> observed = [];
        List<string> builderMismatches = [];
        await FundedIntegrationTests.WithWalletKeyAsync((key, token) => RunAsync(key, observed, builderMismatches, token), deadline.Token);
        // Outside the key callback, which replaces every exception by its type name: only shape ids and verdict words, reported all at once.
        // A row differs unless the node itself gave the ledger's word: see Differs.
        string[] mismatches = [.. observed.Where(Differs)
            .Select(row => row.Shape.Id.ToString() + " at " + row.Version.ToString(CultureInfo.InvariantCulture) + " node " + row.Verdict.ToString())];
        Assert.True(mismatches.Length == 0, "The node's verdicts differ from the ledger's: " + string.Join("; ", mismatches));
        Assert.Equal(Shapes.Count(shape => shape.Accepted(observed[0].Version) is not null), observed.Count);
        Assert.True(builderMismatches.Count == 0, "TxBuilder differs from the node's verdict: " + string.Join("; ", builderMismatches));
    }

    // True when the node's word on a row is not the ledger's. A shape the ledger accepts must be accepted. A shape it refuses must be refused at submission, which is the node's own word, never at build (the cli's
    // refusal, with no word from the node, must not pass for it), and for the ledger's reason: every refused row has an entry in Reasons, and a row without one differs.
    private static bool Differs(Observed row) => row.Shape.Accepted(row.Version) is true
        ? row.Verdict != FactWord.Accepted
        : row.Verdict != FactWord.RefusedAtSubmission || row.Path is not { } path || !Reasons.TryGetValue((row.Shape.Id, row.Version), out int[]? reason) || !path.AsSpan().StartsWith(reason);

    private static async Task RunAsync(PrivateKey key, List<Observed> observed, List<string> builderMismatches, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "verdicts", cancellationToken);
        int version = (int)chain.Parameters.ProtocolVersion!.Value.Major;
        chain.Facts.Set("protocol_major", version);
        chain.Facts.Set("protocol_minor", chain.Parameters.ProtocolVersion!.Value.SequenceNumber);
        Shape[] shapes = [.. Shapes.Where(shape => shape.Accepted(version) is not null)];
        chain.Require(1, shapes.Length != 0);
        string suffix = "_v" + version.ToString(CultureInfo.InvariantCulture);

        // One confirmed set-up: the shared collateral and reference-script outputs, then each shape's own spent outputs, every one with a lovelace of its own so that it is found again by it.
        Address wallet = new(chain.AddressBytes);
        ulong lovelace = 2_000_000;
        List<(string Name, TransactionOutput Output)> outputs =
        [
            ("c", PostAlonzoTransactionOutput.Create(wallet, Lovelace.Create(3_000_000))),
            ("r", PostAlonzoTransactionOutput.Create(wallet, Lovelace.Create(lovelace), scriptRef: new CborEncodedValue(CborSerializer.Serialize(NativeReference))))
        ];
        outputs.AddRange(shapes.SelectMany(shape => shape.Spends.Select((kind, index) => (Name(shape, index), Locked(kind, wallet, ++lovelace)))));
        PostMaryTransaction setup = await chain.BuildAsync(1, builder => outputs.Aggregate(builder, (current, entry) => current.AddOutput(entry.Output)), cancellationToken);
        _ = await chain.AcceptAsync(1, setup, fromFunds: true, cancellationToken);
        Dictionary<string, ResolvedInput> held = outputs.ToDictionary(entry => entry.Name, entry => DevnetChain.Output(setup, DevnetChain.IndexOfLovelace(setup, entry.Output.Amount().Lovelace())), StringComparer.Ordinal);
        await chain.WaitForAsync(1, held["r"].Outref, cancellationToken);
        chain.Facts.Set("setup_outputs", outputs.Count);

        // The public script files and the parameters stay in the session's temp folder, which is deleted with it.
        string parameterFile = chain.TempFile("parameters.json"), v2File = chain.TempFile("v2.script"), v3File = chain.TempFile("v3.script"), v2TailFile = chain.TempFile("v2tail.script"), v3TailFile = chain.TempFile("v3tail.script");
        await File.WriteAllTextAsync(parameterFile, chain.ParametersJson.GetRawText(), cancellationToken);
        await File.WriteAllTextAsync(v2File, Envelope("PlutusScriptV2", V2), cancellationToken);
        await File.WriteAllTextAsync(v3File, Envelope("PlutusScriptV3", V3), cancellationToken);
        await File.WriteAllTextAsync(v2TailFile, Envelope("PlutusScriptV2", V2Tail), cancellationToken);
        await File.WriteAllTextAsync(v3TailFile, Envelope("PlutusScriptV3", V3Tail), cancellationToken);
        string[] network = ["--socket-path", Env.Required(Env.Socket), "--testnet-magic", Env.NetworkMagic.ToString(CultureInfo.InvariantCulture)];
        // build-raw wants the units each Plutus script may use, as (steps, memory): a hundredth of the node's maximum per transaction, far above the cost of an always-succeeding script and paid for by RawFee.
        ExUnits maximum = chain.Parameters.MaxTxExUnits!.Value;
        chain.Facts.Set("max_tx_mem", maximum.Mem);
        chain.Facts.Set("max_tx_steps", maximum.Steps);
        string units = "(" + (maximum.Steps / 100).ToString(CultureInfo.InvariantCulture) + "," + (maximum.Mem / 100).ToString(CultureInfo.InvariantCulture) + ")";
        using NodeClient node = await NodeConnections.OpenAsync(cancellationToken);

        foreach (Shape shape in shapes)
        {
            chain.Stage(2 + observed.Count);
            string label = shape.Key + suffix;
            ResolvedInput[] spends = [.. shape.Spends.Select((_, index) => held[Name(shape, index)])];

            // The shape's inputs as cardano-cli flags; build-raw also wants the units of each Plutus script.
            string[] Inputs(bool raw)
            {
                List<string> flags = [];
                for (int index = 0; index < spends.Length; index++)
                {
                    flags.AddRange(["--tx-in", Text(spends[index])]);
                    if (shape.Spends[index] is Lock.V2 or Lock.V3 or Lock.V2Tail or Lock.V3Tail)
                    {
                        flags.AddRange(["--tx-in-script-file", shape.Spends[index] == Lock.V2 ? v2File : shape.Spends[index] == Lock.V3 ? v3File : shape.Spends[index] == Lock.V2Tail ? v2TailFile : v3TailFile, "--tx-in-inline-datum-present", "--tx-in-redeemer-value", "42"]);
                        flags.AddRange(raw ? ["--tx-in-execution-units", units] : []);
                    }
                    flags.AddRange(shape.Spends[index] == Lock.Native ? ["--simple-script-tx-in-reference", Text(held["r"])] : []);
                }
                flags.AddRange(shape.Overlap ? ["--read-only-tx-in-reference", Text(spends[0])] : []);
                flags.AddRange(shape.Elsewhere ? ["--read-only-tx-in-reference", Text(held["r"])] : []);
                flags.AddRange(shape.Collateral ? ["--tx-in-collateral", Text(held["c"])] : []);
                return [.. flags];
            }

            async Task<PostMaryTransaction?> CliAsync(string command, string[] arguments)
            {
                string file = chain.TempFile(command + "_" + label + ".body");
                (int exit, string text) = await chain.RunCliAsync(command + "_" + label, [.. arguments, "--out-file", file], cancellationToken);
                chain.Facts.Set(command + "_" + label + "_usage", text.Contains("Usage:", StringComparison.Ordinal));
                chain.Facts.Write();
                if (exit != 0)
                {
                    return null;
                }
                using JsonDocument envelope = JsonDocument.Parse(await File.ReadAllTextAsync(file, cancellationToken));
                return Assert.IsType<PostMaryTransaction>(Transaction.Read(Convert.FromHexString(envelope.RootElement.GetProperty("cborHex").GetString()!), Era.Conway).Value);
            }

            // Where transaction build refuses (it evaluates the scripts), the body is made with build-raw, so that the node's own verdict is on record (T8 section 12).
            // A shape with no key input and no collateral needs no signature, but the case signs every body; the cli would price none, so it is told to price the wallet's one (RC-1 D1: it prices the override plus one).
            string[] witness = shape.Collateral || shape.Spends.Contains(Lock.Key) ? [] : ["--witness-override", "1"];
            FactWord command = FactWord.CliBuild;
            PostMaryTransaction? body = await CliAsync("build", ["latest", "transaction", "build", .. Inputs(false), "--change-address", chain.Address, .. witness, .. network]);
            if (body is null)
            {
                command = FactWord.CliBuildRaw;
                ulong change = spends.Aggregate(0UL, (sum, spend) => sum + spend.Output.Amount().Lovelace()) - RawFee;
                body = await CliAsync("build_raw", ["latest", "transaction", "build-raw", "--protocol-params-file", parameterFile, .. Inputs(true),
                    "--tx-out", chain.Address + "+" + change.ToString(CultureInfo.InvariantCulture), "--fee", RawFee.ToString(CultureInfo.InvariantCulture)]);
            }
            if (body is null && shape.Spends.Contains(Lock.V3Tail))
            {
                // Neither cli command writes a body for a V3 script with a byte after its program (the cli refuses the script before the node does), so this body is TxBuilder's under fixed units, which skips the built-in
                // evaluator where the trailing-bytes rule runs: the node still gives the verdict, and Reasons guards against another failure coming first.
                command = FactWord.TxBuilder;
                body = await new TxBuilder(new CliSnapshotProvider(chain.Parameters, [.. spends, held["c"]])).AddInput(spends[0], PlutusInt.Create(42)).ProvideScript(V3Tail).ProvideCollateral([held["c"]]).SetChangeAddress(chain.Address)
                    .UseEvaluator((_, _) => Task.FromResult<IReadOnlyList<EvaluationResult>>([new(0, 0, new(maximum.Mem / 100, maximum.Steps / 100))])).Complete().WaitAsync(cancellationToken);
            }
            FactWord verdict = FactWord.RefusedAtBuild;
            int[]? path = null;
            if (body is { } built)
            {
                path = await SubmitAsync(node, chain.SignedBytes(built), cancellationToken);
                verdict = path is null ? FactWord.Accepted : FactWord.RefusedAtSubmission;
            }
            if (path is not null)
            {
                chain.Facts.Set(label + "_path", path);
            }
            chain.Facts.Set(label + "_verdict", verdict);
            chain.Facts.Set(label + "_command", command);
            chain.Facts.Write();
            observed.Add(new(shape, version, verdict, path));
        }

        // The builder, given the shape's real outputs and the same intent, must give the node's verdict before anything is submitted (T8 section 12): it builds where the node accepted, and where the node refused it
        // throws the rule's exception (an input that is also a reference input, or a V3 script with a byte after its program) or "Insufficient collateral funds." (a Plutus script and no collateral).
        for (int row = 0; row < observed.Count; row++)
        {
            chain.Stage(40 + row);
            Shape shape = observed[row].Shape;
            bool accepted = observed[row].Verdict == FactWord.Accepted, agrees;
            ResolvedInput[] spends = [.. shape.Spends.Select((_, index) => held[Name(shape, index)])];
            List<ResolvedInput> known = [.. spends, held["r"]];
            if (shape.Collateral)
            {
                known.Add(held["c"]);
            }
            TxBuilder builder = new TxBuilder(new CliSnapshotProvider(chain.Parameters, known)).SetChangeAddress(chain.Address);
            for (int index = 0; index < spends.Length; index++)
            {
                builder = shape.Spends[index] switch
                {
                    Lock.V2 => builder.AddInput(spends[index], PlutusInt.Create(42)).ProvideScript(V2),
                    Lock.V3 => builder.AddInput(spends[index], PlutusInt.Create(42)).ProvideScript(V3),
                    Lock.V2Tail => builder.AddInput(spends[index], PlutusInt.Create(42)).ProvideScript(V2Tail),
                    Lock.V3Tail => builder.AddInput(spends[index], PlutusInt.Create(42)).ProvideScript(V3Tail),
                    Lock.Key or Lock.Native => builder.AddInput(spends[index]),
                    _ => throw new ArgumentOutOfRangeException(nameof(observed))
                };
            }
            builder = shape.Overlap ? builder.AddReferenceInput(spends[0]) : builder;
            builder = shape.Elsewhere || shape.Spends.Contains(Lock.Native) ? builder.AddReferenceInput(held["r"]) : builder;
            builder = shape.Collateral ? builder.ProvideCollateral([held["c"]]) : builder;
            try
            {
                _ = await builder.Complete().WaitAsync(cancellationToken);
                agrees = accepted;
            }
            catch (TransactionRuleException refused)
            {
                agrees = !accepted && ((shape.Overlap && refused.Rule == TransactionRule.InputAlsoReferenced) || (shape.Spends.Contains(Lock.V3Tail) && refused.Rule == TransactionRule.ScriptTrailingBytes));
            }
            catch (InvalidOperationException refused)
            {
                agrees = !accepted && !shape.Overlap && string.Equals(refused.Message, "Insufficient collateral funds.", StringComparison.Ordinal);
            }
            chain.Facts.Set(shape.Key + suffix + "_builder_agrees", agrees);
            chain.Facts.Write();
            if (!agrees)
            {
                builderMismatches.Add(shape.Id.ToString() + " at " + version.ToString(CultureInfo.InvariantCulture) + " node " + observed[row].Verdict.ToString());
            }
        }
        chain.Finish();
    }

    private static string Name(Shape shape, int index) => shape.Key + index.ToString(CultureInfo.InvariantCulture);

    private static string Text(ResolvedInput input) => Convert.ToHexStringLower(input.Outref.TransactionId.AsSpan()) + "#" + input.Outref.Index.ToString(CultureInfo.InvariantCulture);

    // An output locked by a public script (an inline datum for a Plutus one) or at the wallet's key.
    private static TransactionOutput Locked(Lock kind, Address wallet, ulong lovelace) => kind switch
    {
        Lock.V2 => DevnetScripts.WithDatum(DevnetScripts.AddressOf(V2), lovelace, PlutusInt.Create(42), inline: true),
        Lock.V3 => DevnetScripts.WithDatum(DevnetScripts.AddressOf(V3), lovelace, PlutusInt.Create(42), inline: true),
        Lock.V2Tail => DevnetScripts.WithDatum(DevnetScripts.AddressOf(V2Tail), lovelace, PlutusInt.Create(42), inline: true),
        Lock.V3Tail => DevnetScripts.WithDatum(DevnetScripts.AddressOf(V3Tail), lovelace, PlutusInt.Create(42), inline: true),
        Lock.Native => PostAlonzoTransactionOutput.Create(DevnetScripts.AddressOf(NativeReference), Lovelace.Create(lovelace)),
        Lock.Key => PostAlonzoTransactionOutput.Create(wallet, Lovelace.Create(lovelace)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    // The text envelope cardano-cli reads a script from: the script's bytes as a CBOR byte string.
    private static string Envelope(string type, Script script)
    {
        ReadOnlyMemory<byte> bytes = script.Bytes();
        byte[] head = bytes.Length < 24 ? [(byte)(0x40 | bytes.Length)] : [0x58, checked((byte)bytes.Length)];
        return JsonSerializer.Serialize(new { type, description = string.Empty, cborHex = Convert.ToHexStringLower((byte[])[.. head, .. bytes.Span]) });
    }

    // Null when the node accepts the signed transaction, else the constructor tags of its refusal (numbers only).
    private static async Task<int[]?> SubmitAsync(NodeClient node, byte[] signed, CancellationToken cancellationToken) =>
        await node.LocalTxSubmit.SubmitTxAsync(new SubmitTx(0, new EraTx((int)Era.Conway, new CborEncodedValue(signed))), cancellationToken) switch
        {
            AcceptTx => null,
            RejectTx refused => DevnetChain.TagPath(refused.Describe()),
            _ => throw new InvalidOperationException("The node answered a submission with neither accept nor reject.")
        };
}
