using System.IO.Pipelines;
using System.Net.Sockets;
using Chrysalis.Codec.Serialization;
using Chrysalis.Network.Cbor.KeepAlive;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.Multiplexer;
using Xunit;
using ProtocolType = Chrysalis.Network.Core.ProtocolType;

namespace Chrysalis.Network.Tests;

public sealed class ConnectionLifecycleTests
{
    /// <summary>
    /// A PeerClient over the bearer, started against an accept, by default that of WireVersionEqualityTests.cs:30 (version 14, magic 42), with its
    /// first keep-alive answered and the wire cleared: the loop waits for its next tick, clock.Timers[1].
    /// </summary>
    internal static async Task<PeerClient> StartedPeerAsync(SendBearer bearer, ManualClock clock, CancellationToken startup, string accept = "83010e84182af500f4")
    {
        PeerClient client = PeerClient.CreateFromBearer(bearer);
        try
        {
            client.Replies.Clock = clock;
            Task start = client.StartAsync(42, TimeSpan.FromHours(1), startup);
            await PeerWire.ReplyAsync(bearer, ProtocolType.Handshake, Convert.FromHexString(accept));
            await start.WaitAsync(PeerWire.Deadline, CancellationToken.None);
            MessageKeepAlive first = Assert.IsType<MessageKeepAlive>(CborSerializer.Deserialize<KeepAliveMessage>(SegmentSplitTests.Frames(bearer.Output.Bytes)[^1].Payload));
            await PeerWire.ReplyAsync(bearer, ProtocolType.KeepAlive, CborSerializer.Serialize(KeepAliveMessages.KeepAliveResponse(first.Cookie)));
            Assert.True(SpinWait.SpinUntil(() => client.KeepAlive.HasAgency, PeerWire.Deadline));
            bearer.Output.Clear();
            return client;
        }
        catch
        {
            await client.DisposeAsync();
            throw;
        }
    }

    /// <summary>Holds the write lock with a parked flush and checks that DisposeAsync returns only once the bearer is disposed.</summary>
    private static async Task DisposeWaitsForTheBearerAsync(SendBearer bearer, IAsyncDisposable client, ChainSync sync)
    {
        // Not DirectSendShutdownTests.ParkFlush: the end of the connection must not release this flush.
        TaskCompletionSource<FlushResult> stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bearer.Output.AsyncFlush = () => new ValueTask<FlushResult>(stalled.Task);
        Task parked = sync.DoneAsync(CancellationToken.None);
        Task stop;
        try
        {
            Assert.False(parked.IsCompleted);     // in its flush, holding the write lock; on an ended connection it has already failed
            stop = client.DisposeAsync().AsTask();
            Assert.False(stop.IsCompleted);       // the bearer cannot be disposed while the write lock is held
            Assert.False(bearer.IsDisposed);
        }
        finally
        {
            _ = stalled.TrySetResult(default);    // a failed assertion must not leave the lock held: the teardown would wait for ever
        }
        await stop.WaitAsync(PeerWire.Deadline, CancellationToken.None);
        Assert.True(bearer.IsDisposed);
        _ = await Assert.ThrowsAsync<ConnectionClosedException>(() => parked);
    }

    private static async Task AssertHandshakeTimeoutAsync(
        SendBearer bearer,
        ManualClock clock,
        IAsyncDisposable client,
        Task start,
        Task completion,
        Func<bool> isHealthy,
        Func<Exception?> getException)
    {
        try
        {
            ManualTimer timer = Assert.Single(clock.Timers);
            Assert.Equal(TimeSpan.FromSeconds(10), timer.Due);
            timer.Fire();
            ConnectionClosedException closed = await Assert.ThrowsAsync<ConnectionClosedException>(() => start.WaitAsync(PeerWire.Deadline, CancellationToken.None));
            ReplyTimeoutException timeout = Assert.IsType<ReplyTimeoutException>(closed.InnerException);
            Assert.Equal(ProtocolType.Handshake, timeout.Protocol);
            Assert.Equal(TimeSpan.FromSeconds(10), timeout.Limit);
            await client.DisposeAsync();
            Assert.True(bearer.IsDisposed);
            Assert.False(isHealthy());
            Assert.Same(timeout, getException());
            Assert.True(completion.IsFaulted);
            Assert.Same(timeout, Assert.IsType<ConnectionClosedException>(completion.Exception!.InnerExceptions[0]).InnerException);
        }
        finally
        {
            await client.DisposeAsync();
            _ = await Record.ExceptionAsync(() => start);
        }
    }

