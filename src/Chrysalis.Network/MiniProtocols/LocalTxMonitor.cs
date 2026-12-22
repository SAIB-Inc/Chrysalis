using Chrysalis.Network.Cbor.LocalTxMonitor;
using Chrysalis.Network.Cbor.Handshake;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>
/// Implementation of the Ouroboros LocalTxMonitor mini-protocol for monitoring the local mempool.
/// Allows querying transactions, sizes, and measures from the Cardano node's mempool.
/// </summary>
/// <remarks>Only one request may run at a time. If a call fails or is cancelled after its request is sent and the node still owes its reply, the handler refuses further requests: dispose the client and connect again.</remarks>
public class LocalTxMonitor : IMiniProtocol
{
    private readonly ChannelBuffer _channelBuffer;
    private readonly OwedReply _owed;
    private readonly N2CVersionContext? _versions;
    private readonly ReplyLimit? _replies;
    private bool _acquired;

    /// <summary>Initializes a standalone handler whose negotiated version remains the caller's responsibility.</summary>
    /// <param name="channel">The local-tx-monitor channel.</param>
    /// <remarks>For compatibility, operations behave as before when this legacy constructor has no negotiated context.</remarks>
    public LocalTxMonitor(AgentChannel channel) : this(channel, (N2CVersionContext?)null) { }

    /// <summary>Initializes a standalone handler bound to its caller's negotiated N2C version.</summary>
    /// <param name="channel">The local-tx-monitor channel.</param>
    /// <param name="negotiatedVersion">The real negotiated N2C wire version.</param>
    public LocalTxMonitor(AgentChannel channel, N2CVersion negotiatedVersion) : this(channel, new N2CVersionContext(negotiatedVersion)) { }

    internal LocalTxMonitor(AgentChannel channel, N2CVersionContext? versions, ReplyLimit? replies = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        _channelBuffer = new ChannelBuffer(channel);
        _owed = new OwedReply(channel);
        _versions = versions;
        _replies = replies;
    }

    /// <summary>
    /// Gets whether the protocol is done.
    /// </summary>
    public bool IsDone => false;

    /// <summary>
    /// Acquires a snapshot of the current mempool state for subsequent queries.
    /// Called while a snapshot is held, it waits until the mempool changes; that wait has no reply time limit.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The response message from the Cardano node.</returns>
    public async Task<LocalTxMonitorMessage> AcquireAsync(CancellationToken cancellationToken)
    {
        Acquire acquire = LocalTxMonitorMessages.Acquire();
        // With a snapshot held this is the node's await-acquire: it answers when the mempool changes, so no limit applies.
        using OwedReply.Turn turn = _owed.Take();
        using ReplyLimit.Wait? wait = _acquired ? null : _replies?.Start(ProtocolType.LocalTxMonitor);
        await _channelBuffer.SendFullMessageAsync(acquire, cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        LocalTxMonitorMessage reply = _owed.Read(await _channelBuffer.ReceiveFullMessageAsync<LocalTxMonitorMessage>(cancellationToken).ConfigureAwait(false));
        _acquired = reply is Acquired;
        return reply;
    }

    /// <summary>
    /// Releases the acquired mempool snapshot. The node sends no reply, so this returns once the release is sent;
    /// a new snapshot can then be acquired on the same connection. When no snapshot is acquired it sends nothing.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>A task that completes when the release is sent.</returns>
    /// <exception cref="OperationCanceledException">The token is already cancelled; nothing is sent.</exception>
    public async Task ReleaseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_acquired)
        {
            return;
        }

