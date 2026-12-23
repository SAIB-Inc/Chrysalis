using Chrysalis.Codec;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Xunit;
using BlockWithEra = Chrysalis.Codec.Types.Cardano.Core.BlockWithEra;

namespace Chrysalis.Network.Tests;

public sealed class BlockFetchSingleTests
{
    private static readonly byte[] StartBatch = [0x81, 0x02];
    private static readonly byte[] NoBlocks = [0x81, 0x03];
    private static readonly byte[] BatchDone = [0x81, 0x05];

    // The replayed peer answers whatever point is asked for.
    private static readonly Point Requested = Point.Specific(1UL, new BlockHash(new byte[32]));

    [Fact]
    public async Task APeerWithoutTheBlockGivesNull()
    {
        using ProtocolReplay replay = new(ProtocolType.BlockFetch, NoBlocks);
        BlockFetch fetch = new(replay.Channel);

        BlockWithEra? block = await fetch.FetchSingleAsync<BlockWithEra>(Requested, TestContext.Current.CancellationToken);

        Assert.Null(block);
        Assert.Equal(BlockFetchState.Idle, fetch.State);
    }

    [Fact]
    public async Task APeerWithTheBlockGivesThatBlock()
    {
        FollowTests.Wire wire = FollowTests.Wire.Load();
        using ProtocolReplay replay = new(ProtocolType.BlockFetch, StartBatch, wire.BodyA, BatchDone);
        BlockFetch fetch = new(replay.Channel);

        BlockWithEra? block = await fetch.FetchSingleAsync<BlockWithEra>(Requested, TestContext.Current.CancellationToken);

        BlockWithEra found = Assert.NotNull(block);
        Assert.Equal(wire.PointA, $"{found.Block.Slot}/{Convert.ToHexStringLower(found.Block.Hash.ToArray())}");
        Assert.Equal(BlockFetchState.Idle, fetch.State);
    }
}
