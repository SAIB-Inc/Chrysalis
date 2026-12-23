using System.Buffers;
using System.Diagnostics;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.Multiplexer;
using Chrysalis.Network.Tests.Receive;
using Xunit;

namespace Chrysalis.Network.Tests;

public sealed class SegmentRoutingTests
{
    private static readonly byte[] Payload = [0x82, 0x01, 0x02];

    // One segment as the peer sends it; `responder` is the mode bit of its header.
    private static byte[] Segment(ProtocolType protocol, bool responder, byte[] payload)
    {
        byte[] segment = new byte[ProtocolConstants.SegmentHeaderSize + payload.Length];
        MuxSegmentCodec.WriteHeader(segment, 0, protocol, checked((ushort)payload.Length), responder);
        payload.CopyTo(segment, ProtocolConstants.SegmentHeaderSize);
        return segment;
    }

    [Fact]
    public async Task SegmentOfAnUnknownProtocolFaultsTheConnection()
    {
        using SendBearer bearer = new();
        using Plexer plexer = new(bearer);
        Task run = plexer.RunAsync(CancellationToken.None);
        _ = await bearer.Input.WriteAsync(Segment((ProtocolType)11, true, [0x01]), CancellationToken.None);
        ConnectionClosedException closed = await Assert.ThrowsAsync<ConnectionClosedException>(() => plexer.Completion.WaitAsync(PeerWire.Deadline, CancellationToken.None));
        InvalidDataException cause = Assert.IsType<InvalidDataException>(closed.InnerException);
        Assert.Contains("mini-protocol 11 ", cause.Message, StringComparison.Ordinal);
        _ = await Record.ExceptionAsync(() => run.WaitAsync(PeerWire.Deadline, CancellationToken.None));
    }

    [Fact]
    public async Task KeepAliveSegmentsReachTheChannelOfTheirOwnMode()
    {
        using SendBearer bearer = new();
        using Plexer plexer = new(bearer);
        AgentChannel client = plexer.SubscribeClient(ProtocolType.KeepAlive);
        AgentChannel server = plexer.SubscribeServer(ProtocolType.KeepAlive);
        Task run = plexer.RunAsync(CancellationToken.None);
        byte[] response = [0x82, 0x01, 0x2A];
        byte[] request = [0x82, 0x00, 0x2A];
        _ = await bearer.Input.WriteAsync(Segment(ProtocolType.KeepAlive, true, response), CancellationToken.None);
        _ = await bearer.Input.WriteAsync(Segment(ProtocolType.KeepAlive, false, request), CancellationToken.None);
        Assert.Equal(request, (await server.ReadSegmentAsync(CancellationToken.None).AsTask().WaitAsync(PeerWire.Deadline, CancellationToken.None)).ToArray());
        Assert.Equal(response, (await client.ReadSegmentAsync(CancellationToken.None).AsTask().WaitAsync(PeerWire.Deadline, CancellationToken.None)).ToArray());
        Assert.False(run.IsCompleted);
    }

    [Fact]
    public async Task RawBatchSegmentsCarryATransmissionTime()
    {
        using SendBearer bearer = new();
        using Plexer plexer = new(bearer);
        ChainSync sync = new(plexer.SubscribeClient(ProtocolType.ClientChainSync));
        long started = Stopwatch.GetTimestamp();
        // The stamp counts microseconds from the connection's start: once a millisecond has passed it is at least 1,000.
        await SharedReaderTests.UntilAsync(() => Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(1));
        await sync.SendNextRequestBatchAsync(2, CancellationToken.None);
        List<(MuxSegmentHeader Header, byte[] Payload)> frames = SegmentSplitTests.Frames(bearer.Output.Bytes);
        Assert.Equal(2, frames.Count);
        Assert.All(frames, frame => Assert.True(frame.Header.TransmissionTime >= 1_000));
        Assert.Equal(frames[0].Header.TransmissionTime, frames[1].Header.TransmissionTime);
    }

    [Fact]
    public async Task TransmissionTimeCountsMicroseconds()
    {
        using SendBearer bearer = new();
        using Plexer plexer = new(bearer);
        AgentChannel channel = plexer.SubscribeClient(ProtocolType.KeepAlive);
        await channel.EnqueueChunkAsync(new ReadOnlySequence<byte>(Payload), CancellationToken.None);
        long sent = Stopwatch.GetTimestamp();
        await SharedReaderTests.UntilAsync(() => Stopwatch.GetElapsedTime(sent) >= TimeSpan.FromMilliseconds(20));
        await channel.EnqueueChunkAsync(new ReadOnlySequence<byte>(Payload), CancellationToken.None);
        List<(MuxSegmentHeader Header, byte[] Payload)> frames = SegmentSplitTests.Frames(bearer.Output.Bytes);
        Assert.Equal(2, frames.Count);
        // A lower bound only: a slow runner makes the gap larger, never smaller.
        Assert.True(frames[1].Header.TransmissionTime - frames[0].Header.TransmissionTime >= 20_000);
    }
}
