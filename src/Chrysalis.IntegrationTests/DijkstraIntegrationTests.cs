using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Network.Cbor.BlockFetch;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Following;
using Chrysalis.Network.Multiplexer;
using Xunit;
using Env = Chrysalis.IntegrationTests.IntegrationEnvironment;

namespace Chrysalis.IntegrationTests;

/// <summary>Explicit DijkstraNet probes and the public-network sync; never selected by an offline suite.</summary>
public sealed class DijkstraIntegrationTests
{
    internal const string Enabled = "CHRYSALIS_DIJKSTRA_PROBES";
    internal const string Relay = "CHRYSALIS_PUBLIC_RELAY";
    internal const string LeiosRelay = "CHRYSALIS_LEIOS_RELAY";

    /// <summary>Keeps every block and header in a contiguous window across the real fork.</summary>
    [IntegrationFact([Enabled, Env.Host, Env.Port, Env.Magic, Env.Output])]
    [Trait("Category", "Integration")]
    public async Task NodeToNodeSyncKeepsEveryBlockAcrossTheFork()
    {
        Assert.Equal("1", Env.Required(Enabled));
        Assert.Equal(6UL, Env.NetworkMagic);
        await DijkstraProbes.CaptureForkAsync();
    }

    /// <summary>Submits a Chrysalis-built Conway transaction and keeps the Dijkstra node's answer.</summary>
    [IntegrationFact([Enabled, Env.Socket, Env.Magic, Env.Cli, Env.NodeVersion, Env.Output, Env.WalletFile, Env.WalletAddress, Env.FundedOptIn])]
    [Trait("Category", "Integration")]
    public async Task ConwaySelfTransferKeepsTheDijkstraNodesAnswer()
    {
        Assert.Equal("1", Env.Required(Enabled));
        Assert.Equal(6UL, Env.NetworkMagic);
        Env.RequireFundedOptIn();
        await DijkstraProbes.SubmitConwayAsync();
    }

