using System.Net;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Certificates;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Governance;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Codec.Types.Cardano.Core.TransactionWitness;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Tx.Test.Providers;
using Chrysalis.Tx.Utils;
using Xunit;
using WalletAddress = Chrysalis.Wallet.Models.Addresses.Address;

namespace Chrysalis.Tx.Test;

/// <summary>
/// The transaction builders agree with each other on what a transaction carries.
/// </summary>
public sealed class BuilderParityTests(BuilderFeeFixture fixture) : IClassFixture<BuilderFeeFixture>
{
    private static readonly byte[] OwnAddress = [0x60, .. new byte[28]];
    private static readonly byte[] OtherAddress = [0x60, .. Enumerable.Repeat((byte)2, 28)];

    // An evaluator that charges every redeemer nothing.
    private static readonly Func<Transaction, IReadOnlyList<ResolvedInput>, CancellationToken, Task<IReadOnlyList<EvaluationResult>>> NoUnits = (candidate, _, _) =>
        Task.FromResult<IReadOnlyList<EvaluationResult>>([.. TransactionBuilderExtensions.RedeemerUnits(Assert.IsType<PostAlonzoTransactionWitnessSet>(candidate.Witnesses.Value).Redeemers)
            .Select(unit => new EvaluationResult(unit.Tag, unit.Index, new(0, 0)))]);

