using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>Whose turn it is on one request-and-reply protocol. One request holds the handler from before its send until its reply is read and applied; a request that left with its reply still owed holds it for good.</summary>
internal sealed class OwedReply(AgentChannel channel)
{
    private const int Free = 0, Held = 1, Owed = 2;
    private int _state;

    /// <summary>Takes the handler for one request, or throws while another request holds it or its reply is owed. An ended connection reports its own error first. Dispose the result when the call leaves.</summary>
    internal Turn Take()
    {
        if (Interlocked.CompareExchange(ref _state, Held, Free) != Free)
        {
            channel.ThrowIfEnded();
            throw new InvalidOperationException("Another request on this protocol has not finished: an earlier call is still running, or was cancelled or failed after its request was sent and the node still owes that reply. Await that call, or dispose the client and connect again.");
        }
        return new Turn(this);
    }

    /// <summary>The request is out; the node owes its reply.</summary>
    internal void Sent() => Volatile.Write(ref _state, Owed);

    /// <summary>The reply has been read; the call keeps the handler until it leaves.</summary>
    internal T Read<T>(T reply)
    {
        Volatile.Write(ref _state, Held);
        return reply;
    }

    /// <summary>One request's hold on the handler. Leaving frees it, unless the reply is still owed.</summary>
    internal readonly struct Turn(OwedReply owner) : IDisposable
    {
        public void Dispose() => _ = Interlocked.CompareExchange(ref owner._state, Free, Held);
    }
}
