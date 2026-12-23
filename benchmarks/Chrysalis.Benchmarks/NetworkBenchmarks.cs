using System.Buffers;
using BenchmarkDotNet.Attributes;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using SAIB.Cbor.Serialization;

namespace Chrysalis.Benchmarks;

/// <summary>Shows what it costs to decode one chain-sync header and its point, and to frame and unframe one multiplexer segment.</summary>
[MemoryDiagnoser]
public class NetworkBenchmarks
{
    private readonly byte[] headerMessage = HeaderMessage();
    private readonly MuxSegment segment = new(new(0, ProtocolType.NodeChainSync, 1024, false), new ReadOnlySequence<byte>(new byte[1024]));
    private readonly ChainSyncHeader header;

    public NetworkBenchmarks() => header = ChainSyncHeader.Decode(headerMessage);

    [Benchmark] public ChainSyncHeader DecodeHeader() => ChainSyncHeader.Decode(headerMessage);

    [Benchmark] public ChainPoint ExtractPoint() => header.ExtractPoint();

    [Benchmark]
    public ReadOnlySequence<byte> FrameAndUnframeSegment()
    {
        ReadOnlySequence<byte> wire = MuxSegmentCodec.Encode(segment);
        MuxSegmentHeader decoded = MuxSegmentCodec.DecodeHeader(wire);
        return wire.Slice(ProtocolConstants.SegmentHeaderSize, decoded.PayloadLength);
    }

    // The message of a Conway block's header in ChainSync: the era variant and the header as a tag 24 byte string.
    private static byte[] HeaderMessage()
    {
        ArrayBufferWriter<byte> output = new();
        CborWriter writer = new(output);
        writer.WriteBeginArray(2);
        writer.WriteUInt64(6);
        writer.WriteSemanticTag(24);
        writer.WriteByteString(CborSerializer.Deserialize<BlockWithEra>(Fixtures.Read("fixtures/block-00-139055739.cbor")).Block.Header.Raw.Span);
        writer.WriteEndArray(2);
        return output.WrittenSpan.ToArray();
    }
}
