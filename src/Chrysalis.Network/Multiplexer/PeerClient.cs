using Chrysalis.Codec;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Cbor.Handshake;
using Chrysalis.Network.Core;
using Chrysalis.Network.Following;
using Chrysalis.Network.MiniProtocols;

namespace Chrysalis.Network.Multiplexer;

/// <summary>
/// Provides a high-level N2N client for connecting to Cardano nodes over TCP.
/// </summary>
public sealed class PeerClient : IDisposable, IAsyncDisposable
{
    /// <summary>Gets the network magic number used during the handshake (e.g., 764824073 for mainnet); 0 until the client is started.</summary>
    public ulong NetworkMagic { get; private set; }

    private readonly Plexer _plexer;
    private Task? _plexerTask;
    private Task? _keepAliveTask;
    private readonly CancellationTokenSource _keepAliveCts = new();
    private readonly CancellationToken _keepAliveToken;
    private int _started;
    private int _disposed;

    internal ReplyLimit Replies { get; }

    /// <summary>Gets the accepted node-to-node version, or null before successful negotiation.</summary>
    public N2NVersion? NegotiatedVersion { get; private set; }

    /// <summary>
    /// Gets a task that settles once when the connection ends: ran to completion on local
    /// <see cref="Dispose"/> or <see cref="DisposeAsync"/> (and after a failed <see cref="StartAsync"/>
    /// with no prior connection fault), or faulted with <see cref="ConnectionClosedException"/> on a peer close or fault.
    /// </summary>
    /// <remarks>The first end wins. Awaiting this task observes the connection's end without polling.</remarks>
    public Task Completion => _plexer.Completion;

    /// <summary>
    /// Gets the Handshake protocol handler.
    /// </summary>
    public Handshake Handshake { get; private set; }

    /// <summary>
    /// Gets the ChainSync protocol handler (N2N).
    /// </summary>
    public ChainSync ChainSync { get; private set; }

    /// <summary>
    /// Gets the KeepAlive protocol handler (N2N).
    /// </summary>
    /// <remarks>The client's keep-alive loop owns this handler from <see cref="StartAsync"/> on: do not call its methods on a started
    /// client, where a call that meets a round trip of the loop can end the connection.</remarks>
    public KeepAliveClient KeepAlive { get; private set; }

    /// <summary>
    /// Gets the BlockFetch protocol handler (N2N).
    /// </summary>
    public BlockFetch BlockFetch { get; private set; }

    /// <summary>
    /// Gets the TxSubmission protocol handler (N2N), which hands transactions to the peer.
    /// </summary>
    public TxSubmission TxSubmission { get; private set; }

    /// <summary>
    /// Gets the Leios fetch protocol handler (N2N 16 and later).
    /// </summary>
    public LeiosFetch LeiosFetch { get; private set; }

    private PeerClient(Plexer plexer)
    {
        _plexer = plexer;
        _keepAliveToken = _keepAliveCts.Token;
        AgentChannel handshake = _plexer.SubscribeClient(ProtocolType.Handshake);
        Replies = new ReplyLimit(handshake);
        Handshake = new(handshake);
        ChainSync = new(_plexer.SubscribeClient(ProtocolType.NodeChainSync), ProtocolType.NodeChainSync);
        KeepAlive = new(_plexer.SubscribeClient(ProtocolType.KeepAlive));
        BlockFetch = new(_plexer.SubscribeClient(ProtocolType.BlockFetch));
        TxSubmission = new(_plexer.SubscribeClient(ProtocolType.TxSubmission));
        LeiosFetch = new(_plexer.SubscribeClient(ProtocolType.LeiosFetch));
    }

    /// <summary>Opens the connection; call <see cref="StartAsync"/> before any mini-protocol.</summary>
    /// <param name="socketPath">The path to the node's Unix domain socket.</param>
    /// <param name="cancellationToken">A token to cancel the connection operation.</param>
    /// <returns>A connected client that has not started.</returns>
    /// <exception cref="System.Net.Sockets.SocketException">The socket connect to <paramref name="socketPath"/> fails.</exception>
    public static Task<PeerClient> OpenAsync(string socketPath, CancellationToken cancellationToken = default) =>
        OpenBearerAsync(() => UnixBearer.CreateAsync(socketPath, cancellationToken));

    /// <summary>Opens the connection over TCP; call <see cref="StartAsync"/> before any mini-protocol.</summary>
    /// <param name="host">The host to connect to.</param>
    /// <param name="port">The port to connect to.</param>
    /// <param name="cancellationToken">A token to cancel the connection operation.</param>
    /// <returns>A connected client that has not started.</returns>
    /// <exception cref="System.Net.Sockets.SocketException">The TCP connect fails.</exception>
    public static Task<PeerClient> OpenAsync(string host, int port, CancellationToken cancellationToken = default) =>
        OpenBearerAsync(() => TcpBearer.CreateAsync(host, port, cancellationToken));

