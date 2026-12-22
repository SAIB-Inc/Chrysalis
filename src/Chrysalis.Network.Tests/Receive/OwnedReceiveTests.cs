using System.Reflection;
using SAIB.Cbor;
using System.Threading.Channels;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests.Receive;

public sealed class OwnedReceiveTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(23)]
    [InlineData(256)]
    public void EveryHeadStringAndNestedSplitYieldsOneOwnedItem(int size)
    {
        byte[] message = ReceiveVectors.Body(size);
        for (int split = 1; split < message.Length; split++)
        {
            using MessageAssembler assembler = new();
            Assert.True(assembler.Append(message.AsMemory(0, split)).IsEmpty);
            ReadOnlyMemory<byte> result = assembler.Append(message.AsMemory(split));
            Assert.Equal(message, result.ToArray());
            byte[] following = ReceiveVectors.Body(24);
            Assert.Equal(following, assembler.Append(following).ToArray());
            Assert.Equal(message, result.ToArray());
        }
    }

    [Fact]
    public void PackedMessagesEmptyItemsAndStagingRelease()
    {
        byte[] a = ReceiveVectors.Body(1000);
        byte[] b = ReceiveVectors.Body();
        using MessageAssembler assembler = new();
        Assert.True(assembler.Append(ReadOnlyMemory<byte>.Empty).IsEmpty);
        Assert.True(assembler.Append(a.AsMemory(0, 800)).IsEmpty);
        FieldInfo field = typeof(MessageAssembler).GetField("_staging", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.NotNull(field.GetValue(assembler));
        byte[] last = [.. a.AsSpan(800), .. b];
        ReadOnlyMemory<byte> first = assembler.Append(last);
        Assert.Null(field.GetValue(assembler));
        Assert.Equal(a.Concat(b), first.ToArray());
        for (int i = 0; i < 3; i++)
        {
            Assert.True(assembler.Append(a.AsMemory(0, 800)).IsEmpty);
            Assert.NotNull(field.GetValue(assembler));
            Assert.Equal(a, assembler.Append(a.AsMemory(800)).ToArray());
            Assert.Null(field.GetValue(assembler));
        }
        Assert.Equal(a.Concat(b), first.ToArray());
    }

    [Fact]
    public void FailAfterAClosedPartialReleasesTheStagingAndTheScannerSpill()
    {
        using MessageAssembler assembler = new();
        Assert.True(assembler.Append(Enumerable.Repeat((byte)0x81, 65).ToArray()).IsEmpty);
        _ = assembler.Fail(new ChannelClosedException());
        Assert.Null(typeof(MessageAssembler).GetField("_staging", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(assembler));
        object scanner = typeof(MessageAssembler).GetField("_scanner", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(assembler)!;
        Assert.Null(typeof(CborFrameScanner.State).GetField("_spill", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(scanner));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AssemblerFailureIsSticky(bool cap)
    {
        using MessageAssembler assembler = new(cap ? 2 : null);
        Assert.True(assembler.Append(new byte[] { 0x82, 0x04 }).IsEmpty);
        byte[] invalid = cap ? Convert.FromHexString("D8184100") : [0xff];
        Exception error = Assert.ThrowsAny<Exception>(() => assembler.Append(invalid));
        Assert.Equal(cap ? typeof(InvalidDataException) : typeof(CborException), error.GetType());
        Assert.Same(error, Assert.ThrowsAny<Exception>(() => assembler.Append(new byte[] { 0 })));
    }

    [Fact]
    public async Task ExactN2NCapPasses()
    {
        // A definite byte string: five-byte head plus 2,499,995 body bytes = exactly the cap.
        byte[] message = new byte[2_500_000];
        Convert.FromHexString("5A0026259B").CopyTo(message, 0);
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        ChannelReader<ReadOnlyMemory<byte>> reader = demuxer.Subscribe(ProtocolType.BlockFetch);
        bearer.Deliver(Frames(ProtocolType.BlockFetch, message).Wire.ToArray(), end: true);
        Task run = demuxer.RunAsync(CancellationToken.None);
        ReadOnlyMemory<byte> item;
        do { item = await reader.ReadAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None); } while (item.IsEmpty);
        Assert.Equal(message, item.ToArray());
        await run.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    [Fact]
    public void ProtocolLimitTableCoversEveryProtocol()
    {
        foreach (ProtocolType protocol in Enum.GetValues<ProtocolType>())
        {
            int? cap = ProtocolLimits.Get(protocol);
            Assert.Equal(protocol is ProtocolType.ClientChainSync or ProtocolType.LocalTxSubmission or ProtocolType.LocalStateQuery or ProtocolType.LocalTxMonitor ? null : 2_500_000, cap);
        }
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolLimits.Get((ProtocolType)99));
    }

    [Theory]
    [InlineData(ProtocolType.Handshake, 5_760, 65_535)]
    [InlineData(ProtocolType.NodeChainSync, 462_000, 524_280)]
    [InlineData(ProtocolType.TxSubmission, 721_424, 786_420)]
    [InlineData(ProtocolType.KeepAlive, 1_408, 65_535)]
    [InlineData(ProtocolType.PeerSharing, 5_760, 65_535)]
    public async Task OversizedN2NMessageEndsAtItsBudget(ProtocolType protocol, long budget, long queued)
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        ChannelReader<ReadOnlyMemory<byte>> target = demuxer.Subscribe(protocol);
        ChannelReader<ReadOnlyMemory<byte>> other = demuxer.Subscribe(ProtocolType.ClientChainSync);
        // The independently generated 2.5 MB vector is still incomplete at byte 2,500,001.
        byte[] message = ReceiveVectors.Body(2500000)[..2_500_001];
        ReceiveSchedule schedule = Frames(protocol, message);
        bearer.Deliver(schedule.Wire.ToArray());
        Task run = demuxer.RunAsync(CancellationToken.None);
        Exception? fault = await Record.ExceptionAsync(() => run.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        IngressOverrunException overrun = Assert.IsType<IngressOverrunException>(fault);
        Assert.Equal(protocol, overrun.Protocol);
        Assert.Equal(budget, overrun.Budget);
        Assert.Equal(queued, overrun.Queued);
        ConnectionClosedException end = await Assert.ThrowsAsync<ConnectionClosedException>(() => target.ReadAsync(CancellationToken.None).AsTask());
        Assert.Equal(fault!.GetType(), end.InnerException!.GetType());
        end = await Assert.ThrowsAsync<ConnectionClosedException>(() => other.ReadAsync(CancellationToken.None).AsTask());
        Assert.Equal(fault.GetType(), end.InnerException!.GetType());
    }

    [Fact]
    public async Task OversizedBlockFetchMessageEndsAtItsLimit()
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        ChannelReader<ReadOnlyMemory<byte>> target = demuxer.Subscribe(ProtocolType.BlockFetch);
        ChannelReader<ReadOnlyMemory<byte>> other = demuxer.Subscribe(ProtocolType.ClientChainSync);
        // BlockFetch's budget is above its message limit, so it still ends at the limit.
        byte[] message = ReceiveVectors.Body(2500000)[..2_500_001];
        bearer.Deliver(Frames(ProtocolType.BlockFetch, message).Wire.ToArray());
        Task run = demuxer.RunAsync(CancellationToken.None);
        Exception? fault = await Record.ExceptionAsync(() => run.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        _ = Assert.IsType<InvalidDataException>(fault);
        ConnectionClosedException end = await Assert.ThrowsAsync<ConnectionClosedException>(() => target.ReadAsync(CancellationToken.None).AsTask());
        _ = Assert.IsType<InvalidDataException>(end.InnerException);
        end = await Assert.ThrowsAsync<ConnectionClosedException>(() => other.ReadAsync(CancellationToken.None).AsTask());
        _ = Assert.IsType<InvalidDataException>(end.InnerException);
    }

    [Fact]
    public async Task FiveMegabyteN2CReplyAndFollowingProtocolPassWithoutAReaderStall()
    {
        using ScriptedReceiveBearer bearer = new();
        using Demuxer demuxer = new(bearer);
        ChannelReader<ReadOnlyMemory<byte>> local = demuxer.Subscribe(ProtocolType.LocalStateQuery);
        ChannelReader<ReadOnlyMemory<byte>> keep = demuxer.Subscribe(ProtocolType.KeepAlive);
        byte[] message = ReceiveVectors.Body(5000000);
        ReceiveSchedule schedule = Frames(ProtocolType.LocalStateQuery, message);
        schedule.Segment(ProtocolType.KeepAlive, ReceiveVectors.Body());
        bearer.Deliver(schedule.Wire.ToArray(), end: true);
        Task run = demuxer.RunAsync(CancellationToken.None);
        ReadOnlyMemory<byte> result;
        do { result = await local.ReadAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None); } while (result.IsEmpty);
        Assert.Equal(message, result.ToArray());
        Assert.Equal(ReceiveVectors.Body(), (await keep.ReadAsync(CancellationToken.None)).ToArray());
        await run.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    internal static ReceiveSchedule Frames(ProtocolType protocol, byte[] message, int chunk = 65535)
    {
        ReceiveSchedule schedule = new("risk");
        for (int offset = 0; offset < message.Length; offset += chunk)
        {
            schedule.Segment(protocol, message.AsSpan(offset, Math.Min(chunk, message.Length - offset)).ToArray());
        }
        return schedule;
    }
}
