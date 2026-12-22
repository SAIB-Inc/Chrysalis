using System.Text.Json;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Tx.Providers.UtxoRpcTests;
using Xunit;

namespace Chrysalis.Network.Tests;

// The node's own answer to the era-7 parameters query (Golden/Dijkstra/parameters.node-answer.cbor, recorded in that folder's README.md),
// read through the helpers and compared with Golden/Dijkstra/parameters.json over all 54 keys. The replies of the last two tests are SYNTHETIC.
public sealed class DijkstraParameterQueryTests
{
    [Fact]
    public async Task FreshParametersReadTheDijkstraNodeAnswer()
    {
        byte[] reply = NodeAnswer();
        using ProtocolReplay replay = N1QueryResultTests.Conversation("parameters", 7, reply);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        AssertNodeAnswer(reply, await B1CarbonGuardTests.InvokeHelper(query, "parameters", deadline.Token));
        Assert.False(query.IsAcquired);
        // Acquire, the era query, the era-7 parameters query inside its envelope (N1QueryResultTests.BlockQueryNamesTheGivenEra), release.
        byte[] parametersQuery = [0x82, 0x03, 0x82, 0x00, .. Convert.FromHexString("820082078103")];
        List<byte[]> sent = replay.ReadSentPayloads();
        Assert.Equal(4, sent.Count);
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-002.cbor"), sent[0]);
        Assert.Equal(PreprodFixtureTests.Wire("c4-out-p7-003.cbor"), sent[1]);
        Assert.Equal(parametersQuery, sent[2]);
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-004.cbor"), sent[^1]);
    }

    [Theory]
    [InlineData("tip")]
    [InlineData("address")]
    [InlineData("input")]
    public async Task OneSnapshotOpensParametersOnlyInDijkstra(string helper)
    {
        byte[] reply = NodeAnswer();
        using ProtocolReplay replay = N1QueryResultTests.Conversation("parameters", 7, reply);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await using (LedgerSnapshot snapshot = await query.AcquireSnapshotAsync(null, deadline.Token))
        {
            AssertNodeAnswer(reply, await SnapshotHelper(snapshot, "parameters", deadline.Token));
            InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => SnapshotHelper(snapshot, helper, deadline.Token));
            Assert.Equal("The node's ledger is in era 7, which these helpers cannot query.", failure.Message);
            // The snapshot is still held after the refusal.
            Assert.True(query.IsAcquired);
        }

        Assert.False(query.IsAcquired);
        // Acquire, the era query, the parameters query, and the one release that the dispose sends.
        List<byte[]> sent = replay.ReadSentPayloads();
        Assert.Equal(4, sent.Count);
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-004.cbor"), sent[^1]);
    }

    // SYNTHETIC: the node's answer with one more item, a list of 55 inside the one-item envelope.
    [Fact]
    public async Task ATooLongDijkstraAnswerIsAnInvalidOperation()
    {
        using ProtocolReplay replay = N1QueryResultTests.Conversation("parameters", 7, [0x82, 0x04, 0x81, 0x98, 0x37, .. NodeAnswer()[5..], 0x00]);
        InvalidOperationException failure = await FailedRead(replay);
        Assert.StartsWith("Failed to deserialize response: ", failure.Message, StringComparison.Ordinal);
        _ = Assert.IsAssignableFrom<CborDecodeException>(failure.InnerException);
    }

    // SYNTHETIC: [4, [[7, "Dijkstra"], [6, "Conway"]]], the query era first and the ledger era second.
    [Fact]
    public async Task ADijkstraEraMismatchNamesBothEras()
    {
        using ProtocolReplay replay = N1QueryResultTests.Conversation("parameters", 7, Convert.FromHexString("82048282076844696a6b73747261820666436f6e776179"));
        InvalidOperationException failure = await FailedRead(replay);
        Assert.Equal("Era mismatch: the query is for Dijkstra (7), but the node's ledger is in Conway (6).", failure.Message);
    }

    private static byte[] NodeAnswer() => PreprodFixtures.Read("Dijkstra", "parameters.node-answer.cbor");

    private static void AssertNodeAnswer(byte[] reply, CborRecord answer)
    {
        CurrentProtocolParamsResponse response = Assert.IsType<CurrentProtocolParamsResponse>(answer);
        byte[] payload = reply[2..];
        Assert.Equal(payload, response.Raw.ToArray());
        byte[] padded = [.. payload, 0x00];
        _ = CurrentProtocolParamsResponse.Read(padded, out int consumed);
        Assert.Equal(payload.Length, consumed);
        using JsonDocument expected = JsonDocument.Parse(PreprodFixtures.Read("Dijkstra", "parameters.json"));
        Assert.Equal(54, expected.RootElement.EnumerateObject().Count());
        LedgerParameters.Equal(expected.RootElement, response.ProtocolParams);
        Assert.True(response.ProtocolParams.PerasBootstrapRound is { Count: 1 });
        Assert.Equal(0UL, response.ProtocolParams.PerasBootstrapRound?.ToArray()[0]);
    }

    // The fresh parameters helper on a reply that it must refuse; the state is released.
    private static async Task<InvalidOperationException> FailedRead(ProtocolReplay replay)
    {
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => B1CarbonGuardTests.InvokeHelper(query, "parameters", deadline.Token));
        Assert.False(query.IsAcquired);
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-004.cbor"), replay.ReadSentPayloads()[^1]);
        return failure;
    }

    private static async Task<CborRecord> SnapshotHelper(LedgerSnapshot snapshot, string helper, CancellationToken token) => helper switch
    {
        "tip" => await snapshot.GetTipAsync(token),
        "parameters" => await snapshot.GetCurrentProtocolParamsAsync(token),
        "address" => await snapshot.GetUtxosByAddressAsync([PreprodFixtureTests.Wire("c1-out-p7-012.cbor").AsMemory(^57..)], token),
        "input" => await snapshot.GetUtxosByTxInAsync([], token),
        _ => throw new ArgumentOutOfRangeException(nameof(helper))
    };
}
