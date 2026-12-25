using Chrysalis.Codec.Serialization.Attributes;
using Chrysalis.Codec.Types;
using Chrysalis.Network.Cbor.LocalTxMonitor;
using Chrysalis.Network.Cbor.LocalTxSubmit;

namespace Chrysalis.Network.Cbor.TxSubmission;

/// <summary>
/// Base type for the CBOR messages of the Ouroboros tx-submission mini-protocol, version 2 (N2N).
/// The peer asks; the side that has the transactions answers.
/// </summary>
[CborSerializable]
[CborUnion]
public closed partial record TxSubmissionMessage : CborRecord;

/// <summary>
/// The peer asks for the ids of new transactions and acknowledges earlier ones (MsgRequestTxIds).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 0 for this message type).</param>
/// <param name="Blocking">Whether the answer may wait until there is a transaction; true exactly when no id is left unacknowledged.</param>
/// <param name="Acknowledged">How many of the oldest ids the peer is done with.</param>
/// <param name="Requested">The most ids the answer may hold.</param>
[CborSerializable]
[CborList]
[CborIndex(0)]
public partial record RequestTxIds(
    [CborOrder(0)] int Idx,
    [CborOrder(1)] bool Blocking,
    [CborOrder(2)] ushort Acknowledged,
    [CborOrder(3)] ushort Requested
) : TxSubmissionMessage;

/// <summary>
/// The ids of new transactions, oldest first (MsgReplyTxIds).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 1 for this message type).</param>
/// <param name="TxIds">The ids and sizes; empty only in answer to a request that does not block.</param>
[CborSerializable]
[CborList]
[CborIndex(1)]
public partial record ReplyTxIds(
    [CborOrder(0)] int Idx,
    [CborOrder(1), CborIndefinite] List<TxIdAndSize> TxIds
) : TxSubmissionMessage;

/// <summary>
/// The peer asks for transactions it was given the ids of (MsgRequestTxs).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 2 for this message type).</param>
/// <param name="TxIds">The ids of the transactions.</param>
[CborSerializable]
[CborList]
[CborIndex(2)]
public partial record RequestTxs(
    [CborOrder(0)] int Idx,
    [CborOrder(1), CborIndefinite] List<EraTxId> TxIds
) : TxSubmissionMessage;

/// <summary>
/// The transactions the peer asked for (MsgReplyTxs).
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 3 for this message type).</param>
/// <param name="Txs">The era-tagged transactions.</param>
[CborSerializable]
[CborList]
[CborIndex(3)]
public partial record ReplyTxs(
    [CborOrder(0)] int Idx,
    [CborOrder(1), CborIndefinite] List<EraTx> Txs
) : TxSubmissionMessage;

/// <summary>
/// Opens the protocol (MsgInit); after it the peer asks.
/// </summary>
/// <param name="Idx">The CBOR message index identifier (always 6 for this message type).</param>
[CborSerializable]
[CborList]
[CborIndex(6)]
public partial record Init(
    [CborOrder(0)] int Idx
) : TxSubmissionMessage;

/// <summary>
/// A transaction id with the size of its transaction.
/// </summary>
/// <param name="TxId">The era-tagged id.</param>
/// <param name="Size">The size in bytes of the era-tagged transaction as it is sent.</param>
[CborSerializable]
[CborList]
public partial record TxIdAndSize(
    [CborOrder(0)] EraTxId TxId,
    [CborOrder(1)] uint Size
) : CborRecord;
