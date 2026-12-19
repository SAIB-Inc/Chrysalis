using Chrysalis.Codec;
using Chrysalis.Network.Cbor.Common;
using Chrysalis.Network.Cbor.Handshake;
using Chrysalis.Network.Core;
using Chrysalis.Network.Following;
using Chrysalis.Network.MiniProtocols;

namespace Chrysalis.Network.Multiplexer;

/// <summary>
/// Provides a high-level client for connecting to Cardano nodes.
/// </summary>
public sealed class NodeClient : IDisposable, IAsyncDisposable
{
    /// <summary>Gets the network magic number used during the handshake (e.g., 764824073 for mainnet); 0 until the client is started.</summary>
    public ulong NetworkMagic { get; private set; }

    private readonly Plexer _plexer;
    private Task? _plexerTask;
    private readonly N2CVersionContext _versions = new();
    private int _started;
    private int _disposed;

    /// <summary>Gets the accepted node-to-client version, or null before successful negotiation.</summary>
    public N2CVersion? NegotiatedVersion => _versions.NegotiatedVersion;

    /// <summary>
    /// Gets a task that settles once when the connection ends: ran to completion on local
    /// <see cref="Dispose"/> or <see cref="DisposeAsync"/> (and after a failed <see cref="StartAsync(ulong, CancellationToken)"/>
    /// with no prior connection fault), or faulted with <see cref="ConnectionClosedException"/> on a peer close or fault.
    /// </summary>
    /// <remarks>The first end wins. Awaiting this task observes the connection's end without polling.</remarks>
    public Task Completion => _plexer.Completion;

    internal ReplyLimit Replies { get; }

    /// <summary>
    /// Gets or sets how long the node may take to send a reply it owes on the local state query, local tx submission
    /// and local tx monitor protocols, to answer chain-sync's find-intersect, and to take a local state query release. The default is 180 seconds;
    /// <see cref="Timeout.InfiniteTimeSpan"/> turns the limit off. A new value applies to calls that start after it is set.
    /// </summary>
    /// <remarks>
    /// A large local state query on mainnet (for example a whole-UTxO or stake-distribution query) can run longer than
    /// 180 seconds; raise this property or set it to <see cref="Timeout.InfiniteTimeSpan"/> before calling such a query.
    /// When the limit passes, the connection ends: the waiting call and every later call throw
    /// <see cref="ConnectionClosedException"/> whose inner exception is a <see cref="ReplyTimeoutException"/>.
    /// After a find-intersect that failed or was cancelled, that client's <see cref="ChainSync"/> refuses further calls
    /// with <see cref="InvalidOperationException"/>; dispose the client and connect again.
    /// If a local state query, tx monitor or tx submission call fails or is cancelled after its request is sent and its reply is still owed,
    /// that handler refuses further requests with <see cref="InvalidOperationException"/>; dispose the client and connect again.
    /// The handshake reply has 10 seconds whatever this value is. Chain-sync's next-request is not limited, and neither is
    /// <c>LocalTxMonitor.AcquireAsync</c> while a snapshot is held: the node answers those when the chain or the mempool changes.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is zero, negative and not <see cref="Timeout.InfiniteTimeSpan"/>, or longer than a timer accepts.</exception>
    public TimeSpan ReplyTimeLimit { get => Replies.Value; set => Replies.Value = value; }

    /// <summary>
    /// Gets the Handshake protocol handler.
    /// </summary>
    public Handshake Handshake { get; private set; }

    /// <summary>
    /// Gets the LocalStateQuery protocol handler.
    /// </summary>
    public LocalStateQuery LocalStateQuery { get; private set; }

    /// <summary>
    /// Gets the ChainSync protocol handler.
    /// </summary>
    public ChainSync ChainSync { get; private set; }

    /// <summary>
    /// Gets the LocalTxSubmit protocol handler.
    /// </summary>
    public LocalTxSubmit LocalTxSubmit { get; private set; }

    /// <summary>
    /// Gets the LocalTxMonitor protocol handler.
    /// </summary>
    public LocalTxMonitor LocalTxMonitor { get; private set; }

