using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Chrysalis.Codec;
using Chrysalis.Codec.Extensions.Cardano.Core.Common;
using Chrysalis.Codec.Extensions.Cardano.Core.Transaction;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.MiniProtocols.Extensions;
using Chrysalis.Network.Multiplexer;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Test;
using Chrysalis.Wallet.Models.Keys;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;
using EvaluationResult = Chrysalis.Plutus.VM.Models.EvaluationResult;
using ExUnitsResult = Chrysalis.Plutus.VM.Models.ExUnitsResult;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.IntegrationTests;

/// <summary>The words a facts file may hold besides integers, flags and tag paths (plan 5.1 rule 2).</summary>
internal enum FactWord
{
    Equal,
    BuilderLower,
    BuilderHigher,
    // The words of the VERD rows (T8 plan, section 12): the shape ids, the verdicts and the command that built the body (a cli command, or TxBuilder for trail3 when both cli commands refuse it).
    E3A, E3B, E3C, E3D, E10A, E10B, E10C, E10D,
    Trail3, Trail2,
    Accepted, RefusedAtBuild, RefusedAtSubmission,
    CliBuild, CliBuildRaw, TxBuilder
}

/// <summary>
/// The facts writer of plan 5.1 rule 2: integers, flags, words of <see cref="FactWord"/> and constructor-tag paths, under keys of
/// lower-case letters, digits and underscores. It has no call that takes bytes or free text.
/// </summary>
internal sealed partial class RcFacts(string name)
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private readonly SortedDictionary<string, object> _values = [with(StringComparer.Ordinal)];

    internal void Set(string key, long value) => Put(key, value);

    internal void Set(string key, ulong value) => Put(key, value);

    internal void Set(string key, bool value) => Put(key, value);

    internal void Set(string key, FactWord value) => Put(key, value.ToString());

    internal void Set(string key, IEnumerable<int> path) => Put(key, (int[])[.. path]);

    internal string Render() => JsonSerializer.Serialize(_values, Indented);

    internal void Write() => File.WriteAllText(Path.Combine(Env.OutputDirectory, "rc-facts-" + name + ".json"), Render());

    [GeneratedRegex("^[a-z][a-z0-9_]{0,47}$")]
    private static partial Regex KeyPattern();

    private void Put(string key, object value)
    {
        if (!KeyPattern().IsMatch(key))
        {
            throw new ArgumentException("A facts key is lower-case letters, digits and underscores.", nameof(key));
        }
        _values[key] = value;
    }
}

/// <summary>
/// One devnet session of the RC tests (plan 5.1 and 5.2): the wallet's funds, one node connection, the facts file and the
/// unrecorded cli runner. It takes the wallet key only inside <see cref="FundedIntegrationTests.WithWalletKeyAsync"/>.
/// </summary>
internal sealed partial class DevnetChain(PrivateKey key, NodeClient node, RcFacts facts, string address, ProtocolParams parameters, JsonElement parametersJson, ResolvedInput funds) : IAsyncDisposable
{
    internal const ulong Floor = 1_000_000_000_000;
    internal const ulong TidyLow = 5_000_000;
    internal const ulong TidyHigh = 2_000_000_000;
    private static readonly string[] CliEnvironment = ["PATH", "HOME", "TMP", "TEMP", "SystemRoot", "LD_LIBRARY_PATH"];
    private static readonly string[] Purposes = ["spend", "mint", "publish", "withdraw", "vote", "propose"];
    private static readonly bool[] Dimensions = [true, false];
    private string? _folder;
    private int _waits;
    private int _accepted;

    internal RcFacts Facts => facts;

    internal ProtocolParams Parameters => parameters;

    internal JsonElement ParametersJson => parametersJson;

    internal string Address => address;

    internal byte[] AddressBytes => WalletAddress.FromBech32(address).ToBytes();

    // The wallet's key hash is only ever used in memory (plan 5.1 rule 3).
    internal byte[] KeyHash => key.GetPublicKey().ToBlake2b224();