    /// <summary>
    /// Opens the connection and starts it on a public network; a private network uses
    /// <see cref="OpenAsync(string, CancellationToken)"/> then <see cref="StartAsync"/> with its magic.
    /// </summary>
    /// <param name="socketPath">The path to the node's Unix domain socket.</param>
    /// <param name="network">Mainnet, Preprod or Preview.</param>
    /// <param name="keepAliveInterval">Interval between keepalive roundtrips, from 1 millisecond to 4,294,967,294 milliseconds; 20 seconds when null.
    /// A cardano-node ends the connection when 97 seconds pass without a keep-alive; stay well below.</param>
    /// <param name="cancellationToken">Cancels the connect and the handshake.</param>
    /// <returns>The started client. It is disposed if the start fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="network"/> is not Mainnet, Preprod or Preview.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="keepAliveInterval"/> is below 1 millisecond or above 4,294,967,294 milliseconds; no connection is opened.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The socket connect fails.</exception>
    /// <exception cref="InvalidOperationException">The accept does not match the offer.</exception>
    /// <exception cref="HandshakeRefusedException">The peer supplied a typed refusal; the remarks of <see cref="StartAsync"/> say what a refusal of version 16 means.</exception>
    public static Task<PeerClient> ConnectAsync(string socketPath, NetworkType network, TimeSpan? keepAliveInterval = null, CancellationToken cancellationToken = default) =>
        StartedAsync(network.GetNetworkMagic(), ValidKeepAliveInterval(keepAliveInterval), () => OpenAsync(socketPath, cancellationToken), cancellationToken);

    /// <summary>
    /// Opens the connection over TCP and starts it on a public network; a private network uses
    /// <see cref="OpenAsync(string, int, CancellationToken)"/> then <see cref="StartAsync"/> with its magic.
    /// </summary>
    /// <param name="host">The host to connect to.</param>
    /// <param name="port">The port to connect to.</param>
    /// <param name="network">Mainnet, Preprod or Preview.</param>
    /// <param name="keepAliveInterval">Interval between keepalive roundtrips, from 1 millisecond to 4,294,967,294 milliseconds; 20 seconds when null.
    /// A cardano-node ends the connection when 97 seconds pass without a keep-alive; stay well below.</param>
    /// <param name="cancellationToken">Cancels the connect and the handshake.</param>
    /// <returns>The started client. It is disposed if the start fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="network"/> is not Mainnet, Preprod or Preview.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="keepAliveInterval"/> is below 1 millisecond or above 4,294,967,294 milliseconds; no connection is opened.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The TCP connect fails.</exception>
    /// <exception cref="InvalidOperationException">The accept does not match the offer.</exception>
    /// <exception cref="HandshakeRefusedException">The peer supplied a typed refusal; the remarks of <see cref="StartAsync"/> say what a refusal of version 16 means.</exception>
    public static Task<PeerClient> ConnectAsync(string host, int port, NetworkType network, TimeSpan? keepAliveInterval = null, CancellationToken cancellationToken = default) =>
        StartedAsync(network.GetNetworkMagic(), ValidKeepAliveInterval(keepAliveInterval), () => OpenAsync(host, port, cancellationToken), cancellationToken);

    // Owns the bearer from its creation until the client holds it.
    private static async Task<PeerClient> OpenBearerAsync<TBearer>(Func<Task<TBearer>> create)
        where TBearer : IBearer
    {
        TBearer bearer = await create().ConfigureAwait(false);
        try
        {
            return CreateFromBearer(bearer);
        }
        catch
        {
            bearer.Dispose();
            throw;
        }
    }

