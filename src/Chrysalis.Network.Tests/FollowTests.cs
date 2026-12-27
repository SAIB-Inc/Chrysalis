using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.BlockFetch;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Core;
using Chrysalis.Network.Following;
using Chrysalis.Network.Multiplexer;
using Xunit;
using BlockWithEra = Chrysalis.Codec.Types.Cardano.Core.BlockWithEra;
using DijkstraBlock = Chrysalis.Codec.Types.Cardano.Core.DijkstraBlock;
using ProtocolType = Chrysalis.Network.Core.ProtocolType;

namespace Chrysalis.Network.Tests;

public sealed class FollowTests
{
    private const ulong AnchorSlot = 139_055_739;
    private const string AnchorHash = "e5c46f069110d4f8d00a126fd06a783c0eb0a72fe4b9b60be3b3701b1d0b538b";
    private const string AnchorText = "139055739/" + AnchorHash;
    private const string MainnetAnchorSlot = "203130896";

    private static readonly Point Anchor = Point.Specific(AnchorSlot, new BlockHash(Convert.FromHexString(AnchorHash)));
    private static readonly byte[] AwaitReply = [0x81, 0x01];
    private static readonly byte[] StartBatch = [0x81, 0x02];
    private static readonly byte[] NoBlocks = [0x81, 0x03];
    private static readonly byte[] BatchDone = [0x81, 0x05];

    [Fact]
    public async Task AFollowFromAPointTheNodeDoesNotHaveFailsOnItsFirstMove()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using NodeClient client = await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        _ = Assert.Throws<ArgumentNullException>(() => client.Follow(null!, CancellationToken.None));
        byte[] notFound = [0x82, 0x06, .. TipOf(wire.HeaderA)];
        await FeedAsync(bearer, client.ChainSync.Protocol, notFound, wire.Found, wire.Rollback);

