using System.Net;
using System.Net.Sockets;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Network.Cbor.Handshake;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

/// <summary>ConnectAsync opens a connection and starts it in one call, exercised against an offline local peer.</summary>
public sealed class ConnectTests
{
    /// <summary>A named network offers its own magic and the client comes back started.</summary>
    [Fact]
    public async Task ConnectAsync_NetworkType_OffersMagicAndStarts()
    {
        TaskCompletionSource<int> port = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        TaskCompletionSource<byte[]> proposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // SYNTHETIC from pinned OND CDDL: accept V20/magic 1.
        Task peer = NodeClientApiTests.ReplyAsync(port, Convert.FromHexString("83011980148201f4"), proposed, release.Task, deadline.Token);
        try
        {
            using NodeClient client = await NodeClient.ConnectAsync("127.0.0.1", await port.Task.WaitAsync(deadline.Token), NetworkType.Preprod, deadline.Token);
            Assert.Equal(1UL, client.NetworkMagic);
            Assert.Equal(32788, Assert.IsType<N2CVersion>(client.NegotiatedVersion).Value);
            ProposeVersions proposal = CborSerializer.Deserialize<ProposeVersions>(await proposed.Task.WaitAsync(deadline.Token));
            N2CVersionTable table = Assert.IsType<N2CVersionTable>(proposal.VersionTable);
            Assert.All(table.Value.Values, data => Assert.Equal(1UL, data.NetworkMagic));
        }
        finally
        {
            _ = release.TrySetResult();
            await peer;
        }
    }

    /// <summary>An explicit table is the whole offer, and its magic is the client's.</summary>
    [Fact]
    public async Task ConnectAsync_VersionTable_SendsExactlyItsTable()
    {
        TaskCompletionSource<int> port = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        TaskCompletionSource<byte[]> proposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task peer = NodeClientApiTests.ReplyAsync(port, Convert.FromHexString("830119801482182af4"), proposed, release.Task, deadline.Token);
        try
        {
            N2CVersionTable offer = new(new Dictionary<N2CVersion, N2CVersionData> { [new N2CVersion(32788)] = new(42, false) });
            using NodeClient client = await NodeClient.ConnectAsync("127.0.0.1", await port.Task.WaitAsync(deadline.Token), offer, deadline.Token);
            Assert.Equal(42UL, client.NetworkMagic);
            Assert.Equal(32788, Assert.IsType<N2CVersion>(client.NegotiatedVersion).Value);
            ProposeVersions proposal = CborSerializer.Deserialize<ProposeVersions>(await proposed.Task.WaitAsync(deadline.Token));
            KeyValuePair<N2CVersion, N2CVersionData> entry = Assert.Single(Assert.IsType<N2CVersionTable>(proposal.VersionTable).Value);
            Assert.Equal(32788, entry.Key.Value);
            Assert.Equal(42UL, entry.Value.NetworkMagic);
        }
        finally
        {
            _ = release.TrySetResult();
            await peer;
        }
    }

    /// <summary>A named network offers its own magic to a peer and the client comes back started.</summary>
    /// <param name="accept">The peer's accept.</param>
    /// <param name="version">The version it accepts.</param>
    [Theory]
    [InlineData("83010e8401f500f4", 14)]
    [InlineData("83010f8401f500f4", 15)]
    [InlineData("8301108401f500f4", 16)]
    public async Task ConnectAsync_PeerNetworkType_OffersMagicAndStarts(string accept, int version)
    {
        TaskCompletionSource<int> port = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        TaskCompletionSource<byte[]> proposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // SYNTHETIC from pinned OND CDDL: accept V14, V15 or V16/magic 1.
        Task peer = NodeClientApiTests.ReplyAsync(port, Convert.FromHexString(accept), proposed, release.Task, deadline.Token);
        try
        {
            await using PeerClient client = await PeerClient.ConnectAsync("127.0.0.1", await port.Task.WaitAsync(deadline.Token), NetworkType.Preprod, cancellationToken: deadline.Token);
            Assert.Equal(1UL, client.NetworkMagic);
            Assert.Equal(version, Assert.IsType<N2NVersion>(client.NegotiatedVersion).Value);
            ProposeVersions proposal = CborSerializer.Deserialize<ProposeVersions>(await proposed.Task.WaitAsync(deadline.Token));
            N2NVersionTable table = Assert.IsType<N2NVersionTable>(proposal.VersionTable);
            Assert.All(table.Value.Values, data => Assert.Equal(1UL, data.NetworkMagic));
        }
        finally
        {
            _ = release.TrySetResult();
            await peer;
        }
    }

