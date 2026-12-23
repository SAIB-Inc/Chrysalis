using System.Buffers;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

public sealed class MuxSegmentCodecHeaderTests
{
    private static readonly MuxSegmentHeader Expected = new(0x01020304, ProtocolType.BlockFetch, 300, true);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(4, 0)]
    [InlineData(7, 0)]
    [InlineData(1, 3)]
    [InlineData(4, 3)]
    [InlineData(7, 3)]
    [InlineData(8, 3)]
    public void DecodeHeaderReadsEightBytesSplitOverTwoSegments(int firstLength, int trailing)
    {
        ReadOnlySequence<byte> sequence = Split(Wire(trailing), firstLength);

        Assert.Equal(Expected, MuxSegmentCodec.DecodeHeader(sequence));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void DecodeHeaderReadsEightBytesSplitOverOneByteSegments(int trailing)
    {
        ReadOnlySequence<byte> sequence = OneByteSegments(Wire(trailing));

        Assert.Equal(Expected, MuxSegmentCodec.DecodeHeader(sequence));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    public void DecodeHeaderRefusesFewerThanEightBytesInOneSegment(int length)
    {
        ReadOnlySequence<byte> sequence = new(Wire(0), 0, length);

        ArgumentException error = Assert.Throws<ArgumentException>(() => MuxSegmentCodec.DecodeHeader(sequence));
        Assert.Equal("headerSequence", error.ParamName);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 6)]
    [InlineData(3, 4)]
    [InlineData(6, 1)]
    public void DecodeHeaderRefusesFewerThanEightBytesOverTwoSegments(int firstLength, int secondLength)
    {
        ReadOnlySequence<byte> sequence = Split(Wire(0)[..(firstLength + secondLength)], firstLength);

        ArgumentException error = Assert.Throws<ArgumentException>(() => MuxSegmentCodec.DecodeHeader(sequence));
        Assert.Equal("headerSequence", error.ParamName);
    }

    private static byte[] Wire(int trailing)
    {
        byte[] wire = new byte[ProtocolConstants.SegmentHeaderSize + trailing];
        MuxSegmentCodec.WriteHeader(wire, Expected.TransmissionTime, Expected.ProtocolId, Expected.PayloadLength, Expected.Mode);
        return wire;
    }

    private static ReadOnlySequence<byte> Split(byte[] bytes, int firstLength) =>
        Chunk.Chain([bytes.AsMemory(0, firstLength), bytes.AsMemory(firstLength)]);

    private static ReadOnlySequence<byte> OneByteSegments(byte[] bytes) =>
        Chunk.Chain([.. Enumerable.Range(0, bytes.Length).Select(index => bytes.AsMemory(index, 1))]);

    private sealed class Chunk : ReadOnlySequenceSegment<byte>
    {
        internal static ReadOnlySequence<byte> Chain(ReadOnlyMemory<byte>[] parts)
        {
            Chunk[] chunks = new Chunk[parts.Length];
            long offset = 0;
            for (int index = 0; index < parts.Length; index++)
            {
                chunks[index] = new() { Memory = parts[index], RunningIndex = offset };
                offset += parts[index].Length;
                if (index > 0)
                {
                    chunks[index - 1].Next = chunks[index];
                }
            }

            return new(chunks[0], 0, chunks[^1], parts[^1].Length);
        }
    }
}
