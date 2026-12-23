using System.IO.Pipelines;
using System.Threading.Channels;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.BlockFetch;
using Chrysalis.Network.Cbor.LocalStateQuery.Messages;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

public sealed class ChannelBufferCancellationTests
{
    [Fact]
    public async Task SendFullMessageAsyncWithCancelledTokenThrowsAndWritesNothing()
    {
        using ProtocolReplay replay = new(ProtocolType.LocalStateQuery);
        ChannelBuffer buffer = new(replay.Channel);
        CancellationToken cancelled = new(canceled: true);

        OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => buffer.SendFullMessageAsync(new Release(5), cancelled));
        Assert.Equal(cancelled, error.CancellationToken);
        replay.AssertNothingSent("A cancelled send wrote an outgoing frame.");
    }

    [Fact]
    public async Task SendFullMessageAsyncCancelledAfterItsCommitStillSendsEverySegment()
    {
        Pipe outgoing = new(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
        Channel<ReadOnlyMemory<byte>> incoming = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        AgentChannel channel = new(ProtocolType.BlockFetch, outgoing.Writer, incoming.Reader, new Connection(null), ProtocolMode.Initiator);
        ChannelBuffer buffer = new(channel);
        BlockBody message = new(4, new CborEncodedValue(new byte[ProtocolConstants.MaxSegmentPayloadLength + 1]));
        int length = CborSerializer.Serialize(message).Length;
        using CancellationTokenSource cancel = new();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));

        Task send = buffer.SendFullMessageAsync(message, cancel.Token);
        try
        {
            ReadResult sent = await outgoing.Reader.ReadAsync(deadline.Token);
            Assert.False(send.IsCompleted);
            await cancel.CancelAsync();
            Assert.Equal(length + (SegmentSplitTests.SegmentLengths(length).Length * ProtocolConstants.SegmentHeaderSize), sent.Buffer.Length);
            outgoing.Reader.AdvanceTo(sent.Buffer.End);
            await send.WaitAsync(deadline.Token);
            ProtocolReplay.AssertNothingSent(outgoing, "A send wrote more than its one message.");
        }
        finally
        {
            await cancel.CancelAsync();
            await outgoing.Reader.CompleteAsync();
            await outgoing.Writer.CompleteAsync();
            _ = incoming.Writer.TryComplete();
            _ = await Record.ExceptionAsync(() => send.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
        }
    }

    [Fact]
    public async Task AReceiveCancelledWhileNothingIsQueuedLosesNothingAndTheNextReceiveCompletesIt()
    {
        Channel<ReadOnlyMemory<byte>> incoming = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        ChannelBuffer buffer = new(new AgentChannel(ProtocolType.BlockFetch, new Pipe().Writer, incoming.Reader, new Connection(null), ProtocolMode.Initiator));
        byte[] message = CborSerializer.Serialize(new BlockBody(4, new CborEncodedValue(new byte[256])));
        using CancellationTokenSource cancel = new();
        Task<BlockFetchMessage> interrupted = buffer.ReceiveFullMessageAsync<BlockFetchMessage>(cancel.Token).AsTask();
        Assert.False(interrupted.IsCompleted);
        await cancel.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);
        Assert.True(incoming.Writer.TryWrite(message));
        BlockFetchMessage next = await buffer.ReceiveFullMessageAsync<BlockFetchMessage>(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        Assert.Equal(message, next.Raw.ToArray());
    }

    [Fact]
    public async Task LocalStateQueryReleaseAsyncWithCancelledTokenThrowsAndKeepsIsAcquired()
    {
        using ProtocolReplay replay = new(ProtocolType.LocalStateQuery, PreprodFixtureTests.Wire("c1-in-p7-002.cbor"));
        await using LocalStateQuery query = new(replay.Channel);
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
        await query.AcquireAsync(null, deadline.Token);
        Assert.True(query.IsAcquired);
        _ = replay.ReadSentPayload();

        CancellationToken cancelled = new(canceled: true);
        OperationCanceledException releaseError = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => query.ReleaseAsync(cancelled));
        Assert.Equal(cancelled, releaseError.CancellationToken);
        Assert.True(query.IsAcquired);
        replay.AssertNothingSent("A cancelled release wrote an outgoing frame.");

        OperationCanceledException acquireError = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => query.AcquireAsync(null, cancelled));
        Assert.Equal(cancelled, acquireError.CancellationToken);
        Assert.True(query.IsAcquired);
        replay.AssertNothingSent("A cancelled acquire wrote an outgoing frame.");
    }
}
