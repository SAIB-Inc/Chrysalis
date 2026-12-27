using System.Security.Cryptography;
using Blake2Fast;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Network.Core;
using Chrysalis.Network.MiniProtocols;
using Xunit;

namespace Chrysalis.Network.Tests;

/// <summary>
/// Leios fetch against bytes written out from the node's CDDL (ouroboros-consensus 6.1.0.0 (ea09ca5b),
/// ouroboros-consensus-cardano/cddl/node-to-node/leiosfetch/leiosFetch.cddl, and cardano-ledger 48bf9494a983,
/// eras/dijkstra/impl/cddl/data/dijkstra.cddl) around the ledger's golden transaction, whose hash the ledger publishes.
/// The headers and the certificate are synthetic: only the fields the client reads have a meaning. Every integer and
/// length is written in its fewest bytes, as a peer writes them (MiniProtocol/LeiosFetch/Type.hs:221-224).
/// </summary>
public sealed class LeiosFetchTests
{
    // cardano-ledger 48bf9494a983, eras/dijkstra/impl/golden: tx.cbor by its SHA-256, and hashtx.hex, the Blake2b-256 of its block form.
    private const string GoldenSha = "b82dad309333a1b1fd943b2877e2f77e1b37303324438441a78b8b4bbc670183";
    private const string GoldenHash = "01c7f26ff1c2759afab6ac40ed86374e2a382999fec979c11a1f087d53dac861";

    /// <summary>The ledger's golden transaction as a block holds it (dijkstra.cddl:8-9): four items, the validity flag last, 19,219 bytes.</summary>
    internal static byte[] GoldenTransaction(byte flag = 0xF5)
    {
        byte[] golden = PreprodFixtures.Read("Ledger", "dijkstra.cbor");
        Assert.Equal(GoldenSha, Convert.ToHexStringLower(SHA256.HashData(golden)));
        return [0x84, .. golden.AsSpan(1), flag];
    }

    /// <summary>An endorser block (dijkstra.cddl:56-61): each referenced transaction's hash with its size, in order.</summary>
    internal static byte[] EndorserBlock(params (byte[] Hash, ulong Size)[] references) =>
        [.. Head(5, (ulong)references.Length), .. references.SelectMany(reference => (byte[])[.. Bytes(reference.Hash), .. Head(0, reference.Size)])];

    /// <summary>An endorser block of the golden transaction by its published hash, at its own size or at a claimed one.</summary>
    internal static byte[] EndorserBlockOfTheGolden(ulong size = 19_219) => EndorserBlock((Convert.FromHexString(GoldenHash), size));

    /// <summary>A twelve-field header (dijkstra.cddl:63-78, the announcement :112-115) with zeros in the fields the client does not read, and a KES signature of zeros.</summary>
    internal static byte[] Header(ulong slot, byte[] previous, bool certified, byte[]? endorserBlock) =>
    [
        0x82, 0x8C, 0x01, .. Head(0, slot), .. Bytes(previous), .. Bytes(new byte[32]), .. Bytes(new byte[32]),
        0x82, .. Bytes(new byte[64]), .. Bytes(new byte[80]), 0x00, .. Bytes(new byte[32]),
        0x84, .. Bytes(new byte[32]), 0x00, 0x00, .. Bytes(new byte[64]), 0x82, 0x0C, 0x00, certified ? (byte)0xF5 : (byte)0xF4,
        .. endorserBlock is null ? [0xF6] : (byte[])[0x82, .. Bytes(Blake2b.HashData(32, endorserBlock)), .. Head(0, (ulong)endorserBlock.Length)],
        .. Bytes(new byte[448])
    ];

    /// <summary>The hash of a Dijkstra header, as the ledger takes it: the body's bytes, then the signature's own 448 bytes.</summary>
    internal static byte[] HashOf(byte[] header) => Blake2b.HashData(32, [.. header[1..^451], .. header[^448..]]);

    /// <summary>A block (dijkstra.cddl:3, :117-121) with no transactions and a certificate (:944-949) of zeros, or with neither.</summary>
    internal static byte[] BlockOf(byte[] header, bool certified) =>
        [0x82, .. header, 0x83, 0x80, .. certified ? (byte[])[0x82, 0x41, 0x80, .. Bytes(new byte[48])] : [0xF6], 0xF6];

    /// <summary>CBOR in CBOR, as the protocol carries an endorser block and a transaction (leiosFetch.cddl:28, :59).</summary>
    internal static byte[] Tagged(byte[] bytes) => [0xD8, 0x18, .. Bytes(bytes)];

    private static byte[] Bytes(byte[] bytes) => [.. Head(2, (ulong)bytes.Length), .. bytes];

