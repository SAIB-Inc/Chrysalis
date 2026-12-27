using System.Buffers.Binary;
using Blake2Fast;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Cbor.LeiosFetch;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>
/// The Leios fetch mini-protocol (N2N 16 and later, channel 19). A Dijkstra block with a Leios certificate travels between
/// nodes without its transactions; they are those of the endorser block that the block before it announced.
/// </summary>
/// <remarks>Only one call may run at a time. If a call fails or is cancelled while the peer still owes a reply, the handler refuses further calls: dispose the client and connect again.
/// Inside a block fetch loop, ask for short ranges: more than 23,068,694 bytes of unread blocks stop all reading, this protocol's too.</remarks>
/// <param name="channel">The Leios fetch channel.</param>
public sealed class LeiosFetch(AgentChannel channel)
{
    // What the node's own client asks for at most in one request.
    private const int RequestBytes = 500_000;

    private readonly ChannelBuffer _buffer = new(channel);
    private readonly OwedReply _owed = new(channel);

    /// <summary>
    /// Fetches the transactions of a block with a Leios certificate and returns the block with them, under the same header and
    /// certificate, as a node gives it to its local clients. Any other block is returned as it is, and nothing is sent.
    /// </summary>
    /// <param name="block">The block, as block fetch gave it.</param>
    /// <param name="previous">The header of the block before it.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The block with its transactions. Their hashes are checked against the announcement; the certificate's signature is not.</returns>
    /// <remarks>The peer ends the connection when it does not have the endorser block or was accepted below N2N 16.</remarks>
    /// <exception cref="ArgumentException"><paramref name="previous"/> is not the header before <paramref name="block"/>, or announces no endorser block; nothing is sent.</exception>
    /// <exception cref="InvalidOperationException">The peer's answer is not the endorser block announced or not the transactions asked for, the endorser block names more than 23,068,694 bytes of transactions, or another call has not finished.</exception>
    /// <exception cref="CborDecodeException">Thrown when the peer's reply, or the endorser block or a transaction it carries, is not well-formed.</exception>
    public async Task<Block> CompleteBlockAsync(Block block, BlockHeader previous, CancellationToken cancellationToken = default)
    {
        if (block is not DijkstraBlock { Body.LeiosCertificate: { } certificate } certified)
        {
            return block;
        }
        if (AnnouncedFor(certified, previous) is not { } announced)
        {
            throw new ArgumentException("The header is not the one before the block, or it announces no endorser block.", nameof(previous));
        }

        using OwedReply.Turn turn = _owed.Take();
        Point point = Point.Specific(previous.HeaderBody.Slot, new BlockHash(announced.Hash.AsSpan()));
        ReadOnlyMemory<byte> endorser = (await AskAsync<LeiosBlock>(new LeiosBlockRequest(1, point), cancellationToken).ConfigureAwait(false)).Block.Value;
        Check(endorser, announced.Hash);
        KeyValuePair<Hash32, ulong>[] references = [.. CborSerializer.Deserialize<EndorserBlock>(endorser).References];
        // A peer writes the header that announces the endorser block, so the hashes alone bound nothing: the sizes it names may not pass what this protocol's queue may hold.
        int limit = ProtocolLimits.Budget(ProtocolType.LeiosFetch);
        ulong left = (ulong)limit;
        foreach ((_, ulong size) in references)
        {
            left = size <= left ? left - size : throw new InvalidOperationException($"The endorser block names more than {limit} bytes of transactions.");
        }
        List<DijkstraBlockTransaction> transactions = [with(references.Length)];
        while (transactions.Count < references.Length)
        {
            int first = transactions.Count;
            int end = BatchEnd(references, first);
            LeiosTransactions reply = await AskAsync<LeiosTransactions>(new LeiosTransactionsRequest(3, point, Offsets(first, end)), cancellationToken).ConfigureAwait(false);
            if (reply.Transactions.Count != end - first)
            {
                throw new InvalidOperationException($"The peer sent {reply.Transactions.Count} of the {end - first} transactions asked for.");
            }
            foreach (CborEncodedValue transaction in reply.Transactions)
            {
                Check(transaction.Value, references[transactions.Count].Key);
                transactions.Add(CborSerializer.Deserialize<DijkstraBlockTransaction>(transaction.Value));
            }
        }

        return DijkstraBlock.Create(certified.Header, DijkstraBlockBody.Create(CborList.Create(transactions), certificate, certified.Body.PerasCertificate));
    }

    /// <summary>The endorser block that <paramref name="previous"/> announced, or null when it announced none or is not the header before <paramref name="block"/>.</summary>
    internal static EndorserBlockAnnouncement? AnnouncedFor(DijkstraBlock block, BlockHeader previous) =>
        block.Header.HeaderBody.PrevHash == previous.Hash && previous.HeaderBody is DijkstraHeaderBody body ? body.EndorserBlockAnnouncement : null;

    /// <summary>The end of the longest run from <paramref name="first"/> within one request's bytes; one reference at least.</summary>
    private static int BatchEnd(KeyValuePair<Hash32, ulong>[] references, int first)
    {
        int end = first + 1;
        for (ulong bytes = references[first].Value; end < references.Length && (bytes += references[end].Value) <= RequestBytes; end++) { }
        return end;
    }

    /// <summary>The references from <paramref name="first"/> up to <paramref name="end"/> as the protocol's bitmaps, in ascending order.</summary>
    internal static Dictionary<int, ReadOnlyMemory<byte>> Offsets(int first, int end)
    {
        Dictionary<int, ReadOnlyMemory<byte>> offsets = [];
        for (int run = first / 64; run * 64 < end; run++)
        {
            ulong bits = ulong.MaxValue >> Math.Max(first - (run * 64), 0);
            int after = ((run + 1) * 64) - end;
            byte[] bitmap = new byte[8];
            BinaryPrimitives.WriteUInt64BigEndian(bitmap, after > 0 ? bits >> after << after : bits);
            offsets.Add(run, bitmap);
        }
        return offsets;
    }

    private async Task<T> AskAsync<T>(LeiosFetchMessage request, CancellationToken cancellationToken) where T : LeiosFetchMessage
    {
        await _buffer.SendFullMessageAsync(request, cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        LeiosFetchMessage reply = _owed.Read(await _buffer.ReceiveFullMessageAsync<LeiosFetchMessage>(cancellationToken).ConfigureAwait(false));
        return reply as T ?? throw new InvalidOperationException($"Unexpected Leios fetch reply {reply.GetType().Name}.");
    }

    private static void Check(ReadOnlyMemory<byte> bytes, Hash32 expected)
    {
        if (!Blake2b.HashData(32, bytes.Span).AsSpan().SequenceEqual(expected.AsSpan()))
        {
            throw new InvalidOperationException($"The peer sent other bytes than the ones with the hash {expected}.");
        }
    }
}