    /// <summary>
    /// Initializes a new instance of the NodeClient class.
    /// </summary>
    /// <param name="plexer">The multiplexer for managing protocol channels.</param>
    private NodeClient(Plexer plexer)
    {
        _plexer = plexer ?? throw new ArgumentNullException(nameof(plexer));
        AgentChannel handshake = _plexer.SubscribeClient(ProtocolType.Handshake);
        Replies = new ReplyLimit(handshake);
        Handshake = new(handshake);
        ChainSync = new(_plexer.SubscribeClient(ProtocolType.ClientChainSync), ProtocolType.ClientChainSync, Replies);
        LocalTxSubmit = new(_plexer.SubscribeClient(ProtocolType.LocalTxSubmission), Replies);
        LocalStateQuery = new(_plexer.SubscribeClient(ProtocolType.LocalStateQuery), _versions, Replies);
        LocalTxMonitor = new(_plexer.SubscribeClient(ProtocolType.LocalTxMonitor), _versions, Replies);
    }

    /// <summary>Opens the connection; call <see cref="StartAsync(ulong, CancellationToken)"/> before any mini-protocol.</summary>
    /// <param name="socketPath">The path to the node's Unix domain socket.</param>
    /// <param name="cancellationToken">A token to cancel the connection operation.</param>
    /// <returns>A connected client that has not started.</returns>
    /// <exception cref="System.Net.Sockets.SocketException">The socket connect to <paramref name="socketPath"/> fails.</exception>
    public static Task<NodeClient> OpenAsync(string socketPath, CancellationToken cancellationToken = default) =>
        OpenBearerAsync(() => UnixBearer.CreateAsync(socketPath, cancellationToken));

    /// <summary>Opens the connection over TCP; call <see cref="StartAsync(ulong, CancellationToken)"/> before any mini-protocol.</summary>
    /// <param name="host">The host to connect to.</param>
    /// <param name="port">The port to connect to.</param>
    /// <param name="cancellationToken">A token to cancel the connection operation.</param>
    /// <returns>A connected client that has not started.</returns>
    /// <exception cref="System.Net.Sockets.SocketException">The TCP connect fails.</exception>
    public static Task<NodeClient> OpenAsync(string host, int port, CancellationToken cancellationToken = default) =>
        OpenBearerAsync(() => TcpBearer.CreateAsync(host, port, cancellationToken));

    /// <summary>
    /// Opens the connection and starts it on a public network; a private network uses the version-table form,
    /// or <see cref="OpenAsync(string, CancellationToken)"/> then <see cref="StartAsync(ulong, CancellationToken)"/>.
    /// </summary>
    /// <param name="socketPath">The path to the node's Unix domain socket.</param>
    /// <param name="network">Mainnet, Preprod or Preview.</param>
    /// <param name="cancellationToken">Cancels the connect and the handshake.</param>
    /// <returns>The started client. It is disposed if the start fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="network"/> is not Mainnet, Preprod or Preview.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The socket connect fails.</exception>
    /// <exception cref="InvalidOperationException">The accept does not match the offer.</exception>
    /// <exception cref="HandshakeRefusedException">The node supplied a typed refusal.</exception>
    public static Task<NodeClient> ConnectAsync(string socketPath, NetworkType network, CancellationToken cancellationToken = default) =>
        ConnectAsync(socketPath, VersionTables.N2cV10AndAbove(network.GetNetworkMagic()), cancellationToken);

    /// <summary>Opens the connection and starts it with an explicit version offer.</summary>
    /// <param name="socketPath">The path to the node's Unix domain socket.</param>
    /// <param name="versions">A nonempty, same-network N2C offer with query=false.</param>
    /// <param name="cancellationToken">Cancels the connect and the handshake.</param>
    /// <returns>The started client. It is disposed if the start fails.</returns>
    /// <exception cref="System.Net.Sockets.SocketException">The socket connect fails.</exception>
    /// <exception cref="ArgumentException">The offer is empty, duplicates a wire version, mixes networks or requests query mode.</exception>
    /// <exception cref="InvalidOperationException">The accept does not match the offer.</exception>
    /// <exception cref="HandshakeRefusedException">The node supplied a typed refusal.</exception>
    public static Task<NodeClient> ConnectAsync(string socketPath, N2CVersionTable versions, CancellationToken cancellationToken = default) =>
        StartedAsync(versions, () => OpenAsync(socketPath, cancellationToken), cancellationToken);