    private static byte[] Head(int major, ulong value) => value switch
    {
        < 24 => [(byte)((major << 5) | (int)value)],
        <= byte.MaxValue => [(byte)((major << 5) | 24), (byte)value],
        <= ushort.MaxValue => [(byte)((major << 5) | 25), (byte)(value >> 8), (byte)value],
        _ => [(byte)((major << 5) | 26), (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]
    };

    /// <summary>A block with a certificate, after a header at slot 12,345 that announces the endorser block.</summary>
    private static (Block Block, BlockHeader Previous) Certified(byte[] endorserBlock)
    {
        byte[] previous = Header(12_345, new byte[32], false, endorserBlock);
        return (DijkstraBlock.Read(BlockOf(Header(12_365, HashOf(previous), true, null), true)), BlockHeader.Read(previous));
    }

    [Fact]
    public async Task ACertifiedBlockGetsTheTransactionsOfTheEndorserBlock()
    {
        byte[] endorser = EndorserBlockOfTheGolden();
        (Block block, BlockHeader previous) = Certified(endorser);
        byte[] transaction = GoldenTransaction();
        Assert.Equal(GoldenHash, Convert.ToHexStringLower(Blake2b.HashData(32, transaction)));
        using ProtocolReplay replay = new(ProtocolType.LeiosFetch, [0x82, 0x02, .. Tagged(endorser)], [0x82, 0x04, 0x81, .. Tagged(transaction)]);

        DijkstraBlock complete = Assert.IsType<DijkstraBlock>((await new LeiosFetch(replay.Channel).CompleteBlockAsync(block, previous, TestContext.Current.CancellationToken)).Value);

        // [1, point] and [3, point, {0: the first reference}] (leiosFetch.cddl:14, :17, :20, :47): the point is the announcing block's slot and the endorser block's hash.
        byte[] point = [0x82, 0x19, 0x30, 0x39, .. Bytes(Blake2b.HashData(32, endorser))];
        List<byte[]> sent = replay.ReadSentPayloads();
        Assert.Equal(2, sent.Count);
        Assert.Equal([0x82, 0x01, .. point], sent[0]);
        Assert.Equal([0x83, 0x03, .. point, 0xA1, 0x00, 0x48, 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], sent[1]);
        Assert.Equal(transaction, Assert.Single(complete.Body.Transactions).Raw.ToArray());
        // The node's form for its local clients (ouroboros-consensus-cardano Shelley/Leios.hs:104-125): the transactions in the list, the header and the certificate as they were.
        DijkstraBlock original = Assert.IsType<DijkstraBlock>(block.Value);
        Assert.Equal([0x82, .. original.Header.Raw.Span, 0x83, 0x81, .. transaction, .. original.Body.Raw.Span[2..]], CborSerializer.Serialize(complete));
    }

    [Theory]
    [InlineData("other endorser block", "other bytes")]
    [InlineData("other transaction", "other bytes")]
    [InlineData("no transaction", "0 of the 1")]
    [InlineData("other message", "LeiosTransactions")]
    public async Task AnAnswerThatIsNotTheAnnouncedOneIsRefused(string kind, string message)
    {
        (Block block, BlockHeader previous) = Certified(EndorserBlockOfTheGolden());
        byte[] endorser = [0x82, 0x02, .. Tagged(EndorserBlockOfTheGolden(kind == "other endorser block" ? 19_218UL : 19_219UL))];
        byte[] transactions = kind == "no transaction" ? [0x82, 0x04, 0x80] : [0x82, 0x04, 0x81, .. Tagged(GoldenTransaction(0xF4))];
        using ProtocolReplay replay = kind == "other message" ? new(ProtocolType.LeiosFetch, transactions) : new(ProtocolType.LeiosFetch, endorser, transactions);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => new LeiosFetch(replay.Channel).CompleteBlockAsync(block, previous, TestContext.Current.CancellationToken));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
    }

    // A reply that does not decode, here an endorser block answer whose block is not CBOR in CBOR (leiosFetch.cddl:28), is a decode error.
    [Fact]
    public async Task AnAnswerThatDoesNotDecodeIsADecodeError()
    {
        (Block block, BlockHeader previous) = Certified(EndorserBlockOfTheGolden());
        using ProtocolReplay replay = new(ProtocolType.LeiosFetch, [0x82, 0x02, 0x00]);

        _ = await Assert.ThrowsAsync<CborDecodeException>(() => new LeiosFetch(replay.Channel).CompleteBlockAsync(block, previous, TestContext.Current.CancellationToken));
    }

    // The endorser block is the one the block's direct predecessor announced (ouroboros-consensus Leios/Protocol.hs:152-153, :190; none announced: :114-117).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AHeaderThatIsNotTheOneBeforeOrAnnouncesNothingIsRefused(bool chained)
    {
        byte[] previous = Header(12_345, new byte[32], false, chained ? null : EndorserBlockOfTheGolden());
        Block block = DijkstraBlock.Read(BlockOf(Header(12_365, chained ? HashOf(previous) : new byte[32], true, null), true));
        using ProtocolReplay replay = new(ProtocolType.LeiosFetch);

        ArgumentException error = await Assert.ThrowsAsync<ArgumentException>(() => new LeiosFetch(replay.Channel).CompleteBlockAsync(block, BlockHeader.Read(previous), TestContext.Current.CancellationToken));

        Assert.Equal("previous", error.ParamName);
        replay.AssertNothingSent();
    }

