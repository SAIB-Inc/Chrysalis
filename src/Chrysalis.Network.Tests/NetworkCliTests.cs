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

    /// <summary>A start slot without the hash of its block is refused, not read as the origin.</summary>
    [Fact]
    public void TryParseOptions_LoneSlot_IsRefused()
    {
        Assert.False(Program.TryParseOptions(["blockfetch", "--slot", "5", .. GivenOptions], out _, out string? error));
        Assert.NotNull(error);
    }

    /// <summary>A run parked at the tip, its requests answered by the node's wait, returns 0 once its token is cancelled.</summary>
    [Fact]
    public async Task ChainSyncN2N_CancelledAtTip_ReturnsZero()
    {
        using SendBearer bearer = new();
        await using PeerClient peer = await N5LifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        using CancellationTokenSource cancel = new();
        int sent = bearer.Output.Bytes.Length;
        async Task<int> RunAsync() => await Program.RunChainSyncN2N(peer, 2, true, cancel.Token).ConfigureAwait(false);
        Task<int> run = RunAsync();
        await Receive.SharedReaderRiskTests.UntilAsync(() => bearer.Output.Bytes.Length > sent);
        await N5Wire.ReplyAsync(bearer, ProtocolType.NodeChainSync, Convert.FromHexString("830580828000"));
        sent = bearer.Output.Bytes.Length;
        await Receive.SharedReaderRiskTests.UntilAsync(() => bearer.Output.Bytes.Length > sent);
        await N5Wire.ReplyAsync(bearer, ProtocolType.NodeChainSync, [0x81, 0x01]);
        await cancel.CancelAsync();

        Assert.Equal(0, await run.WaitAsync(N5Wire.Deadline, CancellationToken.None));
    }

    /// <summary>A run that reaches the tip fetches the block that follows the node's wait and sends no request while one is owed.</summary>
    [Fact]
    public async Task ChainSyncN2N_AtTip_FetchesTheNextBlockAndOwesNoMore()
    {
        FollowTests.Wire wire = FollowTests.Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient peer = await N5LifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        byte[][] chainSync = [wire.Found, wire.HeaderA, [0x81, 0x01], wire.HeaderA];
        byte[][] blockFetch = [[0x81, 0x02], wire.BodyA, [0x81, 0x05], [0x81, 0x02], wire.BodyA, [0x81, 0x05]];
        foreach (byte[] reply in chainSync)
        {
            await N5Wire.ReplyAsync(bearer, ProtocolType.NodeChainSync, reply);
        }
        foreach (byte[] reply in blockFetch)
        {
            await N5Wire.ReplyAsync(bearer, ProtocolType.BlockFetch, reply);
        }
        using CancellationTokenSource cancel = new();
        async Task<int> RunAsync() => await Program.RunChainSyncN2N(peer, 1, false, cancel.Token).ConfigureAwait(false);
        Task<int> run = RunAsync();
        await Receive.SharedReaderRiskTests.UntilAsync(() => Sent(bearer).Count >= 5);

        // The first request is answered by a block, the second by the node's wait: the next block is then fetched and no third request goes out before it.
        Assert.Equal(["NodeChainSync", "next", "BlockFetch", "next", "BlockFetch"], Sent(bearer).GetRange(0, 5));
        await cancel.CancelAsync();
        Assert.Equal(0, await run.WaitAsync(N5Wire.Deadline, CancellationToken.None));
    }

    private static List<string> Sent(SendBearer bearer) =>
        [.. N15SegmentTests.Frames(bearer.Output.Bytes)
            .Where(frame => frame.Header.ProtocolId != ProtocolType.Handshake)
            .Select(frame => Convert.ToHexStringLower(frame.Payload) == "8100" ? "next" : frame.Header.ProtocolId.ToString())];
}