    // The magic and the interval lead the arguments so that a network without a magic, or an interval a timer refuses, throws before a connection is opened.
    private static async Task<PeerClient> StartedAsync(ulong networkMagic, TimeSpan keepAliveInterval, Func<Task<PeerClient>> open, CancellationToken cancellationToken)
    {
        PeerClient client = await open().ConfigureAwait(false);
        try
        {
            await client.StartAsync(networkMagic, keepAliveInterval, cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // The period a PeriodicTimer takes: a whole millisecond or more, and no more than a timer's longest.
    internal static bool IsKeepAliveInterval(TimeSpan interval) => interval >= TimeSpan.FromMilliseconds(1) && interval <= ReplyLimit.Longest;

    private static TimeSpan ValidKeepAliveInterval(TimeSpan? keepAliveInterval)
    {
        TimeSpan interval = keepAliveInterval ?? TimeSpan.FromSeconds(20);
        if (!IsKeepAliveInterval(interval))
        {
            throw new ArgumentOutOfRangeException(nameof(keepAliveInterval), interval, "The keep-alive interval is from 1 millisecond to 4,294,967,294 milliseconds.");
        }
        return interval;
    }

    internal static PeerClient CreateFromBearer(IBearer bearer)
    {
        Plexer plexer = new(bearer);
        try
        {
            PeerClient client = new(plexer);
            return client;
        }
        catch
        {
            plexer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts the client: the handshake, then the keep-alive loop.
    /// </summary>
    /// <param name="networkMagic">Network magic for handshake.</param>
    /// <param name="keepAliveInterval">Interval between keepalive roundtrips, from 1 millisecond to 4,294,967,294 milliseconds; 20 seconds when null.
    /// A cardano-node ends the connection when 97 seconds pass without a keep-alive; stay well below.</param>
    /// <param name="cancellationToken">Cancels startup; it does not change the lifetime of an accepted connection.</param>
    /// <remarks>
    /// The peer has 10 seconds to answer the handshake and 60 seconds to answer each keep-alive; a limit that passes ends the
    /// connection, and its calls throw <see cref="ConnectionClosedException"/> with a <see cref="ReplyTimeoutException"/> inside.
    /// A keep-alive protocol error also ends the connection. Pending and later mini-protocol calls on an ended connection throw
    /// <see cref="ConnectionClosedException"/>. A start that fails, or is cancelled after it has begun, disposes the connection.
    /// It offers node-to-node versions 11 to 16. A node of 11.2.x or older with experimental protocols switched on knows an older,
    /// incompatible version 16: it picks 16 and refuses the offer (<see cref="HandshakeRefusedException"/>), where an offer below 16 was accepted.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="keepAliveInterval"/> is below 1 millisecond or above 4,294,967,294 milliseconds; nothing is sent.</exception>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The client was already started or the accept does not match the offer.</exception>
    /// <exception cref="HandshakeRefusedException">The peer supplied a typed refusal.</exception>
    public async Task StartAsync(ulong networkMagic, TimeSpan? keepAliveInterval = null, CancellationToken cancellationToken = default)
    {
        TimeSpan interval = ValidKeepAliveInterval(keepAliveInterval);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The client has already started its handshake.");
        }
        _plexerTask = _plexer.StartReading();

        NetworkMagic = networkMagic;

        N2NVersionTable offer = VersionTables.N2nV11AndAbove(networkMagic);
        try
        {
            using ReplyLimit.Wait wait = Replies.Start(ProtocolType.Handshake, ReplyLimit.Handshake);
            N2NAcceptVersion accepted = await Handshake.SendAsync<N2NAcceptVersion>(HandshakeMessages.ProposeVersions(offer), cancellationToken).ConfigureAwait(false);
            if (!offer.Value.ContainsKey(accepted.Version) || accepted.VersionData.NetworkMagic != networkMagic)
            {
                throw new InvalidOperationException("The peer accepted a version or network magic outside the handshake offer.");
            }
            NegotiatedVersion = accepted.Version;
        }
        catch
        {
            _plexer.Dispose();
            throw;
        }

        _keepAliveTask = Plexer.Observed(RunKeepAliveLoop(interval, _keepAliveToken));
    }

    /// <summary>
    /// Follows the peer's chain from a point: every block as a <see cref="RollForward"/> and every rollback as a
    /// <see cref="RollBackward"/>, in the peer's order. The first event is the peer's rollback to <paramref name="from"/>.
    /// Headers are requested ahead and their blocks fetched as ranges. A block with a Leios certificate comes with the
    /// transactions of its endorser block, as from a node.
    /// </summary>
    /// <param name="from">A point on the peer's chain.</param>
    /// <param name="cancellationToken">Cancels a pending move; a token given to <c>WithCancellation</c> also cancels the follow.</param>
    /// <remarks>
    /// For a started client. Nothing is sent before the first move, and the stream does not end by itself. One follow at a time
    /// drives <see cref="ChainSync"/>, <see cref="BlockFetch"/> and <see cref="LeiosFetch"/>, until its enumerator is disposed: do not call any of them meanwhile.
    /// A block with a Leios certificate fails the move with <see cref="InvalidOperationException"/> when the peer is below version 16 or the block before it announced no endorser block.
    /// The first move throws <see cref="InvalidOperationException"/> when the peer does not have <paramref name="from"/>, while
    /// another follow has not been disposed, and after a follow that was left while the peer still owed it a reply; after the last,
    /// dispose the client and connect again. A peer follow keeps header requests outstanding, so leaving it early (a break, a cancel
    /// or a failure) means disposing the client before following again; only a node follow left between events can be followed by
    /// another. A connection that ends is reported as <see cref="ConnectionClosedException"/>. The result can be enumerated only once.
    /// </remarks>
    public IAsyncEnumerable<ChainEvent> Follow(Point from, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(from);
        // 32 requests ahead: their replies fit unread well inside the 462,000 bytes a node-to-node ChainSync queue holds while a block range arrives.
        return new ChainFollower(ChainSync, BlockFetch, from, 32, cancellationToken, NegotiatedVersion?.Value >= N2NVersions.V16.Value ? LeiosFetch : null);
    }

    /// <summary>
    /// Checks if the plexer is running and its connection has not ended.
    /// </summary>
    /// <value><see langword="true"/> once started and while <see cref="Completion"/> is pending; otherwise <see langword="false"/>.</value>
    public bool IsConnected => _plexer.IsPlexerHealthy();

    /// <summary>
    /// Gets the exception that ended the connection, if any.
    /// </summary>
    /// <value>
    /// The first fault cause, the <see cref="ConnectionClosedException"/> itself on a clean peer close,
    /// or <see langword="null"/> before an end or after a local disposal.
    /// </value>
    public Exception? ConnectionException => _plexer.GetPlexerException();

    /// <summary>
    /// Checks if the keepalive loop is running on a live connection.
    /// </summary>
    /// <value>
    /// <see langword="true"/> while the keep-alive loop has not completed and <see cref="Completion"/> is still pending;
    /// otherwise <see langword="false"/> (an idle loop exits quietly at its next tick or on disposal).
    /// </value>
    public bool IsKeepAliveRunning => _keepAliveTask is { IsCompleted: false } && !Completion.IsCompleted;

    /// <summary>
    /// Gets the exception that caused the keepalive loop to fail, if any.
    /// </summary>
    /// <value>
    /// The underlying <see cref="ReplyTimeoutException"/> on a keep-alive reply timeout, the protocol error on a
    /// keep-alive mismatch or decode failure, or <see langword="null"/> while running, after an external or local close, or
    /// when the connection ended for another cause such as an <see cref="IngressOverrunException"/>; that cause is the inner
    /// exception of the <see cref="ConnectionClosedException"/> the connection's calls throw.
    /// </value>
    public Exception? KeepAliveException => Plexer.ExtractException(_keepAliveTask);

    private async Task RunKeepAliveLoop(TimeSpan interval, CancellationToken cancellationToken)
    {
        using PeriodicTimer timer = new(interval, Replies.Clock);
        try
        {
            // The first round trip goes at once: a node closes a connection that has started no protocol 5 seconds after the handshake.
            // A Done sent on the handler ends the protocol, so the loop ends quietly at its next tick.
            do
            {
                // A peer that stops answering keep-alives is silent: when the limit passes, the connection ends for every caller.
                using ReplyLimit.Wait wait = Replies.Start(ProtocolType.KeepAlive, ReplyLimit.KeepAlive);
                await KeepAlive.KeepAliveRoundtripAsync(cancellationToken).ConfigureAwait(false);
            } while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false) && !KeepAlive.IsDone);
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }
        catch (ConnectionClosedException error) when (error.InnerException is not ReplyTimeoutException { Protocol: ProtocolType.KeepAlive })
        {
            // The connection already ended for another reason; stop the loop quietly.
        }
        catch (ConnectionClosedException)
        {
            // Keep-alive's own reply limit ended the connection; stay faulted so KeepAliveException reports the ReplyTimeoutException.
            throw;
        }
        catch (Exception error)
        {
            // A keep-alive protocol error ends the connection (first cause wins) and keeps the loop faulted with that error.
            _plexer.End(error);
            throw;
        }
    }

    /// <summary>
    /// Disposes the client and releases all resources.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _keepAliveCts.Cancel();
            _keepAliveCts.Dispose();
        }
        _plexer.Dispose();
    }

    /// <summary>
    /// Disposes the client and completes once its read loop and keep-alive loop have stopped and its socket is closed.
    /// It may be called more than once, and after <see cref="Dispose"/>.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return new ValueTask(StopAsync());
    }

    private async Task StopAsync()
    {
        await _plexer.CloseAsync().ConfigureAwait(false);
        if (_plexerTask is Task run)
        {
            await run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        if (_keepAliveTask is Task keepAlive)
        {
            await keepAlive.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
