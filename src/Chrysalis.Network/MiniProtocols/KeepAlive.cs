using System.Security.Cryptography;
using Chrysalis.Network.Cbor.KeepAlive;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>
/// Represents the state machine states for the Ouroboros KeepAlive mini-protocol.
/// </summary>
public enum KeepAliveState
{
    /// <summary>The client has agency and can send a KeepAlive request or Done message.</summary>
    Client,
    /// <summary>The server has agency and must respond with a KeepAlive response.</summary>
    Server,
    /// <summary>The protocol has been terminated.</summary>
    Done
}

/// <summary>
/// Client-side implementation of the Ouroboros KeepAlive mini-protocol.
/// Sends periodic keep-alive requests with a random cookie and validates the echoed response.
/// </summary>
public sealed class KeepAliveClient(AgentChannel channel)
{
    private readonly ChannelBuffer _buffer = new(channel);
    private ushort _pendingCookie;

    /// <summary>Gets the current state of the KeepAlive protocol.</summary>
    public KeepAliveState State { get; private set; } = KeepAliveState.Client;

    /// <summary>Gets whether the protocol has been terminated.</summary>
    public bool IsDone => State == KeepAliveState.Done;

    /// <summary>Gets whether the client currently has agency to send messages.</summary>
    public bool HasAgency => State == KeepAliveState.Client;

    /// <summary>
    /// Sends a KeepAlive request with a randomly generated cookie to the Cardano node.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public async Task SendKeepAliveRequestAsync(CancellationToken cancellationToken = default)
    {
        EnsureAgency();
        ushort cookie = GenerateCookie();
        await _buffer.SendFullMessageAsync(KeepAliveMessages.KeepAlive(cookie), cancellationToken).ConfigureAwait(false);
        _pendingCookie = cookie;
        State = KeepAliveState.Server;
    }

    /// <summary>
    /// Receives and validates a KeepAlive response from the Cardano node, ensuring the cookie matches.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <exception cref="InvalidOperationException">Thrown if the response is invalid or the cookie does not match.</exception>
    public async Task ReceiveKeepAliveResponseAsync(CancellationToken cancellationToken = default)
    {
        EnsureAwaitingResponse();
        KeepAliveMessage message = await _buffer.ReceiveFullMessageAsync<KeepAliveMessage>(cancellationToken).ConfigureAwait(false);

        if (message is not MessageKeepAliveResponse response)
        {
            throw new InvalidOperationException($"Invalid keepalive response: {message}");
        }

        if (response.Cookie != _pendingCookie)
        {
            throw new InvalidOperationException("Keepalive cookie mismatch.");
        }

        State = KeepAliveState.Client;
    }

    /// <summary>
    /// Performs a complete KeepAlive roundtrip: sends a request and waits for the matching response.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public async Task KeepAliveRoundtripAsync(CancellationToken cancellationToken = default)
    {
        await SendKeepAliveRequestAsync(cancellationToken).ConfigureAwait(false);
        await ReceiveKeepAliveResponseAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a Done message to terminate the KeepAlive protocol.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public async Task SendDoneAsync(CancellationToken cancellationToken = default)
    {
        EnsureAgency();
        await _buffer.SendFullMessageAsync(KeepAliveMessages.Done(), cancellationToken).ConfigureAwait(false);
        State = KeepAliveState.Done;
    }

    private void EnsureAgency()
    {
        if (State != KeepAliveState.Client)
        {
            throw new InvalidOperationException($"Cannot send keepalive in state {State}");
        }
    }

    private void EnsureAwaitingResponse()
    {
        if (State != KeepAliveState.Server)
        {
            throw new InvalidOperationException($"Cannot receive keepalive response in state {State}");
        }
    }

    private static ushort GenerateCookie() => (ushort)RandomNumberGenerator.GetInt32(0, ushort.MaxValue + 1);
}
