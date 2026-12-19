using System.Net;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Tx.Providers;
using Chrysalis.Codec;
using Xunit;

namespace Chrysalis.Tx.Test.Providers;

/// <summary>What the providers put on the wire for an id: its lower-case text, whatever the case of the text the caller held.</summary>
public class TypedIdProviderTests
{
    private static readonly string Upper = new('A', 64);
    private static readonly string Lower = new('a', 64);

    [Theory]
    [InlineData(0)] // Blockfrost, GetUtxoByOutRefAsync
    [InlineData(1)] // Koios, GetUtxoByOutRefAsync
    [InlineData(2)] // Kupmios, GetUtxoByOutRefAsync
    [InlineData(3)] // Blockfrost, GetTransactionMetadataAsync
    public async Task WireTextIsLowerCase(int operation)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        string? seenBody = null;
        using StubHttpHandler stub = new(async (request, ct) =>
        {
            seenBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return operation is 1 or 2 ? StubHttpHandler.Json("[]") : StubHttpHandler.Json(BlockfrostTests.Absent, HttpStatusCode.NotFound);
        });
        using Blockfrost blockfrost = new("CANARY-test-project", NetworkType.Preprod, url: "https://blockfrost.test/", handler: stub);
        using Koios koios = new(NetworkType.Preprod, url: "https://koios.test/", handler: stub);
        using Kupmios kupmios = KupmiosTests.Create(stub);
        Task call = operation switch
        {
            0 => blockfrost.GetUtxoByOutRefAsync(TxId.Parse(Upper), 0, timeout.Token),
            1 => koios.GetUtxoByOutRefAsync(TxId.Parse(Upper), 0, timeout.Token),
            2 => kupmios.GetUtxoByOutRefAsync(TxId.Parse(Upper), 0, timeout.Token),
            _ => blockfrost.GetTransactionMetadataAsync(TxId.Parse(Upper), timeout.Token)
        };
        await call;
        (string expected, string actual) = operation switch
        {
            0 => ($"/txs/{Lower}/utxos", Assert.Single(stub.Requests).Uri),
            1 => ($$"""{"_utxo_refs":["{{Lower}}#0"],"_extended":true}""", seenBody!),
            2 => ($"/matches/0@{Lower}?unspent&resolve_hashes", Assert.Single(stub.Requests).Uri),
            _ => ($"/txs/{Lower}/metadata/cbor", Assert.Single(stub.Requests).Uri)
        };
        Assert.Equal(expected, actual);
    }

    /// <summary>One output given twice, as ids parsed from texts of different case, is one request and one answer.</summary>
    [Fact]
    public async Task KupmiosAsksOnceForTheSameOutputGivenTwice()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json($"[{KupmiosTests.Match().Replace(BlockfrostTests.Hash, Lower, StringComparison.Ordinal)}]"));
        using Kupmios kupmios = KupmiosTests.Create(stub);
        _ = Assert.Single(await kupmios.GetUtxosByOutRefsAsync([TransactionInput.Create(TxId.Parse(Upper), 0), TransactionInput.Create(TxId.Parse(Lower), 0)], timeout.Token));
        _ = Assert.Single(stub.Requests);
    }

    /// <summary>Submit answers the id the service named, whatever its case. Koios, Ouroboros and UTxO RPC have their answers asserted in their own tests.</summary>
    [Theory]
    [InlineData(0)] // Blockfrost: the answer is a JSON string
    [InlineData(1)] // Kupmios: the answer is Ogmios's result
    public async Task SubmitAnswersTheIdTheServiceNamed(int provider)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using StubHttpHandler stub = new(_ => StubHttpHandler.Json(provider == 0 ? $"\"{Upper}\"" : $$"""{"jsonrpc":"2.0","result":{"transaction":{"id":"{{Upper}}" } } }"""));
        using Blockfrost blockfrost = new("CANARY-test-project", NetworkType.Preprod, url: "https://blockfrost.test/", handler: stub);
        using Kupmios kupmios = KupmiosTests.Create(stub);
        TxId answered = provider == 0
            ? await blockfrost.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token)
            : await kupmios.SubmitTransactionAsync(BlockfrostTests.Transaction, timeout.Token);
        Assert.Equal(TxId.Parse(Lower), answered);
    }
}
