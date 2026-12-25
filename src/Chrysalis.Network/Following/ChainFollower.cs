using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;
using Chrysalis.Codec;
using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Header;
using Chrysalis.Network.Cbor.ChainSync;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.MiniProtocols;

namespace Chrysalis.Network.Following;

/// <summary>
/// One follow of a chain. A move reads the node's next reply on the caller's own call: it finishes at once when the reply is
/// already buffered, and otherwise parks on the very receive the caller would wait for, with no task, channel or hand-off of
/// its own. Requests go out one window at a time, when every earlier one has been answered, so the replies the node owes
/// never outnumber one window and fit unread in the protocol's queue while a block range arrives. A peer's headers are kept
/// until the window is full, the peer has no more, or it rolls back; their blocks are then fetched as one range. The end of a
/// range is read before its last block is yielded, so a peer that sends more blocks than the range asked for fails the follow
/// before the caller sees that block, and the block-fetch protocol is at rest again when the caller holds the last one.
/// A block with a Leios certificate gets its transactions from the endorser block that the block before it announced; when a range
/// would start with one, it starts one block earlier.
/// </summary>
internal sealed class ChainFollower(ChainSync chain, BlockFetch? fetch, Point from, int window, CancellationToken cancellationToken, LeiosFetch? leios = null)
    : IAsyncEnumerable<ChainEvent>, IAsyncEnumerator<ChainEvent>, IValueTaskSource<bool>
{
    private enum Wait { None, Intersection, Requests, Reply, Range, Block, Endorsed, RangeEnd }

    private readonly Queue<N2NMessageRollForward> _announced = new();
    private ManualResetValueTaskSourceCore<bool> _move;
    private Action? _resume;
    private CancellationToken _token = cancellationToken;
    private CancellationTokenSource? _linked;
    private OwedReply.Turn? _turn;
    private IAsyncEnumerator<BlockWithEra>? _blocks;
    private N2NMessageRollForward? _newest;
    private MessageRollBackward? _rollback;
    private Point? _point = from;
    private BlockHeader? _previous;
    private Block? _fetched;
    private Task? _task;
    private ConfiguredValueTaskAwaitable<MessageNextResponse>.ConfiguredValueTaskAwaiter _reply;
    private ConfiguredValueTaskAwaitable<bool>.ConfiguredValueTaskAwaiter _block;
    private Wait _wait;
    private int _owed;
    private int _read;
    private bool _range;
    private bool _lead;
    private Exception? _failure;

    public ChainEvent Current { get; private set; } = default!;

    public IAsyncEnumerator<ChainEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _read, 1) != 0)
        {
            throw new InvalidOperationException("A follow is read once; call Follow again for another.");
        }
        // The compiler's rule for an [EnumeratorCancellation] token, as BlockFetch.ReceiveBlocksAsync follows it:
        // a token given to WithCancellation cancels the follow as well as the one given to Follow.
        _linked = CancellationTokenSource.CreateLinkedTokenSource(_token, cancellationToken);
        _token = _linked.Token;

        return this;
    }

    public ValueTask<bool> MoveNextAsync()
    {
        // A follow that failed while it held the handler stays failed: a later move would go on from what the failure left, such as
        // the node's own read pointer. A move refused the handler took nothing, so a later move asks for it again.
        if (_failure is not null) { return ValueTask.FromException<bool>(_failure); }
        _move.Reset();
        short version = _move.Version;
        try
        {
            return Advance() ? new ValueTask<bool>(true) : new ValueTask<bool>(this, version);
        }
        catch (Exception error)
        {
            if (_turn is not null) { _failure = error; }
            return ValueTask.FromException<bool>(error);
        }
    }

    /// <summary>Leaves the handler to the next follow only when the node owes this one nothing. Safe to call twice.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_turn is { } turn && _owed == 0 && chain.State == ChainSyncState.Idle && fetch?.State is null or BlockFetchState.Idle)
        {
            turn.Dispose();
        }
        _turn = null;
        if (_linked is not null)
        {
            await _linked.CancelAsync().ConfigureAwait(false);
            _linked.Dispose();
            _linked = null;
        }
        if (_blocks is not null)
        {
            await _blocks.DisposeAsync().ConfigureAwait(false);
            _blocks = null;
        }
    }

    private void Resume()
    {
        bool moved;
        try
        {
            moved = Advance();
        }
        catch (Exception error)
        {
            _move.SetException(_failure = error);
            return;
        }
        if (moved) { _move.SetResult(true); }
    }

    /// <summary>Runs until an event is ready (true) or an operation is still pending (false: its completion calls <see cref="Resume"/>).</summary>
    private bool Advance()
    {
        while (true)
        {
            Wait wait = _wait;
            _wait = Wait.None;
            switch (wait)
            {
                case Wait.Intersection:
                    if (((Task<ChainSyncMessage>)_task!).GetAwaiter().GetResult() is not MessageIntersectFound)
                    {
                        throw new InvalidOperationException("The node does not have the point to follow from on its chain.");
                    }
                    break;
                case Wait.Requests:
                    _task!.GetAwaiter().GetResult();
                    _owed = window;
                    break;
                case Wait.Reply:
                    if (Apply(_reply.GetResult())) { return true; }
                    break;
                case Wait.Range:
                    _task!.GetAwaiter().GetResult();
                    _blocks = fetch!.ReceiveBlocksAsync<BlockWithEra>(_token).GetAsyncEnumerator(_token);
                    break;
                case Wait.Block:
                    if (!_block.GetResult())
                    {
                        throw new InvalidOperationException($"The peer ended a block range {_announced.Count} short of the blocks it announced.");
                    }
                    Block block = _blocks!.Current.Block;
                    if (_lead)
                    {
                        _lead = false;
                        _previous = HeaderOf(block);
                        break;
                    }
                    if (block.Hash != new BlockHash(ChainSyncHeader.Decode(_announced.Peek().Payload.Raw).ExtractPoint().Hash))
                    {
                        throw new InvalidOperationException("The peer sent a block other than the one it announced.");
                    }
                    if (block is DijkstraBlock { Body.LeiosCertificate: not null } certified)
                    {
                        if (leios is null) { throw new InvalidOperationException("The block has its transactions in an endorser block, which a peer serves from node-to-node version 16 on."); }
                        if (_previous is not { } previous || LeiosFetch.AnnouncedFor(certified, previous) is null)
                        {
                            throw new InvalidOperationException("The peer sent a block with a Leios certificate after a block that is not the one before it or announced no endorser block.");
                        }
                        if (!Park(leios.CompleteBlockAsync(block, previous, _token), Wait.Endorsed)) { return false; }
                        continue;
                    }
                    _fetched = block;
                    break;
                case Wait.Endorsed:
                    _fetched = ((Task<Block>)_task!).GetAwaiter().GetResult();
                    break;
                case Wait.RangeEnd:
                    if (_block.GetResult()) { throw new InvalidOperationException("The peer sent more blocks than the range asked for."); }
                    _blocks = null;
                    return true;
                case Wait.None:
                default:
                    break;
            }

            if (_turn is null)
            {
                _turn = chain.Follows.Take();
                if (!Park(chain.FindIntersectionAsync([_point!], _token), Wait.Intersection)) { return false; }
            }
            else if (_fetched is { } next)
            {
                _fetched = null;
                _previous = HeaderOf(next);
                _point = null;
                Current = new RollForward(next, _announced.Dequeue().Tip);
                if (_announced.Count != 0) { return true; }
                if (!Park(_blocks!.MoveNextAsync(), Wait.RangeEnd)) { return false; }
            }
            else if (_blocks is not null)
            {
                if (!Park(_blocks.MoveNextAsync(), Wait.Block)) { return false; }
            }
            else if (_range)
            {
                _range = false;
                N2NMessageRollForward first = _announced.Peek();
                _lead = _point is not null && HasCertificate(first);
                if (!Park(fetch!.RequestRangeAsync(_lead ? _point! : PointOf(first), PointOf(_newest!), _token), Wait.Range)) { return false; }
            }
            else if (_rollback is { } back)
            {
                _rollback = null;
                _previous = null;
                _point = back.Point;
                Current = new RollBackward(back.Point, back.Tip);
                return true;
            }
            else if (_owed == 0)
            {
                if (!Park(chain.SendNextRequestBatchAsync(window, _token), Wait.Requests)) { return false; }
            }
            else if (!Park(chain.ReceiveNextAsync(_token), Wait.Reply))
            {
                return false;
            }
        }
    }

    /// <summary>Takes one reply into the follow's state; true when it is an event by itself (a node's block).</summary>
    private bool Apply(MessageNextResponse reply)
    {
        switch (reply)
        {
            case MessageAwaitReply:
                _range = _announced.Count != 0;
                return false;
            case N2CMessageRollForward block:
                _owed--;
                Current = new RollForward(CborSerializer.Deserialize<BlockWithEra>(block.Payload.Value).Block, block.Tip);
                return true;
            case N2NMessageRollForward header when fetch is not null:
                _owed--;
                _announced.Enqueue(_newest = header);
                _range = _announced.Count == window;
                return false;
            case MessageRollBackward back:
                _owed--;
                _rollback = back;
                _range = _announced.Count != 0;
                return false;
            default:
                throw new InvalidOperationException($"Unexpected chain-sync reply {reply.GetType().Name}.");
        }
    }

    private static bool HasCertificate(N2NMessageRollForward header) =>
        ChainSyncHeader.Decode(header.Payload.Raw) is { Variant: 7 } dijkstra &&
        CborSerializer.Deserialize<BlockHeader>(dijkstra.HeaderCbor).HeaderBody is DijkstraHeaderBody { BodyContainsLeiosCertificate: true };

    /// <summary>The header that can announce an endorser block: a Dijkstra block's, or null.</summary>
    private static BlockHeader? HeaderOf(Block block) => block is DijkstraBlock dijkstra ? dijkstra.Header : null;

    private static Point PointOf(N2NMessageRollForward header)
    {
        ChainPoint point = ChainSyncHeader.Decode(header.Payload.Raw).ExtractPoint();
        return Point.Specific(point.Slot, new BlockHash(point.Hash));
    }

    private bool Park(Task task, Wait wait)
    {
        _task = task;
        _wait = wait;
        if (task.IsCompleted) { return true; }
        task.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(_resume ??= Resume);
        return false;
    }

    private bool Park(ValueTask<MessageNextResponse> reply, Wait wait)
    {
        _reply = reply.ConfigureAwait(false).GetAwaiter();
        _wait = wait;
        if (_reply.IsCompleted) { return true; }
        _reply.UnsafeOnCompleted(_resume ??= Resume);
        return false;
    }

    private bool Park(ValueTask<bool> block, Wait wait)
    {
        _block = block.ConfigureAwait(false).GetAwaiter();
        _wait = wait;
        if (_block.IsCompleted) { return true; }
        _block.UnsafeOnCompleted(_resume ??= Resume);
        return false;
    }

    bool IValueTaskSource<bool>.GetResult(short token) => _move.GetResult(token);

    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token) => _move.GetStatus(token);

    void IValueTaskSource<bool>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) =>
        _move.OnCompleted(continuation, state, token, flags);
}
