using System.Buffers;
using System.Text.Json;
using System.Threading.Channels;
using Chrysalis.Codec.Test;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

/// <summary>Sends split at the node's segment size, checked against the node's own captured segments and headers.</summary>
public sealed class N15SegmentTests
{
    /// <summary>The payload lengths, in order, that a send of <paramref name="payloadLength"/> bytes puts on the wire.</summary>
    internal static int[] SegmentLengths(int payloadLength) =>
        [.. Enumerable.Range(0, (payloadLength + ProtocolConstants.SendSegmentPayloadLength - 1) / ProtocolConstants.SendSegmentPayloadLength)
            .Select(index => Math.Min(ProtocolConstants.SendSegmentPayloadLength, payloadLength - (index * ProtocolConstants.SendSegmentPayloadLength)))];

    [Fact]
    public async Task ResponderSendSplitsTheCapturedRollForwardAsTheNodeDid()
    {
        byte[][] captured = [PreprodFixtureTests.Wire("c7-in-p5-004.cbor"), PreprodFixtureTests.Wire("c7-in-p5-005.cbor"), PreprodFixtureTests.Wire("c7-in-p5-006.cbor")];
        using SendBearer bearer = new();
        using Plexer plexer = new(bearer);
        await plexer.SubscribeServer(ProtocolType.ClientChainSync).EnqueueChunkAsync(new ReadOnlySequence<byte>([.. captured.SelectMany(part => part)]), CancellationToken.None);
        List<(MuxSegmentHeader Header, byte[] Payload)> frames = Frames(bearer.Output.Bytes);
        Assert.Equal(captured.Length, frames.Count);
        for (int index = 0; index < captured.Length; index++)
        {
            Assert.Equal(captured[index], frames[index].Payload);
            Assert.Equal(new MuxSegmentHeader(frames[0].Header.TransmissionTime, ProtocolType.ClientChainSync, (ushort)captured[index].Length, true), frames[index].Header);
        }
        Assert.Equal(1, bearer.Output.Flushes);
    }

    [Theory]
    [InlineData(12_288, 1, 12_288)]
    [InlineData(12_289, 2, 1)]
    [InlineData(65_535, 6, 4_095)]
    [InlineData(65_536, 6, 4_096)]
    public async Task SendSplitsAtTheSegmentSizeInOneFlush(int length, int segments, int last)
    {
        int[] expected = [.. Enumerable.Repeat(12_288, segments - 1), last];
        byte[] payload = [.. Enumerable.Range(0, length).Select(index => (byte)index)];
        using SendBearer bearer = new(new SendWriter(capacity: length + (segments * ProtocolConstants.SegmentHeaderSize)));
        using Plexer plexer = new(bearer);
        await plexer.SubscribeClient(ProtocolType.BlockFetch).EnqueueChunkAsync(new ReadOnlySequence<byte>(payload), CancellationToken.None);
        List<(MuxSegmentHeader Header, byte[] Payload)> frames = Frames(bearer.Output.Bytes);
        Assert.Equal(expected, frames.Select(frame => (int)frame.Header.PayloadLength));
        Assert.Equal(payload, frames.SelectMany(frame => frame.Payload));
        Assert.All(frames, frame => Assert.Equal(new MuxSegmentHeader(frames[0].Header.TransmissionTime, ProtocolType.BlockFetch, frame.Header.PayloadLength, false), frame.Header));
        Assert.Equal(1, bearer.Output.Flushes);
    }

    [Theory]
    [InlineData("wrong-magic-node-11.1.3.cbor")]
    [InlineData("legacy-mismatch-node-11.2.1.cbor")]
    [InlineData("v23-accept-node-11.2.1.cbor")]
    public void NodeSegmentHeaderRoundTripsThroughOurHeaderWriter(string capture)
    {
        using JsonDocument manifest = JsonDocument.Parse(PreprodFixtures.Read("Handshake", "manifest.json"));
        JsonElement entry = manifest.RootElement.GetProperty("captures").GetProperty(capture);
        byte[] header = Convert.FromHexString(entry.GetProperty("mux_header_hex").GetString()!);
        MuxSegmentHeader decoded = MuxSegmentCodec.DecodeHeader(new ReadOnlySequence<byte>(header));
        Assert.Equal((ProtocolType)entry.GetProperty("protocol").GetInt32(), decoded.ProtocolId);
        Assert.Equal(entry.GetProperty("bytes").GetInt32(), decoded.PayloadLength);
        Assert.True(decoded.Mode);
        byte[] written = new byte[ProtocolConstants.SegmentHeaderSize];
        MuxSegmentCodec.WriteHeader(written, decoded.TransmissionTime, decoded.ProtocolId, decoded.PayloadLength, decoded.Mode);
        Assert.Equal(header, written);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(25_892)]
    public void UncontendedMuxedSendAllocatesNothing(int length)
    {
        SendWriter writer = new();
        using SemaphoreSlim gate = new(1, 1);
        AgentChannel channel = new(ProtocolType.BlockFetch, writer, Channel.CreateUnbounded<ReadOnlyMemory<byte>>().Reader, gate);
        ReadOnlySequence<byte> chunk = new(new byte[length]);
        void Send()
        {
            for (int i = 0; i < 2; i++)
            {
                writer.Clear();
                Assert.True(channel.EnqueueChunkAsync(chunk).IsCompletedSuccessfully);
            }
        }
        Assert.Equal(0, AllocationAssert.Measure(Send, Send));
    }

    internal static List<(MuxSegmentHeader Header, byte[] Payload)> Frames(byte[] wire)
    {
        List<(MuxSegmentHeader Header, byte[] Payload)> frames = [];
        for (int offset = 0; offset < wire.Length;)
        {
            MuxSegmentHeader header = MuxSegmentCodec.DecodeHeader(new ReadOnlySequence<byte>(wire, offset, ProtocolConstants.SegmentHeaderSize));
            frames.Add((header, wire.AsSpan(offset + ProtocolConstants.SegmentHeaderSize, header.PayloadLength).ToArray()));
            offset += ProtocolConstants.SegmentHeaderSize + header.PayloadLength;
        }
        return frames;
    }
}
