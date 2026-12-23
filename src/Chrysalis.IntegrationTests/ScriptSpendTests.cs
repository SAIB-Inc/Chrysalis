using System.Globalization;
using System.Text.RegularExpressions;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Tx.Test;
using Chrysalis.Wallet.Models.Keys;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;
using EvaluationResult = Chrysalis.Plutus.VM.Models.EvaluationResult;
using ExUnitsResult = Chrysalis.Plutus.VM.Models.ExUnitsResult;
using VmData = Chrysalis.Plutus.Types.UplcData;

namespace Chrysalis.IntegrationTests;

/// <summary>
/// The confirmed set-up of the script spend tests, made once by the first test that needs it: one transaction that locks eight outputs with public scripts (a datum on each, by hash
/// or inline), makes two reference outputs and six fuel outputs of at least 2,000 ADA, so that the wallet stays tidy.
/// </summary>
public sealed class SpendSetUp
{
    internal const ulong FuelLovelace = 2_500_000_000;
    private static readonly string[] Locks = ["v1", "v2", "fail1", "fail2", "t5a1", "t5a3", "t5b2", "t5b3"];
    private Dictionary<string, ResolvedInput> _outputs = [];
    private Task? _ready;

    internal Task EnsureAsync(DevnetChain chain, CancellationToken cancellationToken) => _ready ??= RunAsync(chain, cancellationToken);

    internal ResolvedInput Output(string name) => _outputs[name];

    // The datum of a locked output, which a Spend script wants as its redeemer, too.
    internal static PlutusData Datum(string name) => PlutusInt.Create(Array.IndexOf(Locks, name) + 1);

    private async Task RunAsync(DevnetChain chain, CancellationToken cancellationToken)
    {
        AddressBytes wallet = new(chain.AddressBytes);
        (Script Lock, bool Inline)[] kinds = [(DevnetScripts.Spend(1), false), (DevnetScripts.Spend(2), true), (DevnetScripts.Fail(1), false), (DevnetScripts.Fail(2), true),
            (DevnetScripts.Spend(1), false), (DevnetScripts.Guard(10), false), (DevnetScripts.Spend(2), false), (DevnetScripts.Guard(11), false)];
        List<(string Name, TransactionOutput Output)> outputs = [.. Locks.Select((name, index) => (name, DevnetScripts.WithDatum(DevnetScripts.AddressOf(kinds[index].Lock), 10_000_001 + (ulong)index, Datum(name), kinds[index].Inline)))];
        outputs.Add(("ref1", PostAlonzoTransactionOutput.Create(wallet, Lovelace.Create(3_000_001))));
        outputs.Add(("ref2", DevnetScripts.WithDatum(wallet, 4_000_002, Datum("v1"), inline: true, DevnetScripts.Guard(9))));
        outputs.AddRange(Enumerable.Range(1, 6).Select(n => ("fuel" + n.ToString(CultureInfo.InvariantCulture), (TransactionOutput)PostAlonzoTransactionOutput.Create(wallet, Lovelace.Create(FuelLovelace + (ulong)n)))));
        PostMaryTransaction setup = await chain.BuildAsync(1, builder => outputs.Aggregate(builder, (current, entry) => current.AddOutput(entry.Output)), cancellationToken);
        _ = await chain.AcceptAsync(1, setup, fromFunds: true, cancellationToken);
        _outputs = outputs.ToDictionary(entry => entry.Name, entry => DevnetChain.Output(setup, DevnetChain.IndexOfLovelace(setup, entry.Output.Amount.Lovelace)));
        await chain.WaitForAsync(1, _outputs["fuel6"].Outref, cancellationToken);
    }
}