    internal ResolvedInput Funds { get; private set; } = funds;

    internal static async Task<DevnetChain> OpenAsync(PrivateKey walletKey, string factsName, CancellationToken cancellationToken)
    {
        Env.RequireDevnet();
        Env.RequireFundedOptIn();
        TransactionInput collateral = FundingSelection.ParseInputReference(Env.Required(Env.CollateralTxIn));
        string walletAddress = Env.Required(Env.WalletAddress);
        byte[] addressBytes = WalletAddress.FromBech32(walletAddress).ToBytes();
        Assert.Equal(0, addressBytes[0] & 15);
        Assert.True(addressBytes.AsSpan(1, 28).SequenceEqual(walletKey.GetPublicKey().ToBlake2b224()), "The wallet key does not own the address.");
        await OracleCli.RecordVersionAsync(cancellationToken);
        JsonElement parameterAnswer = await OracleCli.QueryJsonAsync("rc-parameters", cancellationToken, "protocol-parameters");
        JsonElement utxos = await OracleCli.QueryJsonAsync("rc-wallet-utxos", cancellationToken, "utxo", "--address", walletAddress, "--output-json");
        FundingSelection.RequireCollateralPresent(utxos, collateral);
        ResolvedInput chosen = SelectFunds(FundedIntegrationTests.ReadAdaInputs(utxos), collateral);
        return new DevnetChain(walletKey, await NodeConnections.OpenAsync(cancellationToken), new RcFacts(factsName), walletAddress, ProtocolOracles.Parameters(parameterAnswer), parameterAnswer, chosen);
    }

    // The largest ADA-only output of at least 1,000,000 ADA that is not the collateral.
    internal static ResolvedInput SelectFunds(IEnumerable<ResolvedInput> adaOnly, TransactionInput collateral)
    {
        ArgumentNullException.ThrowIfNull(adaOnly);
        return adaOnly.Where(input => !(input.Outref.Index == collateral.Index && input.Outref.TransactionId.AsSpan().SequenceEqual(collateral.TransactionId.AsSpan())) && input.Output.Amount().Lovelace() >= Floor)
            .OrderByDescending(input => input.Output.Amount().Lovelace()).FirstOrDefault()
            ?? throw new InvalidOperationException("No ADA-only wallet output of at least 1,000,000 ADA that is not the collateral.");
    }

