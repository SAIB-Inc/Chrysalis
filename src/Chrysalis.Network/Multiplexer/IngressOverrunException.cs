using Chrysalis.Network.Core;

namespace Chrysalis.Network.Multiplexer;

/// <summary>
/// A mini-protocol's unread bytes passed its budget, and the connection has ended.
/// It is the <see cref="Exception.InnerException"/> of the <see cref="ConnectionClosedException"/> that the connection's calls throw.
/// </summary>
public sealed class IngressOverrunException : Exception
{
    /// <summary>Initializes an ingress-overrun exception.</summary>
    public IngressOverrunException() { }
    /// <summary>Initializes an exception with a message.</summary>
    public IngressOverrunException(string? message) : base(message) { }
    /// <summary>Initializes an exception with a message and an inner exception.</summary>
    public IngressOverrunException(string? message, Exception? innerException) : base(message, innerException) { }
    /// <summary>Initializes an exception for a queue that stayed full until a reply's time limit passed.</summary>
    public IngressOverrunException(ProtocolType protocol, ProtocolMode mode, long queued, long budget, TimeSpan waited) : base(FormattableString.Invariant(
        $"{protocol} ({mode}) had {queued:N0} unread bytes against a budget of {budget:N0}, and its queue had been full for {waited.TotalSeconds:0} s when a reply's time limit passed; while a queue is full, nothing else on the connection is received. Read {protocol} results sooner, or ask for less at a time."))
    {
        Protocol = protocol;
        Mode = mode;
        Queued = queued;
        Budget = budget;
        Waited = waited;
    }
    /// <summary>Initializes an exception for bytes that passed the budget with nothing queued that a read could free.</summary>
    public IngressOverrunException(ProtocolType protocol, ProtocolMode mode, long queued, long budget) : base(FormattableString.Invariant(
        $"The peer sent {queued:N0} {protocol} bytes ({mode}) past the budget of {budget:N0} with nothing queued that a read could free. Ask for less at a time; a peer that sends this unasked is at fault."))
    {
        Protocol = protocol;
        Mode = mode;
        Queued = queued;
        Budget = budget;
    }

    /// <summary>Gets the mini-protocol whose queue overran.</summary>
    public ProtocolType Protocol { get; }
    /// <summary>Gets the side of that protocol the bytes were for.</summary>
    public ProtocolMode Mode { get; }
    /// <summary>Gets the unread bytes when the connection ended, a message still arriving included.</summary>
    public long Queued { get; }
    /// <summary>Gets the queue's budget in bytes.</summary>
    public long Budget { get; }
    /// <summary>Gets how long the queue had been full when the connection ended; a read that frees too little starts the count again. Zero when it ended at once.</summary>
    public TimeSpan Waited { get; }
}
