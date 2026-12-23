using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.Handshake;
using Chrysalis.Network.Cbor.LocalStateQuery;
using Chrysalis.Network.Cbor.LocalTxMonitor;
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

public sealed class ReplyLimitTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(7);
    internal static readonly byte[] QueryAcquired = PreprodFixtureTests.Wire("c1-in-p7-002.cbor");
    internal static readonly byte[] MonitorAcquired = PreprodFixtureTests.Wire("c3-in-p9-002.cbor");
    internal static readonly SubmitTx Transaction = LocalTxSubmissionMessages.SubmitTx(
        new EraTx(6, new CborEncodedValue(Convert.FromHexString("84a300d901028001800200a0f5f6"))));

    /// <summary>A NodeClient over the bearer, started against the accept of NodeClientApiTests.NoArgumentStartStillBindsTheMagicOnlyOverload (version 32788, magic 2).</summary>
    internal static async Task<NodeClient> StartedNodeAsync(SendBearer bearer, ManualClock clock, CancellationToken startup)
    {
        NodeClient client = NodeClient.CreateFromBearer(bearer);
        try
        {
            client.Replies.Clock = clock;
            Task start = client.StartAsync(2, startup);
            await PeerWire.ReplyAsync(bearer, ProtocolType.Handshake, Convert.FromHexString("83011980148202f4"));
            await start.WaitAsync(PeerWire.Deadline, CancellationToken.None);
            return client;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    internal static async Task AcquireMonitorAsync(NodeClient client, SendBearer bearer)
    {
        Task acquire = client.LocalTxMonitor.AcquireAsync(CancellationToken.None);
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, MonitorAcquired);
        await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None);
    }

    internal static Task Request(NodeClient client, string call, CancellationToken token) => call switch
    {
        "monitor acquire" => client.LocalTxMonitor.AcquireAsync(token),
        "monitor next-tx" => client.LocalTxMonitor.NextTxAsync(token),
        "monitor has-tx" => client.LocalTxMonitor.HasTxAsync(new string('0', 64), token),
        "monitor sizes" => client.LocalTxMonitor.GetSizesAsync(token),
        "monitor measures" => client.LocalTxMonitor.GetMeasuresAsync(token),
        "submit" => client.LocalTxSubmit.SubmitTxAsync(Transaction, token),
        "query acquire" => client.LocalStateQuery.AcquireAsync(null, token),
        "query result" => client.LocalStateQuery.QueryAsync(RawQueries.GetCurrentEra, token),
        "query result with minimum" => client.LocalStateQuery.QueryAsync(RawQueries.GetCurrentEra, new N2CVersion(32784), token),
        "chain-sync intersect" => client.ChainSync.FindIntersectionAsync([], token),
        _ => throw new ArgumentOutOfRangeException(nameof(call))
    };

    [Theory]
    [InlineData("monitor acquire")]
    [InlineData("monitor next-tx")]
    [InlineData("monitor has-tx")]
    [InlineData("monitor sizes")]
    [InlineData("monitor measures")]
    [InlineData("submit")]
    [InlineData("query acquire")]
    [InlineData("query result")]
    [InlineData("query result with minimum")]
    [InlineData("chain-sync intersect")]
    public async Task ASilentNodeEndsTheConnectionWithAReplyTimeout(string call)
    {
        ArgumentNullException.ThrowIfNull(call);
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using NodeClient client = await StartedNodeAsync(bearer, clock, CancellationToken.None);
        client.ReplyTimeLimit = Limit;
        if (call.StartsWith("query result", StringComparison.Ordinal))
        {
            Task acquire = client.LocalStateQuery.AcquireAsync(null, CancellationToken.None);
            await PeerWire.ReplyAsync(bearer, ProtocolType.LocalStateQuery, QueryAcquired);
            await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None);
        }
        else if (call is "monitor next-tx" or "monitor has-tx" or "monitor sizes" or "monitor measures")
        {
            await AcquireMonitorAsync(client, bearer);
        }
        Task pending = RunRequestAsync();
        ProtocolType protocol = call.Split(' ')[0] switch
        {
            "monitor" => ProtocolType.LocalTxMonitor,
            "submit" => ProtocolType.LocalTxSubmission,
            "chain-sync" => ProtocolType.ClientChainSync,
            _ => ProtocolType.LocalStateQuery
        };
        ManualTimer timer = clock.Timers[^1];
        Assert.Equal(Limit, timer.Due);
        Assert.False(pending.IsCompleted);

        timer.Fire();

        ConnectionClosedException closed = await Assert.ThrowsAsync<ConnectionClosedException>(() => pending.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        ReplyTimeoutException timeout = Assert.IsType<ReplyTimeoutException>(closed.InnerException);
        Assert.Equal(protocol, timeout.Protocol);
        Assert.Equal(Limit, timeout.Limit);
        ConnectionClosedException later = await Assert.ThrowsAsync<ConnectionClosedException>(
            () => client.LocalTxSubmit.SubmitTxAsync(Transaction, CancellationToken.None));
        Assert.Same(timeout, later.InnerException);
        if (call == "chain-sync intersect")
        {
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChainSync.NextRequestAsync(CancellationToken.None));
        }
        await client.DisposeAsync();
        Assert.False(client.IsConnected);
        Assert.Same(timeout, client.ConnectionException);
        Assert.True(client.Completion.IsFaulted);
        Assert.Same(timeout, Assert.IsType<ConnectionClosedException>(client.Completion.Exception!.InnerExceptions[0]).InnerException);

        async Task RunRequestAsync() => await Request(client, call, CancellationToken.None);
    }

    [Fact]
    public async Task AReplyInTimeDisarmsTheLimit()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using NodeClient client = await StartedNodeAsync(bearer, clock, CancellationToken.None);

        Task<LocalTxMonitorMessage> acquire = client.LocalTxMonitor.AcquireAsync(CancellationToken.None);
        ManualTimer timer = clock.Timers[^1];
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, MonitorAcquired);
        _ = Assert.IsType<Acquired>(await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        Assert.True(timer.Disposed);

        timer.Fire();
        Task sizes = client.LocalTxMonitor.GetSizesAsync(CancellationToken.None);
        Assert.False(sizes.IsCompleted);
        await client.DisposeAsync();
        _ = await Record.ExceptionAsync(() => sizes);
    }

    [Fact]
    public async Task ACallCancelledByItsTokenDisarmsTheLimitAndKeepsTheConnection()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using NodeClient client = await StartedNodeAsync(bearer, clock, CancellationToken.None);
        await AcquireMonitorAsync(client, bearer);
        using CancellationTokenSource cancel = new();

        Task sizes = client.LocalTxMonitor.GetSizesAsync(cancel.Token);
        ManualTimer timer = clock.Timers[^1];
        Assert.False(sizes.IsCompleted);
        await cancel.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sizes.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        Assert.True(timer.Disposed);

        timer.Fire();
        Assert.True(client.IsConnected);
        Task<LocalTxSubmissionMessage> next = client.LocalTxSubmit.SubmitTxAsync(Transaction, CancellationToken.None);
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxSubmission, Convert.FromHexString("8101"));
        _ = Assert.IsType<AcceptTx>(await next.WaitAsync(PeerWire.Deadline, CancellationToken.None));
    }

    [Fact]
    public async Task AReplyJustInsideTheDefaultLimitIsNotCut()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using NodeClient client = await StartedNodeAsync(bearer, clock, CancellationToken.None);

        Task acquire = client.LocalStateQuery.AcquireAsync(null, CancellationToken.None);
        ManualTimer timer = clock.Timers[^1];
        Assert.Equal(TimeSpan.FromSeconds(180), timer.Due);
        Assert.False(acquire.IsCompleted);

        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalStateQuery, QueryAcquired);
        await acquire.WaitAsync(PeerWire.Deadline, CancellationToken.None);
        Assert.True(client.LocalStateQuery.IsAcquired);
        Assert.True(timer.Disposed);

        timer.Fire();
        Assert.True(client.IsConnected);
        Task next = client.LocalStateQuery.QueryAsync(RawQueries.GetCurrentEra, CancellationToken.None);
        Assert.False(next.IsCompleted);
        await client.DisposeAsync();
        _ = await Record.ExceptionAsync(() => next);
    }

    [Fact]
    public async Task AnInfiniteLimitStartsNoTimer()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using NodeClient client = await StartedNodeAsync(bearer, clock, CancellationToken.None);
        await AcquireMonitorAsync(client, bearer);
        int before = clock.Timers.Count;
        client.ReplyTimeLimit = Timeout.InfiniteTimeSpan;

        Task pending = client.LocalTxMonitor.NextTxAsync(CancellationToken.None);
        Assert.Equal(before, clock.Timers.Count);
        Assert.False(pending.IsCompleted);
        await client.DisposeAsync();
        _ = await Record.ExceptionAsync(() => pending);
    }

    [Fact]
    public async Task ReplyTimeLimitDefaultsTo180SecondsAndRejectsOtherNonPositiveValues()
    {
        using SendBearer bearer = new();
        await using NodeClient client = NodeClient.CreateFromBearer(bearer);
        TimeSpan longest = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
        Assert.Equal(TimeSpan.FromSeconds(180), client.ReplyTimeLimit);
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => client.ReplyTimeLimit = TimeSpan.Zero);
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => client.ReplyTimeLimit = TimeSpan.FromMilliseconds(-2));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => client.ReplyTimeLimit = longest + TimeSpan.FromMilliseconds(1));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => client.ReplyTimeLimit = TimeSpan.FromDays(50));
        client.ReplyTimeLimit = longest;
        Assert.Equal(longest, client.ReplyTimeLimit);
        client.ReplyTimeLimit = Timeout.InfiniteTimeSpan;
        Assert.Equal(Timeout.InfiniteTimeSpan, client.ReplyTimeLimit);
        client.ReplyTimeLimit = TimeSpan.FromSeconds(5);
        Assert.Equal(TimeSpan.FromSeconds(5), client.ReplyTimeLimit);
    }

    [Fact]
    public async Task AnAcquireWhileASnapshotIsHeldHasNoLimit()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using NodeClient client = await StartedNodeAsync(bearer, clock, CancellationToken.None);

        int beforeFirst = clock.Timers.Count;
        Task<LocalTxMonitorMessage> first = client.LocalTxMonitor.AcquireAsync(CancellationToken.None);
        Assert.Equal(beforeFirst + 1, clock.Timers.Count);
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, MonitorAcquired);
        _ = Assert.IsType<Acquired>(await first.WaitAsync(PeerWire.Deadline, CancellationToken.None));

        int beforeSecond = clock.Timers.Count;
        Task<LocalTxMonitorMessage> second = client.LocalTxMonitor.AcquireAsync(CancellationToken.None);
        Assert.Equal(beforeSecond, clock.Timers.Count);
        Assert.False(second.IsCompleted);
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, MonitorAcquired);
        _ = Assert.IsType<Acquired>(await second.WaitAsync(PeerWire.Deadline, CancellationToken.None));

        await client.LocalTxMonitor.ReleaseAsync(CancellationToken.None);

        int beforeThird = clock.Timers.Count;
        Task<LocalTxMonitorMessage> third = client.LocalTxMonitor.AcquireAsync(CancellationToken.None);
        Assert.Equal(beforeThird + 1, clock.Timers.Count);
        await PeerWire.ReplyAsync(bearer, ProtocolType.LocalTxMonitor, MonitorAcquired);
        _ = Assert.IsType<Acquired>(await third.WaitAsync(PeerWire.Deadline, CancellationToken.None));
    }

    [Fact]
    public async Task AReplyLimitThatPassesAfterAReadRelievedTheDemuxersOverrunStopEndsAsATimeout()
    {
        using SendBearer bearer = new();
        Connection connection = new(bearer);
        using Demuxer demuxer = new(bearer, connection);
        AgentChannel keepAlive = new(ProtocolType.KeepAlive, bearer.Writer, demuxer.Subscribe(ProtocolType.KeepAlive), connection, ProtocolMode.Initiator);
        ProtocolQueue headers = (ProtocolQueue)demuxer.Subscribe(ProtocolType.NodeChainSync);
        ManualClock clock = new();
        ReplyLimit limit = new(keepAlive) { Clock = clock };
        using ReplyLimit.Wait wait = limit.Start(ProtocolType.KeepAlive, ReplyLimit.KeepAlive);
        Task run = demuxer.RunAsync(CancellationToken.None);
        // One message is queued, then a byte string arrives in pieces; the last piece fits alone but not beside the queued message.
        byte[] piece = new byte[ProtocolConstants.MaxSegmentPayloadLength];
        piece[0] = 0x5A;
        piece[2] = 0x20;
        await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, Convert.FromHexString("8101"));
        for (int sent = 0; sent < 7; sent++)
        {
            await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, piece);
            piece[0] = 0;
            piece[2] = 0;
        }
        await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, new byte[headers.Budget - (7 * ProtocolConstants.MaxSegmentPayloadLength) - 33]);
        await Receive.SharedReaderTests.UntilAsync(() => demuxer.Stopped);

        _ = await headers.ReadAsync(CancellationToken.None);
        Assert.False(demuxer.Stopped);
        clock.Timers.Single().Fire();

        ReplyTimeoutException timeout = await Assert.ThrowsAsync<ReplyTimeoutException>(() => run.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        Assert.Equal(ProtocolType.KeepAlive, timeout.Protocol);
        Assert.Equal(ReplyLimit.KeepAlive, timeout.Limit);
    }
}
