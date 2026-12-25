using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

/// <summary>The network tool's option parsing, with every other option given so the environment decides nothing, and its chain-sync run on a scripted peer.</summary>
public sealed class NetworkCliTests
{
    private static readonly string[] GivenOptions = ["--tcp-port", "3001", "--magic", "2", "--keepalive", "20", "--blocks", "100", "--pipeline", "50"];

    /// <summary>Options with no command run chainsync, the default the usage names.</summary>
    [Fact]
    public void TryParseOptions_OptionsOnly_DefaultsToChainSync()
    {
        Assert.True(Program.TryParseOptions(GivenOptions, out Program.Options options, out string? error), error);
        Assert.Null(error);
        Assert.Equal("CHAINSYNC", options.Command);
    }

    /// <summary>A start slot and the hash of its block go together: either one alone is refused, not read as the origin.</summary>
    [Theory]
    [InlineData("--slot", "5")]
    [InlineData("--hash", "0000000000000000000000000000000000000000000000000000000000000000")]
    public void TryParseOptions_LoneSlotOrHash_IsRefused(string option, string value)
    {
        Assert.False(Program.TryParseOptions(["blockfetch", option, value, .. GivenOptions], out _, out string? error));
        Assert.Equal("Options '--slot' and '--hash' go together.", error);
    }

