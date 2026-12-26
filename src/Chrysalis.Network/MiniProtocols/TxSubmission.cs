using Chrysalis.Codec.Serialization;
using Chrysalis.Codec.Types.Cardano.Core;
using Chrysalis.Codec.Types.Cardano.Core.Transaction;
using Chrysalis.Network.Cbor.LocalTxMonitor;
using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Cbor.TxSubmission;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>
/// The sending side of the Ouroboros tx-submission mini-protocol (N2N): hands transactions to a peer, which pulls them.
/// </summary>
/// <remarks>
/// A peer never says whether its mempool accepted a transaction, and no answer means nothing: look for the transaction on the chain,
/// with a deadline, as a dropped one never appears there. cardano-node asks for the first transaction 60 seconds after the protocol
/// starts, unless its operator changed that, and for later ones at once: call <see cref="StartAsync"/> early and keep the connection.
/// The calls have no time limit of their own: the waits are long by design, and a <see cref="PeerClient"/> ends the connection to a
/// peer that stops answering its keep-alives, within about 80 seconds at the default interval. Only one call may run at a time. If a
/// call fails or is cancelled after it has offered its transaction, the handler refuses further calls: dispose the client and connect again.
/// </remarks>
public sealed class TxSubmission(AgentChannel channel)
{
    private readonly AgentChannel _channel = channel;
    private readonly ChannelBuffer _buffer = new(channel);
    private readonly OwedReply _owed = new(channel);
    private bool _started;
    private bool _asked; // The peer's request for the next transaction is open. It waits here between two calls.

    /// <summary>
    /// Starts the protocol: sends its opening message and completes, without waiting for the peer. <see cref="SubmitAsync"/> waits for
    /// the peer's first request, and starts the protocol itself if nobody has. A later call does nothing.
    /// </summary>
    /// <param name="cancellationToken">Cancels the send; a later call sends it.</param>
    /// <exception cref="InvalidOperationException">Another call has not finished.</exception>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        using OwedReply.Turn turn = _owed.Take();
        await StartOnceAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Offers a transaction to the peer, sends it if the peer asks for it, and completes when the peer is done with it.
    /// </summary>
    /// <param name="transaction">The signed transaction with its era, 1 (Shelley) to 7 (Dijkstra), as for <see cref="LocalTxSubmit"/>.</param>
    /// <param name="cancellationToken">Cancels the call; a call cancelled while it waits for the peer's request leaves that request to the next call.</param>
    /// <returns>
    /// Whether the peer asked for the transaction. True: it has the bytes, and has put them in its mempool or dropped them.
    /// False: it did not need them, as a node that has the transaction already. Neither says that the transaction is valid.
    /// </returns>
    /// <exception cref="CborDecodeException">The bytes are not a transaction of that era, and nothing is sent; or a message of the peer does not decode, which ends the connection, and the peer may have the transaction.</exception>
    /// <exception cref="InvalidOperationException">Another call has not finished, or the peer broke the protocol, which ends the connection.</exception>
    public async Task<bool> SubmitAsync(EraTx transaction, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        Transaction read = Transaction.Read(transaction.Tx.Value, (Era)transaction.Era, out int consumed);
        if (consumed != transaction.Tx.Value.Length) { throw CborError.Decode(transaction.Tx.Value, consumed, nameof(Transaction), "single transaction", "trailing bytes"); }
        EraTxId id = new(transaction.Era, read.Id.ToArray());
        uint size = (uint)CborSerializer.SerializeToMemory(transaction).Length;
        using OwedReply.Turn turn = _owed.Take();
        await StartOnceAsync(cancellationToken).ConfigureAwait(false);
        if (!_asked)
        {
            // A node's first request comes defaultTxSubmissionInitDelay after MsgInit: 60 seconds at the ouroboros-network tags cardano-diffusion-1.1.1.0,
            // -1.3.0.0, -1.4.1.0 and -2.0.0.0 (ouroboros-network/lib/Ouroboros/Network/TxSubmission/Inbound/V2/Types.hs).
            TxSubmissionMessage first = await _buffer.ReceiveFullMessageAsync<TxSubmissionMessage>(cancellationToken).ConfigureAwait(false);
            if (first is not RequestTxIds { Blocking: true, Acknowledged: 0, Requested: > 0 }) { throw Broken(first); }
            _asked = true;
        }
        await _buffer.SendFullMessageAsync(new ReplyTxIds(1, [new TxIdAndSize(id, size)]), cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        _asked = false;
        bool taken = false;
        while (true)
        {
            TxSubmissionMessage message = await _buffer.ReceiveFullMessageAsync<TxSubmissionMessage>(cancellationToken).ConfigureAwait(false);
            switch (message)
            {
                case RequestTxs { TxIds: [EraTxId wanted] } when !taken && wanted.Hash.Span.SequenceEqual(id.Hash.Span):
                    await _buffer.SendFullMessageAsync(new ReplyTxs(3, [transaction]), cancellationToken).ConfigureAwait(false);
                    taken = true;
                    break;
                case RequestTxIds { Blocking: false, Acknowledged: 0, Requested: > 0 }:
                    await _buffer.SendFullMessageAsync(new ReplyTxIds(1, []), cancellationToken).ConfigureAwait(false);
                    break;
                case RequestTxIds { Blocking: true, Acknowledged: 1, Requested: > 0 }:
                    _asked = true;
                    return _owed.Read(taken);
                default:
                    throw Broken(message);
            }
        }
    }

    private async Task StartOnceAsync(CancellationToken cancellationToken)
    {
        if (!_started)
        {
            await _buffer.SendFullMessageAsync(new Init(6), cancellationToken).ConfigureAwait(false);
            _started = true;
        }
    }

    // Ends the connection, as a message that does not decode does.
    private InvalidOperationException Broken(TxSubmissionMessage message)
    {
        InvalidOperationException error = new($"The peer broke the tx-submission protocol with an unexpected {message.GetType().Name}.");
        _channel.End(error);
        return error;
    }
}