    /// <summary>Follows a public relay's tip for three new headers, then fetches that range and reads every block.</summary>
    [IntegrationFact([Relay, Env.Port, Env.Magic, Env.Output])]
    [Trait("Category", "Integration")]
    public async Task NewestBlocksOfAPublicNetworkDecode()
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(10));
        CancellationToken ct = deadline.Token;
        await using PeerClient peer = await PeerClient.OpenAsync(Env.Required(Relay), Env.NodeToNodePort, ct);
        await peer.StartAsync(Env.NetworkMagic, cancellationToken: ct);
        Point from = Assert.IsType<MessageIntersectFound>(await peer.ChainSync.FindIntersectionAsync([Point.Origin], ct)).Tip.Point;
        _ = Assert.IsType<MessageIntersectFound>(await peer.ChainSync.FindIntersectionAsync([from], ct));
        List<ChainPoint> headers = [];
        while (headers.Count < 3)
        {
            // The first answer rolls back to the intersection; a later rollback is a fork, and the range restarts at its point.
            MessageNextResponse? next = await peer.ChainSync.NextRequestAsync(ct);
            if (next is MessageRollBackward backward)
            {
                from = backward.Point;
                headers.Clear();
            }
            else if (next is N2NMessageRollForward forward)
            {
                headers.Add(Kept($"header-at-tip-{forward.Tip.BlockNumber}", forward.Payload.Raw, raw => ChainSyncHeader.Decode(raw).ExtractPoint()));
            }
        }
        // A fetched range is one chain, so its heights are consecutive from the block before the first header followed.
        ulong height = headers[0].BlockNumber - 1;
        List<string> blocks = [];
        // The end is the last header's own point: the tip a relay reports with a header can be the block before it.
        await peer.BlockFetch.RequestRangeAsync(from, Point.Specific(headers[^1].Slot, new(headers[^1].Hash)), ct);
        await foreach (BlockFetchMessage message in peer.BlockFetch.ReceiveBlockMessagesAsync(ct))
        {
            blocks.Add(Kept($"block-{height + (ulong)blocks.Count}", Assert.IsType<BlockBody>(message).Body.Value, ReadBlock));
        }
        await File.WriteAllLinesAsync(Path.Combine(Env.OutputDirectory, "blocks.txt"), blocks, ct);
        Assert.All(headers, header => Assert.Contains(blocks, block => block.EndsWith(Convert.ToHexStringLower(header.Hash), StringComparison.Ordinal)));
    }

    /// <summary>
    /// Follows a public Leios network (MusashiNet, magic 164) from its tip to a block with a Leios certificate, then again from the block before it
    /// on a new connection: both give the block with the transactions of its endorser block, byte for byte, each checked against the announcing
    /// header. The block is kept in the output folder.
    /// </summary>
    [IntegrationFact([LeiosRelay, Env.Port, Env.Magic, Env.Output])]
    [Trait("Category", "Integration")]
    public async Task ACertifiedBlockOfAPublicNetworkComesWithItsTransactions()
    {
        Assert.Equal(164UL, Env.NetworkMagic);
        using CancellationTokenSource deadline = new(TimeSpan.FromMinutes(30));
        CancellationToken ct = deadline.Token;
        (Point before, byte[] block) = await FollowToACertifiedBlockAsync(null, ct);
        await File.WriteAllBytesAsync(Path.Combine(Env.OutputDirectory, "certified-block.cbor"), block, ct);
        Assert.Equal(block, (await FollowToACertifiedBlockAsync(before, ct)).Block);
    }

    // On a new connection, a follow from the tip or from a point to the first block with a Leios certificate: the point before that block, and the block.
    private static async Task<(Point Before, byte[] Block)> FollowToACertifiedBlockAsync(Point? from, CancellationToken ct)
    {
        await using PeerClient peer = await PeerClient.OpenAsync(Env.Required(LeiosRelay), Env.NodeToNodePort, ct);
        await peer.StartAsync(Env.NetworkMagic, cancellationToken: ct);
        Assert.Equal(16, peer.NegotiatedVersion?.Value);
        Point before = from ?? Assert.IsType<MessageIntersectFound>(await peer.ChainSync.FindIntersectionAsync([Point.Origin], ct)).Tip.Point;
        await foreach (ChainEvent next in peer.Follow(before, ct))
        {
            switch (next)
            {
                case RollForward { Block: DijkstraBlock { Body.LeiosCertificate: not null } certified }:
                    Assert.NotEmpty(certified.Body.Transactions);
                    return (before, CborSerializer.Serialize(certified));
                case RollForward forward:
                    before = Point.Specific(forward.Block.Slot, forward.Block.Hash);
                    break;
                case RollBackward back:
                    before = back.Point;
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected chain event {next.GetType().Name}.");
            }
        }
        throw new InvalidOperationException("A follow does not end by itself.");
    }

    // The reads a consumer makes first: the era, the header, and each transaction's body, witnesses and auxiliary data.
    private static string ReadBlock(ReadOnlyMemory<byte> wire)
    {
        BlockWithEra block = CborSerializer.Deserialize<BlockWithEra>(wire);
        _ = block.Block.TransactionBodies.Select(body => (body.Inputs.Count(), body.Outputs.Count(), body.Fee)).ToArray();
        _ = block.Block.TransactionWitnessSets.Count();
        _ = block.Block.AuxiliaryDataSet();
        _ = block.Block.InvalidTransactions()?.Count;
        return $"{block.Era} {block.Block.Height} {block.Block.Slot} {block.Block.Hash}";
    }

    // Bytes that do not decode stay in the output directory, named for their place on the chain.
    private static T Kept<T>(string name, ReadOnlyMemory<byte> wire, Func<ReadOnlyMemory<byte>, T> read)
    {
        try { return read(wire); }
        catch
        {
            File.WriteAllBytes(Path.Combine(Env.OutputDirectory, name + ".cbor"), wire.ToArray());
            throw;
        }
    }
}