    /// <summary>
    /// Opens the connection over TCP and starts it on a public network; a private network uses the version-table form,
    /// or <see cref="OpenAsync(string, int, CancellationToken)"/> then <see cref="StartAsync(ulong, CancellationToken)"/>.
    /// </summary>
    /// <param name="host">The host to connect to.</param>
    /// <param name="port">The port to connect to.</param>
    /// <param name="network">Mainnet, Preprod or Preview.</param>
    /// <param name="cancellationToken">Cancels the connect and the handshake.</param>
    /// <returns>The started client. It is disposed if the start fails.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="network"/> is not Mainnet, Preprod or Preview.</exception>
    /// <exception cref="System.Net.Sockets.SocketException">The TCP connect fails.</exception>
    /// <exception cref="InvalidOperationException">The accept does not match the offer.</exception>
    /// <exception cref="HandshakeRefusedException">The node supplied a typed refusal.</exception>
    public static Task<NodeClient> ConnectAsync(string host, int port, NetworkType network, CancellationToken cancellationToken = default) =>
        ConnectAsync(host, port, VersionTables.N2cV10AndAbove(network.GetNetworkMagic()), cancellationToken);

    /// <summary>Opens the connection over TCP and starts it with an explicit version offer.</summary>
    /// <param name="host">The host to connect to.</param>
    /// <param name="port">The port to connect to.</param>
    /// <param name="versions">A nonempty, same-network N2C offer with query=false.</param>
    /// <param name="cancellationToken">Cancels the connect and the handshake.</param>
    /// <returns>The started client. It is disposed if the start fails.</returns>
    /// <exception cref="System.Net.Sockets.SocketException">The TCP connect fails.</exception>
    /// <exception cref="ArgumentException">The offer is empty, duplicates a wire version, mixes networks or requests query mode.</exception>
    /// <exception cref="InvalidOperationException">The accept does not match the offer.</exception>
    /// <exception cref="HandshakeRefusedException">The node supplied a typed refusal.</exception>
    public static Task<NodeClient> ConnectAsync(string host, int port, N2CVersionTable versions, CancellationToken cancellationToken = default) =>
        StartedAsync(versions, () => OpenAsync(host, port, cancellationToken), cancellationToken);

    // Owns the bearer from its creation until the client holds it.
    private static async Task<NodeClient> OpenBearerAsync<TBearer>(Func<Task<TBearer>> create)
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

