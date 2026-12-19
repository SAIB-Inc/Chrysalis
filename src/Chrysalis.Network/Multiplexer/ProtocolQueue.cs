using System.Threading.Channels;
using System.Threading.Tasks.Sources;
using Chrysalis.Network.Core;

namespace Chrysalis.Network.Multiplexer;

/// <summary>A single-consumer queue of the messages each segment completed. Only consuming an item frees its bytes of the budget.</summary>
internal sealed class ProtocolQueue(Demuxer owner, ProtocolType protocol, ProtocolMode mode) : ChannelReader<ReadOnlyMemory<byte>>,
    IValueTaskSource<ReadOnlyMemory<byte>>, IValueTaskSource<bool>
{
    // A pending operation is either a read or a notification, never both.
    private const int NoWaiter = 0;
    private const int ReadWaiter = 1;
    private const int NotificationWaiter = 2;
    private const int NonEmptyReadWaiter = 3;
    // A queued item's cost beyond its bytes: its array's header and padding (32), and two 16-byte slots of a queue that doubles.
    private const int ItemCost = 64;
    private readonly Demuxer _owner = owner;
    private readonly Queue<ReadOnlyMemory<byte>> _items = new();
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal MessageAssembler Assembler { get; } = new(ProtocolLimits.Get(protocol));
    private ManualResetValueTaskSourceCore<ReadOnlyMemory<byte>> _read;
    private ManualResetValueTaskSourceCore<bool> _wait;
    private CancellationTokenRegistration _registration;
    private CancellationToken _waitToken;
    private long _queued; // The payload and cost of the queued items.
    private int _waiting;
    private int _outstanding;
    private bool _ended;
    private Exception? _cause;
    private int _generation;
    internal bool Waiting { get { lock (_owner.Gate) { return _waiting != NoWaiter; } } }
    internal ProtocolType Protocol { get; } = protocol;
    internal ProtocolMode Mode { get; } = mode;
    internal int Budget { get; } = ProtocolLimits.Budget(protocol);
    internal int Occupancy => _items.Count; // Caller holds Gate.
    internal long Unread => _queued + Assembler.Staged; // Items with their cost, plus the message being assembled. Caller holds Gate.
    internal bool OverBudgetWith(int arriving) => Unread + arriving > Budget; // Caller holds Gate.
    public override bool CanCount => true;
    public override bool CanPeek => true;
    public override Task Completion => _completion.Task;
    public override int Count { get { lock (_owner.Gate) { return Occupancy; } } }

    public override bool TryPeek(out ReadOnlyMemory<byte> item)
    {
        lock (_owner.Gate) { item = Occupancy == 0 ? default : _items.Peek(); return Occupancy != 0; }
    }

    public override bool TryRead(out ReadOnlyMemory<byte> item) => TryDequeue(skipEmpty: false, out item);

    private bool TryDequeue(bool skipEmpty, out ReadOnlyMemory<byte> item)
    {
        bool restart;
        lock (_owner.Gate)
        {
            if (Occupancy == 0) { item = default; return false; }
            do
            {
                item = _items.Dequeue();
                _queued -= item.Length + ItemCost;
            } while (skipEmpty && item.IsEmpty && Occupancy != 0);
            Drained();
            restart = _owner.RestartLocked(this);
        }
        if (restart) { _owner.CallerTurn(); }
        return !skipEmpty || !item.IsEmpty;
    }

    public override ValueTask<ReadOnlyMemory<byte>> ReadAsync(CancellationToken cancellationToken = default) =>
        ReadCoreAsync(skipEmpty: false, cancellationToken);

    internal ValueTask<ReadOnlyMemory<byte>> ReadNonEmptyAsync(CancellationToken cancellationToken = default) =>
        ReadCoreAsync(skipEmpty: true, cancellationToken);

    private ValueTask<ReadOnlyMemory<byte>> ReadCoreAsync(bool skipEmpty, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (cancellationToken.IsCancellationRequested) { return ValueTask.FromCanceled<ReadOnlyMemory<byte>>(cancellationToken); }
            lock (_owner.Gate) { RejectConcurrent(); }
            if (TryDequeue(skipEmpty, out ReadOnlyMemory<byte> item)) { return ValueTask.FromResult(item); }
            int generation;
            short version;
            lock (_owner.Gate)
            {
                RejectConcurrent();
                // A producer or a restarted reader may have queued another item. Retry outside Gate.
                if (Occupancy != 0 || cancellationToken.IsCancellationRequested) { continue; }
                if (_ended) { return ValueTask.FromException<ReadOnlyMemory<byte>>(new ConnectionClosedException(_cause)); }
                _read.Reset();
                _read.RunContinuationsAsynchronously = true;
                _waiting = _outstanding = skipEmpty ? NonEmptyReadWaiter : ReadWaiter;
                _waitToken = cancellationToken;
                generation = ++_generation;
                version = _read.Version;
            }
            Register(generation, cancellationToken);
            return new ValueTask<ReadOnlyMemory<byte>>(this, version);
        }
    }

    public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) { return ValueTask.FromCanceled<bool>(cancellationToken); }
        int generation;
        short version;
        lock (_owner.Gate)
        {
            RejectConcurrent();
            if (Occupancy != 0) { return ValueTask.FromResult(true); }
            if (_ended) { return WaitEnd(); }
            _wait.Reset();
            _wait.RunContinuationsAsynchronously = true;
            _waiting = _outstanding = NotificationWaiter;
            _waitToken = cancellationToken;
            generation = ++_generation;
            version = _wait.Version;
        }
        Register(generation, cancellationToken);
        return new ValueTask<bool>(this, version);
    }

    private ValueTask<bool> WaitEnd() => _cause is null || Connection.IsLocal(_cause)
        ? ValueTask.FromResult(false) : ValueTask.FromException<bool>(_cause);

    private void RejectConcurrent()
    {
        if (_outstanding != NoWaiter) { throw new InvalidOperationException("Only one protocol read may be outstanding."); }
    }

    private void Register(int generation, CancellationToken token)
    {
        if (!token.CanBeCanceled) { return; }
        CancellationTokenRegistration registration = token.UnsafeRegister(static (state, cancellation) =>
        {
            ProtocolQueue queue = (ProtocolQueue)state!;
            Delivery delivery;
            lock (queue._owner.Gate)
            {
                if (queue._waiting == NoWaiter || queue._waitToken != cancellation) { return; }
                delivery = queue.TakeWaiter(default, new OperationCanceledException(cancellation));
            }
            delivery.Complete(false);
        }, this);
        bool keep;
        lock (_owner.Gate)
        {
            keep = _waiting != NoWaiter && _generation == generation;
            if (keep) { _registration = registration; }
        }
        if (!keep) { _ = registration.Unregister(); }
    }

    internal Delivery EnqueueLocked(ReadOnlyMemory<byte> item)
    {
        if (item.IsEmpty) { return default; }
        if (_waiting == ReadWaiter) { return TakeWaiter(item, null); }
        if (_waiting == NonEmptyReadWaiter) { return item.IsEmpty ? default : TakeWaiter(item, null); }
        _items.Enqueue(item);
        _queued += item.Length + ItemCost;
        return _waiting == NotificationWaiter ? TakeWaiter(default, null) : default;
    }

    internal Delivery EndLocked(Exception? cause)
    {
        _ended = true;
        _cause = cause;
        Drained();
        return _waiting == NoWaiter ? default : TakeWaiter(default,
            _waiting != NotificationWaiter ? new ConnectionClosedException(cause) : cause is null || Connection.IsLocal(cause) ? null : cause);
    }

    private void Drained()
    {
        if (!_ended || Occupancy != 0) { return; }
        if (_cause is null || Connection.IsLocal(_cause)) { _ = _completion.TrySetResult(); }
        else { _ = _completion.TrySetException(_cause); }
    }

    private Delivery TakeWaiter(ReadOnlyMemory<byte> item, Exception? error)
    {
        Delivery delivery = new(this, _waiting == NonEmptyReadWaiter ? ReadWaiter : _waiting, item, error, _registration, !_ended || Occupancy != 0);
        _waiting = NoWaiter;
        _registration = default;
        _waitToken = default;
        return delivery;
    }

    internal readonly record struct Delivery(ProtocolQueue? Queue, int Kind, ReadOnlyMemory<byte> Item,
        Exception? Error, CancellationTokenRegistration Registration, bool Available)
    {
        internal void Complete(bool inline)
        {
            if (Queue is null) { return; }
            _ = Registration.Unregister();
            if (Kind == ReadWaiter)
            {
                Queue._read.RunContinuationsAsynchronously = !inline;
                if (Error is null) { Queue._read.SetResult(Item); }
                else { Queue._read.SetException(Error); }
            }
            else
            {
                Queue._wait.RunContinuationsAsynchronously = !inline;
                if (Error is null) { Queue._wait.SetResult(Available); }
                else { Queue._wait.SetException(Error); }
            }
        }
    }

    ReadOnlyMemory<byte> IValueTaskSource<ReadOnlyMemory<byte>>.GetResult(short token)
    {
        try { return _read.GetResult(token); }
        finally { lock (_owner.Gate) { _outstanding = NoWaiter; } }
    }
    bool IValueTaskSource<bool>.GetResult(short token)
    {
        try { return _wait.GetResult(token); }
        finally { lock (_owner.Gate) { _outstanding = NoWaiter; } }
    }
    ValueTaskSourceStatus IValueTaskSource<ReadOnlyMemory<byte>>.GetStatus(short token) => _read.GetStatus(token);
    ValueTaskSourceStatus IValueTaskSource<bool>.GetStatus(short token) => _wait.GetStatus(token);
    void IValueTaskSource<ReadOnlyMemory<byte>>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) => _read.OnCompleted(continuation, state, token, flags);
    void IValueTaskSource<bool>.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) => _wait.OnCompleted(continuation, state, token, flags);
}
