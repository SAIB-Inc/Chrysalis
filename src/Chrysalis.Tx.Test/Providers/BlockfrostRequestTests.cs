using System.Net;
using System.Text;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Tx.Providers;
using Xunit;

namespace Chrysalis.Tx.Test.Providers;

public class BlockfrostRequestTests
{
    private const string EvaluationAnswer = /*lang=json,strict*/ """{"type":"jsonwsp/response","methodname":"EvaluateTx","result":{"EvaluationResult":{"spend:0":{"memory":1,"steps":2}}}}""";

    [Fact]
    public async Task EvaluationSendsTheTransactionAsLowerCaseHexText()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        string? seenContentType = null;
        byte[]? seenBody = null;
        using StubHttpHandler stub = new(async (request, ct) =>
        {
            seenContentType = request.Content!.Headers.ContentType?.ToString();
            seenBody = await request.Content.ReadAsByteArrayAsync(ct);
            return StubHttpHandler.Json(EvaluationAnswer);
        });
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        Dictionary<(int Tag, ulong Index), (ulong Mem, ulong Steps)> expected = new() { [(0, 0)] = (1, 2) };
        Assert.Equal(expected, await provider.EvaluateTransactionAsync(BlockfrostTests.Transaction, timeout.Token));
        byte[] cbor = CborSerializer.Serialize(BlockfrostTests.Transaction);
        Assert.Equal((HttpMethod.Post, "/utils/txs/evaluate"), Assert.Single(stub.Requests));
        Assert.Equal("application/cbor", seenContentType);
        Assert.NotNull(seenBody);
        Assert.Equal(Convert.ToHexStringLower(cbor), Encoding.ASCII.GetString(seenBody));
        Assert.NotEqual(Convert.ToHexString(cbor), Encoding.ASCII.GetString(seenBody));
        Assert.NotEqual(cbor, seenBody);
    }

    [Fact]
    public async Task EvaluatorSendsTheTransactionAsLowerCaseHexText()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        byte[]? seenBody = null;
        using StubHttpHandler stub = new(async (request, ct) =>
        {
            seenBody = await request.Content!.ReadAsByteArrayAsync(ct);
            return StubHttpHandler.Json(EvaluationAnswer);
        });
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        _ = Assert.Single(await provider.CreateEvaluator()(BlockfrostTests.Transaction, [], timeout.Token));
        Assert.Equal(Encoding.ASCII.GetBytes(Convert.ToHexStringLower(CborSerializer.Serialize(BlockfrostTests.Transaction))), seenBody);
    }

    [Fact]
    public async Task SubmissionSendsTheRawBytes()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        string? seenContentType = null;
        byte[]? seenBody = null;
        using StubHttpHandler stub = new(async (request, ct) =>
        {
            seenContentType = request.Content!.Headers.ContentType?.ToString();
            seenBody = await request.Content.ReadAsByteArrayAsync(ct);
            return StubHttpHandler.Json($"\"{BlockfrostTests.Hash}\"");
        });
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url: "https://blockfrost.test/", handler: stub);
        Assert.Equal(BlockfrostTests.HashId, await provider.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token));
        Assert.Equal((HttpMethod.Post, "/tx/submit"), Assert.Single(stub.Requests));
        Assert.Equal("application/cbor", seenContentType);
        Assert.Equal(CborSerializer.Serialize(BlockfrostTests.Transaction), seenBody);
    }

    [Theory]
    [InlineData("https://blockfrost.test/api/v0", "/api/v0/")]
    [InlineData("https://blockfrost.test/api/v0/", "/api/v0/")]
    [InlineData("https://blockfrost.test/api/v0//", "/api/v0/")]
    [InlineData("https://blockfrost.test", "/")]
    public async Task ABaseAddressReachesTheSamePathsWithOrWithoutItsLastSlash(string url, string prefix)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json("failure", HttpStatusCode.Forbidden));
        using Blockfrost provider = new("CANARY-test-project", NetworkType.Preview, url, stub);
        _ = await Assert.ThrowsAsync<ProviderStatusException>(() => provider.GetParametersAsync(timeout.Token));
        _ = await Assert.ThrowsAsync<ProviderStatusException>(() => provider.GetUtxosAsync(BlockfrostTests.Address, timeout.Token));
        _ = await Assert.ThrowsAsync<ProviderStatusException>(() => provider.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token));
        _ = await Assert.ThrowsAsync<ProviderStatusException>(() => provider.EvaluateTransactionAsync(BlockfrostTests.Transaction, timeout.Token));
        Assert.Equal(
            [
                $"GET {prefix}epochs/latest/parameters",
                $"GET {prefix}addresses/{BlockfrostTests.Address}/utxos",
                $"POST {prefix}tx/submit",
                $"POST {prefix}utils/txs/evaluate"
            ],
            stub.Requests.Select(request => $"{request.Method} {request.Uri.Split('?', 2)[0]}"));
    }
}