    private static async Task<NodeClient> StartedAsync(N2CVersionTable versions, Func<Task<NodeClient>> open, CancellationToken cancellationToken)
    {
        NodeClient client = await open().ConfigureAwait(false);
        try
        {
            await client.StartAsync(versions, cancellationToken).ConfigureAwait(false);
            return client;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static NodeClient CreateFromBearer(IBearer bearer)
    {
        Plexer plexer = new(bearer);
        try
        {
            NodeClient client = new(plexer);
            return client;
        }
        catch
        {
            plexer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Starts the client and initializes protocol handlers.
    /// </summary>
    /// <param name="networkMagic">The network magic number for the handshake.</param>
    /// <param name="cancellationToken">Cancels startup; it does not change the lifetime of an accepted connection.</param>
    /// <remarks>Pending and later mini-protocol calls on an ended connection throw <see cref="ConnectionClosedException"/>.</remarks>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    /// <exception cref="InvalidOperationException">Thrown if the client is already started.</exception>
    /// <exception cref="HandshakeRefusedException">The node supplied a typed refusal.</exception>
    public Task StartAsync(ulong networkMagic, CancellationToken cancellationToken = default) => StartAsync(VersionTables.N2cV10AndAbove(networkMagic), cancellationToken);

    /// <summary>Starts this connection with an explicit version offer; one entry forces one version.</summary>
    /// <param name="versions">A nonempty, same-network N2C offer with query=false. Explicit untested versions do not change the default support claim.</param>
    /// <param name="cancellationToken">Cancels startup; it does not change the lifetime of an accepted connection.</param>
    /// <remarks>Pending and later mini-protocol calls on an ended connection throw <see cref="ConnectionClosedException"/>.</remarks>
    /// <exception cref="ArgumentException">The offer is empty, duplicates a wire version, mixes networks or requests query mode.</exception>
    /// <exception cref="ObjectDisposedException">The client has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The client was already started or the accept does not match its offer.</exception>
    /// <exception cref="HandshakeRefusedException">The node supplied a typed refusal.</exception>
    public async Task StartAsync(N2CVersionTable versions, CancellationToken cancellationToken = default)
    {
        N2CVersionTable offer = NormalizeOffer(versions);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The client has already started its handshake.");
        }
        NetworkMagic = offer.Value.First().Value.NetworkMagic;
        _plexerTask = _plexer.StartReading();
        try
        {
            using ReplyLimit.Wait wait = Replies.Start(ProtocolType.Handshake, ReplyLimit.Handshake);
            N2CAcceptVersion accepted = await Handshake.SendAsync<N2CAcceptVersion>(HandshakeMessages.ProposeVersions(offer), cancellationToken).ConfigureAwait(false);
            if (!offer.Value.Keys.Any(version => version.Value == accepted.Version.Value)
                || accepted.VersionData.NetworkMagic != NetworkMagic || accepted.VersionData.Query is not false)
            {
                throw new InvalidOperationException("The node accepted a version or network datum outside the explicit handshake offer.");
            }
            _versions.SetNegotiatedVersion(accepted.Version);
        }
        catch
        {
            _plexer.Dispose();
            throw;
        }
    }

    private static N2CVersionTable NormalizeOffer(N2CVersionTable versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(versions.Value);
        if (versions.Value.Count == 0)
        {
            throw new ArgumentException("A handshake must offer at least one version.", nameof(versions));
        }
        N2CVersionData first = versions.Value.First().Value
            ?? throw new ArgumentException("Handshake version data cannot be null.", nameof(versions));
        ulong magic = first.NetworkMagic;
        Dictionary<N2CVersion, N2CVersionData> sorted = [];
        HashSet<int> seen = [];
        foreach (KeyValuePair<N2CVersion, N2CVersionData> entry in versions.Value.OrderBy(entry => entry.Key.Value))
        {
            N2CVersionContext.ValidateWireVersion(entry.Key, nameof(versions));
            if (entry.Value is null || !seen.Add(entry.Key.Value) || entry.Value.NetworkMagic != magic || entry.Value.Query is not false)
            {
                throw new ArgumentException("Handshake versions must be distinct, use one network magic and have query=false.", nameof(versions));
            }
            sorted.Add(new N2CVersion(entry.Key.Value), new N2CVersionData(magic, false));
        }
        return new N2CVersionTable(sorted);
    }

    /// <summary>
    /// Follows the node's chain from a point: every block as a <see cref="RollForward"/> and every rollback as a
    /// <see cref="RollBackward"/>, in the node's order. The first event is the node's rollback to <paramref name="from"/>.
    /// </summary>
    /// <param name="from">A point on the node's chain.</param>
    /// <param name="cancellationToken">Cancels a pending move; a token given to <c>WithCancellation</c> also cancels the follow.</param>
    /// <remarks>
    /// For a started client. Nothing is sent before the first move, and the stream does not end by itself. One follow at a time
    /// drives <see cref="ChainSync"/>, until its enumerator is disposed: do not call <see cref="ChainSync"/> meanwhile.
    /// The first move throws <see cref="InvalidOperationException"/> when the node does not have <paramref name="from"/>, while
    /// another follow has not been disposed, and after a follow that was left while the node still owed it a reply; after the last,
    /// dispose the client and connect again. A connection that ends is reported as <see cref="ConnectionClosedException"/>.
    /// The result can be enumerated only once.
    /// </remarks>
    public IAsyncEnumerable<ChainEvent> Follow(Point from, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(from);
        return new ChainFollower(ChainSync, null, from, 1, cancellationToken);
    }

    /// <summary>
    /// Checks if the plexer is running and its connection has not ended.
    /// </summary>
    /// <returns><see langword="true"/> once started and while <see cref="Completion"/> is pending; otherwise <see langword="false"/>.</returns>
    public bool IsPlexerHealthy() => _plexer.IsPlexerHealthy();

    /// <summary>
    /// Gets the exception that ended the connection, if any.
    /// </summary>
    /// <returns>
    /// The first fault cause, the <see cref="ConnectionClosedException"/> itself on a clean peer close,
    /// or <see langword="null"/> before an end or after a local disposal.
    /// </returns>
    public Exception? GetPlexerException() => _plexer.GetPlexerException();

    /// <summary>
    /// Disposes the client and releases all resources.
    /// </summary>
    public void Dispose()
    {
        Volatile.Write(ref _disposed, 1);
        _plexer.Dispose();
    }

    /// <summary>
    /// Disposes the client and completes once its read loop has stopped and its socket is closed.
    /// It may be called more than once, and after <see cref="Dispose"/>.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        Volatile.Write(ref _disposed, 1);
        return new(StopAsync());
    }

    private async Task StopAsync()
    {
        await _plexer.CloseAsync().ConfigureAwait(false);
        if (_plexerTask is Task run)
        {
            await run.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
