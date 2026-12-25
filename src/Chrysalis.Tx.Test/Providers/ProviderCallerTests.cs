using System.Net;
using System.Text.Json.Nodes;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Common;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Plutus.VM.Models;
using Chrysalis.Tx.Builders;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Chrysalis.Tx.Test.Cli;
using Chrysalis.Tx.Test.Fees;
using Chrysalis.Codec;
using Xunit;

namespace Chrysalis.Tx.Test.Providers;

public class ProviderCallerTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TemplateOnlyReportsMissingWhenOutrefIsAbsent(bool forbidden)
    {
        string change = $"/matches/{BlockfrostTests.Address}?unspent&resolve_hashes";
        string outref = $"/matches/0@{BlockfrostTests.Hash}?unspent&resolve_hashes";
        using StubHttpHandler stub = new(request => request.Method == HttpMethod.Post
            ? StubHttpHandler.Json(KupmiosTests.OgmiosParameters())
            : request.RequestUri!.PathAndQuery == outref && forbidden
                ? StubHttpHandler.Json("forbidden", HttpStatusCode.Forbidden) : StubHttpHandler.Json("[]"));
        using Kupmios kupmios = KupmiosTests.Create(stub);
        ObservedProvider provider = new(kupmios);
        TransactionTemplate<int> template = TransactionTemplateBuilder.Create<int>(provider)
            .SetChangeAddress(BlockfrostTests.Address)
            .AddInput((options, _) => options.UtxoRef = TransactionInput.Create(new TxId(new byte[32]), 0))
            .Build(eval: false);
        if (forbidden)
        {
            ProviderStatusException error = await Assert.ThrowsAsync<ProviderStatusException>(() => template(0, TestContext.Current.CancellationToken));
            Assert.Same(provider.OutrefFailure, error);
            Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        }
        else
        {
            InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => template(0, TestContext.Current.CancellationToken));
            Assert.StartsWith("UTxO not found:", error.Message, StringComparison.Ordinal);
        }
        Assert.Equal(["/", change, outref], stub.Requests.Select(r => r.Uri));
    }

    [Fact]
    public async Task CallerCanTreatAnUnusedBlockfrostAddressAsEmpty()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json(BlockfrostTests.Absent, HttpStatusCode.NotFound));
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        Assert.Empty(await provider.GetUtxosAsync([BlockfrostTests.Address], timeout.Token));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task CompleteSurfacesParameterErrorWithoutReadingUtxos()
    {
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json("forbidden", HttpStatusCode.Forbidden));
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://stub.test/", handler: stub);
        TxBuilder builder = new TxBuilder(provider).SetChangeAddress(BlockfrostTests.Address);
        ProviderStatusException error = await Assert.ThrowsAsync<ProviderStatusException>(() => builder.CompleteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal((HttpMethod.Get, "/epochs/latest/parameters"), Assert.Single(stub.Requests));
    }

    [Fact]
    public async Task DefaultBundleForwardsTokenAndClaimsNoSnapshot()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(request => StubHttpHandler.Json(request.Method == HttpMethod.Post ? KupmiosTests.OgmiosParameters() : "[]"));
        using Kupmios kupmios = new("https://kupo.test/", "https://ogmios.test/", NetworkType.Preprod, stub);
        ObservedProvider observed = new(kupmios);
        List<string> addresses = [BlockfrostTests.Address];
        ProviderInputs result = await ((ICardanoDataProvider)observed).GetInputsAsync(addresses, timeout.Token);
        Assert.Equal(new[] { ("parameters", timeout.Token), ("utxos", timeout.Token) }, observed.Reads);
        Assert.Same(addresses, observed.Addresses);
        Assert.Equal("ObservedProvider Preprod", result.Source);
        Assert.Null(result.ParametersPoint);
        Assert.Null(result.UtxosPoint);
        Assert.Null(result.Era);
        Assert.Equal(2, stub.Requests.Count);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(" ", false)]
    [InlineData(" ", true)]
    public async Task DefaultBundleValidatesAddressesBeforeCancellationAndIo(string? address, bool cancel)
    {
        using CancellationTokenSource caller = new(TimeSpan.FromSeconds(10));
        if (cancel) { await caller.CancelAsync(); }
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json("forbidden", HttpStatusCode.Forbidden));
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => ((ICardanoDataProvider)provider).GetInputsAsync([address!], caller.Token));
        Assert.Empty(stub.Requests);
    }

    // A cost model under a name the provider does not map, as a Plutus version after V4, is skipped: the known ones are read, and a build gets the script data hash the ledger computes from them.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task UnknownCostModelIsSkippedAndTheBuildHashesTheKnownOnes(int provider)
    {
        JsonObject cli = JsonNode.Parse(KoiosTests.Vectors.Value.Bytes(CliVectors.G1))!.AsObject();
        cli["costModels"]!["PlutusV9"] = new JsonArray(0);
        string body = provider switch
        {
            0 => $$"""{"min_fee_ref_script_cost_per_byte":15,"cost_models_raw":{{cli["costModels"]!.ToJsonString()}},{{BlockfrostTests.LegacyParameters}}}""",
            1 => KupmiosTests.OgmiosParameters(result => result["plutusCostModels"]!["plutus:v9"] = new JsonArray(0)),
            _ => cli.ToJsonString()
        };
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json(body));
        using Blockfrost blockfrost = new("CANARY-test-project", NetworkType.Preprod, url: "https://blockfrost.test/", handler: stub);
        using Kupmios kupmios = KupmiosTests.Create(stub);
        using Koios koios = new(NetworkType.Preprod, url: "https://koios.test/", handler: stub);
        CostMdls? read = (await (provider switch
        {
            0 => blockfrost.GetParametersAsync(TestContext.Current.CancellationToken),
            1 => kupmios.GetParametersAsync(TestContext.Current.CancellationToken),
            _ => koios.GetParametersAsync(TestContext.Current.CancellationToken)
        })).CostModelsForScriptLanguage;
        ProtocolParams g1 = KoiosTests.Vectors.Value.Parameters(CliVectors.G1);
        Assert.Null(read?.PlutusV4);
        Assert.Equal(TransactionBuilderExtensions.LanguageViews(g1.CostModelsForScriptLanguage, 7), TransactionBuilderExtensions.LanguageViews(read, 7));

        Script lockScript = TestScripts.ValidityRange;
        ResolvedInput locked = new(TransactionInput.Create(new TxId([1, .. new byte[31]]), 0),
            new OutputBuilder([0x70, .. lockScript.Hash().AsSpan()], Lovelace.Create(10_000_000)).WithInlineDatum(PlutusInt.Create(1)).Build());
        ResolvedInput funds = CoinSelectionTests.MakeUtxo(2, 30_000_000);
        PostMaryTransaction tx = Assert.IsType<PostMaryTransaction>((await new TxBuilder(new CliSnapshotProvider(g1 with { CostModelsForScriptLanguage = read }, [locked, funds]))
            .AddInput(locked, PlutusInt.Create(42)).ProvideScript(lockScript).From(CliSnapshotProvider.Bech32(funds.Output))
            .UseEvaluator((_, _, _) => Task.FromResult<IReadOnlyList<EvaluationResult>>([new(0, 0, new(0, 0))]))
            .CompleteAsync(TestContext.Current.CancellationToken)).Value);
        Assert.Equal(BuilderFeeTests.LedgerScriptDataHash(tx, g1.CostModelsForScriptLanguage, 3), tx.Body.ScriptDataHash?.ToArray());
    }

    private sealed class ObservedProvider(ICardanoDataProvider inner) : ICardanoDataProvider
    {
        public NetworkType NetworkType => inner.NetworkType;
        internal List<(string Method, CancellationToken Token)> Reads { get; } = [];
        internal List<string>? Addresses { get; private set; }
        internal ProviderStatusException? OutrefFailure { get; private set; }

        public Task<ProtocolParams> GetParametersAsync(CancellationToken cancellationToken = default)
        {
            Reads.Add(("parameters", cancellationToken));
            return inner.GetParametersAsync(cancellationToken);
        }

        public Task<List<ResolvedInput>> GetUtxosAsync(List<string> address, CancellationToken cancellationToken = default)
        {
            Addresses = address;
            Reads.Add(("utxos", cancellationToken));
            return inner.GetUtxosAsync(address, cancellationToken);
        }

        public async Task<ResolvedInput?> GetUtxoByOutRefAsync(TxId txId, ulong index, CancellationToken cancellationToken = default)
        {
            try { return await inner.GetUtxoByOutRefAsync(txId, index, cancellationToken); }
            catch (ProviderStatusException error)
            {
                OutrefFailure = error;
                throw;
            }
        }

        public Task<TxId> SubmitTransactionAsync(Transaction tx, CancellationToken cancellationToken = default) =>
            inner.SubmitTransactionAsync(tx, cancellationToken);

        public Task<Metadata?> GetTransactionMetadataAsync(TxId txId, CancellationToken cancellationToken = default) =>
            inner.GetTransactionMetadataAsync(txId, cancellationToken);
    }
}