    // A validity start of slot zero is a start: the body carries it.
    [Fact]
    public async Task Template_WritesAValidityStartOfZero()
    {
        ResolvedInput funds = new(TransactionInput.Create(new TxId([1, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(AddressBytes.Create(OwnAddress), Lovelace.Create(30_000_000)));
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(fixture.Pp(fixture.Row("F01")), [funds]))
            .SetChangeAddress(WalletAddress.FromBytes(OwnAddress).ToBech32()).AddStaticParty("payee", WalletAddress.FromBytes(OtherAddress).ToBech32())
            .AddInput((options, _) => options.Utxo = funds).SetValidFrom(0)
            .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(5_000_000); }).Build();
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await template(0, TestContext.Current.CancellationToken)).Value);
        ConwayTransactionBody body = Assert.IsType<ConwayTransactionBody>(tx.Body.Value);
        Assert.Equal(0UL, body.ValidityIntervalStart);
    }

    // A validity end of slot zero is an end, as TxBuilder writes it: the body carries it.
    [Fact]
    public async Task Template_WritesAValidityEndOfZero()
    {
        TransactionTemplate<int> template = Template(Funds(30_000_000)).SetValidTo(0).Build();
        Assert.Equal(0UL, Body(await template(0, TestContext.Current.CancellationToken)).TimeToLive);
    }

    // One validity window through each builder: the same body fields, and the low builder reads them back.
    [Fact]
    public async Task EveryBuilder_WritesTheSameValidityWindow()
    {
        ResolvedInput funds = Funds(30_000_000);
        TransactionBuilder low = TransactionBuilder.Create(fixture.Pp(fixture.Row("F01"))).AddInput(funds.Outref).SetFee(200_000).SetValidFrom(100).SetValidTo(200);
        Transaction viaTxBuilder = await Medium(funds).PayLovelace(Other, 5_000_000).SetValidFrom(100).SetValidTo(200).CompleteAsync(TestContext.Current.CancellationToken);
        TransactionTemplate<int> template = Template(funds).SetValidFrom(100).SetValidTo(200).Build();
        Transaction viaTemplate = await template(0, TestContext.Current.CancellationToken);
        Assert.Equal(100UL, low.ValidFrom);
        Assert.Equal(200UL, low.ValidTo);
        foreach (Transaction transaction in new[] { low.Build(), viaTxBuilder, viaTemplate })
        {
            Assert.Equal(100UL, Body(transaction).ValidityIntervalStart);
            Assert.Equal(200UL, Body(transaction).TimeToLive);
        }
    }

    // A slot from SlotUtil goes to SetValidFrom and SetValidTo as it is: both are ulong, so no cast stands between them.
    [Fact]
    public async Task ASlotFromSlotUtilIsAValidityBound()
    {
        DateTime start = new(2022, 10, 26, 0, 0, 0, DateTimeKind.Utc); // Preview's system start plus one day: slot 86,400
        Transaction transaction = await Medium(Funds(30_000_000)).PayLovelace(Other, 5_000_000)
            .SetValidFrom(SlotUtil.GetSlotFromUtcTime(SlotNetworkConfig.Preview, start)).SetValidTo(SlotUtil.GetSlotFromUtcTime(SlotNetworkConfig.Preview, start.AddHours(1)))
            .CompleteAsync(TestContext.Current.CancellationToken);
        Assert.Equal(86_400UL, Body(transaction).ValidityIntervalStart);
        Assert.Equal(90_000UL, Body(transaction).TimeToLive);
    }

    // The keys of MintOptions<T>.Assets and of the assets TxBuilder.AddMint takes are asset names in hex: "0001" is the two bytes 00 01 and "CAFE" the two bytes CA FE, not the bytes of the text.
    [Fact]
    public async Task MintAssetKeysAreAssetNamesInHex()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        NativeScript policyScript = ScriptAll.Create(CborList.Create<NativeScript>([]));
        PolicyId policy = PolicyId.Parse(policyScript.HashHex());
        ResolvedInput funds = Funds(30_000_000);
        Transaction viaTxBuilder = await new TxBuilder(new CliSnapshotProvider(pp, [funds])).SetChangeAddress(Own).AddUnspentOutputs([funds])
            .PayLovelace(Other, 5_000_000).AddMint(policy, new() { ["0001"] = 1, ["CAFE"] = 2 }, policyScript).CompleteAsync(TestContext.Current.CancellationToken);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [funds])).SetChangeAddress(Own).AddStaticParty("payee", Other)
            .AddInput((options, _) => options.Utxo = funds)
            .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(5_000_000); })
            .AddMint((options, _) => { options.Policy = policy; options.Assets["0001"] = 1; options.Assets["CAFE"] = 2; }).SetNativeScript(_ => policyScript).Build();
        Transaction viaTemplate = await template(0, TestContext.Current.CancellationToken);
        string[] expected = ["0001", "CAFE"];
        foreach (Transaction transaction in new[] { viaTxBuilder, viaTemplate })
        {
            string[] names = [.. Assert.Single(Body(transaction).Mint!.Value.Value).Value.Value.Select(asset => Convert.ToHexString(asset.Key.Span)).Order(StringComparer.Ordinal)];
            Assert.Equal(expected, names);
        }
    }

    // The same UTxO given to AddInput twice is refused at the second call, in the words a template uses, and the first stays the only input.
    [Fact]
    public async Task TxBuilder_RefusesAUtxoAddedTwice()
    {
        ResolvedInput funds = Funds(30_000_000);
        TxBuilder builder = Medium(funds).AddInput(funds).PayLovelace(Other, 5_000_000);
        string words = $"Duplicate spending input {funds.Outref.TransactionId}#{funds.Outref.Index}.";
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.AddInput(funds)).Message);
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.AddInput(funds, PlutusInt.Create(42))).Message);
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.AddInput(funds, PlutusInt.Create(42), PlutusInt.Create(1))).Message);
        Assert.Single(Body(await builder.CompleteAsync(TestContext.Current.CancellationToken)).Inputs);
    }

    // The same input given to the low builder twice, by any AddInput form, is refused in the same words, and the first stays the only input.
    [Fact]
    public void TransactionBuilder_RefusesAnInputAddedTwice()
    {
        ResolvedInput funds = Funds(30_000_000);
        TransactionInput input = funds.Outref;
        TransactionBuilder builder = new TransactionBuilder().AddInput(input);
        string words = $"Duplicate spending input {input.TransactionId}#{input.Index}.";
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.AddInput(input)).Message);
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.AddInput(input.TransactionId, input.Index)).Message);
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.AddInput($"{input.TransactionId}#{input.Index}")).Message);
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.AddInput(new InputBuilder(input, funds.Output).PaymentKey())).Message);
        Assert.Single(builder.Inputs);
    }

    // A list that holds the same input twice, given to SetInputs of the low builder, is refused in the same words, and the inputs it held stay.
    [Fact]
    public void TransactionBuilder_RefusesAnInputSetTwice()
    {
        TransactionInput input = Funds(30_000_000).Outref;
        TransactionInput other = TransactionInput.Create(input.TransactionId, input.Index + 1);
        TransactionBuilder builder = new TransactionBuilder().AddInput(other);
        string words = $"Duplicate spending input {input.TransactionId}#{input.Index}.";
        Assert.Equal(words, Assert.Throws<InvalidOperationException>(() => builder.SetInputs([input, other, input])).Message);
        Assert.Equal(other.Index, Assert.Single(builder.Inputs).Index);
        Assert.Equal(2, builder.SetInputs([input, other]).Inputs.Count);
    }

    // One intent (a payment, a native mint, a V3 script spend, a certificate and metadata inside a validity window) through the low builder with CalculateFee, TxBuilder and a template:
    // the same fee and the same inputs, outputs, mint, certificates, metadata hash, validity, script data hash, redeemers and collateral.
    [Fact]
    public async Task EveryBuilder_BuildsOneIntentWithTheSameBodyAndFee()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        Script script = PlutusV3Script.Create(TestScripts.Wrap("(program 1.0.0 (lam ctx (con unit ())))"));
        NativeScript policyScript = ScriptAll.Create(CborList.Create<NativeScript>([]));
        PolicyId policy = PolicyId.Parse(policyScript.HashHex());
        ResolvedInput funds = Funds(30_000_000), collateral = Funds(40_000_000, 3);
        ResolvedInput locked = new(TransactionInput.Create(new TxId([0x30, .. new byte[31]]), 0),
            new OutputBuilder([0x70, .. script.Hash().AsSpan()], Lovelace.Create(10_000_000)).WithInlineDatum(PlutusInt.Create(1)).Build());
        TransactionMetadatum message = MetadatumText.Create("one intent");

        // The low builder's redeemer keeps 0 units, as NoUnits gives the other two: it is built without the refusal of Build.
        Transaction viaLow = TransactionBuilder.Create(pp).AddInput(funds.Outref).AddInput(new InputBuilder(locked.Outref, locked.Output).PlutusScriptInlineDatum(script, PlutusInt.Create(42)))
            .AddOutput(new OutputBuilder(Other, Lovelace.Create(5_000_000))).AddMint(policy, "00", 1).AddNativeScript(policyScript).AddCertificate(StakeCertificate)
            .AddMetadata(674, message).SetValidFrom(100).SetValidTo(200)
            .CalculateFee([script], changeAddress: Own, resolvedInputs: [funds, locked], availableInputs: [collateral]).BuildPostMary();
        Transaction viaTxBuilder = await new TxBuilder(new CliSnapshotProvider(pp, [funds, locked, collateral])).SetChangeAddress(Own).AddInput(funds).AddInput(locked, PlutusInt.Create(42)).ProvideScript(script)
            .PayLovelace(Other, 5_000_000).AddMint(policy, new() { ["00"] = 1 }, policyScript).AddCertificate(StakeCertificate).AddMetadata(674, message)
            .SetValidFrom(100).SetValidTo(200).ProvideCollateral([collateral]).UseEvaluator(NoUnits).CompleteAsync(TestContext.Current.CancellationToken);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(pp, [funds, collateral])).SetChangeAddress(Own).AddStaticParty("payee", Other)
            .AddInput((options, _) => options.Utxo = funds)
            .AddInput((options, ignored) =>
            {
                options.Id = "script";
                options.Utxo = locked;
                _ = options.SetRedeemerBuilder(_ => PlutusInt.Create(42));
            })
            .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(5_000_000); })
            .AddMint((options, _) => { options.Policy = policy; options.Assets["00"] = 1; }).SetNativeScript(_ => policyScript)
            .AddCertificate((options, _) => options.Certificate = StakeCertificate)
            .SetMetadata(_ => Metadata.Create(new Dictionary<ulong, TransactionMetadatum> { [674] = message }))
            .SetValidFrom(100).SetValidTo(200).AddPreBuildHook((builder, _, _) => builder.AddPlutusScript(script)).UseEvaluator(NoUnits).Build();
        Transaction viaTemplate = await template(0, TestContext.Current.CancellationToken);

        ConwayTransactionBody expected = Body(viaLow);
        Assert.Equal(2, expected.Outputs.Count);
        Assert.True(expected.Mint is not null && expected.Certificates is not null && expected.AuxiliaryDataHash is not null && expected.ScriptDataHash is not null && expected.Collateral is not null && expected.CollateralReturn is not null);
        foreach (Transaction transaction in new[] { viaTxBuilder, viaTemplate })
        {
            ConwayTransactionBody body = Body(transaction);
            Assert.Equal(expected.Fee, body.Fee);
            Assert.Equal(Inputs(expected), Inputs(body));
            Assert.Equal(Outputs(expected), Outputs(body));
            Assert.Equal(expected.Mint is { } mint ? Convert.ToHexString(CborSerializer.Serialize(mint)) : null, body.Mint is { } minted ? Convert.ToHexString(CborSerializer.Serialize(minted)) : null);
            Assert.Equal(expected.Certificates?.Raw.ToArray(), body.Certificates?.Raw.ToArray());
            Assert.Equal(expected.AuxiliaryDataHash?.ToArray(), body.AuxiliaryDataHash?.ToArray());
            Assert.Equal(expected.ValidityIntervalStart, body.ValidityIntervalStart);
            Assert.Equal(expected.TimeToLive, body.TimeToLive);
            Assert.Equal(expected.ScriptDataHash?.ToArray(), body.ScriptDataHash?.ToArray());
            Assert.Equal(expected.Collateral?.Raw.ToArray(), body.Collateral?.Raw.ToArray());
            Assert.Equal(expected.TotalCollateral, body.TotalCollateral);
            Assert.Equal(expected.CollateralReturn is { } returned ? Convert.ToHexString(CborSerializer.Serialize(returned)) : null,
                body.CollateralReturn is { } given ? Convert.ToHexString(CborSerializer.Serialize(given)) : null);
            Assert.Equal(viaLow.Witnesses.Redeemers?.Raw.ToArray(), transaction.Witnesses.Redeemers?.Raw.ToArray());
        }

        static string[] Inputs(ConwayTransactionBody candidate) => [.. candidate.Inputs.Select(input => input.TransactionId.ToString()).Order(StringComparer.Ordinal)];
        static string[] Outputs(ConwayTransactionBody candidate) => [.. candidate.Outputs.Select(output => Convert.ToHexString(CborSerializer.Serialize(output)))];
    }

    [Fact]
    public async Task TxBuilder_AddsAStakeVoteRegDelegCertificate()
    {
        Transaction transaction = await Medium(Funds(30_000_000)).AddCertificate(StakeCertificate).CompleteAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, Body(transaction).Certificates?.Count);
    }

    [Fact]
    public async Task TxBuilder_AddCertificateTakesATypedRedeemer()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        List<ResolvedInput> funds = [Funds(30_000_000), Funds(20_000_000, 2)];
        Transaction transaction = await new TxBuilder(new CliSnapshotProvider(pp, funds)).SetChangeAddress(Own).AddUnspentOutputs(funds)
            .AddCertificate(StakeCertificate, TestScripts.ValidityRange, TypedRedeemer).UseEvaluator(NoUnits).CompleteAsync(TestContext.Current.CancellationToken);
        AssertTyped(2, Assert.Single(RedeemersOf(transaction).Value));
    }

    // A draft script spend keeps its redeemer when selection adds an input that sorts before it; the draft's own collateral holds a token, is the one used, and its return carries the token.
    [Fact]
    public async Task CompleteAsync_KeysADraftSpendAfterSelectionAndReturnsTheTokensOfItsCollateral()
    {
        ProtocolParams pp = fixture.Pp(fixture.Row("F09"));
        Script script = TestScripts.ValidityRange;
        ResolvedInput funds = Funds(30_000_000);
        ResolvedInput locked = new(TransactionInput.Create(new TxId([0x30, .. new byte[31]]), 0),
            new OutputBuilder([0x70, .. script.Hash().AsSpan()], Lovelace.Create(10_000_000)).WithInlineDatum(PlutusInt.Create(1)).Build());
        ResolvedInput collateral = new(TransactionInput.Create(new TxId([0x40, .. new byte[31]]), 0),
            PostAlonzoTransactionOutput.Create(AddressBytes.Create(OwnAddress), LovelaceWithMultiAsset.Create(10_000_000, TestScripts.OneToken(new string('a', 56)))));
        TransactionBuilder draft = TransactionBuilder.Create(pp).AddInput(new InputBuilder(locked.Outref, locked.Output).PlutusScriptInlineDatum(script, PlutusInt.Create(42)))
            .AddOutput(new OutputBuilder(Other, Lovelace.Create(20_000_000))).AddCollateral(collateral.Outref);
        Transaction transaction = await new TxBuilder(new CliSnapshotProvider(pp, [funds, locked, collateral])).SetChangeAddress(Own).AddUnspentOutputs([funds])
            .UseEvaluator(NoUnits)
            .CompleteAsync(draft, TestContext.Current.CancellationToken);
        ConwayTransactionBody body = Body(transaction);
        Assert.Equal(2, body.Inputs.Count);
        KeyValuePair<RedeemerKey, RedeemerValue> spend = Assert.Single(RedeemersOf(transaction).Value);
        Assert.Equal((0, 1UL), (spend.Key.Tag, spend.Key.Index));
        Assert.Equal(CborSerializer.Serialize(PlutusInt.Create(42)), CborSerializer.Serialize(spend.Value.Data));
        Assert.Equal(collateral.Outref.TransactionId, Assert.Single(body.Collateral!.Value).TransactionId);
        TransactionOutput returned = body.CollateralReturn!.Value;
        Assert.Equal(collateral.Output.Amount.ToAssetList(), returned.Amount.ToAssetList());
        Assert.Equal(10_000_000UL - body.TotalCollateral!.Value, returned.Amount.Lovelace);
    }

    [Fact]
    public async Task CompleteAsync_RefusesADraftWithASignature()
    {
        TransactionBuilder draft = Draft().AddVKeyWitness(VKeyWitness.Create(new byte[32], new byte[64]));
        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Medium(Funds(30_000_000)).CompleteAsync(draft, TestContext.Current.CancellationToken));
        Assert.Equal("The draft carries a signature; sign the transaction that CompleteAsync returns.", refusal.Message);
    }

    [Fact]
    public async Task CompleteAsync_RefusesADraftWhoseRedeemersAreSetByIndex()
    {
        TransactionBuilder draft = Draft().SetRedeemers(RedeemerList.Create([RedeemerEntry.Create(0, 0, PlutusInt.Create(42), ExUnits.Create(1, 2))]));
        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Medium(Funds(30_000_000)).CompleteAsync(draft, TestContext.Current.CancellationToken));
        Assert.StartsWith("Set the draft's redeemers by target", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("input")]
    [InlineData("total")]
    [InlineData("return")]
    public async Task CompleteAsync_RefusesADraftThatSetsCollateralAndRunsNoScript(string part)
    {
        ResolvedInput funds = Funds(30_000_000);
        TransactionBuilder draft = part switch
        {
            "input" => Draft().AddCollateral(funds.Outref),
            "total" => Draft().SetTotalCollateral(1_000_000),
            _ => Draft().SetCollateralReturn(funds.Output)
        };
        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => Medium(funds).CompleteAsync(draft, TestContext.Current.CancellationToken));
        Assert.Equal("The draft sets collateral but runs no script.", refusal.Message);
    }

    // Named by both, an input or a reference input would stand in the body twice.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteAsync_RefusesAnInputThatTheBuilderNamesToo(bool reference)
    {
        ResolvedInput funds = Funds(30_000_000);
        TransactionBuilder draft = reference ? new TransactionBuilder().AddReferenceInput(funds.Outref) : Draft();
        TxBuilder builder = Medium(Funds(20_000_000, 2));
        _ = reference ? builder.AddReferenceInput(funds) : builder.AddInput(funds);
        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(draft, TestContext.Current.CancellationToken));
        Assert.Equal($"The draft and the builder both name {funds.Outref.TransactionId}#0; name it once.", refusal.Message);
    }

    // A completion that fails after its first write into the draft takes the draft: the retry with it is refused instead of paying the output twice, and a new draft completes.
    [Fact]
    public async Task CompleteAsync_RefusesADraftThatAFailedCallTook()
    {
        int requests = 0;
        using StubHttpHandler stub = new(_ => ++requests == 1 ? StubHttpHandler.Json("failure", HttpStatusCode.ServiceUnavailable) : StubHttpHandler.Json("[]"));
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        ProtocolParams pp = fixture.Pp(fixture.Row("F01"));
        TxBuilder builder = new TxBuilder(provider).From(Own).AddUnspentOutputs([Funds(30_000_000)]);
        TransactionBuilder draft = TransactionBuilder.Create(pp).AddOutput(new OutputBuilder(Other, Lovelace.Create(5_000_000)));
        _ = await Assert.ThrowsAsync<ProviderStatusException>(() => builder.CompleteAsync(draft, TestContext.Current.CancellationToken));
        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.CompleteAsync(draft, TestContext.Current.CancellationToken));
        Assert.Equal("The draft was taken by an earlier CompleteAsync, which writes into it even when it fails or is cancelled; make a new draft.", refusal.Message);
        TransactionBuilder fresh = TransactionBuilder.Create(pp).AddOutput(new OutputBuilder(Other, Lovelace.Create(5_000_000)));
        ConwayTransactionBody body = Body(await builder.CompleteAsync(fresh, TestContext.Current.CancellationToken));
        Assert.Equal(2, body.Outputs.Count);
        _ = Assert.Single(body.Outputs, output => output.Address.Span.SequenceEqual(OtherAddress) && output.Amount.Lovelace == 5_000_000UL);
    }

    // Two completions of one draft at once, while the first still waits for the provider: the second is refused at once, and the first completes.
    [Fact]
    public async Task CompleteAsync_RefusesASecondCallOnTheDraftWhileTheFirstWaits()
    {
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GatedParameters provider = new(new CliSnapshotProvider(fixture.Pp(fixture.Row("F01")), []), gate.Task);
        TxBuilder builder = new TxBuilder(provider).From(Own).AddUnspentOutputs([Funds(30_000_000)]);
        TransactionBuilder draft = new TransactionBuilder().AddOutput(new OutputBuilder(Other, Lovelace.Create(5_000_000)));

        Task<Transaction> first = builder.CompleteAsync(draft, TestContext.Current.CancellationToken);
        Task<Transaction> second = builder.CompleteAsync(draft, TestContext.Current.CancellationToken);

        Assert.True(second.IsFaulted);
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        gate.SetResult();
        Assert.Equal(2, Body(await first).Outputs.Count);
    }

    // A draft the low builder priced with CalculateFee, and one it also evaluated, are accepted: their redeemers were written by target, not by index.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteAsync_AcceptsADraftPricedAndEvaluatedOnTheLowBuilder(bool evaluated)
    {
        ResolvedInput funds = Funds(30_000_000);
        Script policy = PlutusV3Script.Create(TestScripts.Wrap("(program 1.0.0 (lam ctx (con unit ())))"));
        TransactionBuilder draft = TransactionBuilder.Create(fixture.Pp(fixture.Row("F09"))).AddInput(funds.Outref).AddOutput(new OutputBuilder(Other, Lovelace.Create(5_000_000)))
            .AddMint(PolicyId.Parse(policy.HashHex()), "00", 1, policy, PlutusInt.Create(0)).CalculateFee([policy]);
        if (evaluated)
        {
            _ = draft.Evaluate([funds], null);
        }

        Transaction transaction = await Medium(funds, Funds(20_000_000, 2)).CompleteAsync(draft, TestContext.Current.CancellationToken);
        KeyValuePair<RedeemerKey, RedeemerValue> minted = Assert.Single(RedeemersOf(transaction).Value);
        Assert.Equal((1, 0UL), (minted.Key.Tag, minted.Key.Index));
    }

    // The template hands its token to the provider, whose first call refuses a cancelled one before any request is sent.
    [Fact]
    public async Task Template_PassesItsTokenToTheProvider()
    {
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json("[]"));
        using Kupmios provider = KupmiosTests.Create(stub);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider).SetChangeAddress(Own).AddStaticParty("payee", Other)
            .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(5_000_000); }).Build();
        OperationCanceledException failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => template(0, cancelled.Token));
        Assert.Equal(cancelled.Token, failure.CancellationToken);
        Assert.Empty(stub.Requests);
    }

    // The template's fee carries the padding and holds the minimum, each on its own, and the template accepts the coin selector.
    [Fact]
    public async Task Template_PricesAtLeastItsPaddingAndMinimumFee()
    {
        ResolvedInput funds = Funds(30_000_000);
        ulong plain = await Fee(Template(funds));
        Assert.True(plain < 300_000UL);
        Assert.True(await Fee(Template(funds).UseCoinSelector(CoinSelectionStrategy.RandomImprove).SetFeePadding(1000)) >= plain + 1000);
        Assert.True(await Fee(Template(funds).SetMinimumFee(300_000)) >= 300_000UL);

        static async Task<ulong> Fee(TransactionTemplateBuilder<int> builder) => Body(await builder.Build()(0, TestContext.Current.CancellationToken)).Fee;
    }

    // A built template stays what it was built from: an output and a change address set on the builder after Build do not reach it.
    [Fact]
    public async Task Template_IsNotChangedByCallsAfterBuild()
    {
        TransactionTemplateBuilder<int> builder = Template(Funds(30_000_000));
        TransactionTemplate<int> template = builder.Build();
        _ = builder.AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(7_000_000); }).SetChangeAddress(Other);
        ConwayTransactionBody body = Body(await template(0, TestContext.Current.CancellationToken));
        Assert.Equal(2, body.Outputs.Count);
        _ = Assert.Single(body.Outputs, output => output.Address.Span.SequenceEqual(OtherAddress) && output.Amount.Lovelace == 5_000_000UL);
        _ = Assert.Single(body.Outputs, output => output.Address.Span.SequenceEqual(OwnAddress));
    }

    // Two templates built from one builder, with an output added between the two builds, each pay what was set before its own build.
    [Fact]
    public async Task Template_BuiltTwiceFromOneBuilderGivesTwoTemplates()
    {
        TransactionTemplateBuilder<int> builder = Template(Funds(30_000_000));
        TransactionTemplate<int> first = builder.Build();
        TransactionTemplate<int> second = builder.AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(7_000_000); }).Build();
        Assert.Equal(2, Body(await first(0, TestContext.Current.CancellationToken)).Outputs.Count);
        Assert.Equal(3, Body(await second(0, TestContext.Current.CancellationToken)).Outputs.Count);
    }

    [Fact]
    public void LowBuilder_AddMintTakesATypedRedeemer()
    {
        PolicyId policy = new(new byte[28]);
        TransactionBuilder low = TransactionBuilder.Create(fixture.Pp(fixture.Row("F01")))
            .AddMint(policy, "41", 1, PlutusV3Script.Create(new byte[] { 1, 2, 3 }), Credential.Create(0, new Hash28(new byte[28])));
        Assert.True(low.RedeemerSet.HasRedeemers);
    }

    [Fact]
    public void LowBuilder_AddCertificateAndAddWithdrawalTakeATypedRedeemer()
    {
        Script script = TestScripts.ValidityRange;
        Transaction transaction = Draft().AddOutput(new OutputBuilder(Own, Lovelace.Create(5_000_000))).SetFee(200_000)
            .AddCertificate(StakeCertificate, script, TypedRedeemer).AddWithdrawal($"f0{script.HashHex()}", 0, script, TypedRedeemer).BuildPostMary();
        AssertTyped(2, Assert.Single(RedeemersOf(transaction).Value, entry => entry.Key.Tag == 2));
        AssertTyped(3, Assert.Single(RedeemersOf(transaction).Value, entry => entry.Key.Tag == 3));
    }

    // The typed redeemer of a mint of several assets reaches the body as the Plutus data it converts to.
    [Fact]
    public void LowBuilder_AddMintOfSeveralAssetsTakesATypedRedeemer()
    {
        Script script = TestScripts.ValidityRange;
        Credential redeemer = Credential.Create(0, new Hash28(new byte[28]));
        MultiAssetMint mint = MintBuilder.Create().AddToken(PolicyId.Parse(script.HashHex()), "00", 1).AddToken(PolicyId.Parse(script.HashHex()), "01", 5).Build();
        Transaction transaction = Draft().AddOutput(new OutputBuilder(Own, Lovelace.Create(5_000_000))).SetFee(200_000).AddMint(mint, script, redeemer).BuildPostMary();
        KeyValuePair<RedeemerKey, RedeemerValue> minted = Assert.Single(RedeemersOf(transaction).Value);
        Assert.Equal(TxBuilder.ToPlutusData(redeemer).Raw.ToArray(), minted.Value.Data.Raw.ToArray());
    }

    // Each script input takes a typed redeemer and keeps the Plutus data it converts to.
    [Fact]
    public void InputBuilder_PlutusScriptTakesATypedRedeemer()
    {
        ResolvedInput funds = Funds(10_000_000);
        Credential redeemer = Credential.Create(0, new Hash28(new byte[28]));
        InputBuilderResult result = new InputBuilder(funds.Outref, funds.Output).PlutusScript(TestScripts.ValidityRange, redeemer, PlutusInt.Create(1));
        Assert.Equal(TxBuilder.ToPlutusData(redeemer).Raw.ToArray(), Assert.NotNull(result.Requirements.RedeemerData).Raw.ToArray());
    }

    [Fact]
    public void InputBuilder_PlutusScriptInlineDatumTakesATypedRedeemer()
    {
        ResolvedInput funds = Funds(10_000_000);
        Credential redeemer = Credential.Create(0, new Hash28(new byte[28]));
        InputBuilderResult result = new InputBuilder(funds.Outref, funds.Output).PlutusScriptInlineDatum(TestScripts.ValidityRange, redeemer);
        Assert.Equal(TxBuilder.ToPlutusData(redeemer).Raw.ToArray(), Assert.NotNull(result.Requirements.RedeemerData).Raw.ToArray());
    }

    [Fact]
    public void InputBuilder_PlutusScriptRefTakesATypedRedeemer()
    {
        ResolvedInput funds = Funds(10_000_000);
        Script script = TestScripts.ValidityRange;
        Credential redeemer = Credential.Create(0, new Hash28(new byte[28]));
        InputBuilderResult result = new InputBuilder(funds.Outref, funds.Output).PlutusScriptRef(script.Hash(), redeemer);
        Assert.Equal(TxBuilder.ToPlutusData(redeemer).Raw.ToArray(), Assert.NotNull(result.Requirements.RedeemerData).Raw.ToArray());
    }

    // A draft output marked as change stays as written; the change goes to the TxBuilder's own address.
    [Fact]
    public async Task CompleteAsync_KeepsADraftChangeMarkedOutputAsWritten()
    {
        ResolvedInput funds = Funds(30_000_000);
        TransactionBuilder draft = new TransactionBuilder().AddInput(funds.Outref).AddOutput(new OutputBuilder(Other, Lovelace.Create(5_000_000)).AsChange());
        ConwayTransactionBody body = Body(await Medium(funds).CompleteAsync(draft, TestContext.Current.CancellationToken));
        Assert.Equal(2, body.Outputs.Count);
        _ = Assert.Single(body.Outputs, output => output.Address.Span.SequenceEqual(OtherAddress) && output.Amount.Lovelace == 5_000_000UL);
        _ = Assert.Single(body.Outputs, output => output.Address.Span.SequenceEqual(OwnAddress));
    }

    // A draft input is not selected again, though it is the largest of the pool, and a draft without protocol parameters is priced with the provider's.
    [Fact]
    public async Task CompleteAsync_SelectsOnlyFromOutsideTheDraftInputs()
    {
        ResolvedInput large = Funds(30_000_000);
        ResolvedInput small = Funds(10_000_000, 2);
        TransactionBuilder draft = new TransactionBuilder().AddInput(large.Outref).AddOutput(new OutputBuilder(Other, Lovelace.Create(35_000_000)));
        ConwayTransactionBody body = Body(await Medium(small, large).CompleteAsync(draft, TestContext.Current.CancellationToken));
        Assert.Equal(2, body.Inputs.Count);
        Assert.Equal(2, body.Inputs.Select(input => input.TransactionId.ToString()).Distinct().Count());
    }

    private static string Own => WalletAddress.FromBytes(OwnAddress).ToBech32();

    private static string Other => WalletAddress.FromBytes(OtherAddress).ToBech32();

    private static ResolvedInput Funds(ulong lovelace, byte id = 1) => new(TransactionInput.Create(new TxId([id, .. new byte[31]]), 0),
        PostAlonzoTransactionOutput.Create(AddressBytes.Create(OwnAddress), Lovelace.Create(lovelace)));

    private TxBuilder Medium(params ResolvedInput[] utxos) => new TxBuilder(new CliSnapshotProvider(fixture.Pp(fixture.Row("F01")), [.. utxos])).SetChangeAddress(Own).AddUnspentOutputs(utxos);

    private static TransactionBuilder Draft() => new TransactionBuilder().AddInput(Funds(30_000_000).Outref);

    private static Certificate StakeCertificate =>
        StakeVoteRegDelegCert.Create(Credential.Create(0, new Hash28(new byte[28])), new PoolId(new byte[28]), Abstain.Create(), 2_000_000);

    private static Credential TypedRedeemer => Credential.Create(0, new Hash28(new byte[28]));

    private static RedeemerMap RedeemersOf(Transaction transaction) => Assert.IsType<RedeemerMap>(transaction.Witnesses.Redeemers?.Value);

    private static void AssertTyped(int tag, KeyValuePair<RedeemerKey, RedeemerValue> entry)
    {
        Assert.Equal((tag, 0UL), (entry.Key.Tag, entry.Key.Index));
        Assert.Equal(TxBuilder.ToPlutusData(TypedRedeemer).Raw.ToArray(), entry.Value.Data.Raw.ToArray());
    }

    private TransactionTemplateBuilder<int> Template(ResolvedInput funds) => TransactionTemplateBuilder.Create<int>(new CliSnapshotProvider(fixture.Pp(fixture.Row("F01")), [funds]))
        .SetChangeAddress(Own).AddStaticParty("payee", Other).AddInput((options, _) => options.Utxo = funds)
        .AddOutput((options, _) => { options.To = "payee"; options.Amount = Lovelace.Create(5_000_000); });

    private static ConwayTransactionBody Body(Transaction transaction) =>
        Assert.IsType<ConwayTransactionBody>(Assert.IsType<PostMaryTransaction>(transaction.Value).Body.Value);

    // The snapshot provider, but it gives the protocol parameters only once the gate task completes.
    private sealed class GatedParameters(CliSnapshotProvider snapshot, Task gate) : ICardanoDataProvider
    {
        public NetworkType NetworkType => snapshot.NetworkType;
        public async Task<ProtocolParams> GetParametersAsync(CancellationToken cancellationToken = default)
        {
            await gate;
            return await snapshot.GetParametersAsync(cancellationToken);
        }
        public Task<List<ResolvedInput>> GetUtxosAsync(List<string> address, CancellationToken cancellationToken = default) => snapshot.GetUtxosAsync(address, cancellationToken);
        public Task<ResolvedInput?> GetUtxoByOutRefAsync(TxId txId, ulong index, CancellationToken cancellationToken = default) => snapshot.GetUtxoByOutRefAsync(txId, index, cancellationToken);
        public Task<TxId> SubmitTransactionAsync(Transaction tx, CancellationToken cancellationToken = default) => snapshot.SubmitTransactionAsync(tx, cancellationToken);
        public Task<Metadata?> GetTransactionMetadataAsync(TxId txId, CancellationToken cancellationToken = default) => snapshot.GetTransactionMetadataAsync(txId, cancellationToken);
    }
}
