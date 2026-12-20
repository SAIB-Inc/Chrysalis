using System.Threading.Channels;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests.Receive;

public sealed class IngressBudgetTests
{
    private const long BlockBudget = 23_068_694;
    private const int FullSegment = 65_535;
    private static readonly byte[] NoBlocks = [0x81, 0x03];

    // A CBOR byte string that fills one whole segment payload; its first payload bytes number it.
    private static byte[] BigMessage(int number)
    {
        byte[] message = new byte[FullSegment];
        message[0] = 0x59;
        message[1] = 0xFF;
        message[2] = 0xFC;
        message[3] = (byte)number;
        message[4] = (byte)(number >> 8);
        return message;
    }

    private static ReceiveSchedule BigSchedule(int count)
    {
        ReceiveSchedule schedule = new("big");
        for (int i = 0; i < count; i++) { schedule.Segment(ProtocolType.BlockFetch, BigMessage(i)); }
        return schedule;
    }

    [Fact]
    public async Task T1SmallChainSyncSegmentsDoNotHoldUpBlockFetch()
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        _ = demuxer.Subscribe(ProtocolType.NodeChainSync);
        ChannelReader<ReadOnlyMemory<byte>> fetch = demuxer.Subscribe(ProtocolType.BlockFetch);
        ReceiveSchedule schedule = new("small");
        for (int i = 0; i < 65; i++) { schedule.Segment(ProtocolType.NodeChainSync, [0x01]); }
        schedule.Segment(ProtocolType.BlockFetch, NoBlocks);
        Task<ReadOnlyMemory<byte>> read = fetch.ReadAsync(CancellationToken.None).AsTask();
        bearer.Deliver(schedule.Wire.ToArray());
        Task run = demuxer.RunAsync(CancellationToken.None);
        Assert.Equal(NoBlocks, (await read.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None)).ToArray());
        await SharedReaderRiskTests.UntilAsync(() => bearer.Consumed == schedule.Wire.Count);
        Assert.False(demuxer.Stopped);
        Assert.False(run.IsCompleted);
    }

    [Fact]
    public async Task T2SlowBlockFetchReaderCompletesWithinBudget()
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        ProtocolQueue queue = (ProtocolQueue)demuxer.Subscribe(ProtocolType.BlockFetch);
        ReceiveSchedule schedule = BigSchedule(400);
        bearer.Deliver(schedule.Wire.ToArray());
        Task run = demuxer.RunAsync(CancellationToken.None);
        for (int i = 0; i < 400; i++)
        {
            await SharedReaderRiskTests.UntilAsync(() => demuxer.Stopped || bearer.Consumed == schedule.Wire.Count);
            if (demuxer.Stopped)
            {
                long unread = queue.Count * (FullSegment + 64L);
                Assert.InRange(unread, BlockBudget - FullSegment + 1, BlockBudget);
            }
            Assert.True(queue.TryRead(out ReadOnlyMemory<byte> message));
            Assert.Equal(BigMessage(i), message.ToArray());
        }
        Assert.False(run.IsCompleted);
    }

    [Fact]
    public async Task T3KeepAliveSegmentOverBudgetEndsAtOnce()
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        _ = demuxer.Subscribe(ProtocolType.KeepAlive);
        byte[] message = new byte[1_409];
        message[0] = 0x59;
        message[1] = 0x05;
        message[2] = 0x7E;
        ReceiveSchedule schedule = new("keep-alive");
        schedule.Segment(ProtocolType.KeepAlive, message);
        bearer.Deliver(schedule.Wire.ToArray());
        IngressOverrunException error = await Assert.ThrowsAsync<IngressOverrunException>(() => demuxer.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Equal(ProtocolType.KeepAlive, error.Protocol);
        Assert.Equal(ProtocolMode.Initiator, error.Mode);
        Assert.Equal(1_409, error.Queued);
        Assert.Equal(1_408, error.Budget);
        Assert.Equal(TimeSpan.Zero, error.Waited);
        Assert.Contains("KeepAlive", error.Message, StringComparison.Ordinal);
        Assert.Contains("1,408", error.Message, StringComparison.Ordinal);
        Assert.Contains("a peer that sends this unasked is at fault", error.Message, StringComparison.Ordinal);
        Assert.False(demuxer.Stopped);
    }

    [Fact]
    public async Task KeepAliveMessageOfExactlyTheBudgetIsQueued()
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        ProtocolQueue queue = (ProtocolQueue)demuxer.Subscribe(ProtocolType.KeepAlive);
        byte[] message = new byte[1_408];
        message[0] = 0x59;
        message[1] = 0x05;
        message[2] = 0x7D;
        ReceiveSchedule schedule = new("keep-alive");
        schedule.Segment(ProtocolType.KeepAlive, message);
        bearer.Deliver(schedule.Wire.ToArray());
        Task run = demuxer.RunAsync(CancellationToken.None);
        await SharedReaderRiskTests.UntilAsync(() => bearer.Consumed == schedule.Wire.Count);
        Assert.False(demuxer.Stopped);
        Assert.Equal(1, queue.Count);
        Assert.Equal(message, (await queue.ReadAsync(CancellationToken.None)).ToArray());
        Assert.False(run.IsCompleted);
    }

    [Fact]
    public async Task T4StuckBlockFetchReaderEndsAsOverrun()
    {
        using ScriptedReceiveBearer bearer = new();
        Connection connection = new(bearer);
        using Demuxer demuxer = new(bearer, connection);
        AgentChannel keepAlive = new(ProtocolType.KeepAlive, bearer.Writer, demuxer.Subscribe(ProtocolType.KeepAlive), connection, ProtocolMode.Initiator);
        _ = demuxer.Subscribe(ProtocolType.BlockFetch);
        ManualClock clock = new();
        ReplyLimit limit = new(keepAlive) { Clock = clock };
        using ReplyLimit.Wait wait = limit.Start(ProtocolType.KeepAlive, ReplyLimit.KeepAlive);
        bearer.Deliver(BigSchedule(352).Wire.ToArray());
        Task run = demuxer.RunAsync(CancellationToken.None);
        await SharedReaderRiskTests.UntilAsync(() => demuxer.Stopped);
        clock.Advance(ReplyLimit.KeepAlive);
        clock.Timers.Single().Fire();
        IngressOverrunException error = await Assert.ThrowsAsync<IngressOverrunException>(() => run.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Equal(ProtocolType.BlockFetch, error.Protocol);
        Assert.Equal(ProtocolMode.Initiator, error.Mode);
        Assert.Equal(ReplyLimit.KeepAlive, error.Waited);
        Assert.Contains("BlockFetch", error.Message, StringComparison.Ordinal);
        Assert.Contains("23,068,694", error.Message, StringComparison.Ordinal);
        Assert.Contains("or ask for less at a time", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task T5LocalStateQueryReplyReadLateCompletes()
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        ProtocolQueue queue = (ProtocolQueue)demuxer.Subscribe(ProtocolType.LocalStateQuery);
        byte[] reply = new byte[70_000];
        reply[0] = 0x5A;
        reply[2] = 0x01;
        reply[3] = 0x11;
        reply[4] = 0x6B;
        ReceiveSchedule schedule = new("late");
        schedule.Stream(ProtocolType.LocalStateQuery, [reply], [.. Enumerable.Repeat(1_000, 70)]);
        bearer.Deliver(schedule.Wire.ToArray());
        Task run = demuxer.RunAsync(CancellationToken.None);
        await SharedReaderRiskTests.UntilAsync(() => bearer.Consumed == schedule.Wire.Count);
        Assert.False(demuxer.Stopped);
        Assert.Equal(1, queue.Count);
        Assert.Equal(reply, (await queue.ReadAsync(CancellationToken.None)).ToArray());
        Assert.False(run.IsCompleted);
    }
}
