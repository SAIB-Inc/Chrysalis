using Chrysalis.Codec.Types;
using Chrysalis.Codec.Serialization;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.MiniProtocols.Extensions;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

// Provenance (Apache-2.0): MsgReAcquire [9] and [6, point] from ouroboros-network 34831d62d6, local-state-query.cddl:32-34
// and LocalStateQuery/Codec.hs:121-128;
// the point is the one the devnet node read (Fixtures/LocalStateQuery/manifest.json:33). The rest is G1 (Fixtures/Preprod/wire, protocol 7).
public sealed class QuerySnapshotTests
{
    private static readonly byte[] Acquired = PreprodFixtureTests.Wire("c1-in-p7-002.cbor");

    [Theory]
    [InlineData(false, "8109")]
    [InlineData(true, "82068218ae58200000000000000000000000000000000000000000000000000000000000000000")]
    public async Task ASecondAcquireSendsReAcquire(bool atPoint, string expected)
    {
        using ProtocolReplay replay = new(ProtocolType.LocalStateQuery, Acquired, Acquired);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await query.AcquireAsync(null, deadline.Token);
        Assert.Equal(PreprodFixtureTests.Wire("c1-out-p7-002.cbor"), replay.ReadSentPayload());
        await query.AcquireAsync(atPoint ? Point.Specific(174UL, new BlockHash(new byte[32])) : null, deadline.Token);
        Assert.Equal(expected, Convert.ToHexStringLower(replay.ReadSentPayload()));
        Assert.True(query.IsAcquired);
    }

    // SYNTHETIC reply (not taken from an independent source): MsgFailure with the unknown reason 2, as AcqFailReasonTests' malformed rows.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AReAcquireWithoutAnAcquiredReplyLeavesNothingAcquired(bool cancelled)
    {
        using ProtocolReplay replay = cancelled
            ? new(ProtocolType.LocalStateQuery, Acquired)
            : new(ProtocolType.LocalStateQuery, Acquired, Convert.FromHexString("820202"));
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await query.AcquireAsync(null, deadline.Token);
        Task second = query.AcquireAsync(null, deadline.Token);
        if (cancelled)
        {
            await deadline.CancelAsync();
        }
        Exception error = await Assert.ThrowsAnyAsync<Exception>(() => second);
        Assert.Equal(cancelled, error is OperationCanceledException);
        Assert.Equal(!cancelled, error is CborDecodeException);
        Assert.False(query.IsAcquired);
    }

    [Fact]
    public async Task OneSnapshotAnswersSeveralQueriesWithOneAcquireOneEraQueryAndOneRelease()
    {
        byte[] tip = PreprodFixtureTests.Wire("c1-in-p7-003.cbor");
        byte[] parameters = PreprodFixtureTests.Wire("c1-in-p7-007.cbor");
        byte[] utxos = PreprodFixtureTests.Wire("c1-in-p7-009.cbor");
        using ProtocolReplay replay = QueryResultTests.Conversation("tip", 6, tip, parameters, utxos, Acquired);
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        await using (LedgerSnapshot snapshot = await query.AcquireSnapshotAsync(null, deadline.Token))
        {
            Assert.Equal(tip[2..], (await snapshot.GetTipAsync(deadline.Token)).Raw.ToArray());
            Assert.Equal(parameters[2..], (await snapshot.GetCurrentProtocolParamsAsync(deadline.Token)).Raw.ToArray());
            Assert.Equal(utxos[2..], (await snapshot.GetUtxosByAddressAsync([PreprodFixtureTests.Wire("c1-out-p7-012.cbor").AsMemory(^57..)], deadline.Token)).Raw.ToArray());
            Assert.True(query.IsAcquired);
        }
        Assert.False(query.IsAcquired);
        // The handler outlives the snapshot's dispose: it acquires again, with a plain acquire, as it holds no state.
        await query.AcquireAsync(null, deadline.Token);
        // Acquire, the era query once, G1's three Conway queries, release, acquire.
        string[] expected = ["c1-out-p7-002", "c4-out-p7-003", "c1-out-p7-003", "c1-out-p7-009", "c1-out-p7-012", "c1-out-p7-004", "c1-out-p7-002"];
        Assert.Equal(
            expected.Select(name => Convert.ToHexStringLower(PreprodFixtureTests.Wire($"{name}.cbor"))),
            replay.ReadSentPayloads().Select(Convert.ToHexStringLower));
    }

    [Theory]
    [InlineData("dispose", "8105")]
    [InlineData("release", "8105")]
    [InlineData("acquire", "8109")]
    [InlineData("helper", "8109 8203820082028101 8105")]
    public async Task AReleasedOrReplacedSnapshotIsRefusedAndSendsNothing(string ended, string sentByThat)
    {
        using ProtocolReplay replay = new(ProtocolType.LocalStateQuery, Acquired, Acquired, PreprodFixtureTests.Wire("c1-in-p7-005.cbor"));
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(10));
        LedgerSnapshot stale = await query.AcquireSnapshotAsync(null, deadline.Token);
        _ = replay.ReadSentPayload();
        switch (ended)
        {
            case "dispose": await stale.DisposeAsync(); break;
            case "release": await query.ReleaseAsync(deadline.Token); break;
            case "acquire": await query.AcquireAsync(null, deadline.Token); break;
            default: _ = await query.GetCurrentEraAsync(deadline.Token); break;
        }
        Assert.Equal(sentByThat, string.Join(' ', replay.ReadSentPayloads().Select(Convert.ToHexStringLower)));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetTipAsync(deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetCurrentEraAsync(deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetSystemStartAsync(deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetEraHistoryAsync(deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetStakeAccountsAsync([], deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetVoteDelegationsAsync([], deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetDRepStatesAsync([], deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetProposalsAsync([], deadline.Token));
        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => stale.GetStakeDistributionAsync(deadline.Token));
        await stale.DisposeAsync();
        Assert.Equal(ended == "acquire", query.IsAcquired);
        replay.AssertNothingSent("A released or replaced snapshot wrote an outgoing frame.");
    }

    [Fact]
    public async Task DisposingOnAClosedConnectionDoesNotThrow()
    {
        using SendBearer bearer = new();
        await using NodeClient client = await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalStateQuery, Acquired);
        LedgerSnapshot snapshot = await client.LocalStateQuery.AcquireSnapshotAsync(null, CancellationToken.None).WaitAsync(PeerWire.Deadline, CancellationToken.None);
        int flushes = 0;
        bearer.Output.Flush = () => ++flushes == 1 ? throw new IOException("release flush fault") : default;
        await snapshot.DisposeAsync().AsTask().WaitAsync(PeerWire.Deadline, CancellationToken.None);
    }
}
