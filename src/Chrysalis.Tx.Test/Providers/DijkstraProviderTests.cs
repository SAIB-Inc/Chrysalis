using System.Text.Json.Nodes;
using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Protocol;
using Chrysalis.Codec.Types.Cardano.Core.Scripts;
using Chrysalis.Tx.Extensions;
using Chrysalis.Tx.Fees;
using Chrysalis.Tx.Models;
using Chrysalis.Tx.Models.Cbor;
using Chrysalis.Tx.Providers;
using Xunit;

namespace Chrysalis.Tx.Test.Providers;

#pragma warning disable JSON002 // Test fixtures include JSON fragments or malformed JSON.
/// <summary>
/// What the HTTP providers read of a network in the Dijkstra era. The parameters are what cardano-cli printed on DijkstraNet at protocol version 12
/// (Chrysalis.IntegrationTests/Golden/Dijkstra/parameters.json). The language is named as cardano-db-sync c49b7268a2f3 (cardano-db/src/Cardano/Db/Types.hs:311),
/// the Koios API 7384dcb33a0d (specs/results/koiosapi-mainnet.yaml:7726) and kupo 53617f64ff40 (src/Kupo/Data/Cardano/Script.hs:126) name it.
/// </summary>
public sealed class DijkstraProviderTests
{
    // The ledger's alwaysSucceeds 3 and BLAKE2b-224 of 0x04 and its bytes (dijkstra.cddl's script_hash), made with coreutils' b2sum -l 224.
    private const string Payload = "4701000022220011";
    private const string Hash = "a7dadad7b530cf88eba8be6670ba33edd4aafbc5a0ed3d6a1eb3dd89";

    internal static JsonObject Parameters() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "dijkstra", "parameters.json")))!.AsObject();

    // The Plutus V4 model, 251 costs, under the name each source gives it: Blockfrost's raw models and cardano-cli's JSON (which Koios serves as it is) name it PlutusV4, ogmios 7.0.0 plutus:v4.
    [Theory]
    [InlineData("blockfrost")]
    [InlineData("koios")]
    [InlineData("kupmios")]
    public async Task ParametersCarryThePlutusV4CostModel(string provider)
    {
        JsonObject parameters = Parameters();
        JsonObject models = parameters["costModels"]!.AsObject();
        string json = provider switch
        {
            "blockfrost" => $$"""{"protocol_major_ver":12,"protocol_minor_ver":0,"min_fee_ref_script_cost_per_byte":15,"cost_models_raw":{{models.ToJsonString()}},{{BlockfrostTests.LegacyParameters}}}""",
            "koios" => parameters.ToJsonString(),
            _ => KupmiosTests.OgmiosParameters(result => result["plutusCostModels"]!["plutus:v4"] = models["PlutusV4"]!.DeepClone())
        };
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        ProtocolParams actual = await Read(provider, json, source => source.GetParametersAsync(timeout.Token));
        long[] expected = [.. models["PlutusV4"]!.AsArray().Select(cost => cost!.GetValue<long>())];
        Assert.Equal(251, expected.Length);
        Assert.Equal(expected, actual.CostModelsForScriptLanguage!.PlutusV4!.Value.ToArray());
    }

    [Theory]
    [InlineData("koios")]
    [InlineData("kupmios")]
    public async Task APlutusV4ReferenceScriptIsReadAndSized(string provider)
    {
        string json = provider == "koios"
            ? $$"""[{"tx_hash":"{{BlockfrostTests.Hash}}","tx_index":0,"address":"{{BlockfrostTests.Address}}","value":"2000000","asset_list":[],"is_spent":false,"reference_script":{"hash":"{{Hash}}","type":"plutusV4","bytes":"{{Payload}}"} }]"""
            : $"[{KupmiosTests.Match()[..^1]},\"script_hash\":\"{Hash}\",\"script\":{{\"language\":\"plutus:v4\",\"script\":\"{Payload}\"}}}}]";
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        int calls = 0;
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json(++calls == 1 ? json : "[]"));
        using Koios koios = KoiosTests.Create(stub);
        using Kupmios kupmios = KupmiosTests.Create(stub);
        ICardanoDataProvider source = provider == "koios" ? koios : kupmios;
        ResolvedInput utxo = Assert.Single(await source.GetUtxosAsync([BlockfrostTests.Address], timeout.Token));
        Assert.Equal("8204" + "48" + Payload, Convert.ToHexString(Assert.NotNull(utxo.Output.ScriptRef).Span));
        Assert.Equal(8UL, FeeEngine.ReferenceScriptSize([utxo.Outref], [], [utxo]));
    }

    [Fact]
    public async Task BlockfrostReadsAPlutusV4Script()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(request => StubHttpHandler.Json(request.RequestUri!.AbsolutePath.EndsWith("/cbor", StringComparison.Ordinal)
            ? $$"""{"cbor":"{{Payload}}"}""" : """{"type":"plutusV4"}"""));
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        Script script = await provider.GetScriptAsync(ScriptHash.Parse(Hash), timeout.Token);
        Assert.Equal((4, Hash), (script.Version(), script.HashHex()));
    }

    // The first request gets the reply and every later one an empty list.
    internal static async Task<T> Read<T>(string provider, string json, Func<ICardanoDataProvider, Task<T>> read)
    {
        int calls = 0;
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json(++calls == 1 ? json : "[]"));
        using Blockfrost blockfrost = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        using Koios koios = KoiosTests.Create(stub);
        using Kupmios kupmios = KupmiosTests.Create(stub);
        return await read(provider switch { "blockfrost" => blockfrost, "koios" => koios, _ => kupmios });
    }
}