/// <summary>
/// V1 and V2 script spends built by TxBuilder.Complete are accepted by the devnet's node with the units Chrysalis computed
/// (equal to Ogmios's), the contexts Chrysalis builds for V1 and V2 are the node's own, and the mixed-language and witness-datum transactions and one that runs one provided script three times are accepted.
/// </summary>
public sealed partial class ScriptSpendTests(SpendSetUp setUp) : IClassFixture<SpendSetUp>
{
    private static readonly Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<EvaluationResult>>> Stub = (transaction, _, _) =>
        Task.FromResult<IReadOnlyList<EvaluationResult>>([.. ScriptContextBuilder.ExtractRedeemers(Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value).Redeemers)
            .Select(redeemer => new EvaluationResult(redeemer.Tag, redeemer.Index, new ExUnitsResult(1_000_000, 1_000_000)))]);

    /// <summary>A V1 spend of a datum-hash output, built by Complete with no outside evaluator.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task AV1SpendIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync((key, token) => RunSpendAsync(key, 1, token), deadline.Token);
    }

    /// <summary>A V2 spend of an inline-datum output, built by Complete with no outside evaluator.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task AV2SpendIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync((key, token) => RunSpendAsync(key, 2, token), deadline.Token);
    }

    /// <summary>The arguments the node gives a V1 script, taken from its refusal of an always-failing script, are the ones Chrysalis builds.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task TheNodesV1ContextIsChrysaliss()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync((key, token) => RunContextAsync(key, 1, token), deadline.Token);
    }

    /// <summary>The arguments the node gives a V2 script, taken from its refusal of an always-failing script, are the ones Chrysalis builds.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task TheNodesV2ContextIsChrysaliss()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync((key, token) => RunContextAsync(key, 2, token), deadline.Token);
    }

    /// <summary>One Complete-built transaction runs a V1 and a V3 script, every spend a datum hash with its witness datum.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task AV1AndAV3ScriptTogetherAreAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync((key, token) => RunTogetherAsync(key, 1, token), deadline.Token);
    }

    /// <summary>One Complete-built transaction runs a V2 and a V3 script, every spend a datum hash with its witness datum.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task AV2AndAV3ScriptTogetherAreAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync((key, token) => RunTogetherAsync(key, 2, token), deadline.Token);
    }

    /// <summary>One Complete-built transaction spends a V2 and a V3 script and withdraws nothing through the V3 script's registered account, every script taken from a reference output, so that its witness set holds no script.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn, Env.OgmiosUrl])]
    [Trait("Category", "Integration")]
    public async Task AV2SpendAndAV3SpendAndZeroWithdrawalByReferenceAreAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunByReferenceAsync, deadline.Token);
    }

    /// <summary>A key-only transaction carries a witness datum and no redeemer, the datum's hash being on one of its outputs.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task AWitnessDatumWithoutARedeemerIsAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunDatumAsync, deadline.Token);
    }

    /// <summary>One Complete-built transaction spends two outputs of one V3 script, locked with one datum by hash, and mints by the same script, given once by ProvideScript: its witness set holds the script and the datum once.</summary>
    [IntegrationFact([Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn, Env.CollateralTxIn])]
    [Trait("Category", "Integration")]
    public async Task TwoSpendsAndAMintByOneProvidedScriptAreAccepted()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(3));
        await FundedIntegrationTests.WithWalletKeyAsync(RunOneScriptThriceAsync, deadline.Token);
    }

    [GeneratedRegex("[A-Za-z0-9+/]{200,}={0,2}")]
    private static partial Regex Base64Run();

    private async Task RunSpendAsync(PrivateKey key, int language, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "spend_v" + language.ToString(CultureInfo.InvariantCulture), cancellationToken);
        await setUp.EnsureAsync(chain, cancellationToken);
        Script script = DevnetScripts.Spend(language);
        string name = language == 1 ? "v1" : "v2";
        ResolvedInput locked = setUp.Output(name), fuel = setUp.Output(language == 1 ? "fuel1" : "fuel2");
        PlutusData datum = SpendSetUp.Datum(name);
        async Task<PostMaryTransaction> BuildAsync(bool? less)
        {
            TxBuilder builder = new TxBuilder(new CliSnapshotProvider(chain.Parameters, [fuel, locked])).AddInput(fuel).ProvideScript(script).ProvideCollateral([fuel]).SetChangeAddress(chain.Address);
            builder = language == 1 ? builder.AddInput(locked, datum, datum) : builder.AddInput(locked, datum);
            return Assert.IsType<PostMaryTransaction>((await (less is { } memory ? builder.UseEvaluator(chain.LessEvaluator(memory)) : builder).CompleteAsync(cancellationToken)).Value);
        }
        chain.Stage(1);
        PostMaryTransaction transaction = await BuildAsync(null);
        _ = await chain.AcceptScriptAsync(2, transaction, memory => BuildAsync(memory), language, script.Bytes(), cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(transaction, 0).Outref, cancellationToken);
        chain.Finish();
    }

    // A spend of an always-failing script, in a transaction with a second key input, a reference input, a validity range, a required signer,
    // a native-script mint and two outputs; the node's refusal gives its arguments, which must be Chrysalis's. Nothing of the transaction, the context or the blob leaves this process.
    private async Task RunContextAsync(PrivateKey key, int language, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "context_v" + language.ToString(CultureInfo.InvariantCulture), cancellationToken);
        await setUp.EnsureAsync(chain, cancellationToken);
        Script fail = DevnetScripts.Fail(language);
        string name = language == 1 ? "fail1" : "fail2";
        ResolvedInput locked = setUp.Output(name), fuel = setUp.Output(language == 1 ? "fuel3" : "fuel4"), reference = setUp.Output(language == 1 ? "ref1" : "ref2");
        PlutusData datum = SpendSetUp.Datum(name);
        await using Ouroboros provider = new(Env.Required(Env.Socket), Env.NetworkMagic);
        SlotNetworkConfig slots = await provider.GetSlotNetworkConfigAsync(cancellationToken);
        ulong tip = (await OracleCli.QueryJsonAsync("rc-tip", cancellationToken, "tip")).GetProperty("slot").GetUInt64();
        NativeScript mint = ScriptAll.Create(CborList.Create<NativeScript>([]));
        TxBuilder builder = new TxBuilder(new CliSnapshotProvider(chain.Parameters, [fuel, locked, reference])).AddInput(fuel).ProvideScript(fail).AddReferenceInput(reference).ProvideCollateral([fuel])
            .SetValidFrom(tip - Math.Min(tip, 100)).SetValidTo(Math.Min(tip + 3000, (slots.EndSlot ?? throw new InvalidOperationException("The node's era history has no end.")) - 1))
            .AddRequiredSigner(new KeyHash(chain.KeyHash)).AddMint(PolicyId.Parse(mint.HashHex()), new() { ["00"] = 1 }, mint)
            .PayAssets(chain.Address, LovelaceWithMultiAsset.Create(3_000_000, TestScripts.OneToken(mint.HashHex()))).SetChangeAddress(chain.Address).UseEvaluator(Stub);
        builder = language == 1 ? builder.AddInput(locked, datum, datum) : builder.AddInput(locked, datum);
        chain.Stage(1);
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>((await builder.CompleteAsync(cancellationToken)).Value);

        // 1. The node refuses it by the Plutus failure; 2. the blob names the script, the datum and the redeemer sent; 3. its context is Chrysalis's; 4. the cli's text.
        byte[] bytes = await chain.RefuseByPlutusAsync(1, transaction, cancellationToken);
        Blob blob = DevnetContextAccess.ReadBlob(bytes);
        chain.Require(2, blob.Language == (ulong)(language - 1) && blob.Script.AsSpan().SequenceEqual(fail.Bytes().Span) && blob.Arguments.Count == 3
            && DevnetContextAccess.Difference(ScriptContextBuilder.CodecPlutusDataToVm(datum), blob.Arguments[0]) is null && DevnetContextAccess.Difference(ScriptContextBuilder.CodecPlutusDataToVm(datum), blob.Arguments[1]) is null);
        List<VmData> ours = DevnetContextAccess.ChrysalisArguments(language, transaction, [fuel, locked, reference], slots, datum);
        (int[] Path, string Kinds)? difference = DevnetContextAccess.Difference(blob.Arguments[2], ours[2]);
        if (difference is { } found)
        {
            chain.Facts.Set("context_difference", found.Path);
        }
        chain.Facts.Set("context_equal", difference is null);
        chain.Facts.Write();
        chain.Require(3, difference is null);
        string file = await chain.WriteEnvelopeAsync("submit.json", chain.SignedBytes(transaction), cancellationToken);
        (int exit, string text) = await chain.RunCliAsync("submit", ["latest", "transaction", "submit", "--tx-file", file, "--socket-path", Env.Required(Env.Socket), "--testnet-magic", Env.NetworkMagic.ToString(CultureInfo.InvariantCulture)], cancellationToken);
        string[] runs = [.. Base64Run().Matches(text).Select(run => run.Value).Where(run => !run.All(char.IsAsciiHexDigit))];
        chain.Facts.Set("cli_shows_blob", runs.Length != 0);
        chain.Facts.Write();
        chain.Require(4, exit != 0 && (runs.Length == 0 || runs.Contains(Convert.ToBase64String(bytes), StringComparer.Ordinal)));
        chain.Finish();
    }

    private async Task RunTogetherAsync(PrivateKey key, int language, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "together_v" + language.ToString(CultureInfo.InvariantCulture), cancellationToken);
        await setUp.EnsureAsync(chain, cancellationToken);
        string[] names = language == 1 ? ["t5a1", "t5a3"] : ["t5b2", "t5b3"];
        ResolvedInput first = setUp.Output(names[0]), second = setUp.Output(names[1]), fuel = setUp.Output(language == 1 ? "fuel5" : "fuel6");
        chain.Stage(1);
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>((await new TxBuilder(new CliSnapshotProvider(chain.Parameters, [fuel, first, second])).AddInput(fuel).AddInput(first, SpendSetUp.Datum(names[0]), SpendSetUp.Datum(names[0]))
            .AddInput(second, PlutusInt.Create(1), SpendSetUp.Datum(names[1])).ProvideScript(DevnetScripts.Spend(language)).ProvideScript(DevnetScripts.Guard(language == 1 ? 10 : 11))
            .ProvideCollateral([fuel]).SetChangeAddress(chain.Address).CompleteAsync(cancellationToken)).Value);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value);
        chain.Require(1, witnesses.PlutusDataSet is { Count: 2 } && witnesses.PlutusV3Scripts is { Count: 1 } && (language == 1 ? witnesses.PlutusV1Scripts : witnesses.PlutusV2Scripts) is { Count: 1 });
        _ = await chain.AcceptAsync(1, transaction, fromFunds: false, cancellationToken);
        await chain.WaitForAsync(1, DevnetChain.Output(transaction, 0).Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunByReferenceAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "by_reference", cancellationToken);
        AddressBytes wallet = new(chain.AddressBytes);
        Script v2 = DevnetScripts.Spend(2), v3 = DevnetScripts.Guard(12);
        PlutusData v2Datum = PlutusInt.Create(21), v3Datum = PlutusInt.Create(22);
        string account = Convert.ToHexStringLower(DevnetScripts.AccountOf(v3).Value.Span);
        static ResolvedInput Made(PostMaryTransaction transaction, ulong lovelace) => DevnetChain.Output(transaction, DevnetChain.IndexOfLovelace(transaction, lovelace));

        // Stage 1 makes the two locked outputs, the two reference outputs (under 5 ADA, as the wallet must stay tidy), one fuel output and the V3 script's stake registration.
        chain.Stage(1);
        PostMaryTransaction setup = await chain.BuildAsync(1, builder => builder.AddRegisterStake(DevnetScripts.CredentialOf(v3))
            .AddOutput(DevnetScripts.WithDatum(DevnetScripts.AddressOf(v2), 10_000_021, v2Datum, inline: true)).AddOutput(DevnetScripts.WithDatum(DevnetScripts.AddressOf(v3), 10_000_022, v3Datum, inline: true))
            .AddOutput(DevnetScripts.WithDatum(wallet, 4_000_021, v2Datum, inline: true, v2)).AddOutput(DevnetScripts.WithDatum(wallet, 4_000_022, v3Datum, inline: true, v3))
            .AddOutput(PostAlonzoTransactionOutput.Create(wallet, Lovelace.Create(SpendSetUp.FuelLovelace + 21))), cancellationToken);
        _ = await chain.AcceptAsync(1, setup, fromFunds: true, cancellationToken);
        ResolvedInput lockedV2 = Made(setup, 10_000_021), lockedV3 = Made(setup, 10_000_022), referenceV2 = Made(setup, 4_000_021), referenceV3 = Made(setup, 4_000_022), fuel = Made(setup, SpendSetUp.FuelLovelace + 21);
        await chain.WaitForAsync(1, fuel.Outref, cancellationToken);

        // Stage 2 spends the two locked outputs by their reference scripts and withdraws 0 from the V3 account by the same reference script; the node's acceptance checks the script data hash over both cost models.
        chain.Stage(2);
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>((await new TxBuilder(new CliSnapshotProvider(chain.Parameters, [fuel, lockedV2, lockedV3, referenceV2, referenceV3])).AddInput(fuel)
            .AddInput(lockedV2, v2Datum).AddInput(lockedV3, PlutusInt.Create(1)).AddReferenceInput(referenceV2).AddReferenceInput(referenceV3).AddWithdrawal(account, 0, v3.Hash(), PlutusInt.Create(2))
            .ProvideCollateral([fuel]).SetChangeAddress(chain.Address).CompleteAsync(cancellationToken)).Value);
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(transaction.Body.Value);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value);
        chain.Require(2, witnesses.PlutusV1Scripts is null && witnesses.PlutusV2Scripts is null && witnesses.PlutusV3Scripts is null && ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers).Count == 3
            && body.ReferenceInputs is { Count: 2 } && body.Withdrawals is { Value: { Count: 1 } withdrawals } && withdrawals.Single().Value == 0);
        _ = await chain.AcceptAsync(2, transaction, fromFunds: false, cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(transaction, 0).Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunDatumAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "datum", cancellationToken);
        PlutusData datum = PlutusInt.Create(99);
        PostMaryTransaction transaction = await chain.BuildAsync(1, builder => builder.ProvideDatum(datum).AddOutput(DevnetScripts.WithDatum(new AddressBytes(chain.AddressBytes), 3_000_007, datum, inline: false)), cancellationToken);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value);
        chain.Require(1, witnesses.PlutusDataSet is { Count: 1 } && witnesses.Redeemers is null);
        _ = await chain.AcceptAsync(1, transaction, fromFunds: true, cancellationToken);
        await chain.WaitForAsync(1, chain.Funds.Outref, cancellationToken);
        chain.Finish();
    }

    private static async Task RunOneScriptThriceAsync(PrivateKey key, CancellationToken cancellationToken)
    {
        await using DevnetChain chain = await DevnetChain.OpenAsync(key, "one_script_thrice", cancellationToken);
        AddressBytes wallet = new(chain.AddressBytes);
        Script guard = DevnetScripts.Guard(13);
        string policy = guard.HashHex();
        PlutusData datum = PlutusInt.Create(31);
        static ResolvedInput Made(PostMaryTransaction transaction, ulong lovelace) => DevnetChain.Output(transaction, DevnetChain.IndexOfLovelace(transaction, lovelace));

        // Stage 1 locks two outputs at the script, both with the one datum by hash, and makes one fuel output.
        chain.Stage(1);
        PostMaryTransaction setup = await chain.BuildAsync(1, builder => builder.AddOutput(DevnetScripts.WithDatum(DevnetScripts.AddressOf(guard), 10_000_031, datum, inline: false))
            .AddOutput(DevnetScripts.WithDatum(DevnetScripts.AddressOf(guard), 10_000_032, datum, inline: false))
            .AddOutput(PostAlonzoTransactionOutput.Create(wallet, Lovelace.Create(SpendSetUp.FuelLovelace + 31))), cancellationToken);
        _ = await chain.AcceptAsync(1, setup, fromFunds: true, cancellationToken);
        ResolvedInput first = Made(setup, 10_000_031), second = Made(setup, 10_000_032), fuel = Made(setup, SpendSetUp.FuelLovelace + 31);
        await chain.WaitForAsync(1, fuel.Outref, cancellationToken);

        // Stage 2 spends both outputs by the script's spending case (redeemer 1) and mints one token by its minting case (redeemer 0), the script provided once;
        // the node refuses a witness set that holds a Plutus script twice, so its acceptance shows the one copy.
        chain.Stage(2);
        PostMaryTransaction transaction = Assert.IsType<PostMaryTransaction>((await new TxBuilder(new CliSnapshotProvider(chain.Parameters, [fuel, first, second])).AddInput(fuel)
            .AddInput(first, PlutusInt.Create(1), datum).AddInput(second, PlutusInt.Create(1), datum).AddMint(PolicyId.Parse(policy), new() { ["00"] = 1 }, guard, PlutusInt.Create(0))
            .ProvideScript(guard).PayAssets(chain.Address, LovelaceWithMultiAsset.Create(3_000_000, TestScripts.OneToken(policy)))
            .ProvideCollateral([fuel]).SetChangeAddress(chain.Address).CompleteAsync(cancellationToken)).Value);
        PostAlonzoTransactionWitnessSet witnesses = Assert.IsType<PostAlonzoTransactionWitnessSet>(transaction.Witnesses.Value);
        chain.Require(2, witnesses.PlutusV3Scripts is { Count: 1 } && witnesses.PlutusDataSet is { Count: 1 } && ScriptContextBuilder.ExtractRedeemers(witnesses.Redeemers).Count == 3);
        _ = await chain.AcceptAsync(2, transaction, fromFunds: false, cancellationToken);
        await chain.WaitForAsync(2, DevnetChain.Output(transaction, 0).Outref, cancellationToken);
        chain.Finish();
    }
}