        await _channelBuffer.SendFullMessageAsync(LocalTxMonitorMessages.Release(), cancellationToken).ConfigureAwait(false);
        _acquired = false;
    }

    /// <summary>
    /// Retrieves the next transaction from the acquired mempool snapshot.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The response message containing the next transaction or an empty response if no more transactions.</returns>
    /// <exception cref="InvalidOperationException">No mempool snapshot is acquired; nothing is sent.</exception>
    public async Task<LocalTxMonitorMessage> NextTxAsync(CancellationToken cancellationToken)
    {
        EnsureAcquired(nameof(NextTxAsync));
        NextTx nextTx = LocalTxMonitorMessages.NextTx();
        using OwedReply.Turn turn = _owed.Take();
        using ReplyLimit.Wait? wait = _replies?.Start(ProtocolType.LocalTxMonitor);
        await _channelBuffer.SendFullMessageAsync(nextTx, cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        return _owed.Read(await _channelBuffer.ReceiveFullMessageAsync<LocalTxMonitorMessage>(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Checks whether a transaction is in the acquired mempool snapshot.
    /// </summary>
    /// <param name="txId">The transaction id as 64 hexadecimal digits, sent with the Conway era.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The node's <see cref="ReplyHasTx"/>.</returns>
    /// <exception cref="ArgumentException">Thrown before anything is sent when <paramref name="txId"/> is not 64 hexadecimal digits.</exception>
    /// <exception cref="InvalidOperationException">No mempool snapshot is acquired; nothing is sent.</exception>
    public Task<LocalTxMonitorMessage> HasTxAsync(string txId, CancellationToken cancellationToken) =>
        HasTxAsync(LocalTxMonitorMessages.ConwayTxId(txId), cancellationToken);

    /// <summary>
    /// Checks whether a transaction is in the acquired mempool snapshot.
    /// </summary>
    /// <param name="txId">The era-tagged transaction id.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The node's <see cref="ReplyHasTx"/>.</returns>
    /// <exception cref="ArgumentException">Thrown before anything is sent when the id is not 32 bytes.</exception>
    /// <exception cref="InvalidOperationException">No mempool snapshot is acquired; nothing is sent.</exception>
    public async Task<LocalTxMonitorMessage> HasTxAsync(EraTxId txId, CancellationToken cancellationToken)
    {
        EnsureAcquired(nameof(HasTxAsync));
        HasTx hasTx = LocalTxMonitorMessages.HasTx(txId);
        using OwedReply.Turn turn = _owed.Take();
        using ReplyLimit.Wait? wait = _replies?.Start(ProtocolType.LocalTxMonitor);
        await _channelBuffer.SendFullMessageAsync(hasTx, cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        return _owed.Read(await _channelBuffer.ReceiveFullMessageAsync<LocalTxMonitorMessage>(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Retrieves the current mempool size information (number of transactions, total bytes, etc.).
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The response message containing mempool size data.</returns>
    /// <exception cref="InvalidOperationException">No mempool snapshot is acquired; nothing is sent.</exception>
    public async Task<LocalTxMonitorMessage> GetSizesAsync(CancellationToken cancellationToken)
    {
        EnsureAcquired(nameof(GetSizesAsync));
        GetSizes getSizes = LocalTxMonitorMessages.DefaultGetSizes;
        using OwedReply.Turn turn = _owed.Take();
        using ReplyLimit.Wait? wait = _replies?.Start(ProtocolType.LocalTxMonitor);
        await _channelBuffer.SendFullMessageAsync(getSizes, cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        return _owed.Read(await _channelBuffer.ReceiveFullMessageAsync<LocalTxMonitorMessage>(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Retrieves mempool capacity measures from the Cardano node (requires N2C V20 when context is available).
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The response message containing mempool measures.</returns>
    /// <exception cref="InvalidOperationException">No mempool snapshot is acquired; nothing is sent.</exception>
    public async Task<LocalTxMonitorMessage> GetMeasuresAsync(CancellationToken cancellationToken)
    {
        _versions?.EnsureMinimum(32788, nameof(GetMeasuresAsync));
        EnsureAcquired(nameof(GetMeasuresAsync));
        GetMeasures getMeasures = LocalTxMonitorMessages.DefaultGetMeasures;
        using OwedReply.Turn turn = _owed.Take();
        using ReplyLimit.Wait? wait = _replies?.Start(ProtocolType.LocalTxMonitor);
        await _channelBuffer.SendFullMessageAsync(getMeasures, cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        return _owed.Read(await _channelBuffer.ReceiveFullMessageAsync<LocalTxMonitorMessage>(cancellationToken).ConfigureAwait(false));
    }

    private void EnsureAcquired(string call)
    {
        if (!_acquired)
        {
            throw new InvalidOperationException($"LocalTxMonitor cannot run {call} without an acquired mempool snapshot. Call AcquireAsync first.");
        }
    }
}
