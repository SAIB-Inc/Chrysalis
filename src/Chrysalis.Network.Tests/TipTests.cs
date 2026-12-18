using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.Common;
using Xunit;

namespace Chrysalis.Network.Tests;

/// <summary>
/// A chain-sync tip decoded from its wire bytes exposes its <see cref="Tip.Point"/> and the
/// <see cref="Tip.Slot"/> number of that point, which is null at origin.
/// </summary>
public sealed class TipTests
{
    // A 32-byte stand-in for a block header hash.
    private static readonly byte[] HashBytes =
        Convert.FromHexString("7EF942E6A670AF6310737E9230B22E11A4BB1AF69BED9AFFB09B1025B371D1CD");
    private static readonly BlockHash PointHash = new(HashBytes);

    [Fact]
    public void WireTip_ExposesPointAndSlot()
    {
        // Tip = [[slot, hash32], blockNo]: 82 [82 1A <slot=126025649> 5820 <32>] 1A <blockNo=4833413>.
        byte[] bytes = [0x82, 0x82, 0x1A, 0x07, 0x82, 0xFF, 0xB1, 0x58, 0x20, .. HashBytes, 0x1A, 0x00, 0x49, 0xC0, 0x85];

        Tip tip = CborSerializer.Deserialize<Tip>(bytes);

        SpecificPoint point = Assert.IsType<SpecificPoint>(tip.Point);
        Assert.Equal(126025649UL, point.Slot);
        Assert.Equal(PointHash, point.Hash);
        Assert.Equal(126025649UL, tip.Slot);
        Assert.Equal(4833413, tip.BlockNumber);
    }

    [Fact]
    public void OriginTip_HasNullSlot()
    {
        // Tip at origin = [[], 0]: 82 80 00.
        byte[] bytes = [0x82, 0x80, 0x00];

        Tip tip = CborSerializer.Deserialize<Tip>(bytes);

        _ = Assert.IsType<OriginPoint>(tip.Point);
        Assert.Null(tip.Slot);
        Assert.Equal(0, tip.BlockNumber);
    }
}