    [Theory]
    [InlineData("node")]
    [InlineData("peer")]
    public async Task ASilentPeerFailsTheHandshakeAfterTenSeconds(string kind)
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        if (kind == "node")
        {
            await using NodeClient client = NodeClient.CreateFromBearer(bearer);
            client.Replies.Clock = clock;
            client.ReplyTimeLimit = Timeout.InfiniteTimeSpan;
            await AssertHandshakeTimeoutAsync(bearer, clock, client, client.StartAsync(2, CancellationToken.None), client.Completion, () => client.IsConnected, () => client.ConnectionException);
        }
        else
        {
            await using PeerClient client = PeerClient.CreateFromBearer(bearer);
            client.Replies.Clock = clock;
            await AssertHandshakeTimeoutAsync(bearer, clock, client, client.StartAsync(42, TimeSpan.FromHours(1), CancellationToken.None), client.Completion, () => client.IsConnected, () => client.ConnectionException);
        }
    }

    private static async Task AssertStartCancelledAsync(
        SendBearer bearer,
        IAsyncDisposable client,
        Task start,
        CancellationTokenSource cancel,
        Func<bool> isHealthy)
    {
        try
        {
            Assert.False(start.IsCompleted);
            await cancel.CancelAsync();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start.WaitAsync(PeerWire.Deadline, CancellationToken.None));
            await client.DisposeAsync();
            Assert.True(bearer.IsDisposed);
            Assert.False(isHealthy());
        }
        finally
        {
            await client.DisposeAsync();
            _ = await Record.ExceptionAsync(() => start);
        }
    }

    [Theory]
    [InlineData("node")]
    [InlineData("peer")]
    public async Task StartIsCancelledByItsToken(string kind)
    {
        using SendBearer bearer = new();
        using CancellationTokenSource cancel = new();
        using SendBearer secondBearer = new();
        CancellationToken cancelled = new(canceled: true);
        if (kind == "node")
        {
            await using NodeClient client = NodeClient.CreateFromBearer(bearer);
            client.Replies.Clock = new ManualClock();
            await AssertStartCancelledAsync(bearer, client, client.StartAsync(2, cancel.Token), cancel, () => client.IsConnected);

            await using NodeClient second = NodeClient.CreateFromBearer(secondBearer);
            second.Replies.Clock = new ManualClock();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.StartAsync(2, cancelled));
            Assert.Empty(secondBearer.Output.Bytes);
            Task start = second.StartAsync(2, CancellationToken.None);
            await PeerWire.ReplyAsync(secondBearer, ProtocolType.Handshake, Convert.FromHexString("83011980148202f4"));
            await start.WaitAsync(PeerWire.Deadline, CancellationToken.None);
            Assert.True(second.IsConnected);
            Assert.NotNull(second.NegotiatedVersion);
        }
        else
        {
            await using PeerClient client = PeerClient.CreateFromBearer(bearer);
            client.Replies.Clock = new ManualClock();
            await AssertStartCancelledAsync(bearer, client, client.StartAsync(42, TimeSpan.FromHours(1), cancel.Token), cancel, () => client.IsConnected);

            await using PeerClient second = PeerClient.CreateFromBearer(secondBearer);
            second.Replies.Clock = new ManualClock();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.StartAsync(42, TimeSpan.FromHours(1), cancelled));
            Assert.Empty(secondBearer.Output.Bytes);
            Task start = second.StartAsync(42, TimeSpan.FromHours(1), CancellationToken.None);
            await PeerWire.ReplyAsync(secondBearer, ProtocolType.Handshake, Convert.FromHexString("83010e84182af500f4"));
            await start.WaitAsync(PeerWire.Deadline, CancellationToken.None);
            Assert.True(second.IsConnected);
            Assert.NotNull(second.NegotiatedVersion);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NodeDisposeAsyncReturnsOnceTheBearerIsDisposed(bool started)
    {
        using SendBearer bearer = new();
        using CancellationTokenSource startup = new();
        await using NodeClient client = started
            ? await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), startup.Token)
            : NodeClient.CreateFromBearer(bearer);
        if (started)
        {
            await startup.CancelAsync();          // cancelling the start token after the start changes nothing
            Assert.True(client.IsConnected);
        }

        await DisposeWaitsForTheBearerAsync(bearer, client, client.ChainSync);

        Assert.False(client.IsConnected);
        await client.DisposeAsync();
        Assert.Null(Record.Exception(client.Dispose));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PeerDisposeAsyncReturnsOnceTheBearerIsDisposed(bool started)
    {
        using SendBearer bearer = new();
        using CancellationTokenSource startup = new();
        await using PeerClient client = started
            ? await StartedPeerAsync(bearer, new ManualClock(), startup.Token)
            : PeerClient.CreateFromBearer(bearer);
        if (started)
        {
            await startup.CancelAsync();
            Assert.Equal(14, client.NegotiatedVersion?.Value);
            Assert.True(client.IsConnected);
            Assert.True(client.IsKeepAliveRunning);
        }
        else
        {
            Assert.Null(client.NegotiatedVersion);
        }

        await DisposeWaitsForTheBearerAsync(bearer, client, client.ChainSync);

        Assert.False(client.IsConnected);
        Assert.False(client.IsKeepAliveRunning);
        await client.DisposeAsync();
        Assert.Null(Record.Exception(client.Dispose));
    }

    [Fact]
    public async Task ASecondPeerStartThrowsAndLeavesTheConnection()
    {
        using SendBearer bearer = new();
        await using PeerClient client = await StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        int sent = bearer.Output.Bytes.Length;

        Task second = client.StartAsync(42, TimeSpan.FromHours(1), CancellationToken.None);

        Assert.True(second.IsFaulted);                      // refused before anything is sent or awaited
        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        Assert.Equal(sent, bearer.Output.Bytes.Length);     // no second proposal
        Assert.True(client.IsConnected);
        Assert.True(client.IsKeepAliveRunning);
        Task tip = client.ChainSync.NextRequestAsync(CancellationToken.None);
        Assert.False(tip.IsCompleted);                      // the connection is open: on an ended one this call has already failed
        await client.DisposeAsync();
        _ = await Record.ExceptionAsync(() => tip);
    }

    [Fact]
    public async Task ASilentPeerEndsTheConnectionWhenAKeepAliveGoesUnanswered()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using PeerClient client = await StartedPeerAsync(bearer, clock, CancellationToken.None);
        ManualTimer tick = clock.Timers[1];                 // the keep-alive loop's periodic timer
        Assert.Equal(TimeSpan.FromHours(1), tick.Due);
        Task tip = client.ChainSync.NextRequestAsync(CancellationToken.None);   // a caller waiting at the tip
        TaskCompletionSource sent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bearer.Output.Flush = () =>
        {
            _ = sent.TrySetResult();
            return default;
        };

        tick.Fire();
        await sent.Task.WaitAsync(PeerWire.Deadline, CancellationToken.None);    // the keep-alive request went out; its limit was started on the line before
        ManualTimer timer = clock.Timers[^1];
        Assert.Equal(TimeSpan.FromSeconds(60), timer.Due);
        timer.Fire();

        ConnectionClosedException closed = await Assert.ThrowsAsync<ConnectionClosedException>(() => tip.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        ReplyTimeoutException timeout = Assert.IsType<ReplyTimeoutException>(closed.InnerException);
        Assert.Equal(ProtocolType.KeepAlive, timeout.Protocol);
        Assert.Equal(TimeSpan.FromSeconds(60), timeout.Limit);
        await client.DisposeAsync();
        Assert.False(client.IsKeepAliveRunning);
        Assert.Same(timeout, client.KeepAliveException);
        Assert.Same(timeout, client.ConnectionException);
        Assert.True(client.Completion.IsFaulted);
        Assert.Same(timeout, Assert.IsType<ConnectionClosedException>(client.Completion.Exception!.InnerExceptions[0]).InnerException);
    }

    [Fact]
    public async Task AnIdlePeerGetsAKeepAliveRightAfterTheHandshake()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using PeerClient client = PeerClient.CreateFromBearer(bearer);
        client.Replies.Clock = clock;

        Task start = client.StartAsync(42, TimeSpan.FromHours(1), CancellationToken.None);
        await PeerWire.ReplyAsync(bearer, ProtocolType.Handshake, Convert.FromHexString("83010e84182af500f4"));
        await start.WaitAsync(PeerWire.Deadline, CancellationToken.None);

        // No tick has fired: a node closes a connection that has started no protocol 5 seconds after the handshake.
        (MuxSegmentHeader header, byte[] payload) = SegmentSplitTests.Frames(bearer.Output.Bytes)[^1];
        Assert.Equal(ProtocolType.KeepAlive, header.ProtocolId);
        _ = Assert.IsType<MessageKeepAlive>(CborSerializer.Deserialize<KeepAliveMessage>(payload));
        Assert.Equal(TimeSpan.FromSeconds(60), clock.Timers[^1].Due);  // its reply limit runs
    }

    [Fact]
    public async Task ADoneOnTheKeepAliveHandlerEndsTheLoopQuietly()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        await using PeerClient client = await StartedPeerAsync(bearer, clock, CancellationToken.None);
        await client.KeepAlive.SendDoneAsync(CancellationToken.None);

        clock.Timers[1].Fire();                             // the loop's next tick finds the protocol done
        Assert.True(SpinWait.SpinUntil(() => !client.IsKeepAliveRunning, PeerWire.Deadline));
        Assert.Null(client.KeepAliveException);
        Assert.True(client.IsConnected);                    // the other protocols go on
    }

    [Fact]
    public async Task ADisposeRightAfterTheHandshakeStopsTheKeepAlive()
    {
        using SendBearer bearer = new();
        ManualClock clock = new();
        using PeerClient client = PeerClient.CreateFromBearer(bearer);
        client.Replies.Clock = clock;

        Task start = client.StartAsync(42, TimeSpan.FromHours(1), CancellationToken.None);
        int proposalBytes = bearer.Output.Bytes.Length;
        ManualTimer handshakeTimer = Assert.Single(clock.Timers);
        handshakeTimer.OnDispose = client.Dispose;

        await PeerWire.ReplyAsync(bearer, ProtocolType.Handshake, Convert.FromHexString("83010e84182af500f4"));
        await start.WaitAsync(PeerWire.Deadline, CancellationToken.None);

        await client.DisposeAsync().AsTask().WaitAsync(PeerWire.Deadline, CancellationToken.None);
        Assert.False(client.IsKeepAliveRunning);
        Assert.Equal(proposalBytes, bearer.Output.Bytes.Length);
    }

    [Theory]
    [InlineData("node", false)]
    [InlineData("node", true)]
    [InlineData("peer", false)]
    [InlineData("peer", true)]
    public async Task AConnectToAClosedPortFailsOrIsCancelled(string kind, bool cancelled)
    {
        int port = PeerWire.ClosedPort();
        CancellationToken token = cancelled ? new CancellationToken(canceled: true) : CancellationToken.None;
        async Task ConnectAsync()
        {
            if (kind == "node")
            {
                await using NodeClient client = await NodeClient.OpenAsync("127.0.0.1", port, token);
            }
            else
            {
                await using PeerClient client = await PeerClient.OpenAsync("127.0.0.1", port, token);
            }
        }

        if (cancelled)
        {
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(ConnectAsync);
        }
        else
        {
            _ = await Assert.ThrowsAnyAsync<SocketException>(ConnectAsync);
        }
    }
}