    // With requireMain exactly one ADA-only wallet output holds the floor (the main change), otherwise none; every other holds under 5 ADA or at least 2,000 ADA.
    internal static bool IsTidy(IEnumerable<TransactionOutput> outputs, ReadOnlySpan<byte> wallet, bool requireMain)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        List<ulong> adaOnly = [];
        foreach (TransactionOutput output in outputs)
        {
            if (output.Address().Span.SequenceEqual(wallet) && output.Amount() is Lovelace)
            {
                adaOnly.Add(output.Amount().Lovelace());
            }
        }
        return adaOnly.Count(coin => coin >= Floor) == (requireMain ? 1 : 0) && adaOnly.Where(coin => coin < Floor).All(coin => coin is < TidyLow or >= TidyHigh);
    }

    // The constructor tags of the first failure of a ledger rejection, read from its diagnostic text, "Rejected in era N: [[tag, [tag, ...]]]", and kept as numbers only.
    internal static int[] TagPath(string description)
    {
        ArgumentNullException.ThrowIfNull(description);
        List<int> path = [];
        Match start = FailureStart().Match(description);
        int at = start.Success ? start.Index + start.Length : -1;
        while (at >= 0 && path.Count < 16 && TagHead().Match(description, at) is { Success: true } head)
        {
            path.Add(int.Parse(head.Groups[1].Value, CultureInfo.InvariantCulture));
            at = head.Groups["next"].Success ? head.Index + head.Length : -1;
        }
        return [.. path];
    }

    // One transaction on the funds; the caller checks it before AcceptAsync.
    internal async Task<PostMaryTransaction> BuildAsync(int step, Func<TxBuilder, TxBuilder> configure, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(configure);
        Facts.Set("step", step);
        Facts.Write();
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(Parameters, [Funds])).AddInput(Funds).SetChangeAddress(Address);
        return await configure(builder).Complete().WaitAsync(cancellationToken);
    }

    // Signs and submits a transaction the node must accept; with fromFunds its main change is the new funds. Returns its id.
    internal async Task<string> AcceptAsync(int step, PostMaryTransaction transaction, bool fromFunds, CancellationToken cancellationToken)
    {
        Require(step, IsTidy(transaction.Body.Outputs, AddressBytes, fromFunds));
        if (await SubmitAsync(transaction, cancellationToken) is { } refused)
        {
            _ = RecordRefusal(step, refused);
            throw Fail(step);
        }
        if (fromFunds)
        {
            TransactionOutput[] outputs = [.. transaction.Body.Outputs];
            Funds = Output(transaction, Array.FindIndex(outputs, output => output.Address().Span.SequenceEqual(AddressBytes) && output.Amount() is Lovelace && output.Amount().Lovelace() >= Floor));
        }
        Facts.Set("steps_accepted", ++_accepted);
        Facts.Write();
        return transaction.Body.Hash.ToString();
    }

    // Submits a transaction the node must refuse; returns the constructor tags of its first failure.
    internal async Task<int[]> RefuseAsync(int step, PostMaryTransaction transaction, CancellationToken cancellationToken) =>
        RecordRefusal(step, await SubmitAsync(transaction, cancellationToken) ?? throw Fail(step));

    // The bytes the node is sent for a transaction: signed by the wallet's key. They stay in memory (plan 5.1 rule 3).
    internal byte[] SignedBytes(PostMaryTransaction unsigned) => CborSerializer.Serialize(TransactionExtension.Sign(unsigned, key));

    // Names the step now under way in the facts, so that a failure inside the key callback, which reaches the report as a type name only, still shows where it happened.
    internal void Stage(int step)
    {
        Facts.Set("stage", step);
        Facts.Write();
    }

    // Submits a transaction the node must refuse by the Plutus failure of a script (A21: the tags 1, 0, 0, 0, then 1 and 1);
    // returns the failure's blob, which the node sends as base64 text, decoded for this process only.
    internal async Task<byte[]> RefuseByPlutusAsync(int step, PostMaryTransaction transaction, CancellationToken cancellationToken)
    {
        RejectTx refused = await SubmitAsync(transaction, cancellationToken) ?? throw Fail(step);
        _ = RecordRefusal(step, refused);
        Match failure = PlutusFailure().Match(refused.Describe());
        Facts.Set("plutus_failure_" + step.ToString(CultureInfo.InvariantCulture), failure.Success);
        Facts.Write();
        Require(step, failure.Success);
        return Convert.FromBase64String(Encoding.ASCII.GetString(Convert.FromHexString(failure.Groups["blob"].Value)));
    }

    // Whether Ogmios's evaluateTransaction gives the units the transaction carries, redeemer by redeemer (D10 step 1); the inputs must be on chain (A15).
    internal async Task<bool> OgmiosAgreesAsync(PostMaryTransaction transaction, CancellationToken cancellationToken)
    {
        using HttpClient http = new();
        using StringContent content = new(JsonSerializer.Serialize(new { jsonrpc = "2.0", method = "evaluateTransaction", @params = new { transaction = new { cbor = Convert.ToHexStringLower(SignedBytes(transaction)) } }, id = 1 }), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await http.PostAsync(new Uri(Env.Required(Env.OgmiosUrl)), content, cancellationToken);
        using JsonDocument answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (!answer.RootElement.TryGetProperty("result", out JsonElement result))
        {
            Facts.Set("ogmios_error_code", answer.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Facts.Write();
            return false;
        }
        JsonElement[] evaluated = [.. result.EnumerateArray()];
        List<RedeemerInfo> carried = ScriptContextBuilder.ExtractRedeemers(Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value).Redeemers);
        if (evaluated.Length != 0 && carried.Count != 0)
        {
            // Units are numbers, so a difference can be read from the facts: the first redeemer's, as Ogmios gives them and as the transaction carries them.
            Facts.Set("ogmios_memory", evaluated[0].GetProperty("budget").GetProperty("memory").GetUInt64());
            Facts.Set("ogmios_steps", evaluated[0].GetProperty("budget").GetProperty("cpu").GetUInt64());
            Facts.Set("carried_memory", carried[0].ExUnitsMem);
            Facts.Set("carried_steps", carried[0].ExUnitsSteps);
            Facts.Write();
        }
        return evaluated.Length == carried.Count && carried.All(redeemer => evaluated.Any(item => item.GetProperty("validator").GetProperty("purpose").GetString() == Purposes[redeemer.Tag]
            && item.GetProperty("validator").GetProperty("index").GetUInt64() == redeemer.Index
            && item.GetProperty("budget").GetProperty("memory").GetUInt64() == redeemer.ExUnitsMem && item.GetProperty("budget").GetProperty("cpu").GetUInt64() == redeemer.ExUnitsSteps));
    }

    // One unit less in one dimension (D10 step 2): a memory unit or a step.
    internal static ExUnits Less(ExUnits units, bool memory) => ExUnits.Create(memory ? units.Mem - 1 : units.Mem, memory ? units.Steps : units.Steps - 1);

    // An evaluator for TxBuilder.UseEvaluator that gives the units Chrysalis measures at the node's cost models and protocol version, one unit less (D10 step 2).
    internal Func<PostMaryTransaction, IReadOnlyList<ResolvedInput>, Task<IReadOnlyList<EvaluationResult>>> LessEvaluator(bool memory) => (transaction, inputs) =>
        Task.FromResult<IReadOnlyList<EvaluationResult>>([.. ScriptContextBuilder.EvaluateTx(Assert.IsType<ConwayTransactionBody>(transaction.Body.Value), Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value),
            inputs, null, parameters.CostModelsForScriptLanguage, (int)parameters.ProtocolVersion!.Value.Major)
            .Select(result => new EvaluationResult(result.RedeemerTag, result.Index, new ExUnitsResult(memory ? result.ExUnits.Mem - 1 : result.ExUnits.Mem, memory ? result.ExUnits.Steps : result.ExUnits.Steps - 1)))]);

    // D10 for a script transaction the node must accept (plan 5.5): its units equal Ogmios's; each copy one unit less (memory, then steps) is refused by the Plutus failure
    // of this script, the blob naming its language and bytes; then the transaction is accepted. Returns its id.
    internal async Task<string> AcceptScriptAsync(int step, PostMaryTransaction transaction, Func<bool, Task<PostMaryTransaction>> less, int language, ReadOnlyMemory<byte> script, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(less);
        Stage(step);
        bool agrees = await OgmiosAgreesAsync(transaction, cancellationToken);
        Facts.Set("ogmios_equal_" + step.ToString(CultureInfo.InvariantCulture), agrees);
        Require(step, agrees);
        foreach (bool memory in Dimensions)
        {
            Blob blob = DevnetContextAccess.ReadBlob(await RefuseByPlutusAsync(step, await less(memory), cancellationToken));
            Require(step, blob.Language == (ulong)(language - 1) && blob.Script.AsSpan().SequenceEqual(script.Span));
        }
        return await AcceptAsync(step, transaction, fromFunds: false, cancellationToken);
    }

    // Waits until the node's ledger holds the output, asking the node itself every half second.
    internal async Task WaitForAsync(int step, TransactionInput outref, CancellationToken cancellationToken)
    {
        List<TransactionInput> wanted = [outref];
        for (int attempt = 0; attempt < 240; attempt++)
        {
            if ((await node.LocalStateQuery.GetUtxosByTxInAsync(wanted, cancellationToken)).Utxos.Count != 0)
            {
                Facts.Set("waits", ++_waits);
                Facts.Write();
                return;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }
        throw Fail(step);
    }

    // Runs the oracle cli without recording it (plan 5.1 rule 4): its files and output hold transactions. Only the label and the exit code become facts.
    internal async Task<(int ExitCode, string Output)> RunCliAsync(string label, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ProcessStartInfo start = new(Env.Required(Env.Cli)) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.Environment.Clear();
        foreach (string name in CliEnvironment)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value)
            {
                start.Environment[name] = value;
            }
        }
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start configured cardano-cli.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        Task<string> stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        Facts.Set("cli_" + label + "_exit", process.ExitCode);
        Facts.Write();
        return (process.ExitCode, await stdout + await stderr);
    }

    // A file in this session's guest temp folder, which lies outside the output directory and goes away with the session.
    internal string TempFile(string name) => Path.Combine(_folder ??= Directory.CreateTempSubdirectory("rc-").FullName, name);

    internal async Task<string> WriteEnvelopeAsync(string name, byte[] cbor, CancellationToken cancellationToken)
    {
        string path = TempFile(name);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { type = "Tx ConwayEra", description = string.Empty, cborHex = Convert.ToHexStringLower(cbor) }), cancellationToken);
        return path;
    }

    internal static ResolvedInput Output(PostMaryTransaction transaction, int index) =>
        new(TransactionInput.Create(transaction.Body.Hash, (ulong)index), transaction.Body.Outputs.ElementAt(index));

    internal static int IndexOfLovelace(PostMaryTransaction transaction, ulong lovelace)
    {
        TransactionOutput[] outputs = [.. transaction.Body.Outputs];
        return Array.FindIndex(outputs, output => output.Amount().Lovelace() == lovelace);
    }

    // Stops a step with a fact that names it; the message is the step's number only (plan 5.1 rules 5 and 6).
    internal InvalidOperationException Fail(int step)
    {
        Facts.Set("failed_step", step);
        Facts.Write();
        return new InvalidOperationException("Step " + step.ToString(CultureInfo.InvariantCulture) + " failed.");
    }

    internal void Finish()
    {
        Facts.Set("completed", true);
        Facts.Write();
    }

    internal void Require(int step, bool condition)
    {
        if (!condition)
        {
            throw Fail(step);
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_folder is not null)
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        finally
        {
            await node.DisposeAsync();
        }
    }

    private async Task<RejectTx?> SubmitAsync(PostMaryTransaction unsigned, CancellationToken cancellationToken)
    {
        byte[] bytes = SignedBytes(unsigned);
        return await node.LocalTxSubmit.SubmitTxAsync(new SubmitTx(0, new EraTx((int)Era.Conway, new CborEncodedValue(bytes))), cancellationToken) switch
        {
            AcceptTx => null,
            RejectTx refused => refused,
            _ => throw new InvalidOperationException("The node answered a submission with neither accept nor reject.")
        };
    }

    private int[] RecordRefusal(int step, RejectTx refused)
    {
        int[] path = TagPath(refused.Describe());
        Facts.Set("refused_step", step);
        Facts.Set("refused_path", path);
        Facts.Write();
        return path;
    }

    [GeneratedRegex(@": \[(?:_ )?(?=\[)")]
    private static partial Regex FailureStart();

    [GeneratedRegex(@"\G\[(\d{1,2})(?!\d)(?<next>, (?=\[))?")]
    private static partial Regex TagHead();

    [GeneratedRegex(@"^Rejected in era \d+: \[(?:_ )?\[1, \[0, \[0, \[0, (?:true|false), \[1, \[(?:_ )?\[1, ""(?:[^""\\]|\\.)*"", h'(?<blob>[0-9a-f]+)'\]")]
    private static partial Regex PlutusFailure();
}