    /// <summary>A network without a magic is refused before a connection is opened.</summary>
    /// <param name="kind">The client to connect: node or peer.</param>
    [Theory]
    [InlineData("node")]
    [InlineData("peer")]
    public async Task ConnectAsync_NetworkWithoutMagic_ThrowsBeforeConnecting(string kind)
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        async Task ConnectAsync()
        {
            if (kind == "node")
            {
                await using NodeClient client = await NodeClient.ConnectAsync("127.0.0.1", port, NetworkType.Testnet, deadline.Token);
            }
            else
            {
                await using PeerClient client = await PeerClient.ConnectAsync("127.0.0.1", port, NetworkType.Testnet, cancellationToken: deadline.Token);
            }
        }

        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(ConnectAsync);
        await AssertNothingConnectedAsync(listener);
    }

    /// <summary>A keep-alive interval a timer refuses is rejected before a connection is opened, not left to fail unseen in the keep-alive loop.</summary>
    /// <param name="ticks">The interval in ticks: zero, negative, just under a millisecond, and just over the longest a timer accepts.</param>
    [Theory]
    [InlineData(0L)]
    [InlineData(-10_000L)]
    [InlineData(9_999L)]
    [InlineData(42_949_672_950_000L)]
    public async Task ConnectAsync_KeepAliveIntervalATimerRefuses_ThrowsBeforeConnecting(long ticks)
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        ArgumentOutOfRangeException error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
        {
            await using PeerClient client = await PeerClient.ConnectAsync("127.0.0.1", port, NetworkType.Preprod, TimeSpan.FromTicks(ticks), deadline.Token);
        });
        Assert.Equal("keepAliveInterval", error.ParamName);
        await AssertNothingConnectedAsync(listener);
    }

    /// <summary>StartAsync refuses such an interval before the handshake and leaves the client able to start.</summary>
    /// <param name="ticks">The interval in ticks: zero, negative, just under a millisecond, and just over the longest a timer accepts.</param>
    [Theory]
    [InlineData(0L)]
    [InlineData(-10_000L)]
    [InlineData(9_999L)]
    [InlineData(42_949_672_950_000L)]
    public async Task StartAsync_KeepAliveIntervalATimerRefuses_ThrowsBeforeTheHandshake(long ticks)
    {
        TaskCompletionSource<int> port = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        TaskCompletionSource<byte[]> proposed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        // SYNTHETIC from pinned OND CDDL: accept V14/magic 1.
        Task peer = NodeClientApiTests.ReplyAsync(port, Convert.FromHexString("83010e8401f500f4"), proposed, release.Task, deadline.Token);
        try
        {
            await using PeerClient client = await PeerClient.OpenAsync("127.0.0.1", await port.Task.WaitAsync(deadline.Token), deadline.Token);
            ArgumentOutOfRangeException error = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.StartAsync(1, TimeSpan.FromTicks(ticks), deadline.Token));
            Assert.Equal("keepAliveInterval", error.ParamName);
            Assert.False(proposed.Task.IsCompleted);
            await client.StartAsync(1, TimeSpan.FromHours(1), deadline.Token);
            Assert.Equal(14, Assert.IsType<N2NVersion>(client.NegotiatedVersion).Value);
        }
        finally
        {
            _ = release.TrySetResult();
            await peer;
        }
    }

    /// <summary>The check takes the keep-alive intervals a PeriodicTimer takes and refuses the ones it refuses, at the edges of its range, except Timeout.InfiniteTimeSpan (-10_000 ticks), which a timer takes and the check refuses: an infinite keep-alive is no keep-alive, as the two tests above pin.</summary>
    /// <param name="ticks">The interval in ticks: zero, just under 1 millisecond, 1 millisecond, 4,294,967,294 milliseconds and one millisecond more.</param>
    [Theory]
    [InlineData(0L)]
    [InlineData(9_999L)]
    [InlineData(10_000L)]
    [InlineData(42_949_672_940_000L)]
    [InlineData(42_949_672_950_000L)]
    public void IsKeepAliveInterval_AgreesWithPeriodicTimer(long ticks)
    {
        TimeSpan interval = TimeSpan.FromTicks(ticks);
        Exception? refused = Record.Exception(() => new PeriodicTimer(interval).Dispose());
        Assert.Equal(refused is null, PeerClient.IsKeepAliveInterval(interval));
        if (refused is not null)
        {
            _ = Assert.IsType<ArgumentOutOfRangeException>(refused);
        }
    }

    /// <summary>A start that fails after the connection is open closes the connection.</summary>
    [Fact]
    public async Task ConnectAsync_FailedStart_DisposesTheClient()
    {
        TaskCompletionSource<int> port = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(15));
        // The peer waits for a proposal; the closed connection ends its read instead.
        Task peer = NodeClientApiTests.ReplyAsync(port, [], new(TaskCreationOptions.RunContinuationsAsynchronously), Task.CompletedTask, deadline.Token);
        try
        {
            // A query-mode offer fails the start before anything is sent, outside the start's own cleanup.
            N2CVersionTable offer = new(new Dictionary<N2CVersion, N2CVersionData> { [new N2CVersion(32788)] = new(42, true) });
            int open = await port.Task.WaitAsync(deadline.Token);
            _ = await Assert.ThrowsAsync<ArgumentException>(() => NodeClient.ConnectAsync("127.0.0.1", open, offer, deadline.Token));
            _ = await Assert.ThrowsAsync<EndOfStreamException>(() => peer);
        }
        finally
        {
            await deadline.CancelAsync();
            _ = await Record.ExceptionAsync(() => peer);
        }
    }

    // A negative wait: it ends early only if a connection reached the listener.
    private static async Task AssertNothingConnectedAsync(TcpListener listener)
    {
        using CancellationTokenSource quiet = new(TimeSpan.FromMilliseconds(500));
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            using TcpClient opened = await listener.AcceptTcpClientAsync(quiet.Token);
        });
    }
}
