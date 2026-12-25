using System.Runtime.CompilerServices;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Network.Cbor.BlockFetch;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>
/// BlockFetch protocol state machine states.
/// </summary>
public enum BlockFetchState
{
    /// <summary>Client has agency. Can send RequestRange or ClientDone.</summary>
    Idle,
    /// <summary>Server has agency. Will respond with StartBatch or NoBlocks.</summary>
    Busy,
    /// <summary>Server has agency. Will send Block messages followed by BatchDone.</summary>
    Streaming,
    /// <summary>Protocol is terminated.</summary>
    Done
}

/// <summary>
/// Implementation of the Ouroboros BlockFetch mini-protocol (N2N, channel 3).
/// </summary>
public class BlockFetch(AgentChannel channel)
{
    private readonly ChannelBuffer _buffer = new(channel);
    private bool _held;

    /// <summary>
    /// Gets the current state of the protocol.
    /// </summary>
    public BlockFetchState State { get; private set; } = BlockFetchState.Idle;

    /// <summary>
    /// Gets whether the protocol is terminated.
    /// </summary>
    public bool IsDone => State == BlockFetchState.Done;

    /// <summary>
    /// Gets whether the client has agency to send messages.
    /// </summary>
    public bool HasAgency => State == BlockFetchState.Idle;

    /// <summary>
    /// Sends a RequestRange message, transitioning from Idle to Busy.
    /// </summary>
    /// <param name="from">The start point (inclusive).</param>
    /// <param name="to">The end point (inclusive).</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public async Task RequestRangeAsync(Point from, Point to, CancellationToken cancellationToken = default)
    {
        if (State == BlockFetchState.Busy)
        {
            throw new InvalidOperationException("BlockFetch cannot request a range: the previous range has not been received. Receive it first.");
        }

        if (State == BlockFetchState.Streaming)
        {
            throw new InvalidOperationException("BlockFetch cannot request a range: the previous range was not read to its end. Finish reading it if its loop is still open; otherwise dispose the client and connect again.");
        }

        if (State != BlockFetchState.Idle)
        {
            throw new InvalidOperationException($"Cannot request range in state {State}");
        }

        RequestRange message = BlockFetchMessages.RequestRange(from, to);
        await _buffer.SendFullMessageAsync<BlockFetchMessage>(message, cancellationToken).ConfigureAwait(false);
        State = BlockFetchState.Busy;
    }

    /// <summary>
    /// Receives blocks after a RequestRange has been sent, deserializing each as <typeparamref name="T"/>.
    /// Transitions: Busy → Streaming → Idle (or Busy → Idle if NoBlocks).
    /// Leaving the loop early, by a break or by an exception in its body, reads and discards the rest of the range first; cancel the token to leave without reading.
    /// </summary>
    /// <typeparam name="T">The CBOR type to deserialize each block body as.</typeparam>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An async enumerable of deserialized block objects.</returns>
    public async IAsyncEnumerable<T> ReceiveBlocksAsync<T>(
        [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : ICborType
    {
        await foreach (BlockFetchMessage message in ReceiveBlockMessagesAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return ((BlockBody)message).Body.Deserialize<T>();
        }
    }

    /// <summary>
    /// Receives raw block messages after a RequestRange, yielding each BlockBody without deserializing.
    /// Leaving the loop early, by a break or by an exception in its body, reads and discards the rest of the range first; cancel the token to leave without reading.
    /// </summary>
    public async IAsyncEnumerable<BlockFetchMessage> ReceiveBlockMessagesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (State != BlockFetchState.Busy)
        {
            throw new InvalidOperationException($"Cannot receive blocks in state {State}");
        }

        BlockFetchMessage response = await _buffer
            .ReceiveFullMessageAsync<BlockFetchMessage>(cancellationToken)
            .ConfigureAwait(false);

        switch (response)
        {
            case NoBlocks:
                State = BlockFetchState.Idle;
                yield break;

            case StartBatch:
                State = BlockFetchState.Streaming;
                break;

            default:
                throw new InvalidOperationException(
                    $"Unexpected message in Busy state: {response.GetType().Name}");
        }

        try
        {
            while (await ReceiveBlockAsync(cancellationToken).ConfigureAwait(false) is BlockBody block)
            {
                _held = true;
                yield return block;
                _held = false;
            }
        }
        finally
        {
            while (_held && !cancellationToken.IsCancellationRequested)
            {
                _held = await ReceiveBlockAsync(cancellationToken).ConfigureAwait(false) is not null;
            }
        }
    }

    private async ValueTask<BlockBody?> ReceiveBlockAsync(CancellationToken cancellationToken)
    {
        BlockFetchMessage message = await _buffer.ReceiveFullMessageAsync<BlockFetchMessage>(cancellationToken).ConfigureAwait(false);
        if (message is BatchDone)
        {
            State = BlockFetchState.Idle;
            return null;
        }

        return message as BlockBody ?? throw new InvalidOperationException($"Unexpected message in Streaming state: {message.GetType().Name}");
    }

    /// <summary>
    /// Fetches all blocks in a range. Combines RequestRange + ReceiveBlocks.
    /// Leaving the loop early, by a break or by an exception in its body, reads and discards the rest of the range first; cancel the token to leave without reading.
    /// </summary>
    /// <typeparam name="T">The CBOR type to deserialize each block body as.</typeparam>
    /// <param name="from">The start point (inclusive).</param>
    /// <param name="to">The end point (inclusive).</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>An async enumerable of deserialized block objects.</returns>
    public async IAsyncEnumerable<T> FetchRangeAsync<T>(
        Point from, Point to,
        [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : ICborType
    {
        await RequestRangeAsync(from, to, cancellationToken).ConfigureAwait(false);
        await foreach (T block in ReceiveBlocksAsync<T>(cancellationToken).ConfigureAwait(false))
        {
            yield return block;
        }
    }

    /// <summary>
    /// Fetches a single block at a specific point.
    /// </summary>
    /// <typeparam name="T">The CBOR type to deserialize the block body as; a struct, so the result is a <see cref="Nullable{T}"/>.</typeparam>
    /// <param name="point">The point identifying the block to fetch.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The deserialized block, or null when the peer has no block at <paramref name="point"/> (it answers NoBlocks); a missing block is never returned as a default <typeparamref name="T"/>.</returns>
    /// <remarks>The block is not checked against <paramref name="point"/>: a peer can send another block, or several, of which the last is returned.
    /// A block's hash covers its header only: when the peer is not trusted, compare the hash and check the body against the header's body hash.</remarks>
    public async Task<T?> FetchSingleAsync<T>(Point point, CancellationToken cancellationToken = default) where T : struct, ICborType
    {
        await RequestRangeAsync(point, point, cancellationToken).ConfigureAwait(false);

        T? result = null;
        await foreach (T block in ReceiveBlocksAsync<T>(cancellationToken).ConfigureAwait(false))
        {
            result = block;
        }
        return result;
    }

    /// <summary>
    /// Terminates the BlockFetch protocol.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public async Task DoneAsync(CancellationToken cancellationToken = default)
    {
        if (State != BlockFetchState.Idle)
        {
            throw new InvalidOperationException($"Cannot send done in state {State}");
        }

        ClientDone doneMessage = BlockFetchMessages.ClientDone();
        await _buffer.SendFullMessageAsync<BlockFetchMessage>(doneMessage, cancellationToken).ConfigureAwait(false);
        State = BlockFetchState.Done;
    }
}