        await using (IAsyncEnumerator<ChainEvent> missing = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None))
        {
            InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(missing));
            Assert.Equal("The node does not have the point to follow from on its chain.", refusal.Message);
            // A later move fails alike, from the same failure.
            Assert.Same(refusal, await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(missing)));
            // One intersect request and no chain-sync request for a block.
            Assert.Equal([$"intersect {AnchorText}"], Sent(bearer));
        }

        await using IAsyncEnumerator<ChainEvent> again = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);
        RollBackward back = Assert.IsType<RollBackward>(await NextAsync(again));
        Assert.Equal(AnchorText, ShowPoint(back.Point));
    }

    [Fact]
    public async Task ANodeAndAPeerFollowYieldTheSameBlocksAndRollbacks()
    {
        Wire wire = Wire.Load();
        List<ChainEvent> fromNode = [];
        using (SendBearer bearer = new())
        {
            await using NodeClient client = await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
            await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback, NodeForward(wire.BodyA, wire.HeaderA), NodeForward(wire.BodyB, wire.HeaderB), wire.RollbackA, AwaitReply, NodeForward(wire.BodyB, WithTip(wire.HeaderB, 0x52)));
            await using IAsyncEnumerator<ChainEvent> events = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);
            for (int count = 0; count < 5; count++)
            {
                fromNode.Add(await NextAsync(events));
            }
            List<string> expected = [$"intersect {AnchorText}", .. Enumerable.Repeat("next", 5)];
            Assert.Equal(expected, Sent(bearer));
        }

        List<ChainEvent> fromPeer = [];
        using (SendBearer bearer = new())
        {
            await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
            await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback, wire.HeaderA, wire.HeaderB, wire.RollbackA, AwaitReply, WithTip(wire.HeaderB, 0x52), AwaitReply);
            await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch, wire.BodyA, wire.BodyB, BatchDone, StartBatch, wire.BodyB, BatchDone);
            await using ChainFollower follow = new(client.ChainSync, client.BlockFetch, Anchor, 3, CancellationToken.None);
            await using IAsyncEnumerator<ChainEvent> events = follow.GetAsyncEnumerator(CancellationToken.None);
            for (int count = 0; count < 5; count++)
            {
                fromPeer.Add(await NextAsync(events));
            }
            // The rollback to A arrives with A and B queued and triggers the first range; the last await triggers the second.
            // Awaiting does not free credit: only two batches of requests go out.
            List<string> expected = [$"intersect {AnchorText}", .. Enumerable.Repeat("next", 6), $"range {wire.PointA} {wire.PointB}", $"range {wire.PointB} {wire.PointB}"];
            Assert.Equal(expected, Sent(bearer));
        }

        List<string> described = [.. fromNode.Select(DescribeEvent)];
        List<string> peerDescribed = [.. fromPeer.Select(DescribeEvent)];
        Assert.Equal(described, peerDescribed);
        _ = Assert.IsType<RollBackward>(fromNode[0]);
        Assert.StartsWith($"back {AnchorText} ", described[0], StringComparison.Ordinal);
        Assert.StartsWith($"forward {wire.PointA} ", described[1], StringComparison.Ordinal);
        Assert.StartsWith($"forward {wire.PointB} ", described[2], StringComparison.Ordinal);
        Assert.StartsWith($"back {wire.PointA} ", described[3], StringComparison.Ordinal);
        Assert.StartsWith($"forward {wire.PointB} ", described[4], StringComparison.Ordinal);
        HashSet<string> tips = [.. fromNode.Select(item => ShowTip(item switch { RollBackward back => back.Tip, RollForward forward => forward.Tip, _ => throw new InvalidOperationException("A chain event is a roll forward or a roll backward.") }))];
        Assert.Equal(5, tips.Count);
        RollForward first = Assert.IsType<RollForward>(fromNode[1]);
        RollForward second = Assert.IsType<RollForward>(fromNode[2]);
        Assert.Equal(Convert.FromHexString(AnchorHash), first.Block.Header.HeaderBody.PrevHash!.Value.ToArray());
        Assert.Equal(first.Block.Hash.ToArray(), second.Block.Header.HeaderBody.PrevHash!.Value.ToArray());
    }

    [Theory]
    [InlineData("none")]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("other")]
    public async Task APeerRangeThatDoesNotMatchItsHeadersFailsTheFollow(string kind)
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        byte[][] blocks = kind switch
        {
            "none" => [NoBlocks],
            "short" => [StartBatch, wire.BodyA, BatchDone],
            "long" => [StartBatch, wire.BodyA, wire.BodyB, wire.BodyA, BatchDone],
            "other" => [StartBatch, wire.BodyB, wire.BodyA, BatchDone],
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback, wire.HeaderA, wire.HeaderB);
        await FeedAsync(bearer, ProtocolType.BlockFetch, blocks);
        await using ChainFollower follow = new(client.ChainSync, client.BlockFetch, Anchor, 2, CancellationToken.None);
        await using IAsyncEnumerator<ChainEvent> events = follow.GetAsyncEnumerator(CancellationToken.None);

        _ = Assert.IsType<RollBackward>(await NextAsync(events));
        if (kind is "short" or "long")
        {
            Assert.StartsWith($"forward {wire.PointA} ", DescribeEvent(await NextAsync(events)), StringComparison.Ordinal);
        }
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(events));
        Assert.Contains(kind switch { "none" => "2 short of the blocks it announced", "short" => "1 short of the blocks it announced", "other" => "a block other than the one it announced", _ => "more blocks than the range asked for" }, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABlockOfAnUnknownEraFailsTheFollow()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using NodeClient client = await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        byte[] unknownEra = [0x83, 0x02, 0xd8, 0x18, 0x43, 0x82, 0x09, 0x80, .. TipOf(wire.HeaderA)];
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback, unknownEra);
        await using IAsyncEnumerator<ChainEvent> events = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);

        _ = Assert.IsType<RollBackward>(await NextAsync(events));
        _ = await Assert.ThrowsAsync<Codec.Types.Cardano.Core.UnknownEraException>(() => NextAsync(events));
    }

    [Fact]
    public async Task AConnectionThatEndsFailsTheFollowWithItsCause()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using NodeClient client = await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        ProtocolType chain = client.ChainSync.Protocol;
        await FeedAsync(bearer, chain, wire.Found, wire.Rollback);
        await using IAsyncEnumerator<ChainEvent> events = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);

        _ = Assert.IsType<RollBackward>(await NextAsync(events));
        // A segment that announces 88 bytes and brings 10, then the end of the input.
        byte[] partial = new byte[ProtocolConstants.SegmentHeaderSize + 10];
        MuxSegmentCodec.WriteHeader(partial, 0, chain, 88, true);
        _ = await bearer.Input.WriteAsync(partial, CancellationToken.None);
        await bearer.Input.CompleteAsync();
        ConnectionClosedException closed = await Assert.ThrowsAsync<ConnectionClosedException>(() => NextAsync(events));
        _ = Assert.IsType<EndOfStreamException>(closed.InnerException);
    }

    [Fact]
    public async Task ACancelledMoveLeavesTheHandlerOwedOnlyWhenAReplyIsOwed()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using NodeClient client = await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), CancellationToken.None);
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback);

        // (a) A token cancelled before the first move sends nothing and leaves nothing owed.
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        await using (IAsyncEnumerator<ChainEvent> before = client.Follow(Anchor, cancelled.Token).GetAsyncEnumerator(CancellationToken.None))
        {
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NextAsync(before));
            Assert.Empty(Sent(bearer));
        }

        // (b) A move cancelled through the follow's own token while the node owes the reply: the reply to the next request is withheld.
        using CancellationTokenSource outer = new();
        using CancellationTokenSource inner = new();
        await using (IAsyncEnumerator<ChainEvent> pending = client.Follow(Anchor, outer.Token).GetAsyncEnumerator(inner.Token))
        {
            _ = Assert.IsType<RollBackward>(await NextAsync(pending));
            int requests = Sent(bearer).Count(line => line == "next");
            TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
            bearer.Output.OnAdvance = () =>
            {
                if (Sent(bearer).Count(line => line == "next") > requests)
                {
                    _ = asked.TrySetResult();
                }
            };
            Task<ChainEvent> second = NextAsync(pending);
            await asked.Task.WaitAsync(PeerWire.Deadline, CancellationToken.None);
            await outer.CancelAsync();
            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            bearer.Output.OnAdvance = null;
        }

        // (c) The handler is still owed a reply: the next follow is refused, writes nothing, and the connection stays up.
        int length = bearer.Output.Bytes.Length;
        await using (IAsyncEnumerator<ChainEvent> refused = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None))
        {
            InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(refused));
            Assert.StartsWith("Another request on this protocol has not finished", refusal.Message, StringComparison.Ordinal);
        }
        Assert.Equal(length, bearer.Output.Bytes.Length);
        Assert.False(client.Completion.IsCompleted);
    }

    [Fact]
    public async Task ARefusedFollowMovesOnceTheFollowHoldingTheProtocolIsDisposed()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using NodeClient client = await ReplyLimitTests.StartedNodeAsync(bearer, new ManualClock(), TestContext.Current.CancellationToken);
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback, wire.Found, wire.Rollback);
        await using IAsyncEnumerator<ChainEvent> waiting = client.Follow(Anchor, TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        await using (IAsyncEnumerator<ChainEvent> first = client.Follow(Anchor, TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken))
        {
            _ = Assert.IsType<RollBackward>(await NextAsync(first));
            InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(waiting));
            Assert.StartsWith("Another request on this protocol has not finished", refusal.Message, StringComparison.Ordinal);
        }

        // The refusal is not kept: once the first follow is disposed, the same enumerator takes the protocol and follows.
        _ = Assert.IsType<RollBackward>(await NextAsync(waiting));
        List<string> expected = [$"intersect {AnchorText}", "next", $"intersect {AnchorText}", "next"];
        Assert.Equal(expected, Sent(bearer));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFollowLeftInsideARangeIsRefusedUntilThePeerOwesItNothing(bool batchDone)
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        ProtocolType chain = client.ChainSync.Protocol;
        await FeedAsync(bearer, chain, wire.Found, wire.Rollback, wire.HeaderA);
        await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch, wire.BodyA);
        if (batchDone)
        {
            await FeedAsync(bearer, ProtocolType.BlockFetch, BatchDone);
        }
        using CancellationTokenSource leave = new();
        // Window 1: the one header is fetched as soon as it arrives. The constructor's token is none; only the enumerator's can cancel.
        await using ChainFollower follow = new(client.ChainSync, client.BlockFetch, Anchor, 1, CancellationToken.None);

        await using (IAsyncEnumerator<ChainEvent> inside = follow.GetAsyncEnumerator(batchDone ? CancellationToken.None : leave.Token))
        {
            _ = Assert.IsType<RollBackward>(await NextAsync(inside));
            if (batchDone)
            {
                Assert.StartsWith($"forward {wire.PointA} ", DescribeEvent(await NextAsync(inside)), StringComparison.Ordinal);
                bearer.Output.Clear();
                await using IAsyncEnumerator<ChainEvent> second = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);
                _ = await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(second));
                Assert.Empty(bearer.Output.Bytes);
            }
            else
            {
                TaskCompletionSource asked = new(TaskCreationOptions.RunContinuationsAsynchronously);
                bearer.Output.OnAdvance = () =>
                {
                    if (Sent(bearer).Any(line => line.StartsWith("range", StringComparison.Ordinal)))
                    {
                        _ = asked.TrySetResult();
                    }
                };
                Task<ChainEvent> move = NextAsync(inside);
                await asked.Task.WaitAsync(PeerWire.Deadline, CancellationToken.None);
                await leave.CancelAsync();
                _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
                bearer.Output.OnAdvance = null;
            }
        }

        bearer.Output.Clear();
        if (!batchDone)
        {
            await using IAsyncEnumerator<ChainEvent> refused = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);
            _ = await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(refused));
            Assert.Empty(bearer.Output.Bytes);
            return;
        }

        // Nothing is owed any more: a third follow goes through, with the public peer window of 32 requests.
        await FeedAsync(bearer, chain, wire.Found, wire.Rollback);
        await using IAsyncEnumerator<ChainEvent> third = client.Follow(Anchor, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None);
        _ = Assert.IsType<RollBackward>(await NextAsync(third));
        List<string> expected = [$"intersect {AnchorText}", .. Enumerable.Repeat("next", 32)];
        Assert.Equal(expected, Sent(bearer));
    }

    // Two synthetic Dijkstra blocks after Preprod's anchor: A announces an endorser block of the ledger's golden transaction and B carries its
    // certificate (LeiosFetchTests). From A, the first header is B's and no header of the follow announces its endorser block, so the range
    // starts one block early, at A, which is not yielded. At a chain's tip each block comes alone, so A and B come in two ranges: B's range
    // starts at B and takes the endorser block from A, the block yielded before it.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ACertifiedBlockIsFollowedWithItsTransactions(bool fromA, bool apart)
    {
        Wire wire = Wire.Load();
        (byte[] headerA, byte[] headerB, byte[] bodyA, byte[] bodyB, byte[] rollbackA, Point a, Point b) = Certified(wire);
        byte[] transaction = LeiosFetchTests.GoldenTransaction();
        byte[][] chain = fromA ? [wire.Found, rollbackA, headerB, AwaitReply] : apart ? [wire.Found, wire.Rollback, headerA, AwaitReply, headerB, AwaitReply] : [wire.Found, wire.Rollback, headerA, headerB, AwaitReply];
        byte[][] blocks = apart ? [StartBatch, bodyA, BatchDone, StartBatch, bodyB, BatchDone] : [StartBatch, bodyA, bodyB, BatchDone];
        string[] ranges = apart ? [$"range {ShowPoint(a)} {ShowPoint(a)}", $"range {ShowPoint(b)} {ShowPoint(b)}"] : [$"range {ShowPoint(a)} {ShowPoint(b)}"];
        string from = fromA ? ShowPoint(a) : AnchorText;
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), TestContext.Current.CancellationToken, "83011084182af500f4");
        await FeedAsync(bearer, client.ChainSync.Protocol, chain);
        await FeedAsync(bearer, ProtocolType.BlockFetch, blocks);
        await FeedAsync(bearer, ProtocolType.LeiosFetch, [0x82, 0x02, .. LeiosFetchTests.Tagged(LeiosFetchTests.EndorserBlockOfTheGolden())], [0x82, 0x04, 0x81, .. LeiosFetchTests.Tagged(transaction)]);
        await using IAsyncEnumerator<ChainEvent> events = client.Follow(fromA ? a : Anchor, TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        Assert.StartsWith($"back {from} ", DescribeEvent(await NextAsync(events)), StringComparison.Ordinal);
        if (!fromA) { Assert.StartsWith($"forward {ShowPoint(a)} ", DescribeEvent(await NextAsync(events)), StringComparison.Ordinal); }
        RollForward certified = Assert.IsType<RollForward>(await NextAsync(events));

        Assert.StartsWith($"forward {ShowPoint(b)} ", DescribeEvent(certified), StringComparison.Ordinal);
        DijkstraBlock block = Assert.IsType<DijkstraBlock>(certified.Block.Value);
        Assert.Equal(transaction, Assert.Single(block.Body.Transactions).Raw.ToArray());
        Assert.Equal([$"intersect {from}", .. Enumerable.Repeat("next", 32), .. ranges, "leios 1", "leios 3"], Sent(bearer));
    }

    // After B the peer rolls back to A and sends B again. The rollback forgets B, so B's range starts at A once more, which is not yielded,
    // and B takes the endorser block from A; with B kept as the block before, B would be asked for alone and refused.
    [Fact]
    public async Task ACertifiedBlockAfterARollbackIsFollowedWithItsTransactions()
    {
        Wire wire = Wire.Load();
        (_, byte[] headerB, byte[] bodyA, byte[] bodyB, byte[] rollbackA, Point a, Point b) = Certified(wire);
        byte[] transaction = LeiosFetchTests.GoldenTransaction();
        byte[] endorser = [0x82, 0x02, .. LeiosFetchTests.Tagged(LeiosFetchTests.EndorserBlockOfTheGolden())];
        byte[] transactions = [0x82, 0x04, 0x81, .. LeiosFetchTests.Tagged(transaction)];
        string range = $"range {ShowPoint(a)} {ShowPoint(b)}";
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), TestContext.Current.CancellationToken, "83011084182af500f4");
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, rollbackA, headerB, AwaitReply, rollbackA, headerB, AwaitReply);
        await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch, bodyA, bodyB, BatchDone, StartBatch, bodyA, bodyB, BatchDone);
        await FeedAsync(bearer, ProtocolType.LeiosFetch, endorser, transactions, endorser, transactions);
        await using IAsyncEnumerator<ChainEvent> events = client.Follow(a, TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        Assert.StartsWith($"back {ShowPoint(a)} ", DescribeEvent(await NextAsync(events)), StringComparison.Ordinal);
        Assert.StartsWith($"forward {ShowPoint(b)} ", DescribeEvent(await NextAsync(events)), StringComparison.Ordinal);
        Assert.StartsWith($"back {ShowPoint(a)} ", DescribeEvent(await NextAsync(events)), StringComparison.Ordinal);
        RollForward certified = Assert.IsType<RollForward>(await NextAsync(events));

        Assert.StartsWith($"forward {ShowPoint(b)} ", DescribeEvent(certified), StringComparison.Ordinal);
        DijkstraBlock block = Assert.IsType<DijkstraBlock>(certified.Block.Value);
        Assert.Equal(transaction, Assert.Single(block.Body.Transactions).Raw.ToArray());
        Assert.Equal([$"intersect {ShowPoint(a)}", .. Enumerable.Repeat("next", 32), range, "leios 1", "leios 3", range, "leios 1", "leios 3"], Sent(bearer));
    }

    // A peer below node-to-node 16 does not serve the endorser block, so the follow fails where it gave an empty block; and a block before a
    // certified one must announce its endorser block (ouroboros-consensus Leios/Protocol.hs:114-117). Nothing is asked for on Leios fetch.
    [Theory]
    [InlineData("83010e84182af500f4", true, "version 16")]
    [InlineData("83011084182af500f4", false, "announced no endorser block")]
    public async Task ACertifiedBlockWithoutItsEndorserBlockFailsTheFollow(string accept, bool announced, string message)
    {
        Wire wire = Wire.Load();
        (byte[] headerA, byte[] headerB, byte[] bodyA, byte[] bodyB, _, Point a, _) = Certified(wire, announced);
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), TestContext.Current.CancellationToken, accept);
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback, headerA, headerB, AwaitReply);
        await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch, bodyA, bodyB, BatchDone);
        await using IAsyncEnumerator<ChainEvent> events = client.Follow(Anchor, TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        _ = Assert.IsType<RollBackward>(await NextAsync(events));
        Assert.StartsWith($"forward {ShowPoint(a)} ", DescribeEvent(await NextAsync(events)), StringComparison.Ordinal);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => NextAsync(events));
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Sent(bearer), line => line.StartsWith("leios ", StringComparison.Ordinal));
    }

    /// <summary>The chain-sync and block-fetch messages of A, which announces an endorser block or none, and of B; a rollback to A; their points.</summary>
    private static (byte[] HeaderA, byte[] HeaderB, byte[] BodyA, byte[] BodyB, byte[] RollbackA, Point A, Point B) Certified(Wire wire, bool announced = true)
    {
        byte[] a = LeiosFetchTests.Header(139_055_800, Convert.FromHexString(AnchorHash), false, announced ? LeiosFetchTests.EndorserBlockOfTheGolden() : null);
        byte[] b = LeiosFetchTests.Header(139_055_820, LeiosFetchTests.HashOf(a), true, null);
        byte[] rollbackA = [.. wire.RollbackA];
        BinaryPrimitives.WriteUInt32BigEndian(rollbackA.AsSpan(4), 139_055_800);
        LeiosFetchTests.HashOf(a).CopyTo(rollbackA, 10);
        return (Announce(a), Announce(b), Body(a, false), Body(b, true), rollbackA,
            Point.Specific(139_055_800, new BlockHash(LeiosFetchTests.HashOf(a))), Point.Specific(139_055_820, new BlockHash(LeiosFetchTests.HashOf(b))));

        byte[] Announce(byte[] header) => [0x83, 0x02, 0x82, 0x07, .. LeiosFetchTests.Tagged(header), .. TipOf(wire.HeaderA)];
        static byte[] Body(byte[] header, bool certified) => [0x82, 0x04, .. LeiosFetchTests.Tagged([0x82, 0x08, .. LeiosFetchTests.BlockOf(header, certified)])];
    }

    [Theory]
    [InlineData("messages")]
    [InlineData("blocks")]
    public async Task ARangeLeftEarlyIsDrainedAndTheNextRangeIsFetched(string loop)
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch, wire.BodyA, wire.BodyB, BatchDone, StartBatch, wire.BodyB, BatchDone);

        await using (IAsyncEnumerator<string> early = ReadRangeAsync(client, loop, CancellationToken.None).GetAsyncEnumerator(CancellationToken.None))
        {
            Assert.True(await early.MoveNextAsync());
        }

        List<string> second = [];
        await foreach (string block in ReadRangeAsync(client, loop, CancellationToken.None))
        {
            second.Add(block);
        }
        Assert.Equal([wire.PointB], second);
    }

    [Theory]
    [InlineData("messages")]
    [InlineData("blocks")]
    public async Task ARangeCancelledMidwayIsNotReadAgainAndRefusesTheNextRange(string loop)
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch, wire.BodyA, wire.BodyB, BatchDone);
        using CancellationTokenSource cancel = new();

        await using (IAsyncEnumerator<string> midway = ReadRangeAsync(client, loop, cancel.Token).GetAsyncEnumerator(CancellationToken.None))
        {
            Assert.True(await midway.MoveNextAsync());
            await cancel.CancelAsync();
        }

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => client.BlockFetch.RequestRangeAsync(Anchor, Anchor, CancellationToken.None));
        Assert.Contains("BlockFetch", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFollowLeftBetweenTheBlocksOfARangeDoesNotReadTheRest()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.Found, wire.Rollback, wire.HeaderA, wire.HeaderB);
        await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch, wire.BodyA, wire.BodyB, BatchDone);
        await using ChainFollower follow = new(client.ChainSync, client.BlockFetch, Anchor, 2, CancellationToken.None);

        await using (IAsyncEnumerator<ChainEvent> inside = follow.GetAsyncEnumerator(CancellationToken.None))
        {
            _ = Assert.IsType<RollBackward>(await NextAsync(inside));
            Assert.StartsWith($"forward {wire.PointA} ", DescribeEvent(await NextAsync(inside)), StringComparison.Ordinal);
        }

        Assert.Equal(MiniProtocols.BlockFetchState.Streaming, client.BlockFetch.State);
    }

    [Theory]
    [InlineData("FindIntersection")]
    [InlineData("NextRequest")]
    [InlineData("Done")]
    public async Task APipelinedReplyOwedRefusesTheCall(string call)
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await client.ChainSync.SendNextRequestBatchAsync(2, CancellationToken.None);
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.HeaderA);
        bearer.Output.Clear();
        Task Call() => call switch
        {
            "FindIntersection" => client.ChainSync.FindIntersectionAsync([Anchor], CancellationToken.None),
            "NextRequest" => client.ChainSync.NextRequestAsync(CancellationToken.None),
            _ => client.ChainSync.DoneAsync(CancellationToken.None)
        };

        _ = await Assert.ThrowsAsync<InvalidOperationException>(Call);
        Assert.Empty(bearer.Output.Bytes);
    }

    [Fact]
    public async Task AFindIntersectionAnsweredByARollIsRefused()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await FeedAsync(bearer, client.ChainSync.Protocol, wire.HeaderA);

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ChainSync.FindIntersectionAsync([Anchor], CancellationToken.None));
    }

    [Fact]
    public async Task OwedRepliesReceivedFreeFindIntersection()
    {
        Wire wire = Wire.Load();
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        await client.ChainSync.SendNextRequestBatchAsync(2, CancellationToken.None);
        await FeedAsync(bearer, client.ChainSync.Protocol, AwaitReply, wire.HeaderA, wire.HeaderB, wire.Found);
        for (int count = 0; count < 3; count++)
        {
            _ = await client.ChainSync.ReceiveNextResponseAsync(CancellationToken.None);
        }

        _ = Assert.IsType<MessageIntersectFound>(await client.ChainSync.FindIntersectionAsync([Anchor], CancellationToken.None));
    }

    [Fact]
    [Trait("Category", "Integration")]
    [Trait("Corpus", "FollowReplay")]
    public async Task MainnetCaptureIsFollowedBlockForBlock()
    {
        string? root = Environment.GetEnvironmentVariable("CHRYSALIS_MAINNET_CORPUS");
        Assert.False(string.IsNullOrWhiteSpace(root), "Set CHRYSALIS_MAINNET_CORPUS to the verified public capture.");
        byte[] index = await VerifiedAsync(Path.Combine(root!, "corpus.json"), "2794807d0226dc2a8cfa69f71ddb55eecc266b893a0e6de57c9177b80e017935");
        byte[] wire = await VerifiedAsync(Path.Combine(root!, "server-to-client.bin"), "01007e6529e417bd252f91031fdf6f81afd8df300e744a8694754c11cf307e44");
        byte[] range = await VerifiedAsync(Path.Combine(root!, "range.json"), "9712ca474b9c72371705f07e3b84a16ad38e1079f23d26b8e49515f87226af08");
        using JsonDocument corpus = JsonDocument.Parse(index);
        using JsonDocument want = JsonDocument.Parse(range);
        string anchorHash = want.RootElement.GetProperty("Anchor").GetProperty("Hash").GetString()!;
        JsonElement blocks = want.RootElement.GetProperty("Blocks");

        // The 1,000 header segments as recorded; the bodies are cut from the joined payloads of the recorded body frames.
        List<ReadOnlyMemory<byte>> headers = [.. corpus.RootElement.GetProperty("headers").EnumerateArray()
            .Select(header => wire.AsMemory(header.GetProperty("offset").GetInt32(), header.GetProperty("length").GetInt32()))];
        ArrayBufferWriter<byte> payload = new();
        foreach (JsonElement group in corpus.RootElement.GetProperty("bodies").EnumerateArray())
        {
            foreach (JsonElement frame in group.EnumerateArray())
            {
                payload.Write(wire.AsSpan(frame.GetProperty("offset").GetInt32() + ProtocolConstants.SegmentHeaderSize, frame.GetProperty("length").GetInt32() - ProtocolConstants.SegmentHeaderSize));
            }
        }
        ReadOnlyMemory<byte> messages = payload.WrittenMemory;
        _ = Assert.IsType<StartBatch>(BlockFetchMessage.Read(messages, out int consumed));
        messages = messages[consumed..];
        List<byte[]> bodies = [];
        for (int count = 0; count < headers.Count; count++)
        {
            _ = Assert.IsType<BlockBody>(BlockFetchMessage.Read(messages, out consumed));
            bodies.Add(messages[..consumed].ToArray());
            messages = messages[consumed..];
        }

        using CancellationTokenSource guard = new(TimeSpan.FromSeconds(60));
        using SendBearer bearer = new();
        await using PeerClient client = await ConnectionLifecycleTests.StartedPeerAsync(bearer, new ManualClock(), CancellationToken.None);
        ProtocolType chain = client.ChainSync.Protocol;

        async Task ReplayAsync()
        {
            _ = await bearer.Input.WriteAsync(wire.AsMemory(20, 192), guard.Token);
            for (int first = 0; first < headers.Count; first += 32)
            {
                int last = Math.Min(first + 32, headers.Count);
                for (int at = first; at < last; at++)
                {
                    _ = await bearer.Input.WriteAsync(headers[at], guard.Token);
                }
                if (last - first < 32)
                {
                    await FeedAsync(bearer, chain, AwaitReply);
                }
                await FeedAsync(bearer, ProtocolType.BlockFetch, StartBatch);
                for (int at = first; at < last; at++)
                {
                    await FeedAsync(bearer, ProtocolType.BlockFetch, bodies[at]);
                }
                await FeedAsync(bearer, ProtocolType.BlockFetch, BatchDone);
            }
        }

        Task replay = ReplayAsync();
        Point from = Point.Specific(203_130_896, new BlockHash(Convert.FromHexString(anchorHash)));
        await using IAsyncEnumerator<ChainEvent> events = client.Follow(from, guard.Token).GetAsyncEnumerator(guard.Token);
        RollBackward start = Assert.IsType<RollBackward>(await NextAsync(events));
        Assert.Equal($"{MainnetAnchorSlot}/{anchorHash}", ShowPoint(start.Point));
        string previous = anchorHash;
        for (int at = 0; at < blocks.GetArrayLength(); at++)
        {
            RollForward forward = Assert.IsType<RollForward>(await NextAsync(events));
            string hash = Convert.ToHexStringLower(forward.Block.Hash.ToArray());
            Assert.Equal(blocks[at].GetProperty("Slot").GetUInt64(), forward.Block.Slot);
            Assert.Equal(blocks[at].GetProperty("Hash").GetString(), hash);
            Assert.Equal(previous, Convert.ToHexStringLower(forward.Block.Header.HeaderBody.PrevHash!.Value.ToArray()));
            previous = hash;
        }
        await replay.WaitAsync(PeerWire.Deadline, CancellationToken.None);
    }

    private static async Task<byte[]> VerifiedAsync(string path, string sha256)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path, CancellationToken.None);
        Assert.Equal(sha256, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        return bytes;
    }

    /// <summary>Writes each payload as responder segments of at most the send size, one write per segment, before the client asks.</summary>
    internal static async Task FeedAsync(SendBearer bearer, ProtocolType protocol, params byte[][] payloads)
    {
        foreach (byte[] payload in payloads)
        {
            for (int offset = 0; offset < payload.Length; offset += ProtocolConstants.SendSegmentPayloadLength)
            {
                await PeerWire.ReplyAsync(bearer, protocol, payload[offset..Math.Min(payload.Length, offset + ProtocolConstants.SendSegmentPayloadLength)]);
            }
        }
    }

    /// <summary>One move, under the hang guard; the event it reached.</summary>
    private static async Task<ChainEvent> NextAsync(IAsyncEnumerator<ChainEvent> events)
    {
        Assert.True(await events.MoveNextAsync().AsTask().WaitAsync(PeerWire.Deadline, CancellationToken.None));
        return events.Current;
    }

    private static async IAsyncEnumerable<string> ReadRangeAsync(PeerClient client, string loop, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (loop == "messages")
        {
            await client.BlockFetch.RequestRangeAsync(Anchor, Anchor, cancellationToken);
            await foreach (BlockFetchMessage message in client.BlockFetch.ReceiveBlockMessagesAsync(cancellationToken))
            {
                yield return ShowBlock(CborSerializer.Deserialize<BlockWithEra>(Assert.IsType<BlockBody>(message).Body.Value));
            }
        }
        else
        {
            await foreach (BlockWithEra block in client.BlockFetch.FetchRangeAsync<BlockWithEra>(Anchor, Anchor, cancellationToken))
            {
                yield return ShowBlock(block);
            }
        }
    }

    /// <summary>What the client wrote on the chain-sync, block-fetch and Leios fetch protocols, in order, one line per segment.</summary>
    private static List<string> Sent(SendBearer bearer) =>
        [.. SegmentSplitTests.Frames(bearer.Output.Bytes)
            .Where(frame => frame.Header.ProtocolId != ProtocolType.Handshake)
            .Select(frame => DescribeWrite(frame.Header.ProtocolId, frame.Payload))];

    private static string DescribeWrite(ProtocolType protocol, byte[] payload)
    {
        if (Convert.ToHexStringLower(payload) == "8100")
        {
            return "next";
        }
        if (protocol == ProtocolType.BlockFetch)
        {
            RequestRange range = Assert.IsType<RequestRange>(CborSerializer.Deserialize<BlockFetchMessage>(payload));
            return $"range {ShowPoint(range.From)} {ShowPoint(range.To)}";
        }
        if (protocol == ProtocolType.LeiosFetch)
        {
            return $"leios {payload[1]}";
        }
        MessageFindIntersect find = Assert.IsType<MessageFindIntersect>(CborSerializer.Deserialize<ChainSyncMessage>(payload));
        return $"intersect {string.Join(',', find.Points.Select(ShowPoint))}";
    }

    private static string DescribeEvent(ChainEvent chainEvent) => chainEvent switch
    {
        RollBackward back => $"back {ShowPoint(back.Point)} tip {ShowTip(back.Tip)}",
        RollForward forward => $"forward {forward.Block.Slot}/{Convert.ToHexStringLower(forward.Block.Hash.ToArray())} tip {ShowTip(forward.Tip)}",
        _ => throw new ArgumentException("Unknown chain event.", nameof(chainEvent))
    };

    private static string ShowPoint(Point point) => point switch
    {
        SpecificPoint specific => $"{specific.Slot}/{Convert.ToHexStringLower(specific.Hash.ToArray())}",
        OriginPoint => "origin",
        _ => throw new ArgumentException("Unknown point.", nameof(point))
    };

    private static string ShowPoint(ChainPoint point) => $"{point.Slot}/{Convert.ToHexStringLower(point.Hash)}";

    private static string ShowTip(Tip tip) => $"{ShowPoint(tip.Point)}#{tip.BlockNumber}";

    private static string ShowBlock(BlockWithEra block) => $"{block.Block.Slot}/{Convert.ToHexStringLower(block.Block.Hash.ToArray())}";

    /// <summary>The last 46 bytes of a chain-sync reply: the node's tip.</summary>
    private static byte[] TipOf(byte[] reply) => reply[^46..];

    /// <summary>The same reply under another tip: the last byte (the block number's low byte) replaced.</summary>
    private static byte[] WithTip(byte[] reply, byte last)
    {
        byte[] copy = [.. reply];
        copy[^1] = last;
        return copy;
    }

    /// <summary>A node's roll forward for a block-fetch body message: the same tag-24 block, the tip of the header reply.</summary>
    private static byte[] NodeForward(byte[] body, byte[] headerReply) => [0x83, 0x02, .. body[2..], .. TipOf(headerReply)];

    private static ChainPoint HeaderPoint(byte[] headerReply) =>
        ChainSyncHeader.Decode(Assert.IsType<N2NMessageRollForward>(CborSerializer.Deserialize<MessageNextResponse>(headerReply)).Payload.Raw).ExtractPoint();

    /// <summary>The recorded preprod chain: the intersect reply, the rollback to the anchor, the headers and bodies of A and B.</summary>
    internal sealed record Wire(byte[] Found, byte[] Rollback, byte[] HeaderA, byte[] HeaderB, byte[] BodyA, byte[] BodyB, byte[] RollbackA, string PointA, string PointB)
    {
        internal static Wire Load()
        {
            BlockFetchCompletenessTests.Recording recording = BlockFetchCompletenessTests.Recording.Load();
            byte[] rollback = recording.ChainSegments[0];
            byte[] joined = [.. recording.FetchSegments.Skip(2).Take(4).SelectMany(segment => segment)];
            _ = BlockFetchMessage.Read(joined, out int consumed);
            ChainPoint a = HeaderPoint(recording.ChainSegments[1]);
            ChainPoint b = HeaderPoint(recording.ChainSegments[2]);
            byte[] pointA = new byte[40];
            pointA[0] = 0x82;
            pointA[1] = 0x1a;
            BinaryPrimitives.WriteUInt32BigEndian(pointA.AsSpan(2), checked((uint)a.Slot));
            pointA[6] = 0x58;
            pointA[7] = 0x20;
            a.Hash.CopyTo(pointA, 8);
            byte[] rollbackA = [0x83, 0x03, .. pointA, .. TipOf(WithTip(rollback, 0x50))];
            return new(PreprodFixtures.Read("BlockFetchRange/p2-frame-0001.payload"), rollback, recording.ChainSegments[1], recording.ChainSegments[2], recording.FetchSegments[1], joined[..consumed], rollbackA, ShowPoint(a), ShowPoint(b));
        }
    }
}
