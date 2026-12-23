using System.Buffers;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;
using Xunit;

namespace Chrysalis.Network.Tests;

public class MuxSegmentCodecLengthTests
{
    [Fact]
    public void Encode_PayloadLengthDiffersFromHeader_Throws()
    {
        MuxSegment segment = new(new MuxSegmentHeader(0, ProtocolType.BlockFetch, 5, false), new ReadOnlySequence<byte>(new byte[3]));

        _ = Assert.Throws<ArgumentException>(() => MuxSegmentCodec.Encode(segment));
    }
}