    [Fact]
    public async Task ABlockWithoutACertificateIsReturnedAsItIs()
    {
        byte[] wire = BlockOf(Header(12_365, new byte[32], false, null), false);
        using ProtocolReplay replay = new(ProtocolType.LeiosFetch);

        Block same = await new LeiosFetch(replay.Channel).CompleteBlockAsync(DijkstraBlock.Read(wire), default, TestContext.Current.CancellationToken);

        Assert.Equal(wire, CborSerializer.Serialize(same));
        replay.AssertNothingSent();
    }

    // At most 500,000 transaction bytes a request (MiniProtocol/LeiosFetch/Type.hs:218-219), by the sizes the endorser block gives: two references
    // of 250,000 bytes fill one request, {0: bits 0 and 1}; of 250,001 bytes, they are asked for one by one, bit 0, then bit 1.
    [Theory]
    [InlineData(250_000UL, new[] { "A10048C000000000000000" })]
    [InlineData(250_001UL, new[] { "A100488000000000000000", "A100484000000000000000" })]
    public async Task TransactionsAreAskedForInBatches(ulong size, string[] requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        byte[] first = GoldenTransaction();
        byte[] second = GoldenTransaction(0xF4);
        byte[] endorser = EndorserBlock((Blake2b.HashData(32, first), size), (Blake2b.HashData(32, second), size));
        byte[][] replies = requests.Length == 1
            ? [[0x82, 0x04, 0x82, .. Tagged(first), .. Tagged(second)]]
            : [[0x82, 0x04, 0x81, .. Tagged(first)], [0x82, 0x04, 0x81, .. Tagged(second)]];
        (Block block, BlockHeader previous) = Certified(endorser);
        using ProtocolReplay replay = new(ProtocolType.LeiosFetch, [[0x82, 0x02, .. Tagged(endorser)], .. replies]);

        DijkstraBlock complete = Assert.IsType<DijkstraBlock>((await new LeiosFetch(replay.Channel).CompleteBlockAsync(block, previous, TestContext.Current.CancellationToken)).Value);

        Assert.Equal([true, false], complete.Body.Transactions.Select(transaction => transaction.IsValid));
        Assert.Equal(requests, replay.ReadSentPayloads().Skip(1).Select(request => Convert.ToHexString(request[^11..])));
    }

    // The sizes an endorser block names may add up to what the protocol's queue may hold, 23,068,694 bytes; one byte more, and no transaction is asked for.
    [Fact]
    public async Task AnEndorserBlockOfMoreThanTheQueueMayHoldIsRefused()
    {
        byte[] endorser = EndorserBlock((new byte[32], 23_068_694), (Convert.FromHexString(GoldenHash), 1));
        (Block block, BlockHeader previous) = Certified(endorser);
        using ProtocolReplay replay = new(ProtocolType.LeiosFetch, [0x82, 0x02, .. Tagged(endorser)]);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => new LeiosFetch(replay.Channel).CompleteBlockAsync(block, previous, TestContext.Current.CancellationToken));

        Assert.Equal("The endorser block names more than 23068694 bytes of transactions.", error.Message);
        _ = Assert.Single(replay.ReadSentPayloads());
    }

    // The CDDL's own examples (leiosFetch.cddl:45-46): the first three references, and those from 17,088 to 17,141, the last 54 a full endorser block can hold.
    [Theory]
    [InlineData(0, 3, 0, "E000000000000000")]
    [InlineData(17_088, 17_142, 267, "FFFFFFFFFFFFFC00")]
    public void ReferencesAreNamedAsInTheProtocolsExamples(int first, int end, int run, string bitmap)
    {
        KeyValuePair<int, ReadOnlyMemory<byte>> only = Assert.Single(LeiosFetch.Offsets(first, end));
        Assert.Equal((run, bitmap), (only.Key, Convert.ToHexString(only.Value.Span)));
    }

    // A request across two runs of 64 references (leiosFetch.cddl:30-32: the first reference of a run is its highest bit; :38-42: runs ascending,
    // none zero): 60 to 63 close run 0 and 64 to 69 open run 1.
    [Fact]
    public void ReferencesAcrossTwoRunsAreNamedInBoth() =>
        Assert.Equal([(0, "000000000000000F"), (1, "FC00000000000000")], LeiosFetch.Offsets(60, 70).Select(run => (run.Key, Convert.ToHexString(run.Value.Span))));
}