    /// <summary>A keep-alive interval that StartAsync would refuse is refused where the options are read, so no connection is opened for it.</summary>
    /// <param name="seconds">The value given to --keepalive: none, a negative one, one past the longest the timer takes, and the largest int.</param>
    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("4294968")]
    [InlineData("2147483647")]
    public void TryParseOptions_KeepAliveOutsideTheTimersRange_IsRefused(string seconds)
    {
        Assert.False(Program.TryParseOptions([.. GivenOptions, "--keepalive", seconds], out _, out string? error));
        Assert.StartsWith("Invalid keepalive seconds value ", error, StringComparison.Ordinal);
        Assert.EndsWith(". It must be from 1 to 4294967.", error, StringComparison.Ordinal);
    }

    /// <summary>The shortest and the longest whole-second keep-alive the timer takes are read as given.</summary>
    /// <param name="seconds">The value given to --keepalive.</param>
    [Theory]
    [InlineData(1)]
    [InlineData(4_294_967)]
    public void TryParseOptions_KeepAliveInsideTheTimersRange_IsRead(int seconds)
    {
        Assert.True(Program.TryParseOptions([.. GivenOptions, "--keepalive", $"{seconds}"], out Program.Options options, out string? error), error);
        Assert.Equal(seconds, options.KeepAliveSeconds);
    }

    /// <summary>A run parked at the tip, its requests answered by the node's wait, returns 0 once its token is cancelled.</summary>
    [Fact]
    public async Task ChainSyncN2N_CancelledAtTip_ReturnsZero()
    {
        using SendBearer bearer = new();
        await using PeerClient peer = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        using CancellationTokenSource cancel = new();
        int sent = bearer.Output.Bytes.Length;
        async Task<int> RunAsync() => await Program.RunChainSyncN2N(peer, 2, true, cancel.Token).ConfigureAwait(false);
        Task<int> run = RunAsync();
        await Receive.SharedReaderTests.UntilAsync(() => bearer.Output.Bytes.Length > sent);
        sent = bearer.Output.Bytes.Length;
        await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, Convert.FromHexString("830580828000"));
        await Receive.SharedReaderTests.UntilAsync(() => bearer.Output.Bytes.Length > sent);
        sent = bearer.Output.Bytes.Length;
        await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, Convert.FromHexString("830380828000"));
        await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, [0x81, 0x01]);

        // The run tops its requests up only after it has taken the node's wait, so the new request shows it is parked at the tip.
        await Receive.SharedReaderTests.UntilAsync(() => bearer.Output.Bytes.Length > sent);
        await cancel.CancelAsync();

        Assert.Equal(0, await run.WaitAsync(PeerWire.Deadline, CancellationToken.None));
    }

    /// <summary>A header that does not decode is skipped: the run asks for the next one and returns 0 once cancelled.</summary>
    [Fact]
    public async Task ChainSyncN2N_UndecodableHeader_IsSkipped()
    {
        using SendBearer bearer = new();
        await using PeerClient peer = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, Convert.FromHexString("830580828000"));
        await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, Convert.FromHexString("83028206d8184100828000"));
        using CancellationTokenSource cancel = new();
        async Task<int> RunAsync() => await Program.RunChainSyncN2N(peer, 1, true, cancel.Token).ConfigureAwait(false);
        Task<int> run = RunAsync();
        await Receive.SharedReaderTests.UntilAsync(() => Sent(bearer).Count >= 3);
        Assert.Equal(["NodeChainSync", "next", "next"], Sent(bearer));
        await cancel.CancelAsync();
        Assert.Equal(0, await run.WaitAsync(PeerWire.Deadline, CancellationToken.None));
    }

    /// <summary>A run that reaches the tip fetches the block that follows the node's wait and sends no request while one is owed.</summary>
    [Fact]
    public async Task ChainSyncN2N_AtTip_FetchesTheNextBlockAndOwesNoMore()
    {
        FollowTests.Wire wire = FollowTests.Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient peer = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        byte[][] chainSync = [wire.Found, wire.HeaderA, [0x81, 0x01], wire.HeaderA];
        byte[][] blockFetch = [[0x81, 0x02], wire.BodyA, [0x81, 0x05], [0x81, 0x02], wire.BodyA, [0x81, 0x05]];
        foreach (byte[] reply in chainSync)
        {
            await PeerWire.ReplyAsync(bearer, ProtocolType.NodeChainSync, reply);
        }
        foreach (byte[] reply in blockFetch)
        {
            await PeerWire.ReplyAsync(bearer, ProtocolType.BlockFetch, reply);
        }
        using CancellationTokenSource cancel = new();
        async Task<int> RunAsync() => await Program.RunChainSyncN2N(peer, 1, false, cancel.Token).ConfigureAwait(false);
        Task<int> run = RunAsync();
        await Receive.SharedReaderTests.UntilAsync(() => Sent(bearer).Count >= 5);

        // The first request is answered by a block, the second by the node's wait: the next block is then fetched and no third request goes out before it.
        Assert.Equal(["NodeChainSync", "next", "BlockFetch", "next", "BlockFetch"], Sent(bearer).GetRange(0, 5));
        await cancel.CancelAsync();
        Assert.Equal(0, await run.WaitAsync(PeerWire.Deadline, CancellationToken.None));
    }

    /// <summary>A rollback inside a batch keeps the headers up to its point: the block of the header before it is still fetched.</summary>
    [Fact]
    public async Task ChainSyncN2N_RollbackInsideABatch_FetchesTheHeadersUpToItsPoint()
    {
        FollowTests.Wire wire = FollowTests.Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient peer = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), TestContext.Current.CancellationToken);
        await FollowTests.FeedAsync(bearer, ProtocolType.NodeChainSync, wire.Found, wire.Rollback, wire.HeaderA, wire.HeaderB, wire.RollbackA);
        await FollowTests.FeedAsync(bearer, ProtocolType.BlockFetch, [0x81, 0x02], wire.BodyA, [0x81, 0x05]);
        using CancellationTokenSource cancel = new();
        async Task<int> RunAsync() => await Program.RunChainSyncN2N(peer, 4, false, cancel.Token).ConfigureAwait(false);
        Task<int> run = RunAsync();
        await Receive.SharedReaderTests.UntilAsync(() => Sent(bearer).Count >= 6);

        // The four requests are answered by the rollback to the anchor, A, B and the rollback to A: A is fetched before the next request.
        Assert.Equal(["NodeChainSync", "next", "next", "next", "next", "BlockFetch"], Sent(bearer).GetRange(0, 6));
        await cancel.CancelAsync();
        Assert.Equal(0, await run.WaitAsync(PeerWire.Deadline, TestContext.Current.CancellationToken));
    }

    /// <summary>A rollback while a batch is collected drops the headers after its point, so the range asked for is on the peer's chain.</summary>
    [Fact]
    public async Task BlockFetch_RollbackWhileCollecting_DropsTheHeadersAfterItsPoint()
    {
        FollowTests.Wire wire = FollowTests.Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient peer = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), TestContext.Current.CancellationToken);
        await FollowTests.FeedAsync(bearer, ProtocolType.NodeChainSync, wire.Found, wire.Rollback, wire.HeaderB, wire.Rollback, wire.HeaderA, wire.HeaderB);
        await FollowTests.FeedAsync(bearer, ProtocolType.BlockFetch, [0x81, 0x02], wire.BodyA, wire.BodyB, [0x81, 0x05]);
        Assert.True(Program.TryParseOptions(["blockfetch", .. GivenOptions, "--blocks", "2"], out Program.Options options, out string? error), error);
        async Task<int> RunAsync() => await Program.RunBlockFetch(peer, options, TestContext.Current.CancellationToken).ConfigureAwait(false);
        Task<int> run = RunAsync();

        Assert.Equal(0, await run.WaitAsync(PeerWire.Deadline, TestContext.Current.CancellationToken));
        // B, then the rollback to the anchor, which drops B; two more requests bring A and B, fetched as one range, then the block-fetch done.
        Assert.Equal(["NodeChainSync", "next", "next", "next", "next", "next", "BlockFetch", "BlockFetch"], Sent(bearer));
    }

    private static List<string> Sent(SendBearer bearer) =>
        [.. SegmentSplitTests.Frames(bearer.Output.Bytes)
            .Where(frame => frame.Header.ProtocolId != ProtocolType.Handshake)
            .Select(frame => Convert.ToHexStringLower(frame.Payload) == "8100" ? "next" : frame.Header.ProtocolId.ToString())];
}
