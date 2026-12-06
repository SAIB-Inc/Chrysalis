using Chrysalis.Network.Cbor.LocalTxSubmit;
using Chrysalis.Network.Core;
using Chrysalis.Network.Multiplexer;

namespace Chrysalis.Network.MiniProtocols;

/// <summary>
/// Implementation of the Ouroboros LocalTxSubmit mini-protocol for submitting transactions to the Cardano node.
/// </summary>
/// <remarks>Only one request may run at a time. If a call fails or is cancelled after its request is sent and the node still owes its reply, the handler refuses further requests: dispose the client and connect again.</remarks>
public class LocalTxSubmit(AgentChannel channel) : IMiniProtocol
{
    private readonly ChannelBuffer _channelBuffer = new(channel);
    private readonly OwedReply _owed = new(channel);
    private readonly ReplyLimit? _replies;

    internal LocalTxSubmit(AgentChannel channel, ReplyLimit? replies) : this(channel) => _replies = replies;

    /// <summary>
    /// Gets whether the protocol is done.
    /// </summary>
    public bool IsDone => false;

    /// <summary>
    /// Submits a transaction to the Cardano node's mempool and waits for the acceptance or rejection response.
    /// </summary>
    /// <param name="submit">The transaction submission message containing the serialized transaction.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The submission response indicating acceptance or rejection with reason.</returns>
    public async Task<LocalTxSubmissionMessage> SubmitTxAsync(SubmitTx submit, CancellationToken cancellationToken)
    {
        using OwedReply.Turn turn = _owed.Take();
        using ReplyLimit.Wait? wait = _replies?.Start(ProtocolType.LocalTxSubmission);
        await _channelBuffer.SendFullMessageAsync(submit, cancellationToken).ConfigureAwait(false);
        _owed.Sent();
        return _owed.Read(await _channelBuffer.ReceiveFullMessageAsync<LocalTxSubmissionMessage>(cancellationToken).ConfigureAwait(false));
    }
}
